module MouseTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The mouse triggers (EventHandler, EventWaiter, the checks of Windows), as the Rust version tests
// them (w10wheel.rs, trigger.rs). The LR trigger's wait runs on the thread of the hooks (EventWaiter):
// its scroll starts in the hook, and its timeout resends when its timer ticks (waitTimesOut) or a
// later event comes. The sender sends on its own thread, some time after the hook returns.

open System
open System.Threading
open Xunit
open Harness

let private eq (expected: Decision) (actual: Decision) = Assert.Equal(expected, actual)
let private notScrolling () = Assert.False(isScrolling ())

// Scroll mode starts in the hook (the LR trigger's too): at once
let private scrolling () = Assert.True(isScrolling ())

// The sent inputs (button, down) within 1 s, count of them
let private sentButtons (count: int) =
    takeSent count 1000 |> List.map (fun i -> (buttonOfInput i).Value)

// What sentButtons gives, the inputs themselves
let private sentInputs (count: int) = takeSent count 1000

let private isClick (inputs: WinAPI.MINPUT list) (b: Button) =
    (inputs |> List.choose buttonOfInput) = [ (b, true); (b, false) ]

[<Fact>]
let ``a single or drag trigger pressed again with its up missed ends the scroll`` () =
    // The second down ends the scroll, suppressed with its up; the next press is the trigger again
    for trigger, b in [ (DataID.Middle, Middle); (DataID.RightDrag, Right) ] do
        reset trigger DataID.None
        eq Suppress (down b 0 0 100)
        scrolling ()
        eq Suppress (down b 0 0 300)
        notScrolling ()
        eq Suppress (up b 0 0 400)
        Assert.True(noneSent 50)
        eq Suppress (down b 0 0 500)
        scrolling ()

[<Fact>]
let ``a button of the LR pair pressed again with its up missed ends the scroll`` () =
    reset DataID.LR DataID.None
    eq Suppress (down Left 0 0 100)
    eq Suppress (down Right 0 0 150)
    scrolling ()
    eq Suppress (down Left 0 0 300)
    notScrolling ()
    // The other button's up is still suppressed
    eq Suppress (up Left 0 0 350)
    eq Suppress (up Right 0 0 400)
    Assert.True(noneSent 50)
    // The next press waits for its pair again
    eq Suppress (down Left 0 0 500)
    eq Suppress (down Right 0 0 520)
    scrolling ()

[<Fact>]
let ``the LR pair ends or releases at its second up by the locktime`` () =
    reset DataID.LR DataID.None

    // The first up keeps the scroll; the second, later than the locktime after the start, ends it
    down Left 0 0 100 |> ignore
    down Right 0 0 150 |> ignore
    scrolling ()
    eq Suppress (up Left 0 0 200)
    scrolling ()
    eq Suppress (up Right 0 0 500)
    notScrolling ()

    // Within the locktime: released, the next down ends it
    down Left 0 0 1000 |> ignore
    down Right 0 0 1050 |> ignore
    scrolling ()
    up Right 0 0 1100 |> ignore
    up Left 0 0 1200 |> ignore
    scrolling ()
    eq Suppress (down Middle 0 0 1500)
    notScrolling ()
    eq Suppress (up Middle 0 0 1550)

    // A button other than the pair's up does not count as the pair's: the ups of the pair, later
    // than the locktime, are the first (the scroll goes on) and the second (it ends)
    down Left 0 0 2000 |> ignore
    down Right 0 0 2050 |> ignore
    scrolling ()
    eq Pass (down X1 0 0 2060)
    eq Pass (up X1 0 0 2070)
    up Left 0 0 2400 |> ignore
    scrolling ()
    up Right 0 0 2450 |> ignore
    notScrolling ()

[<Fact>]
let ``the LR wait timed out resends its down, and the up for it`` () =
    reset DataID.LR DataID.None
    eq Suppress (down Left 50 60 100)
    Assert.True(waitTimesOut ())
    let downs = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, true) ], downs |> List.choose buttonOfInput)

    // The physical up before the resent down reaches the hook: the up is resent (and the physical
    // one suppressed), both pass the hook after
    eq Suppress (up Left 50 60 310)
    let ups = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, false) ], ups |> List.choose buttonOfInput)
    eq Pass (receive downs.Head)
    eq Pass (receive ups.Head)
    notScrolling ()

[<Fact>]
let ``a waiting down resent by a move passes, and the up for it`` () =
    reset DataID.LR DataID.None
    down Left 10 10 100 |> ignore
    eq Suppress (move 12 10 120)
    let downs = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, true) ], downs |> List.choose buttonOfInput)
    eq Pass (receive downs.Head)
    // Its up is resent for it
    eq Suppress (up Left 12 10 200)
    let ups = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, false) ], ups |> List.choose buttonOfInput)
    eq Pass (receive ups.Head)
    notScrolling ()

