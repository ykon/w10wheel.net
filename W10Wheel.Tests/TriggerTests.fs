module TriggerTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// Which buttons each mouse trigger takes and how (the handlers of each button, EventHandler), and
// the names of the triggers (Mouse.getTriggerOfStr): what they do now, for all the triggers and
// buttons, so that the handlers can be rewritten without changing it

open System
open Microsoft.FSharp.Reflection
open Xunit
open Harness

// What a short click of a button (down and up at one point, no move) does under a trigger, told
// apart by the decisions, the scroll state after the down and after the up, and what is sent
type private Kind =
    // The wait of a double trigger: nothing at the down, the click resent at the up
    | Waits
    // Not taken: the down and the up pass
    | Passes
    // A single trigger: scroll mode from the down, locked by the quick up
    | Scrolls
    // A drag trigger: scroll mode from the down, ended by the up with no drag, the click resent
    | Drags

let private buttons = [ Left; Right; Middle; X1; X2 ]

// The kinds of the buttons (left, right, middle, X1, X2) of each trigger
let private triggerTable = [
    DataID.LR, [ Waits; Waits; Passes; Passes; Passes ]
    DataID.Left, [ Waits; Passes; Passes; Passes; Passes ]
    DataID.Right, [ Passes; Waits; Passes; Passes; Passes ]
    DataID.LX1, [ Waits; Passes; Passes; Waits; Passes ]
    DataID.LX2, [ Waits; Passes; Passes; Passes; Waits ]
    DataID.RX1, [ Passes; Waits; Passes; Waits; Passes ]
    DataID.RX2, [ Passes; Waits; Passes; Passes; Waits ]
    DataID.Middle, [ Passes; Passes; Scrolls; Passes; Passes ]
    DataID.X1, [ Passes; Passes; Passes; Scrolls; Passes ]
    DataID.X2, [ Passes; Passes; Passes; Passes; Scrolls ]
    DataID.LeftDrag, [ Drags; Passes; Passes; Passes; Passes ]
    DataID.RightDrag, [ Passes; Drags; Passes; Passes; Passes ]
    DataID.MiddleDrag, [ Passes; Passes; Drags; Passes; Passes ]
    DataID.X1Drag, [ Passes; Passes; Passes; Drags; Passes ]
    DataID.X2Drag, [ Passes; Passes; Passes; Passes; Drags ]
    DataID.None, [ Passes; Passes; Passes; Passes; Passes ] ]

// (down, scrolling after it, up, scrolling after it, the buttons sent)
let private expected (kind: Kind) (b: Button) =
    let click = [ (b, true); (b, false) ]
    match kind with
    | Waits -> (Suppress, false, Suppress, false, click)
    | Passes -> (Pass, false, Pass, false, [])
    | Scrolls -> (Suppress, true, Suppress, true, [])
    | Drags -> (Suppress, true, Suppress, false, click)

let private observe (trigger: string) (b: Button) (sentCount: int) =
    reset trigger DataID.None
    let d = down b 10 10 100
    let scrollingAfterDown = isScrolling ()
    let u = up b 10 10 150
    let scrollingAfterUp = isScrolling ()
    // A click sent is waited for; nothing sent is looked for a while
    let sent = if sentCount > 0 then takeSent sentCount 1000 else takeSent Int32.MaxValue 50
    (d, scrollingAfterDown, u, scrollingAfterUp, sent |> List.choose buttonOfInput)

[<Fact>]
let ``a click of each button does under each trigger what its handlers do`` () =
    for trigger, kinds in triggerTable do
        for b, kind in List.zip buttons kinds do
            let (_, _, _, _, click) as exp = expected kind b
            let actual = observe trigger b click.Length
            Assert.True((exp = actual), sprintf "%s, %A: expected %A, got %A" trigger b exp actual)

// What pressing the two buttons of a double trigger in an order does: (first down, second down,
// scrolling after them)
type private PairResult =
    // The pair: both suppressed, scroll mode
    | Pair
    // The first is not the trigger's own button (Left, Right triggers): it passes, the second waits
    | FirstPasses

let private pairExpected = function
    | Pair -> (Suppress, Suppress, true)
    | FirstPasses -> (Pass, Suppress, false)

[<Fact>]
let ``the double triggers take their two buttons pressed in either order as they do now`` () =
    let table = [
        DataID.LR, Left, Right, Pair
        DataID.LR, Right, Left, Pair
        DataID.Left, Left, Right, Pair
        DataID.Left, Right, Left, FirstPasses
        DataID.Right, Right, Left, Pair
        DataID.Right, Left, Right, FirstPasses
        DataID.LX1, Left, X1, Pair
        DataID.LX1, X1, Left, Pair
        DataID.LX2, Left, X2, Pair
        DataID.LX2, X2, Left, Pair
        DataID.RX1, Right, X1, Pair
        DataID.RX1, X1, Right, Pair
        DataID.RX2, Right, X2, Pair
        DataID.RX2, X2, Right, Pair ]
    for trigger, first, second, result in table do
        reset trigger DataID.None
        let d1 = down first 10 10 100
        let d2 = down second 10 10 150
        let actual = (d1, d2, isScrolling ())
        let exp = pairExpected result
        Assert.True((exp = actual), sprintf "%s, %A then %A: expected %A, got %A" trigger first second exp actual)

[<Fact>]
let ``every trigger is read by its short and its stored name, and nothing else`` () =
    for c in FSharpType.GetUnionCases(typeof<Mouse.Trigger>) do
        let t = FSharpValue.MakeUnion(c, [||]) :?> Mouse.Trigger
        Assert.Equal(t, Mouse.getTriggerOfStr c.Name)
        Assert.EndsWith("Trigger", c.Name)
        Assert.Equal(t, Mouse.getTriggerOfStr (c.Name.Substring(0, c.Name.Length - "Trigger".Length)))
    for s in [ ""; "Trigger"; "lr"; "LRtrigger"; "lrTrigger"; "Foo" ] do
        Assert.Throws<ArgumentException>(fun () -> Mouse.getTriggerOfStr s |> ignore) |> ignore
