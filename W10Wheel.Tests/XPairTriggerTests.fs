module XPairTriggerTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The double triggers of a left or right button and an X button (LX1, LX2, RX1, RX2): they work
// as the LR trigger does, with the X button in place of the other of the left and right buttons.
// Each test runs for the four of them. The resent inputs are taken back through the hook
// (receive), as Windows sends them.

open Xunit
open Harness

let private eq (expected: Decision) (actual: Decision) = Assert.Equal(expected, actual)
let private notScrolling () = Assert.False(isScrolling ())
let private scrolling () = Assert.True(isScrolling ())

let private sentInputs (count: int) = takeSent count 1000

let private buttonsOf (inputs: WinAPI.MINPUT list) = inputs |> List.choose buttonOfInput

let private sentButtons (count: int) = buttonsOf (sentInputs count)

// The inputs sent (count of them) are those, and pass the hook when they come back
let private sentAndPassed (expected: (Button * bool) list) =
    let inputs = sentInputs expected.Length
    Assert.Equal<(Button * bool) list>(expected, buttonsOf inputs)
    for i in inputs do
        eq Pass (receive i)

// (the trigger, its left or right button, its X button, the other of the left and right buttons,
// the other X button)
type private Case =
    { trigger: string; lr: Button; x: Button; other: Button; otherX: Button }

let private cases = [
    { trigger = DataID.LX1; lr = Left; x = X1; other = Right; otherX = X2 }
    { trigger = DataID.LX2; lr = Left; x = X2; other = Right; otherX = X1 }
    { trigger = DataID.RX1; lr = Right; x = X1; other = Left; otherX = X2 }
    { trigger = DataID.RX2; lr = Right; x = X2; other = Left; otherX = X1 } ]

// The two buttons of the pair in both orders: (first, second)
let private orders (c: Case) = [ (c.lr, c.x); (c.x, c.lr) ]

let private mkTargets (pairs: (int * Remap.Target) list) =
    let arr = Array.create Remap.BUTTON_COUNT Remap.Target.NoChange
    for i, t in pairs do
        arr.[i] <- t
    arr

let private setRemap (enabled: bool) (pairs: (int * Remap.Target) list) =
    Remap.ForTests.setConfig { enabled = enabled; targets = mkTargets pairs }

// The button index of Remap (Mouse.buttonOf)
let private indexOf = function
    | Left -> 0 | Right -> 1 | Middle -> 2 | X1 -> 3 | X2 -> 4

[<Fact>]
let ``N1 the pair pressed in either order starts the scroll`` () =
    for c in cases do
        for first, second in orders c do
            reset c.trigger DataID.None
            eq Suppress (down first 10 10 100)
            notScrolling ()
            eq Suppress (down second 10 10 150)
            scrolling ()
            Assert.False(waitTimesOut ())
            eq Suppress (up first 10 10 200)
            eq Suppress (up second 10 10 500)
            notScrolling ()
            Assert.True(noneSent 50)

[<Fact>]
let ``N2 the pair's scroll ends at the second up, is locked by quick ups, and ended by a down`` () =
    for c in cases do
        reset c.trigger DataID.None

        // The first up keeps the scroll; the second, later than the locktime, ends it
        down c.lr 0 0 100 |> ignore
        down c.x 0 0 150 |> ignore
        eq Suppress (up c.lr 0 0 200)
        scrolling ()
        eq Suppress (up c.x 0 0 500)
        notScrolling ()

        // Within the locktime: locked, the other button's down ends it
        down c.lr 0 0 1000 |> ignore
        down c.x 0 0 1050 |> ignore
        up c.x 0 0 1100 |> ignore
        up c.lr 0 0 1150 |> ignore
        scrolling ()
        eq Suppress (down c.other 0 0 1500)
        notScrolling ()
        eq Suppress (up c.other 0 0 1550)
        Assert.True(noneSent 50)

        // Locked, the pair pressed again: the first down ends the scroll, the second waits, and
        // its click is resent (the first's up suppressed as an up without its down), as the LR
        // trigger does
        down c.lr 0 0 2000 |> ignore
        down c.x 0 0 2050 |> ignore
        up c.x 0 0 2100 |> ignore
        up c.lr 0 0 2150 |> ignore
        scrolling ()
        eq Suppress (down c.lr 0 0 2500)
        notScrolling ()
        eq Suppress (down c.x 0 0 2550)
        eq Suppress (up c.lr 0 0 2600)
        eq Suppress (up c.x 0 0 2650)
        sentAndPassed [ (c.x, true); (c.x, false) ]
        notScrolling ()