[<Fact>]
let ``a move at the point of the waiting down does not end the wait`` () =
    reset DataID.LR DataID.None
    down Left 10 10 100 |> ignore
    eq Pass (move 10 10 110)
    eq Suppress (down Right 10 10 150)
    scrolling ()

[<Fact>]
let ``the waiting down released at its point: a click resent`` () =
    reset DataID.LR DataID.None
    down Left 10 10 100 |> ignore
    eq Suppress (up Left 10 10 150)
    Assert.True(isClick (sentInputs 2) Left)
    notScrolling ()

[<Fact>]
let ``a reset ends the LR wait, and the lost input forgets its press`` () =
    // initState: the wait is ended (its down not resent), and the up of that press, whose down
    // reached no application, is suppressed alone
    reset DataID.LR DataID.None
    down Left 10 10 100 |> ignore
    Ctx.initState ()
    Assert.False(waitTimesOut ())
    Assert.True(noneSent 50)
    eq Suppress (up Left 10 10 200)

    // inputLost: the press is forgotten too (its up may have been missed, and the up of a press
    // made meanwhile reached the application with its down): the up passes
    reset DataID.LR DataID.None
    down Left 10 10 100 |> ignore
    Ctx.inputLost ()
    Assert.False(waitTimesOut ())
    Assert.True(noneSent 50)
    eq Pass (up Left 10 10 200)

[<Fact>]
let ``the keyboard hook's changes keep the mouse triggers`` () =
    reset DataID.LR DataID.VK_LMENU

    // The wait of the LR trigger goes on: the other button makes the pair
    down Left 10 10 100 |> ignore
    Ctx.ForTests.keyboardHookLost ()
    Ctx.ForTests.keyboardHookRemoved ()
    eq Suppress (down Right 10 10 150)
    scrolling ()

    // The mouse scroll goes on
    Ctx.ForTests.keyboardHookLost ()
    Ctx.ForTests.keyboardHookRemoved ()
    Assert.True(isScrolling ())
    Assert.True(noneSent 50)

[<Fact>]
let ``the lost mouse hook ends the mouse scroll, the trigger's up passes`` () =
    reset DataID.RightDrag DataID.None
    down Right 10 10 100 |> ignore
    scrolling ()
    Ctx.ForTests.mouseHookLost ()
    notScrolling ()
    eq Pass (up Right 10 10 800)
    Assert.True(noneSent 50)

[<Fact>]
let ``the lost input ends a drag scroll, its up passes`` () =
    // A drag scroll whose trigger was released and pressed again while locked: ended, and the up
    // after the unlock passes
    reset DataID.RightDrag DataID.None
    down Right 10 10 100 |> ignore
    scrolling ()
    Ctx.inputLost ()
    notScrolling ()
    eq Pass (up Right 10 10 800)

[<Fact>]
let ``a physical up ends what the triggers kept of its press`` () =
    // LR: a released scroll ended by Right's down (its up the trigger's), Left waits, then Right's
    // up comes: dropped as a lone up, the wait goes on, and nothing of Right's press is kept after
    // its up
    reset DataID.LR DataID.None
    down Left 0 0 100 |> ignore
    down Right 0 0 150 |> ignore
    scrolling ()
    up Left 0 0 200 |> ignore
    up Right 0 0 250 |> ignore
    scrolling ()
    eq Suppress (down Right 0 0 1000)
    notScrolling ()
    down Left 0 0 1050 |> ignore
    eq Suppress (up Right 0 0 1100)
    Assert.True((takeSent 0 0).IsEmpty)
    Assert.False(Ctx.LastFlags.IsSuppressedDown(Mouse.RightUp(mouseInfo 0 0 0u 0u 0u 0UL)))
    // The wait goes on: Right again makes the pair
    eq Suppress (down Right 0 0 1150)
    scrolling ()

[<Fact>]
let ``a new press forgets a resent down whose up was missed`` () =
    // LR: the wait of Left timed out (resent), its up missed, another button between; Left pressed
    // again over an excluded window (passed), then Right waits: Left's up passes as that of the
    // passed press, not resent as the up of the old resent down, and ends the wait (Right's down
    // resent, as the Rust version does)
    reset DataID.LR DataID.None
    exclude ()
    addExcludedPoint 100 100
    down Left 10 10 100 |> ignore
    Assert.True(waitTimesOut ())
    let downs = sentInputs 1
    eq Pass (receive downs.Head)
    // Longer from now: only Left's up can end Right's wait
    Ctx.ForTests.setNumber DataID.pollTimeout 3000
    eq Pass (down Middle 10 10 400)
    eq Pass (up Middle 10 10 450)
    eq Pass (down Left 100 100 500)
    eq Suppress (down Right 20 20 600)
    eq Pass (up Left 20 20 650)
    let sent = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, true) ], sent |> List.choose buttonOfInput)
    Assert.True(noneSent 300)

