module InertiaTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The inertial scroll (Inertia): the harness has its clock and its timer (Host.milliseconds,
// startGlideTimer), so a flick is moves a given time apart

open System
open Xunit
open Harness

let private REPORT_MS = 8.0
let private TICK_MS = 16.0

// A scroll of the middle trigger with inertia, its button held
let private start () =
    reset DataID.Middle DataID.None
    Ctx.ForTests.setBoolean DataID.inertialScroll true
    down Middle 100 100 100 |> ignore
    Assert.True(isScrolling ())

// Moves a report apart, as RawInput gives them
let private roll (count: int) (dx: int) (dy: int) =
    for _ in 1 .. count do
        advanceTime REPORT_MS
        Windows.ForTests.sendWheelRaw dx dy

let private flick () = roll 15 0 30

// The wheel deltas sent since the last call, of the vertical or the horizontal wheel
let private deltasOf (flag: int) (inputs: WinAPI.MINPUT list): int list =
    inputs |> List.filter (fun i -> int i.mi.dwFlags &&& flag <> 0) |> List.map (fun i -> int i.mi.mouseData)

let private takeAll () = takeSent Int32.MaxValue 100
let private takeV () = takeAll () |> deltasOf WinAPI.Event.MOUSEEVENTF_WHEEL

// The timer ticks until it is stopped (at most count times): the vertical deltas sent then
let private coast (count: int): int list =
    takeAll () |> ignore
    let mutable n = 0
    while n < count && glideTimerRunning () do
        advanceTime TICK_MS
        glideTicks ()
        n <- n + 1
    takeV ()

[<Fact>]
let ``after a flick the scroll goes on, slower and slower, then ends`` () =
    start ()
    flick ()
    let sent = takeV ()
    Assert.Equal(15, sent.Length)

    let glided = coast 1000
    Assert.False(glideTimerRunning ())
    Assert.NotEmpty(glided)
    // The same way as the moves, the last smaller than the first
    Assert.All(glided, fun d -> Assert.Equal(sign sent.Head, sign d))
    Assert.True(abs (List.last glided) < abs glided.Head)
    // Scroll mode goes on: the button is held
    Assert.True(isScrolling ())

[<Fact>]
let ``a slow scroll does not go on`` () =
    start ()
    roll 30 0 3
    Assert.False(glideTimerRunning ())
    Assert.Empty(coast 100)

[<Fact>]
let ``a ball slowed down before it stops does not go on`` () =
    start ()
    flick ()
    roll 30 0 2
    Assert.Empty(coast 100)
    Assert.False(glideTimerRunning ())

[<Fact>]
let ``off, nothing goes on`` () =
    start ()
    up Middle 100 100 1000 |> ignore
    Ctx.ForTests.setBoolean DataID.inertialScroll false
    down Middle 100 100 2000 |> ignore
    flick ()
    Assert.False(glideTimerRunning ())

[<Fact>]
let ``not in Real Wheel Mode`` () =
    reset DataID.Middle DataID.None
    Ctx.ForTests.setBoolean DataID.inertialScroll true
    Ctx.ForTests.setBoolean DataID.realWheelMode true
    down Middle 100 100 100 |> ignore
    flick ()
    Assert.False(glideTimerRunning ())

[<Fact>]
let ``a stronger setting goes on longer`` () =
    let total strength =
        start ()
        up Middle 100 100 1000 |> ignore
        Inertia.setStrength strength
        down Middle 100 100 2000 |> ignore
        flick ()
        coast 1000 |> List.sumBy abs
    let weak = total Inertia.Weak
    let medium = total Inertia.Medium
    let strong = total Inertia.Strong
    Assert.True(weak < medium)
    Assert.True(medium < strong)

[<Fact>]
let ``the release of the trigger ends it`` () =
    start ()
    flick ()
    Assert.NotEmpty(coast 6)
    Assert.Equal(Suppress, up Middle 100 100 1000)
    Assert.False(isScrolling ())
    Assert.False(glideTimerRunning ())
    Assert.Empty(coast 100)

[<Fact>]
let ``a click stops it and does nothing else`` () =
    start ()
    flick ()
    Assert.NotEmpty(coast 6)
    takeAppLog () |> ignore

    Assert.Equal(Suppress, down Left 100 100 500)
    Assert.Equal(Suppress, up Left 100 100 550)
    Assert.False(glideTimerRunning ())
    Assert.True(isScrolling ())
    Assert.Empty(takeAppLog ())

    // The next click is one as always (not the trigger's: it passes)
    Assert.Equal(Pass, down Left 100 100 600)
    Assert.Equal(Pass, up Left 100 100 650)

[<Fact>]
let ``a click in the released scroll mode ends it and is suppressed`` () =
    start ()
    // Released at once: scroll mode locked
    Assert.Equal(Suppress, up Middle 100 100 150)
    flick ()
    Assert.NotEmpty(coast 6)

    Assert.Equal(Suppress, down Left 100 100 500)
    Assert.Equal(Suppress, up Left 100 100 550)
    Assert.False(isScrolling ())
    Assert.False(glideTimerRunning ())

[<Fact>]
let ``a move back stops it`` () =
    start ()
    flick ()
    Assert.NotEmpty(coast 6)
    roll 1 0 -3
    Assert.Empty(coast 100)
    Assert.False(glideTimerRunning ())

[<Fact>]
let ``a slow move the same way leaves it going on`` () =
    start ()
    flick ()
    Assert.NotEmpty(coast 6)
    roll 1 0 1
    takeAll () |> ignore
    Assert.NotEmpty(coast 5)

[<Fact>]
let ``the wheel turned stops it and passes`` () =
    start ()
    flick ()
    Assert.NotEmpty(coast 6)
    Assert.Equal(Pass, wheel 100 100 120 500)
    Assert.Empty(coast 100)

[<Fact>]
let ``a modifier key or Escape pressed stops it`` () =
    for vk in [ WinAPI.VKey.VK_CONTROL; WinAPI.VKey.VK_SHIFT; WinAPI.VKey.VK_ESCAPE ] do
        start ()
        flick ()
        Assert.NotEmpty(coast 6)
        setKeyDown vk true
        Assert.Empty(coast 100)
        Assert.False(glideTimerRunning ())
        setKeyDown vk false

[<Fact>]
let ``a key held since before it does not stop it`` () =
    start ()
    setKeyDown WinAPI.VKey.VK_CONTROL true
    flick ()
    Assert.NotEmpty(coast 5)

[<Fact>]
let ``Pause and the reset of the state end it`` () =
    for stop in [ (fun () -> setPaused true); (fun () -> Ctx.initState ()) ] do
        start ()
        flick ()
        Assert.NotEmpty(coast 6)
        stop ()
        Assert.False(glideTimerRunning ())
        Assert.Empty(coast 100)

[<Fact>]
let ``a horizontal flick goes on horizontally`` () =
    start ()
    roll 15 100 0
    takeAll () |> ignore
    for _ in 1 .. 5 do
        advanceTime TICK_MS
        glideTicks ()
    let sent = takeAll ()
    Assert.NotEmpty(deltasOf WinAPI.Event.MOUSEEVENTF_HWHEEL sent)
    Assert.Empty(deltasOf WinAPI.Event.MOUSEEVENTF_WHEEL sent)