[<Fact>]
let ``N3 a timed out wait resends its down, its up passes, of the X button too`` () =
    // The X button sent with its mouseData (buttonOfInput fails on a wrong one)
    for c in cases do
        for b in [ c.lr; c.x ] do
            reset c.trigger DataID.None
            eq Suppress (down b 50 60 100)
            Assert.True(waitTimesOut ())
            sentAndPassed [ (b, true) ]
            eq Pass (up b 50 60 400)
            notScrolling ()
            Assert.True(noneSent 50)

[<Fact>]
let ``N4 a button of the pair released at its point resends its click`` () =
    for c in cases do
        for b in [ c.lr; c.x ] do
            reset c.trigger DataID.None
            eq Suppress (down b 10 10 100)
            eq Suppress (up b 10 10 150)
            sentAndPassed [ (b, true); (b, false) ]
            Assert.False(waitTimesOut ())
            notScrolling ()

[<Fact>]
let ``N5 a move ends the wait: the down resent, its up passes`` () =
    for c in cases do
        for b in [ c.lr; c.x ] do
            reset c.trigger DataID.None
            eq Suppress (down b 10 10 100)
            eq Suppress (move 12 10 120)
            sentAndPassed [ (b, true) ]
            eq Pass (move 14 10 130)
            eq Pass (up b 14 10 200)
            Assert.True(noneSent 50)
            notScrolling ()

[<Fact>]
let ``N6 a button not of the pair passes and ends the wait`` () =
    // The waiting down is resent at once, its up passes. Which of the resent down and the other
    // button's down the application gets first is not checked.
    for c in cases do
        for b in [ c.lr; c.x ] do
            for n in [ c.other; Middle; c.otherX ] do
                reset c.trigger DataID.None
                Ctx.ForTests.setNumber DataID.pollTimeout 3000
                eq Suppress (down b 10 10 100)
                eq Pass (down n 10 10 120)
                sentAndPassed [ (b, true) ]
                eq Pass (up n 10 10 150)
                eq Pass (up b 10 10 200)
                Assert.True(noneSent 50)
                notScrolling ()

[<Fact>]
let ``N7 the buttons not of the pair pass during the pressed scroll`` () =
    for c in cases do
        for n in [ c.other; Middle; c.otherX ] do
            reset c.trigger DataID.None
            down c.lr 0 0 100 |> ignore
            down c.x 0 0 150 |> ignore
            scrolling ()
            eq Pass (down n 0 0 200)
            eq Pass (up n 0 0 250)
            scrolling ()
            Assert.True(noneSent 50)
            eq Suppress (up c.lr 0 0 300)
            eq Suppress (up c.x 0 0 600)
            notScrolling ()

[<Fact>]
let ``N8 the trigger changed while waiting or after the resend`` () =
    for c in cases do
        // Waiting: the wait is canceled, its down not resent, its up suppressed
        reset c.trigger DataID.None
        eq Suppress (down c.x 10 10 100)
        Ctx.ForTests.setTrigger DataID.LR
        Assert.False(waitTimesOut ())
        Assert.True(noneSent 50)
        eq Suppress (up c.x 10 10 500)
        Assert.True(noneSent 50)

        // The down resent (timed out), and passed: its up passes
        reset c.trigger DataID.None
        eq Suppress (down c.x 10 10 100)
        Assert.True(waitTimesOut ())
        sentAndPassed [ (c.x, true) ]
        Ctx.ForTests.setTrigger DataID.LR
        eq Pass (up c.x 10 10 400)
        Assert.True(noneSent 50)

        // The down resent, not passed yet: its up is resent after it
        reset c.trigger DataID.None
        eq Suppress (down c.x 10 10 100)
        Assert.True(waitTimesOut ())
        Ctx.ForTests.setTrigger DataID.LR
        eq Suppress (up c.x 10 10 400)
        sentAndPassed [ (c.x, true); (c.x, false) ]
        Assert.True(noneSent 50)

        // The pair's scroll: ended, both ups suppressed
        reset c.trigger DataID.None
        down c.lr 0 0 100 |> ignore
        down c.x 0 0 150 |> ignore
        Ctx.ForTests.setTrigger DataID.Middle
        notScrolling ()
        eq Suppress (up c.lr 0 0 200)
        eq Suppress (up c.x 0 0 250)
        Assert.True(noneSent 50)