[<Fact>]
let ``the drag trigger: a click is resent unless it was dragged`` () =
    // Released at the point of its down: the scroll ends and the click is resent
    reset DataID.RightDrag DataID.None
    Ctx.ForTests.setDraggedLock true
    eq Suppress (down Right 10 10 100)
    scrolling ()
    eq Suppress (up Right 10 10 150)
    notScrolling ()
    Assert.True(isClick (sentInputs 2) Right)

    // Moved: dragged, released (draggedLock), no click
    eq Suppress (down Right 10 10 200)
    eq Suppress (move 11 10 210)
    eq Suppress (up Right 11 10 250)
    scrolling ()
    Assert.True(noneSent 50)

    // Released, the moves are suppressed and the next down ends it, with no click
    eq Suppress (move 40 40 300)
    eq Suppress (down Right 40 40 400)
    notScrolling ()
    eq Suppress (up Right 40 40 450)
    Assert.True(noneSent 50)

[<Fact>]
let ``the drag trigger takes a scroll or a real move as dragged`` () =
    // Scrolled with no move seen by the hook: dragged, released (draggedLock)
    reset DataID.RightDrag DataID.None
    Ctx.ForTests.setDraggedLock true
    down Right 10 10 100 |> ignore
    scrolling ()
    Ctx.setScrolled ()
    eq Suppress (up Right 10 10 200)
    scrolling ()
    Assert.True(noneSent 50)

    // Dragged with draggedLock off: its up ends the scroll, with no click
    reset DataID.RightDrag DataID.None
    down Right 10 10 100 |> ignore
    eq Suppress (move 12 10 120)
    eq Suppress (up Right 12 10 200)
    notScrolling ()
    Assert.True(noneSent 50)

    // A move to the same point and an injected move are not a drag: the up ends the scroll and the
    // click is resent
    reset DataID.RightDrag DataID.None
    Ctx.ForTests.setDraggedLock true
    down Right 10 10 1000 |> ignore
    eq Suppress (move 10 10 1010)
    eq Suppress (moveInjected 30 30 1020)
    eq Suppress (up Right 10 10 1100)
    notScrolling ()
    Assert.True(isClick (sentInputs 2) Right)

let private wheelsOf (inputs: WinAPI.MINPUT list): int =
    inputs |> List.filter (fun i -> int i.mi.dwFlags &&& WinAPI.Event.MOUSEEVENTF_WHEEL <> 0) |> List.length

[<Fact>]
let ``the drag trigger: a move within dragThreshold is not a drag, nothing scrolled`` () =
    // The moves added up by axis (x: 2 + 3, y: 1) are within it: the scroll is held (the move of
    // RawInput dropped), the up ends the scroll and the click is resent
    reset DataID.MiddleDrag DataID.None
    Ctx.ForTests.setDraggedLock true
    Ctx.ForTests.setNumber DataID.dragThreshold 5
    eq Suppress (down Middle 10 10 100)
    scrolling ()
    eq Suppress (move 12 10 110)
    Windows.ForTests.sendWheelRaw 0 30
    eq Suppress (move 13 11 120)
    Windows.ForTests.sendWheelRaw 0 30
    eq Suppress (up Middle 10 10 200)
    notScrolling ()
    let sent = sentInputs 2
    Assert.Equal(0, wheelsOf sent)
    Assert.True(isClick sent Middle)

    // A move back and forth adds up too (x: 3 + 3 = 6): past it, a drag, it scrolls from then,
    // released (draggedLock) with no click
    eq Suppress (down Middle 10 10 300)
    eq Suppress (move 13 10 310)
    Windows.ForTests.sendWheelRaw 0 30
    eq Suppress (move 7 10 320)
    Windows.ForTests.sendWheelRaw 0 30
    eq Suppress (up Middle 10 10 400)
    scrolling ()
    eq Suppress (down Middle 10 10 500)
    notScrolling ()
    eq Suppress (up Middle 10 10 550)
    let sent = takeSent Int32.MaxValue 200
    Assert.True(wheelsOf sent > 0)
    Assert.Equal<(Button * bool) list>([], sent |> List.choose buttonOfInput)

