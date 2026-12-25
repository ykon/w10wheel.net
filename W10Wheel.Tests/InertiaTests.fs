module InertiaTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The inertial scroll (Inertia): the harness has its clock and its timer (Host.milliseconds,
// tickCount, startGlideTimer), so a flick is moves made a given time apart

open System
open Xunit
open Harness

let private REPORT_MS = 8.0
let private TICK_MS = 16.0

// A scroll of the middle trigger with inertia, its button held; the times of the messages in steps
// (ms) from before it
let private startInSteps (step: float) =
    reset DataID.Middle DataID.None
    Ctx.ForTests.setBoolean DataID.inertialScroll true
    setTickStep step
    down Middle 100 100 (clockTime ()) |> ignore
    Assert.True(isScrolling ())

let private start () = startInSteps 1.0

// A move made at time (of its message), handled now
let private moveAt (time: int) (dx: int) (dy: int) = Windows.ForTests.sendWheelRawAt time dx dy

// Moves a report apart, as RawInput gives them
let private roll (count: int) (dx: int) (dy: int) =
    for _ in 1 .. count do
        advanceTime REPORT_MS
        moveAt (clockTime ()) dx dy

let private flick () = roll 15 0 30

// The wheel deltas sent since the last call, of the vertical or the horizontal wheel
let private deltasOf (flag: int) (inputs: WinAPI.MINPUT list): int list =
    inputs |> List.filter (fun i -> int i.mi.dwFlags &&& flag <> 0) |> List.map (fun i -> int i.mi.mouseData)

let private takeAll () = takeSent Int32.MaxValue 100
let private takeV () = takeAll () |> deltasOf WinAPI.Event.MOUSEEVENTF_WHEEL

// The timer ticks until it is stopped (at most count times): the deltas of a wheel sent then
let private coastOf (flag: int) (count: int): int list =
    takeAll () |> ignore
    let mutable n = 0
    while n < count && glideTimerRunning () do
        advanceTime TICK_MS
        glideTicks ()
        n <- n + 1
    takeAll () |> deltasOf flag

let private coast = coastOf WinAPI.Event.MOUSEEVENTF_WHEEL
let private coastH = coastOf WinAPI.Event.MOUSEEVENTF_HWHEEL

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
    reset DataID.Middle DataID.None
    Ctx.ForTests.setBoolean DataID.inertialScroll false
    down Middle 100 100 100 |> ignore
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
        Inertia.setStrength strength
        flick ()
        coast 1000 |> List.sumBy abs
    // Each step goes at least a tenth farther than the one before
    let totals = [ for s in 1 .. 10 -> total s ]
    for shorter, longer in List.pairwise totals do
        Assert.True(float longer > float shorter * 1.1, sprintf "%A" totals)

[<Fact>]
let ``it goes on at the speed of its direction, not taken twice`` () =
    let total coastOf dx dy strength speeds =
        reset DataID.Middle DataID.None
        // Read when scroll mode starts
        Ctx.ForTests.setNumber DataID.horizontalThreshold 0
        Ctx.ForTests.setNumber DataID.verticalScrollSpeed (fst speeds)
        Ctx.ForTests.setNumber DataID.horizontalScrollSpeed (snd speeds)
        Ctx.ForTests.setBoolean DataID.accelTable false
        Ctx.ForTests.setBoolean DataID.inertialScroll true
        Inertia.setStrength strength
        down Middle 100 100 (clockTime ()) |> ignore
        roll 3 dx dy
        coastOf 1000 |> List.sumBy abs
    let vertical = total coast 0 20
    let horizontal = total coastH 20 0
    // A little less than the proportion at a low speed: it ends at the same speed. None at all if it
    // starts below that.
    for strength, ways in [ 1, [ 0; 11; 27; 88 ]; 5, [ 2; 48; 106; 335 ] ] do
        for speed, way in List.zip [ 10; 50; 100; 300 ] ways do
            Assert.InRange(vertical strength (speed, 100), way - 1, way + 1)
            Assert.InRange(horizontal strength (100, speed), way - 1, way + 1)
            Assert.False(glideTimerRunning ())

[<Fact>]
let ``it goes on the way of the moves reversed, and a move back stops it still`` () =
    for reversedId, coastOf, dx, dy, way in
        [ DataID.reverseScroll, coast, 0, 30, 1; DataID.reverseHorizontalScroll, coastH, 30, 0, -1 ] do
        reset DataID.Middle DataID.None
        Ctx.ForTests.setNumber DataID.horizontalThreshold 0
        Ctx.ForTests.setBoolean reversedId true
        Ctx.ForTests.setBoolean DataID.inertialScroll true
        down Middle 100 100 (clockTime ()) |> ignore
        roll 15 dx dy
        let glided = coastOf 6
        Assert.NotEmpty(glided)
        Assert.All(glided, fun d -> Assert.Equal(way, sign d))
        roll 1 (-dx / 10) (-dy / 10)
        Assert.Empty(coastOf 100)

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
let ``a click stops it and passes as always`` () =
    start ()
    flick ()
    Assert.NotEmpty(coast 6)

    // Not the trigger's button, the trigger held: the click is the application's
    Assert.Equal(Pass, down Left 100 100 500)
    Assert.Equal(Pass, up Left 100 100 550)
    Assert.False(glideTimerRunning ())
    Assert.True(isScrolling ())
    Assert.Empty(coast 100)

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

// The thresholds decide what is scrolled, not what the ball does (here the horizontal one, 75)

[<Fact>]
let ``a move back below the threshold stops it`` () =
    start ()
    roll 15 100 0
    Assert.NotEmpty(coastH 6)
    roll 5 -20 0
    Assert.Empty(coastH 100)
    Assert.False(glideTimerRunning ())

[<Fact>]
let ``a ball moved back below the threshold before it stops does not go on`` () =
    start ()
    roll 15 100 0
    roll 1 -20 0
    Assert.Empty(coastH 100)

[<Fact>]
let ``a ball slowed down below the threshold does not go on`` () =
    start ()
    roll 15 100 0
    roll 30 2 0
    Assert.Empty(coastH 100)

// VH Adjuster scrolls one way at a time: what was flicked the other way ends with the switch

let private startVha () =
    reset DataID.Middle DataID.None
    Ctx.ForTests.setBoolean DataID.inertialScroll true
    Ctx.ForTests.setBoolean DataID.vhAdjusterMode true
    down Middle 100 100 100 |> ignore

[<Fact>]
let ``a flick before the switch of VH Adjuster does not go on`` () =
    startVha ()
    flick ()
    roll 3 60 0
    Assert.Empty(coast 100)

[<Fact>]
let ``the switch of VH Adjuster ends the scroll going on`` () =
    startVha ()
    flick ()
    Assert.NotEmpty(coast 6)
    roll 1 60 0
    Assert.Empty(coast 100)

[<Fact>]
let ``the speed of long before is not what goes on`` () =
    start ()
    roll 1 100 0
    advanceTime 300.0
    // Flicked, the horizontal moves too small to scroll: only the vertical ones were sent of late
    roll 10 40 20
    Assert.Empty(coastH 100)

[<Fact>]
let ``a flick whose last move is too small to scroll goes on`` () =
    start ()
    // The third move makes it a flick
    roll 2 100 0
    roll 1 20 0
    Assert.NotEmpty(coastH 6)

[<Fact>]
let ``the first moves of a direction of VH Adjuster count for the flick`` () =
    startVha ()
    roll 3 0 30
    Assert.NotEmpty(coast 6)

[<Fact>]
let ``a flick just after the switch of VH Adjuster goes on`` () =
    startVha ()
    flick ()
    roll 3 60 0
    Assert.NotEmpty(coastH 6)

// Flicked again while it goes on, the last move of the flick too small to scroll

[<Fact>]
let ``a flick the other axis takes over also if it ends in small moves`` () =
    start ()
    flick ()
    Assert.NotEmpty(coast 6)
    roll 2 100 0
    roll 1 20 0
    takeAll () |> ignore
    for _ in 1 .. 5 do
        advanceTime TICK_MS
        glideTicks ()
    let sent = takeAll ()
    Assert.Empty(deltasOf WinAPI.Event.MOUSEEVENTF_WHEEL sent)
    Assert.NotEmpty(deltasOf WinAPI.Event.MOUSEEVENTF_HWHEEL sent)

[<Fact>]
let ``a flick the same way takes over also if it ends in small moves`` () =
    start ()
    roll 15 100 0
    let slowed = coastH 30 |> List.last
    roll 2 100 0
    roll 1 20 0
    // The one going on only gets slower: the last faster than before the flick is a new one
    let again = coastH 6 |> List.last
    Assert.True(abs again > abs slowed, sprintf "%d after %d" again slowed)

[<Fact>]
let ``a ball moved back right after a flick again stops it, before a tick too`` () =
    start ()
    flick ()
    Assert.NotEmpty(coast 6)
    // No tick of the timer between the flick of the other axis and the move back
    roll 3 100 0
    roll 1 -1 0
    takeAll () |> ignore
    for _ in 1 .. 10 do
        advanceTime TICK_MS
        glideTicks ()
    Assert.Empty(takeAll ())

// A diagonal flick: the ball about as fast both ways, the horizontal moves too small to scroll
// (threshold 75) but one

[<Fact>]
let ``a diagonal flick goes on the way that was scrolled`` () =
    start ()
    roll 14 70 55
    roll 1 78 55
    takeAll () |> ignore
    for _ in 1 .. 6 do
        advanceTime TICK_MS
        glideTicks ()
    let sent = takeAll ()
    Assert.NotEmpty(deltasOf WinAPI.Event.MOUSEEVENTF_WHEEL sent)
    Assert.Empty(deltasOf WinAPI.Event.MOUSEEVENTF_HWHEEL sent)

[<Fact>]
let ``what goes on is the speed just before the ball stopped, not an older one as high`` () =
    let total (moves: (int * int) list) =
        start ()
        for count, dy in moves do
            roll count 0 dy
        coast 1000 |> List.sumBy abs
    let short = total [ 10, 30 ]
    // Longer at one speed: the same speeds kept
    let long = total [ 40, 30 ]
    // A little faster long before
    let slower = total [ 10, 33; 20, 30 ]
    Assert.True(short = long && short = slower, sprintf "short %d, long %d, slower %d" short long slower)

// The settings: the Default properties of the folder of the tests emptied (see StoreTests)

let private loadEmpty () =
    reset DataID.Middle DataID.None
    for f in IO.Directory.GetFiles(Properties.USER_DIR) do
        IO.File.SetAttributes(f, IO.FileAttributes.Normal)
        IO.File.Delete(f)
    Ctx.setSelectedProperties Properties.DEFAULT_DEF
    Ctx.loadProperties ()

let private reloadLines (lines: string list) =
    IO.File.WriteAllText(Properties.getPath Properties.DEFAULT_DEF, String.Join("\r\n", lines) + "\r\n")
    Assert.True(Ctx.ForTests.reloadProperties ())

let private settings () = Inertia.isEnabled (), Inertia.getStrength ()

[<Fact>]
let ``the settings are loaded, an invalid one is its default, and Reset sets them back`` () =
    loadEmpty ()
    Assert.Equal(Some "False", Ctx.ForTests.defaultSetting DataID.inertialScroll)
    Assert.Equal(Some "5", Ctx.ForTests.defaultSetting DataID.inertialScrollStrength)
    Assert.Equal((false, 5), settings ())

    for s in [ 1; 10 ] do
        reloadLines [ "inertialScroll=true"; sprintf "inertialScrollStrength=%d" s ]
        Assert.Equal((true, s), settings ())
    for s in [ "0"; "11"; "Strong" ] do
        reloadLines [ "inertialScroll=yes"; "inertialScrollStrength=" + s ]
        Assert.Equal((false, 5), settings ())

    // Stored as set, read back
    Ctx.ForTests.setBoolean DataID.inertialScroll true
    Ctx.ForTests.setNumber DataID.inertialScrollStrength 2
    Ctx.storeProperties ()
    let text = IO.File.ReadAllText(Properties.getPath Properties.DEFAULT_DEF)
    Assert.Contains("inertialScroll=True", text)
    Assert.Contains("inertialScrollStrength=2", text)
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Equal((true, 2), settings ())

    Ctx.ForTests.resetToDefaults ()
    Assert.Equal((false, 5), settings ())

[<Fact>]
let ``the moves of the next flick are kept when the one going on ends`` () =
    // Around the tick that ends it (a small strength, so that there are few)
    for ticks in 15 .. 35 do
        start ()
        Inertia.setStrength 2
        flick ()
        coast ticks |> ignore
        // The next flick: two moves, a tick, the third move
        roll 2 0 30
        advanceTime TICK_MS
        glideTicks ()
        roll 1 0 30
        Assert.True(not (List.isEmpty (coast 6)), sprintf "after %d ticks" ticks)

// The moves before a stop are not of the next flick

[<Fact>]
let ``moves long apart are not one flick`` () =
    start ()
    roll 1 100 0
    advanceTime 100.0
    roll 3 20 0
    Assert.Empty(coastH 100)

    start ()
    roll 2 0 30
    advanceTime 40.0
    roll 1 0 1
    Assert.Empty(coast 100)

[<Fact>]
let ``moves handled late together are not a flick`` () =
    start ()
    // A slow roll (5 counts each 8 ms), all of it handled at 300 ms
    advanceTime 200.0
    for i in 1 .. 25 do
        moveAt (100 + 8 * i) 0 5
    Assert.Empty(coast 100)

[<Fact>]
let ``moves made before the click that stops it do not go on`` () =
    start ()
    advanceTime 400.0
    down Left 100 100 500 |> ignore
    up Left 100 100 550 |> ignore
    // Handled after the click, made before it
    for i in 1 .. 15 do
        moveAt (100 + 8 * i) 0 30
    Assert.Empty(coast 100)

    // Those made after it do
    advanceTime 100.0
    flick ()
    Assert.NotEmpty(coast 6)

[<Fact>]
let ``a tick of the timer long after the last one ends it`` () =
    start ()
    flick ()
    Assert.NotEmpty(coast 6)
    advanceTime 2000.0
    Assert.Empty(coast 100)
    Assert.False(glideTimerRunning ())

[<Fact>]
let ``no wheel delta more than a wheel message holds`` () =
    start ()
    // As with a large multiplier of the accel table
    roll 15 0 20000
    let sent = coast 1000
    Assert.NotEmpty(sent)
    Assert.All(sent, fun d -> Assert.InRange(abs d, 0, 32767))

// When the timer sees the stop of the ball and how often it ticks do not change how far it goes
[<Fact>]
let ``it goes as far whenever the timer ticks`` () =
    let total (wait: float) (tick: float) =
        start ()
        Inertia.setStrength 2
        flick ()
        takeAll () |> ignore
        advanceTime wait
        let mutable n = 0
        while n < 200 && glideTimerRunning () do
            glideTicks ()
            advanceTime tick
            n <- n + 1
        takeV () |> List.sumBy abs
    let usual = total 40.0 16.0
    let later = total 55.0 16.0
    let oftener = total 40.0 10.0
    Assert.True(abs (usual - later) <= 3 && abs (usual - oftener) <= 3, sprintf "%d, later %d, oftener %d" usual later oftener)

// How the moves were made tells their speed and what is one flick, not when they are handled

[<Fact>]
let ``moves handled a little late together are not a flick`` () =
    start ()
    // 5 counts each 8 ms (625 a second), the first five handled together as the fifth is made
    advanceTime 40.0
    for i in 1 .. 5 do
        moveAt (100 + 8 * i) 0 5
    for i in 6 .. 12 do
        advanceTime REPORT_MS
        moveAt (100 + 8 * i) 0 5
    Assert.Empty(coast 100)

    // The last 48 ms after the others, handled with them
    start ()
    advanceTime 64.0
    moveAt 108 0 30
    moveAt 116 0 30
    moveAt 164 0 1
    Assert.Empty(coast 100)

[<Fact>]
let ``a small move the same way just before the timer sees the stop leaves it going on`` () =
    start ()
    flick ()
    takeAll () |> ignore
    // 44 ms after the flick, the timer not come yet
    advanceTime 36.0
    roll 1 0 1
    Assert.NotEmpty(coast 6)

[<Fact>]
let ``a timer long late to see the stop does not start it`` () =
    start ()
    flick ()
    advanceTime 2000.0
    Assert.Empty(coast 100)
    Assert.False(glideTimerRunning ())

[<Fact>]
let ``the time of the messages wrapping around changes nothing`` () =
    let glided (startAt: float) =
        reset DataID.Middle DataID.None
        Ctx.ForTests.setBoolean DataID.inertialScroll true
        advanceTime (startAt - 100.0)
        down Middle 100 100 (clockTime ()) |> ignore
        flick ()
        coast 1000
    let usual = glided 100.0
    Assert.NotEmpty(usual)
    // Back to 0 in the middle of the flick
    let wrapped = glided (4294967296.0 - 60.0)
    Assert.Equal<int list>(usual, wrapped)

[<Fact>]
let ``the steps of the time of the messages do not change how far it goes`` () =
    let total (step: float) (phase: int) =
        start ()
        setTickStep step
        // Past the step of the scroll start, then by 1 ms to each place in a step
        advanceTime (float (16 + phase))
        roll 15 0 20
        coast 1000 |> List.sumBy abs
    let exact = total 1.0 0
    let stepped = [ for phase in 0 .. 15 -> total 15.625 phase ]
    Assert.True(stepped |> List.forall ((=) exact), sprintf "exact %d, stepped %A" exact stepped)

// The thread busy while the ball is flicked: its moves are handled together at the last of them, their
// times in steps of about 16 ms. How far it goes, by the place of the flick in a step.
let private PHASES = [ 0 .. 3 .. 15 ]
let private handledLate (count: int) (interval: float) (dy: int) (late: int) =
    [ for phase in PHASES ->
        start ()
        setTickStep 15.625
        advanceTime (float (16 + phase))
        let times = ResizeArray<int>()
        for i in 1 .. count do
            advanceTime interval
            times.Add(clockTime ())
            if i <= count - late then moveAt times.[i - 1] 0 dy
        for i in count - late .. count - 1 do moveAt times.[i] 0 dy
        coast 1000 |> List.sumBy abs ]

[<Fact>]
let ``a flick handled late goes on as if on time`` () =
    for count, interval, dy, late in [ 3, 20.0, 40, 3; 15, 8.0, 20, 6; 12, 15.0, 40, 5 ] do
        let onTime = (handledLate count interval dy 0).Head
        Assert.NotEqual(0, onTime)
        let totals = handledLate count interval dy late
        Assert.True(totals |> List.forall (fun t -> abs (t - onTime) <= onTime / 5),
                    sprintf "%d moves %.0f ms apart, %d late: on time %d, late %A" count interval late onTime totals)

// The scroll started in the steps too: its start is not that of a step
[<Fact>]
let ``a flick handled late after a start within a step goes on as if on time`` () =
    let total (late: bool) (phase: int) =
        startInSteps 15.625
        advanceTime (float (16 + phase))
        let times = ResizeArray<int>()
        for _ in 1 .. 3 do
            advanceTime 20.0
            times.Add(clockTime ())
            if not late then moveAt (clockTime ()) 0 40
        if late then
            for time in times do moveAt time 0 40
        coast 1000 |> List.sumBy abs
    let onTime = total false 0
    Assert.NotEqual(0, onTime)
    let totals = [ for phase in 0 .. 15 -> total true phase ]
    Assert.True(totals |> List.forall (fun t -> abs (t - onTime) <= onTime / 5),
                sprintf "on time %d, late %A" onTime totals)

// Each move handled 1 ms after it was made, at times in the next step: not taken for late, as it did
// not come together with the one before
[<Fact>]
let ``a step ending before a move is handled changes nothing`` () =
    let total (step: float) (phase: int) =
        startInSteps step
        advanceTime (float (16 + phase))
        for _ in 1 .. 15 do
            advanceTime (REPORT_MS - 1.0)
            let time = clockTime ()
            advanceTime 1.0
            moveAt time 0 20
        coast 1000 |> List.sumBy abs
    let exact = total 1.0 0
    Assert.NotEqual(0, exact)
    let stepped = [ for phase in 0 .. 15 -> total 15.625 phase ]
    Assert.True(stepped |> List.forall ((=) exact), sprintf "exact %d, stepped %A" exact stepped)

// A scroll mode a minute long, the time of the messages slower than the clock of the speeds: a move
// on time is not taken for late
[<Fact>]
let ``the clocks going apart change nothing`` () =
    let total (rate: float) (phase: int) =
        start ()
        setTickStep 15.625
        setTickRate rate
        roll 1 0 1
        advanceTime (60000.0 + float phase)
        roll 15 0 20
        coast 1000 |> List.sumBy abs
    let usual = total 1.0 0
    Assert.NotEqual(0, usual)
    for rate in [ 0.9997; 1.0003 ] do
        let totals = PHASES |> List.map (total rate)
        Assert.True(totals |> List.forall ((=) usual), sprintf "%f: usual %d, %A" rate usual totals)

// It goes on from the tick that sees the stop, not from the one after

[<Fact>]
let ``the tick that sees the stop sends what has gone since then`` () =
    start ()
    flick ()
    let way = sign (takeV ()).Head
    // Not taken for stopped yet
    advanceTime 32.0
    glideTicks ()
    Assert.Empty(takeV ())

    advanceTime TICK_MS
    glideTicks ()
    let sent = takeV ()
    Assert.NotEmpty(sent)
    Assert.All(sent, fun d -> Assert.Equal(way, sign d))

[<Fact>]
let ``a move back that sees the stop before the timer lets nothing go on`` () =
    start ()
    flick ()
    let way = sign (takeV ()).Head
    advanceTime 44.0
    roll 1 0 -3
    glideTicks ()
    // That of the move only
    let sent = takeV ()
    Assert.NotEmpty(sent)
    Assert.All(sent, fun d -> Assert.Equal(-way, sign d))
    Assert.Empty(coast 100)