[<Fact>]
let ``N9 a button of the pair pressed again with its up missed`` () =
    for c in cases do
        for b, partner in [ (c.lr, c.x); (c.x, c.lr) ] do
            // In the scroll: it ends it, both ups suppressed, the next press waits again
            reset c.trigger DataID.None
            down c.lr 0 0 100 |> ignore
            down c.x 0 0 150 |> ignore
            scrolling ()
            eq Suppress (down b 0 0 300)
            notScrolling ()
            eq Suppress (up b 0 0 350)
            eq Suppress (up partner 0 0 400)
            Assert.True(noneSent 50)
            eq Suppress (down b 0 0 500)
            eq Suppress (down partner 0 0 520)
            scrolling ()

            // In the wait: the wait starts again from it (the first down not resent)
            reset c.trigger DataID.None
            eq Suppress (down b 0 0 100)
            eq Suppress (down b 0 0 150)
            Assert.True(noneSent 50)
            eq Suppress (down partner 0 0 200)
            scrolling ()

[<Fact>]
let ``N10 a button of the pair on an excluded window passes`` () =
    for c in cases do
        for b in [ c.lr; c.x ] do
            reset c.trigger DataID.None
            exclude ()
            addExcludedPoint 100 100
            eq Pass (down b 100 100 100)
            eq Pass (up b 100 100 150)
            notScrolling ()
            Assert.True(noneSent 50)
            // Out of it: the trigger
            eq Suppress (down c.lr 10 10 200)
            eq Suppress (down c.x 10 10 220)
            scrolling ()

[<Fact>]
let ``N11 Esc, Pause or the input lost while waiting cancels the wait`` () =
    for c in cases do
        // Esc (initState): the up, whose down reached no application, suppressed alone
        reset c.trigger DataID.None
        eq Suppress (down c.x 10 10 100)
        Ctx.initState ()
        Assert.False(waitTimesOut ())
        Assert.True(noneSent 50)
        eq Suppress (up c.x 10 10 200)

        // Pause: the up passes (the mouse hook is removed while paused)
        reset c.trigger DataID.None
        eq Suppress (down c.x 10 10 100)
        Ctx.ForTests.pauseOn ()
        Assert.False(waitTimesOut ())
        Assert.True(noneSent 50)
        eq Pass (up c.x 10 10 200)

        // The input lost: the press forgotten, its up passes
        reset c.trigger DataID.None
        eq Suppress (down c.x 10 10 100)
        Ctx.inputLost ()
        Assert.False(waitTimesOut ())
        Assert.True(noneSent 50)
        eq Pass (up c.x 10 10 200)

[<Fact>]
let ``N12 the pair ends the keyboard trigger's scroll`` () =
    for c in cases do
        for first, second in orders c do
            reset c.trigger DataID.VK_LMENU
            eq Suppress (keyDown VK_LMENU 100)
            scrolling ()
            eq Suppress (down first 10 10 150)
            eq Suppress (down second 10 10 200)
            notScrolling ()
            eq Suppress (up first 10 10 250)
            eq Suppress (up second 10 10 300)
            eq Suppress (keyUp VK_LMENU 350)
            Assert.True(noneSent 50)

[<Fact>]
let ``N13 a button of the pair released at another point with no move resends its down and up`` () =
    for c in cases do
        for b in [ c.lr; c.x ] do
            reset c.trigger DataID.None
            eq Suppress (down b 10 10 100)
            eq Suppress (up b 20 20 150)
            sentAndPassed [ (b, true); (b, false) ]
            notScrolling ()

[<Fact>]
let ``N14 the partner exactly at pollTimeout is the pair, 1 ms later is not`` () =
    // The timer not ticked yet in both
    for c in cases do
        for first, second in orders c do
            reset c.trigger DataID.None
            eq Suppress (down first 10 10 100)
            eq Suppress (down second 10 10 300)
            scrolling ()
            Assert.True(noneSent 50)

            // Later: the first's wait timed out (its down resent), the second waits itself
            reset c.trigger DataID.None
            eq Suppress (down first 10 10 100)
            eq Suppress (down second 10 10 301)
            notScrolling ()
            sentAndPassed [ (first, true) ]
            Assert.True(waitTimesOut ())
            sentAndPassed [ (second, true) ]
            eq Pass (up first 10 10 700)
            eq Pass (up second 10 10 720)
            Assert.True(noneSent 50)

[<Fact>]
let ``N15 the locked scroll ended by a button of the pair: its up does not end the partner's wait`` () =
    // Its down ended the scroll (suppressed), the partner waits: its up is suppressed as an up
    // without its down, and the wait goes on (it makes the pair again)
    for c in cases do
        for b, partner in [ (c.x, c.lr); (c.lr, c.x) ] do
            reset c.trigger DataID.None
            down c.lr 0 0 100 |> ignore
            down c.x 0 0 150 |> ignore
            up c.lr 0 0 200 |> ignore
            up c.x 0 0 250 |> ignore
            scrolling ()
            eq Suppress (down b 0 0 1000)
            notScrolling ()
            eq Suppress (down partner 0 0 1050)
            eq Suppress (up b 0 0 1100)
            Assert.True(noneSent 50)
            eq Suppress (down b 0 0 1150)
            scrolling ()