[<Fact>]
let ``dragThreshold: toward an edge within it, the moves are RawInput's, not the hook's`` () =
    // 3 px below the top edge (threshold 5): the hook's moves up (stopped at the edge) are not
    // added up, the click is resent
    reset DataID.RightDrag DataID.None
    Ctx.ForTests.setDraggedLock true
    Ctx.ForTests.setNumber DataID.dragThreshold 5
    eq Suppress (down Right 500 3 100)
    eq Suppress (move 500 0 110)
    eq Suppress (move 500 0 120)
    eq Suppress (move 500 0 130)
    eq Suppress (up Right 500 3 200)
    notScrolling ()
    Assert.True(isClick (sentInputs 2) Right)

    // RawInput's up (y: 4 + 4) is: past it, a drag, released (draggedLock) with no click
    eq Suppress (down Right 500 3 1000)
    Windows.ForTests.sendWheelRaw 0 -4
    Windows.ForTests.sendWheelRaw 0 -4
    eq Suppress (up Right 500 3 1100)
    scrolling ()
    eq Suppress (down Right 500 3 1200)
    notScrolling ()
    eq Suppress (up Right 500 3 1250)
    Assert.Equal<(Button * bool) list>([], takeSent Int32.MaxValue 200 |> List.choose buttonOfInput)

    // The hook's moves away from it are (y: 6)
    eq Suppress (down Right 500 3 2000)
    eq Suppress (move 500 9 2010)
    eq Suppress (up Right 500 3 2100)
    scrolling ()
    eq Suppress (down Right 500 3 2200)
    notScrolling ()
    eq Suppress (up Right 500 3 2250)
    Assert.Equal<(Button * bool) list>([], takeSent Int32.MaxValue 200 |> List.choose buttonOfInput)

    // 6 px below it (further than the threshold): the hook's are, RawInput's are not
    eq Suppress (down Right 500 6 3000)
    Windows.ForTests.sendWheelRaw 0 -30
    eq Suppress (up Right 500 6 3100)
    notScrolling ()
    Assert.True(isClick (sentInputs 2) Right)
    eq Suppress (down Right 500 6 4000)
    eq Suppress (move 500 0 4010)
    eq Suppress (up Right 500 6 4100)
    scrolling ()
    eq Suppress (down Right 500 6 4200)
    notScrolling ()
    eq Suppress (up Right 500 6 4250)
    Assert.Equal<(Button * bool) list>([], takeSent Int32.MaxValue 200 |> List.choose buttonOfInput)

[<Fact>]
let ``dragThreshold: a move toward the edge the cursor is at is a drag too`` () =
    // At the top edge, a move up is not seen by the hook (its point stays): RawInput's (y: 4 + 4)
    // added up, past it, a drag, it scrolls from then, released (draggedLock) with no click
    reset DataID.RightDrag DataID.None
    Ctx.ForTests.setDraggedLock true
    Ctx.ForTests.setNumber DataID.dragThreshold 5
    eq Suppress (down Right 500 0 100)
    eq Suppress (move 500 0 110)
    Windows.ForTests.sendWheelRaw 0 -4
    Windows.ForTests.sendWheelRaw 0 -4
    Windows.ForTests.sendWheelRaw 0 -30
    eq Suppress (up Right 500 0 200)
    scrolling ()
    eq Suppress (down Right 500 0 300)
    notScrolling ()
    eq Suppress (up Right 500 0 350)
    let sent = takeSent Int32.MaxValue 200
    Assert.True(wheelsOf sent > 0)
    Assert.Equal<(Button * bool) list>([], sent |> List.choose buttonOfInput)

    // Not a move away from the edge, nor one along it (the hook sees them): the click is resent
    eq Suppress (down Right 500 0 1000)
    Windows.ForTests.sendWheelRaw 0 30
    Windows.ForTests.sendWheelRaw 30 0
    eq Suppress (up Right 500 0 1100)
    notScrolling ()
    let sent = sentInputs 2
    Assert.Equal(0, wheelsOf sent)
    Assert.True(isClick sent Right)

    // Nor a move toward an edge the cursor is not at
    eq Suppress (down Right 500 400 2000)
    Windows.ForTests.sendWheelRaw 0 -30
    eq Suppress (up Right 500 400 2100)
    notScrolling ()
    Assert.True(isClick (sentInputs 2) Right)

    // The right edge of the rectangle the cursor is confined to (ClipCursor): a move right
    cursorClip <- Some(0, 0, 800, 600)
    eq Suppress (down Right 799 300 3000)
    Windows.ForTests.sendWheelRaw 6 0
    eq Suppress (up Right 799 300 3100)
    scrolling ()
    eq Suppress (down Right 799 300 3200)
    notScrolling ()
    eq Suppress (up Right 799 300 3250)
    Assert.Equal<(Button * bool) list>([], takeSent Int32.MaxValue 200 |> List.choose buttonOfInput)

    // The move that passes it scrolls: released at once after it (draggedLock off), not a drag
    // that neither scrolls nor clicks
    reset DataID.RightDrag DataID.None
    Ctx.ForTests.setNumber DataID.dragThreshold 5
    eq Suppress (down Right 500 0 4000)
    Windows.ForTests.sendWheelRaw 0 -6
    eq Suppress (up Right 500 0 4100)
    notScrolling ()
    let sent = takeSent Int32.MaxValue 200
    Assert.True(wheelsOf sent > 0)
    Assert.Equal<(Button * bool) list>([], sent |> List.choose buttonOfInput)

[<Fact>]
let ``dragThreshold: the edge near is found through the displays`` () =
    // Two displays side by side, the right one taller (the clip rectangle not read). A move is a
    // drag (released, draggedLock) or a click (the scroll ended)
    let isDrag (x: int) (y: int) (rawX: int) (rawY: int) (time: int) =
        eq Suppress (down Right x y time)
        Windows.ForTests.sendWheelRaw rawX rawY
        eq Suppress (up Right x y (time + 100))
        let dragged = isScrolling ()
        if dragged then
            eq Suppress (down Right x y (time + 200))
            eq Suppress (up Right x y (time + 250))
            Assert.Equal<(Button * bool) list>([], takeSent Int32.MaxValue 200 |> List.choose buttonOfInput)
        else
            Assert.True(isClick (sentInputs 2) Right)
        notScrolling ()
        dragged

    reset DataID.RightDrag DataID.None
    Ctx.ForTests.setDraggedLock true
    Ctx.ForTests.setNumber DataID.dragThreshold 5
    displays <- [ (0, 0, 1920, 1080); (1920, 0, 3840, 1200) ]
    cursorClip <- None

    // 3 px from the right edge of the left one: the right one goes on, not near
    Assert.False(isDrag 1916 500 30 0 1000)
    // In the right one below the left one, 5 px from it: near on the left
    Assert.True(isDrag 1925 1150 -6 0 2000)
    // 6 px from it: not near
    Assert.False(isDrag 1926 1150 -30 0 3000)
    // Near the bottom of the left one (nothing below it), not near on its right (the right one)
    Assert.True(isDrag 1916 1077 0 6 4000)
    Assert.False(isDrag 1916 1077 30 0 5000)
    // The clip rectangle cuts the displays: 2 px from its right edge in the left one
    cursorClip <- Some(0, 0, 1918, 1080)
    Assert.True(isDrag 1916 500 6 0 6000)

[<Fact>]
let ``dragThreshold holds only the drag triggers' scroll`` () =
    // The single trigger scrolls at once, its moves seen by the hook or not
    reset DataID.Middle DataID.None
    Ctx.ForTests.setNumber DataID.dragThreshold 5
    eq Suppress (down Middle 10 10 100)
    scrolling ()
    Windows.ForTests.sendWheelRaw 0 30
    eq Suppress (up Middle 10 10 1000)
    notScrolling ()
    Assert.True(wheelsOf (takeSent Int32.MaxValue 200) > 0)

[<Fact>]
let ``a click of the drag trigger leaves nothing to the keyboard trigger's scroll`` () =
    // Clicked (no move, and a move within dragThreshold), then the keyboard trigger's scroll: its
    // moves are not taken as the drag of the click (the cursor is not changed again)
    for threshold, (x, y) in [ (0, (10, 10)); (5, (12, 10)) ] do
        reset DataID.RightDrag DataID.VK_LMENU
        Ctx.ForTests.setBoolean DataID.cursorChange true
        Ctx.ForTests.setNumber DataID.dragThreshold threshold
        eq Suppress (down Right 10 10 100)
        eq Suppress (move x y 110)
        eq Suppress (up Right 10 10 200)
        Assert.True(isClick (sentInputs 2) Right)
        eq Suppress (keyDown VK_LMENU 300)
        scrolling ()
        let changes = cursorChanges
        eq Suppress (move 14 10 310)
        eq Suppress (move 40 40 320)
        Assert.Equal(changes, cursorChanges)
        eq Suppress (keyUp VK_LMENU 1000)
        notScrolling ()

[<Fact>]
let ``the Left trigger passes the right button alone`` () =
    reset DataID.Left DataID.None
    eq Pass (down Right 10 10 100)
    eq Pass (up Right 10 10 110)
    notScrolling ()
    eq Suppress (down Left 10 10 200)
    eq Suppress (down Right 10 10 220)
    scrolling ()


[<Fact>]
let ``the trigger changed while the LR pair holds its scroll: the pair's ups are suppressed`` () =
    reset DataID.LR DataID.None
    down Left 0 0 100 |> ignore
    down Right 0 0 150 |> ignore
    scrolling ()
    Ctx.ForTests.setTrigger DataID.Middle
    notScrolling ()
    eq Suppress (up Left 0 0 200)
    eq Suppress (up Right 0 0 250)
    Assert.True(noneSent 50)
    // The buttons as the new trigger takes them
    eq Pass (down Left 0 0 300)
    eq Pass (up Left 0 0 350)

[<Fact>]
let ``the trigger changed after the LR wait resent its down: its up is resent`` () =
    reset DataID.LR DataID.None
    down Left 10 10 100 |> ignore
    Assert.True(waitTimesOut ())
    let downs = sentInputs 1
    eq Pass (receive downs.Head)
    Ctx.ForTests.setTrigger DataID.Middle
    eq Suppress (up Left 10 10 400)
    let ups = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, false) ], ups |> List.choose buttonOfInput)
    eq Pass (receive ups.Head)

[<Fact>]
let ``the trigger changed while the LR wait is pending: the wait is canceled, the up suppressed`` () =
    reset DataID.LR DataID.None
    down Left 10 10 100 |> ignore
    Ctx.ForTests.setTrigger DataID.Middle
    Assert.False(waitTimesOut ())
    Assert.True(noneSent 50)
    eq Suppress (up Left 10 10 500)