[<Fact>]
let ``N16 the pair whose scroll cannot start resends both downs, their ups pass`` () =
    // RawInput refused: as the LR trigger, both clicks reach the application in their order
    for c in cases do
        for first, second in orders c do
            reset c.trigger DataID.None
            rawInputFails <- true
            try
                eq Suppress (down first 10 10 100)
                eq Suppress (down second 10 10 120)
                notScrolling ()
                sentAndPassed [ (first, true); (second, true) ]
                eq Pass (up second 10 10 200)
                eq Pass (up first 10 10 220)
                notScrolling ()
                Assert.True(noneSent 50)
            finally
                rawInputFails <- false
            // RawInput registered again: the pair starts the scroll
            eq Suppress (down first 10 10 300)
            eq Suppress (down second 10 10 320)
            scrolling ()

[<Fact>]
let ``R-1 the X button remapped: its resent down and up are of the target`` () =
    for c in cases do
        reset c.trigger DataID.None
        setRemap true [ indexOf c.x, Remap.Target.Button 2 ]
        eq Suppress (down c.x 10 10 100)
        Assert.True(waitTimesOut ())
        sentAndPassed [ (Middle, true) ]
        eq Suppress (up c.x 10 10 400)
        sentAndPassed [ (Middle, false) ]
        Assert.True(noneSent 50)

        // Its click
        eq Suppress (down c.x 10 10 500)
        eq Suppress (up c.x 10 10 550)
        sentAndPassed [ (Middle, true); (Middle, false) ]

[<Fact>]
let ``R-2 the X button Disabled sends nothing`` () =
    for c in cases do
        reset c.trigger DataID.None
        setRemap true [ indexOf c.x, Remap.Target.Disabled ]
        eq Suppress (down c.x 10 10 100)
        Assert.True(waitTimesOut ())
        Assert.True(noneSent 50)
        eq Suppress (up c.x 10 10 400)
        Assert.True(noneSent 50)
        eq Suppress (down c.x 10 10 500)
        eq Suppress (up c.x 10 10 550)
        Assert.True(noneSent 50)

[<Fact>]
let ``R-3 the remap is checked against the new triggers as against the LR trigger`` () =
    // Their X button is not consumed by the trigger (resent after the wait), as the other button of
    // the LR trigger
    let targetsList = [
        []
        [ 0, Remap.Target.Disabled ]
        [ 1, Remap.Target.Disabled ]
        [ 3, Remap.Target.Disabled ]
        [ 4, Remap.Target.Disabled ]
        [ 0, Remap.Target.Disabled; 3, Remap.Target.Button 0 ]
        [ 1, Remap.Target.Disabled; 3, Remap.Target.Button 1 ]
        [ 0, Remap.Target.Disabled; 4, Remap.Target.Button 0 ]
        [ 1, Remap.Target.Disabled; 4, Remap.Target.Button 1 ]
        [ 0, Remap.Target.Disabled; 2, Remap.Target.Button 0 ] ]
    for t in [ Mouse.LX1Trigger; Mouse.LX2Trigger; Mouse.RX1Trigger; Mouse.RX2Trigger ] do
        for pairs in targetsList do
            let targets = mkTargets pairs
            Assert.Equal(Remap.validateForTrigger Mouse.LRTrigger targets,
                         Remap.validateForTrigger t targets)

[<Fact>]
let ``R-4 the X button Disabled still makes the pair`` () =
    for c in cases do
        reset c.trigger DataID.None
        setRemap true [ indexOf c.x, Remap.Target.Disabled ]
        eq Suppress (down c.lr 10 10 100)
        eq Suppress (down c.x 10 10 120)
        scrolling ()

[<Fact>]
let ``R-5 the remap turned off before the physical up releases the target once`` () =
    for c in cases do
        reset c.trigger DataID.None
        setRemap true [ indexOf c.x, Remap.Target.Button 2 ]
        eq Suppress (down c.x 10 10 100)
        Assert.True(waitTimesOut ())
        sentAndPassed [ (Middle, true) ]
        // Released at the change, the physical up sends nothing
        setRemap false []
        sentAndPassed [ (Middle, false) ]
        eq Suppress (up c.x 10 10 400)
        Assert.True(noneSent 50)