[<Fact>]
let ``a down resent for a press forgotten is dropped, one of an unknown kind passes`` () =
    reset DataID.LR DataID.None
    down Left 10 10 100 |> ignore
    Assert.True(waitTimesOut ())
    let d = (sentInputs 1).Head
    // The press forgotten (e.g. the session locked) before the resent down reaches the hook: the
    // down would leave the button pressed
    Ctx.inputLost ()
    eq Suppress (receive d)

    // The kind bits of none (3): not W10Wheel's, passed as the input of other software
    let extra = d.mi.dwExtraInfo.ToUInt64() ||| (3UL <<< 56)
    let mi = WinAPI.MOUSEINPUT(d.mi.dx, d.mi.dy, d.mi.mouseData, d.mi.dwFlags, d.mi.time, UIntPtr(extra))
    eq Pass (receive (WinAPI.MINPUT(mi)))

[<Fact>]
let ``Pause turned on ends the LR wait, the key's up is suppressed alone`` () =
    reset DataID.LR DataID.VK_LMENU
    down Left 10 10 100 |> ignore
    eq Suppress (keyDown VK_LMENU 110)
    Ctx.ForTests.pauseOn ()
    // The wait's down is not resent
    Assert.False(waitTimesOut ())
    Assert.True(noneSent 50)
    // The up of the key suppressed in its scroll is suppressed alone, as its down was
    eq Suppress (keyUp VK_LMENU 600)
    eq Pass (keyUp VK_LMENU 650)
    Ctx.exitScrollMode ()

[<Fact>]
let ``a resent down still queued when Pause is turned on is not sent`` () =
    // The mouse hook is removed while paused: it would not drop the down if its physical up has
    // passed already (dropResent), and nothing would release it. The sender is held by the click
    // of a first press (it sends a click whole), the down of the second queued behind it.
    reset DataID.LR DataID.None
    holdSender ()
    down Left 10 10 100 |> ignore
    up Left 10 10 150 |> ignore
    down Left 10 10 300 |> ignore
    Assert.True(waitTimesOut ())
    setPaused true
    releaseSender ()
    Assert.Equal<(Button * bool) list>([ (Left, true); (Left, false) ], sentButtons 2)
    Assert.True(noneSent 50)

[<Fact>]
let ``a single or drag trigger whose scroll cannot start passes its down and up`` () =
    // RawInput refused: the button works as if it were not the trigger, its click not lost
    for trigger, b in [ (DataID.Middle, Middle); (DataID.RightDrag, Right) ] do
        reset trigger DataID.None
        rawInputFails <- true
        try
            eq Pass (down b 10 10 100)
            notScrolling ()
            eq Pass (up b 10 10 150)
            Assert.True(noneSent 50)
        finally
            rawInputFails <- false
        // RawInput registered again: the trigger
        eq Suppress (down b 10 10 200)
        scrolling ()

[<Fact>]
let ``another button's down ends the LR wait: the waiting down is resent, and the up for it`` () =
    // As the Rust version: the waiting down is resent at once (not after the timeout, nor after the
    // other button's whole click), and its up is resent for it
    for b in [ Middle; X1; X2 ] do
        reset DataID.LR DataID.None
        // Longer than the waits below: the timeout does not resend the down
        Ctx.ForTests.setNumber DataID.pollTimeout 3000
        eq Suppress (down Left 10 10 100)
        eq Pass (down b 10 10 120)
        let downs = sentInputs 1
        Assert.Equal<(Button * bool) list>([ (Left, true) ], downs |> List.choose buttonOfInput)
        eq Pass (receive downs.Head)
        eq Pass (up b 10 10 150)
        eq Suppress (up Left 10 10 200)
        let ups = sentInputs 1
        Assert.Equal<(Button * bool) list>([ (Left, false) ], ups |> List.choose buttonOfInput)
        eq Pass (receive ups.Head)
        Assert.True(noneSent 300)
        notScrolling ()

[<Fact>]
let ``another button's up ends the LR wait, and passes`` () =
    // Pressed before the wait (passed), released while it goes on: its up passes as it is, and the
    // waiting down is resent
    for b in [ Middle; X1 ] do
        reset DataID.LR DataID.None
        Ctx.ForTests.setNumber DataID.pollTimeout 3000
        eq Pass (down b 10 10 50)
        eq Suppress (down Left 10 10 100)
        eq Pass (up b 10 10 150)
        let inputs = sentInputs 1
        Assert.Equal<(Button * bool) list>([ (Left, true) ], inputs |> List.choose buttonOfInput)
        eq Pass (receive inputs.Head)
        eq Suppress (up Left 10 10 200)
        let ups = sentInputs 1
        Assert.Equal<(Button * bool) list>([ (Left, false) ], ups |> List.choose buttonOfInput)
        notScrolling ()

[<Fact>]
let ``the up of another button's suppressed down does not end the LR wait`` () =
    // The middle button ends a released scroll (its down suppressed), then Left waits: the middle's
    // up is suppressed, and the wait goes on (Right makes the pair)
    reset DataID.LR DataID.None
    down Left 0 0 100 |> ignore
    down Right 0 0 150 |> ignore
    scrolling ()
    up Left 0 0 200 |> ignore
    up Right 0 0 250 |> ignore
    eq Suppress (down Middle 0 0 1000)
    notScrolling ()
    eq Suppress (down Left 0 0 1050)
    eq Suppress (up Middle 0 0 1100)
    Assert.True((takeSent 0 0).IsEmpty)
    eq Suppress (down Right 0 0 1150)
    scrolling ()

[<Fact>]
let ``another button released and pressed again while the sender is slow keeps its order`` () =
    // X1 held, Left waits; X1 released (it ends the wait) and pressed again before the sender has
    // sent what the wait queued: the application gets X1's down, up, down and up in their order
    reset DataID.LR DataID.None
    Ctx.ForTests.setNumber DataID.pollTimeout 3000
    eq Pass (down X1 10 10 50)
    eq Suppress (down Left 10 10 100)
    holdSender ()
    up X1 10 10 150 |> ignore
    down X1 10 10 160 |> ignore
    releaseSender ()
    // The sender sends what was queued
    Thread.Sleep(200)
    up X1 10 10 300 |> ignore
    let x1 = takeAppLog () |> List.filter (fun (b, _) -> b = X1)
    Assert.Equal<(Button * bool) list>([ (X1, true); (X1, false); (X1, true); (X1, false) ], x1)

[<Fact>]
let ``the LR waits ended by another button while the sender is slow keep each click`` () =
    // Twice: Left waits, X1 ends the wait (Left's down resent alone), Left's up resent for
    // it, X1 released; all queued while the sender is held. Each resent down passes with its
    // up when they come: the second press's up queued does not drop the first one's down.
    reset DataID.LR DataID.None
    Ctx.ForTests.setNumber DataID.pollTimeout 3000
    holdSender ()
    for t in [ 100; 300 ] do
        eq Suppress (down Left 10 10 t)
        eq Pass (down X1 10 10 (t + 20))
        eq Suppress (up Left 10 10 (t + 40))
        eq Pass (up X1 10 10 (t + 60))
    releaseSender ()
    let inputs = sentInputs 4
    Assert.Equal<(Button * bool) list>(
        [ (Left, true); (Left, false); (Left, true); (Left, false) ],
        inputs |> List.choose buttonOfInput)
    Assert.Equal<Decision list>([ Pass; Pass; Pass; Pass ], inputs |> List.map receive)

[<Fact>]
let ``a passed physical down drops earlier queued releases so a hold is not broken`` () =
    let setup () =
        reset DataID.LR DataID.None
        Ctx.ForTests.setNumber DataID.pollTimeout 3000
        exclude ()
        addExcludedPoint 100 100
        holdSender ()
        eq Suppress (down Left 10 10 100)
        eq Pass (down X1 10 10 120)
        eq Suppress (up Left 10 10 140)
        eq Pass (up X1 10 10 160)
        releaseSender ()
        let inputs = sentInputs 2
        Assert.Equal<(Button * bool) list>([ (Left, true); (Left, false) ], inputs |> List.choose buttonOfInput)
        inputs

    // 1. Resent Down and Release arrive while a later physical press on an excluded window is
    // still held: both are dropped so the hold/drag is not released early.
    let inputs1 = setup ()
    eq Pass (down Left 100 100 200)
    Assert.Equal<Decision list>([ Suppress; Suppress ], inputs1 |> List.map receive)
    eq Pass (up Left 100 100 300)

    // 2. Resent Down passed before the later physical press, then Release arrives while that
    // press is still held: Release is dropped so the hold stays intact until the physical Up.
    let inputs2 = setup ()
    eq Pass (receive inputs2.[0])
    eq Pass (down Left 100 100 200)
    eq Suppress (receive inputs2.[1])
    eq Pass (up Left 100 100 300)

    // 3. The later physical press already completed before the earlier resent Down and Release
    // arrive: both are dropped rather than replayed out of order.
    let inputs3 = setup ()
    eq Pass (down Left 100 100 200)
    eq Pass (up Left 100 100 220)
    Assert.Equal<Decision list>([ Suppress; Suppress ], inputs3 |> List.map receive)