[<Fact>]
let ``R-6 the resent down still queued when the input is lost is released after it`` () =
    for c in cases do
        reset c.trigger DataID.None
        setRemap true [ indexOf c.x, Remap.Target.Button 2 ]
        holdSender ()
        eq Suppress (down c.x 10 10 100)
        Assert.True(waitTimesOut ())
        Ctx.inputLost ()
        releaseSender ()
        sentAndPassed [ (Middle, true); (Middle, false) ]
        Assert.True(noneSent 50)

[<Fact>]
let ``R-7 Pause releases the target of the resent down`` () =
    for c in cases do
        reset c.trigger DataID.None
        setRemap true [ indexOf c.x, Remap.Target.Button 2 ]
        eq Suppress (down c.x 10 10 100)
        Assert.True(waitTimesOut ())
        sentAndPassed [ (Middle, true) ]
        setPaused true
        Assert.Equal<(Button * bool) list>([ (Middle, false) ], sentButtons 1)
        Assert.True(noneSent 50)

[<Fact>]
let ``R-8 Esc releases the target, the physical up sends nothing`` () =
    // As for the LR trigger: initState releases the buttons held as remapped (Windows.
    // resetRemapState), and the physical up is dropped as an up whose down did not reach the
    // application (the left button swapped with the middle one for the LR trigger: a Left button
    // kept)
    let lr = (DataID.LR, Left, [ 0, Remap.Target.Button 2; 2, Remap.Target.Button 0 ])
    let xs = cases |> List.map (fun c -> (c.trigger, c.x, [ indexOf c.x, Remap.Target.Button 2 ]))
    for trigger, b, targets in lr :: xs do
        reset trigger DataID.None
        setRemap true targets
        eq Suppress (down b 10 10 100)
        Assert.True(waitTimesOut ())
        sentAndPassed [ (Middle, true) ]
        Ctx.initState ()
        sentAndPassed [ (Middle, false) ]
        eq Suppress (up b 10 10 400)
        Assert.True(noneSent 50)

[<Fact>]
let ``R-9a a trigger change with no conflict: the target released at the physical up`` () =
    for c in cases do
        reset c.trigger DataID.None
        setRemap true [ indexOf c.x, Remap.Target.Button 2 ]
        eq Suppress (down c.x 10 10 100)
        Assert.True(waitTimesOut ())
        sentAndPassed [ (Middle, true) ]
        Ctx.ForTests.setTrigger DataID.LR
        Assert.True(noneSent 50)
        eq Suppress (up c.x 10 10 400)
        sentAndPassed [ (Middle, false) ]
        Assert.True(noneSent 50)

[<Fact>]
let ``R-9b a trigger change to a conflict: the target released at the change`` () =
    // The X button gives the only left or right button (the other one Disabled): the single
    // trigger of the X button consumes it, the remap is suspended
    for c in cases do
        reset c.trigger DataID.None
        setRemap true [ indexOf c.x, Remap.Target.Button (indexOf c.other)
                        indexOf c.other, Remap.Target.Disabled ]
        eq Suppress (down c.x 10 10 100)
        Assert.True(waitTimesOut ())
        sentAndPassed [ (c.other, true) ]
        Ctx.ForTests.setTrigger (if c.x = X1 then DataID.X1 else DataID.X2)
        sentAndPassed [ (c.other, false) ]
        eq Suppress (up c.x 10 10 400)
        Assert.True(noneSent 50)

[<Fact>]
let ``S-2 the new triggers are listed last, after X2Drag, named as the LR trigger`` () =
    let items = Ctx.ForTests.triggerItems ()
    let values = items |> List.map fst
    let i = values |> List.findIndex ((=) DataID.X2Drag)
    Assert.Equal(values.Length, i + 5)
    Assert.Equal<string list>(
        [ DataID.LX1; DataID.LX2; DataID.RX1; DataID.RX2 ], values |> List.skip (i + 1) |> List.take 4)
    let texts = items |> List.map snd |> List.skip (i + 1) |> List.take 4
    Assert.Equal<string list>(
        [ "LX1 (Left <<-->> X1)"; "LX2 (Left <<-->> X2)"
          "RX1 (Right <<-->> X1)"; "RX2 (Right <<-->> X2)" ], texts)
    Assert.Equal<string list>(
        [ "LX1 (左 <<-->> X1)"; "LX2 (左 <<-->> X2)"; "RX1 (右 <<-->> X1)"; "RX2 (右 <<-->> X2)" ],
        texts |> List.map (Locale.convLang DataID.Japanese))
    Assert.Equal("同時押しのトリガーで、もう一方のボタンを待つ時間です",
                 Locale.convLang DataID.Japanese
                     "How long the two-button triggers wait for the other button")