[<Fact>]
let ``another button ending a released scroll ends the LR wait too`` () =
    // Left waits in the keyboard trigger's scroll, the key released (the scroll locked): the middle
    // button ends the scroll (suppressed), and the wait (its down resent at once)
    reset DataID.LR DataID.VK_LMENU
    Ctx.ForTests.setNumber DataID.pollTimeout 3000
    eq Suppress (keyDown VK_LMENU 100)
    eq Suppress (down Left 10 10 150)
    eq Suppress (keyUp VK_LMENU 200)
    Assert.True(isScrolling ())
    eq Suppress (down Middle 10 10 300)
    notScrolling ()
    let downs = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, true) ], downs |> List.choose buttonOfInput)
    eq Pass (receive downs.Head)
    eq Suppress (up Middle 10 10 350)
    eq Suppress (up Left 10 10 400)
    let ups = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, false) ], ups |> List.choose buttonOfInput)

[<Fact>]
let ``the passed up of the other button of the pair ends the LR wait`` () =
    // Right passed over an excluded window, Left waits out of it: Right's up passes and ends the
    // wait (Left's down resent at once); Right pressed again is not taken for the pair
    reset DataID.LR DataID.None
    Ctx.ForTests.setNumber DataID.pollTimeout 3000
    exclude ()
    addExcludedPoint 100 100
    eq Pass (down Right 100 100 50)
    eq Suppress (down Left 10 10 100)
    eq Pass (up Right 100 100 150)
    let downs = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, true) ], downs |> List.choose buttonOfInput)
    eq Pass (receive downs.Head)
    down Right 10 10 200 |> ignore
    notScrolling ()

[<Fact>]
let ``the other button of the Left or Right trigger released and pressed again keeps its order`` () =
    // Left: Right held (passed, not the trigger's button: no record of it), Left waits; Right
    // released (it ends the wait) and pressed again before the sender has sent what the wait
    // queued: the application gets Right's down, up, down and up in their order. Right: the same,
    // the buttons the other way.
    for trigger, first, other in [ (DataID.Left, Left, Right); (DataID.Right, Right, Left) ] do
        reset trigger DataID.None
        Ctx.ForTests.setNumber DataID.pollTimeout 3000
        eq Pass (down other 10 10 50)
        eq Suppress (down first 10 10 100)
        holdSender ()
        up other 10 10 150 |> ignore
        down other 10 10 160 |> ignore
        releaseSender ()
        // The sender sends what was queued
        Thread.Sleep(200)
        up other 10 10 300 |> ignore
        let all = takeAppLog ()
        let log = all |> List.filter (fun (b, _) -> b = other)
        Assert.Equal<(Button * bool) list>([ (other, true); (other, false); (other, true); (other, false) ], log)
        // The waiting down resent (not lost)
        Assert.Contains((first, true), all)

[<Fact>]
let ``a second down later than the timeout is not the pair, whether the timer has ticked or not`` () =
    // The timer late (WM_TIMER waits for the other messages): Right's down 300 ms after Left's ends
    // the wait as the timeout (Left's down resent first), and waits itself
    reset DataID.LR DataID.None
    eq Suppress (down Left 10 10 100)
    eq Suppress (down Right 10 10 400)
    notScrolling ()
    let downs = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, true) ], downs |> List.choose buttonOfInput)
    eq Pass (receive downs.Head)
    // Right's wait times out in its turn: its down resent, both ups resent for them
    Assert.True(waitTimesOut ())
    let rDown = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, true) ], rDown |> List.choose buttonOfInput)
    eq Pass (receive rDown.Head)
    eq Suppress (up Left 10 10 700)
    eq Suppress (up Right 10 10 720)
    Assert.Equal<(Button * bool) list>([ (Left, false); (Right, false) ], sentButtons 2)

    // Exactly at the timeout: still the pair (as the Rust version, later than it is not)
    reset DataID.LR DataID.None
    eq Suppress (down Left 10 10 100)
    eq Suppress (down Right 10 10 300)
    Assert.True(isScrolling ())
    Assert.True(noneSent 50)

[<Fact>]
let ``the LR pair stops the timer of the wait`` () =
    // Scroll mode starts in the hook (no thread of its own): at once, and no timeout follows
    reset DataID.LR DataID.None
    eq Suppress (down Left 10 10 100)
    eq Suppress (down Right 10 10 150)
    Assert.True(isScrolling ())
    Assert.False(waitTimesOut ())
    Assert.True(noneSent 50)

[<Fact>]
let ``a move later than the timeout before the timer ticks ends the wait as a move does`` () =
    // The timer late: the move would pass before the down resent for the timeout. It ends the wait
    // as a move in it does: this first move is suppressed (the cursor not moved by it) and the down
    // resent, with no timeout left for the timer. (Whether the moves after it come before the down
    // depends on the sender, as for a move in the wait: not checked here.)
    reset DataID.LR DataID.None
    eq Suppress (down Left 10 10 100)
    eq Suppress (move 12 10 400)
    Assert.False(waitTimesOut ())
    let downs = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, true) ], downs |> List.choose buttonOfInput)
    eq Pass (receive downs.Head)
    eq Pass (move 14 10 410)
    eq Suppress (up Left 14 10 500)
    Assert.Equal<(Button * bool) list>([ (Left, false) ], sentButtons 1)
