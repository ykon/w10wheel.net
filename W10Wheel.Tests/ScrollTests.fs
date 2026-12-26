module ScrollTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The deltas sent for the moves (Windows.sendVWheel, sendHWheel): the scroll speeds, and the reverse
// scrolls

open System
open Xunit
open Harness

let private deltasOf (flag: int) (inputs: WinAPI.MINPUT list): int list =
    inputs |> List.filter (fun i -> int i.mi.dwFlags &&& flag <> 0) |> List.map (fun i -> int i.mi.mouseData)

// A scroll of the middle trigger with these moves (right and down are positive): the deltas sent of
// the vertical and of the horizontal wheel
let private scroll (moves: (int * int) list): int list * int list =
    down Middle 100 100 100 |> ignore
    Assert.True(isScrolling ())
    for x, y in moves do Windows.ForTests.sendWheelRaw x y
    up Middle 100 100 1000 |> ignore
    Assert.False(isScrolling ())
    let sent = takeSent Int32.MaxValue 50
    deltasOf WinAPI.Event.MOUSEEVENTF_WHEEL sent, deltasOf WinAPI.Event.MOUSEEVENTF_HWHEEL sent

// Down is negative (as a wheel turned toward the user), right is positive
let private scrollDown (moves: int list) = fst (scroll [ for d in moves -> 0, d ]) |> List.map (~-)
let private scrollRight (moves: int list) = snd (scroll [ for d in moves -> d, 0 ])

let private start () =
    reset DataID.Middle DataID.None
    Ctx.ForTests.setNumber DataID.horizontalThreshold 0

let private setSpeeds (vertical: int) (horizontal: int) =
    Ctx.ForTests.setNumber DataID.verticalScrollSpeed vertical
    Ctx.ForTests.setNumber DataID.horizontalScrollSpeed horizontal

let private setReverse (vertical: bool) (horizontal: bool) =
    Ctx.ForTests.setBoolean DataID.reverseScroll vertical
    Ctx.ForTests.setBoolean DataID.reverseHorizontalScroll horizontal

let private setAccel (b: bool) = Ctx.ForTests.setBoolean DataID.accelTable b

[<Fact>]
let ``at a speed of 100 the deltas are those of the accel table, or of the moves`` () =
    start ()
    let moves = [ 1; 2; 2; 3; 5; 7; 10; 50; -2; -7 ]
    // M5: whole numbers, what is over is dropped
    let accelerated = [ 1; 2; 2; 5; 10; 16; 27; 204; -2; -16 ]
    Assert.Equal<int list>(accelerated, scrollDown moves)
    Assert.Equal<int list>(accelerated, scrollRight moves)
    setAccel false
    Assert.Equal<int list>(moves, scrollDown moves)
    Assert.Equal<int list>(moves, scrollRight moves)

[<Fact>]
let ``a slow scroll at a low speed sends what its moves add up to`` () =
    start ()
    setSpeeds 50 10
    Assert.Equal<int list>([ 1; 1; 1 ], scrollDown (List.replicate 6 1))
    Assert.Equal<int list>([ 1; 1 ], scrollRight (List.replicate 20 1))

[<Fact>]
let ``at any speed the deltas add up to the moves by it, also turning back`` () =
    start ()
    setAccel false
    let random = Random(1)
    for speed in 75 :: [ 10 .. 10 .. 200 ] do
        setSpeeds speed speed
        let moves = [ for _ in 1 .. 200 -> random.Next(-6, 9) ]
        let expected = List.sum moves * speed
        for sent in [ scrollDown moves; scrollRight moves ] do
            Assert.True(abs (List.sum sent * 100 - expected) < 100, sprintf "%d: %d for %d" speed (List.sum sent) expected)

[<Fact>]
let ``a higher speed sends more`` () =
    start ()
    // 2.6 by the accel table, sent as 2: a speed of 90 must not send more than 100 does
    let totals = [ for speed in 10 .. 10 .. 200 ->
                    setSpeeds speed 100
                    List.sum (scrollDown (List.replicate 50 2)) ]
    Assert.Equal(100, totals.[9])
    Assert.Equal(90, totals.[8])
    for less, more in List.pairwise totals do
        Assert.True(less < more, sprintf "%A" totals)

[<Fact>]
let ``each speed is of its own direction, that of the scroll when they are swapped`` () =
    start ()
    setAccel false
    setSpeeds 50 200
    let moves = [ 1, 1; 1, 1; 1, 1 ]
    // The half left of the vertical scroll is not kept for the next one
    for _ in 1 .. 2 do
        Assert.Equal((( [ -1 ], [ 2; 2; 2 ] )), scroll moves)
    Ctx.ForTests.setBoolean DataID.swapScroll true
    // Moves down: to the right
    Assert.Equal((( [], [ 20 ] )), scroll [ 0, 10 ])
    Assert.Equal((( [ -5 ], [] )), scroll [ 10, 0 ])

[<Fact>]
let ``the speeds are not used in Real Wheel Mode`` () =
    let sentAt speed =
        start ()
        Ctx.ForTests.setBoolean DataID.realWheelMode true
        setSpeeds speed speed
        scroll [ for _ in 1 .. 20 -> 13, 13 ]
    let usual = sentAt 100
    Assert.NotEmpty(fst usual)
    Assert.NotEmpty(snd usual)
    for speed in [ 10; 200 ] do
        Assert.Equal(usual, sentAt speed)

[<Fact>]
let ``the thresholds are of the moves, whatever the speeds`` () =
    for speed in [ 10; 200 ] do
        start ()
        setAccel false
        Ctx.ForTests.setNumber DataID.verticalThreshold 20
        Ctx.ForTests.setNumber DataID.horizontalThreshold 30
        setSpeeds speed speed
        Assert.Equal((( [], [] )), scroll [ 30, 20 ])
        let v, h = scroll [ 31, 21 ]
        Assert.Equal<int list>([ -(21 * speed / 100) ], v)
        Assert.Equal<int list>([ 31 * speed / 100 ], h)

[<Fact>]
let ``the direction chosen by VH Adjuster is that of the moves, whatever the speeds`` () =
    start ()
    setAccel false
    Ctx.ForTests.setBoolean DataID.vhAdjusterMode true
    setSpeeds 10 200
    Assert.Equal((( [ -2 ], [] )), scroll [ 10, 20 ])

[<Fact>]
let ``no delta more than a wheel message holds, and the rest of it is not sent later`` () =
    let largest = 32767
    for reversed in [ false; true ] do
        start ()
        setReverse reversed reversed
        let side = if reversed then -1 else 1
        for d in [ 1; -1 ] do
            // M5: 19200, 38400 at 200
            setSpeeds 100 100
            Assert.Equal<int list>([ side * d * 19200 ], scrollDown [ d * 4000 ])
            setSpeeds 200 200
            for sent in [ scrollDown [ d * 4000; d ]; scrollRight [ d * 4000; d ] ] do
                Assert.Equal<int list>([ side * d * largest; side * d * 2 ], sent)
            // At 100 too, and the largest move of all
            setSpeeds 100 100
            for sent in [ scrollDown [ d * 10000; d * Int32.MaxValue ]; scrollRight [ d * 10000; d * Int32.MaxValue ] ] do
                Assert.Equal<int list>([ side * d * largest; side * d * largest ], sent)

[<Fact>]
let ``a custom table with large multipliers keeps the direction`` () =
    start ()
    Ctx.ForTests.setCustomTable [| 1; 5 |] [| 100.0; 1e12 |]
    Ctx.ForTests.setBoolean DataID.customAccelTable true
    setSpeeds 200 200
    for d in [ 1; -1 ] do
        for sent in [ scrollDown [ d; d * 5 ]; scrollRight [ d; d * 5 ] ] do
            Assert.Equal<int list>([ d * 200; d * 32767 ], sent)

// The settings of a scroll in each of its ways, with the moves to give to it
let private ways: (string * (unit -> unit) * (int * int) list) list =
    let on id = fun () -> Ctx.ForTests.setBoolean id true
    [ "usual", ignore, [ 20, 0; 0, 20 ]
      "Real Wheel Mode", on DataID.realWheelMode, [ 60, 0; 0, 60 ]
      "VH Adjuster", on DataID.vhAdjusterMode, [ 60, 0; 0, 60 ]
      "swapped", on DataID.swapScroll, [ 0, 20; 20, 0 ]
      "swapped in Real Wheel Mode", (fun () -> on DataID.swapScroll (); on DataID.realWheelMode ()), [ 0, 60; 60, 0 ] ]

[<Fact>]
let ``each reverse scroll is of its own direction, that of the scroll when they are swapped`` () =
    for name, set, moves in ways do
        for vertical in [ false; true ] do
            for horizontal in [ false; true ] do
                for turned in [ 1; -1 ] do
                    start ()
                    setReverse vertical horizontal
                    set ()
                    // The first scrolls to the right (turned: left), the second down (turned: up)
                    let v, h = scroll [ for x, y in moves -> turned * x, turned * y ]
                    let signs = List.map sign >> List.distinct
                    let case = sprintf "%s, reversed: %b %b, turned: %d, sent %A %A" name vertical horizontal turned v h
                    Assert.True((signs v = [ if vertical then turned else -turned ]), case)
                    Assert.True((signs h = [ if horizontal then -turned else turned ]), case)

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

let private fileText () = IO.File.ReadAllText(Properties.getPath Properties.DEFAULT_DEF)

let private speeds () = Ctx.getVerticalScrollSpeed (), Ctx.getHorizontalScrollSpeed ()

[<Fact>]
let ``the speeds are loaded, an invalid one is its default, and Reset sets them back`` () =
    loadEmpty ()
    for id in [ DataID.verticalScrollSpeed; DataID.horizontalScrollSpeed ] do
        Assert.Equal(Some "100", Ctx.ForTests.defaultSetting id)
    Assert.Equal((100, 100), speeds ())

    // Not only the tens of the slider
    for v, h in [ 10, 200; 200, 10; 75, 123 ] do
        reloadLines [ sprintf "verticalScrollSpeed=%d" v; sprintf "horizontalScrollSpeed=%d" h ]
        Assert.Equal((v, h), speeds ())
    for s in [ "9"; "201"; "fast"; "-50" ] do
        reloadLines [ "verticalScrollSpeed=" + s; "horizontalScrollSpeed=50" ]
        Assert.Equal((100, 50), speeds ())

    // Stored as set, read back
    setSpeeds 40 150
    Ctx.storeProperties ()
    Assert.Contains("verticalScrollSpeed=40", fileText ())
    Assert.Contains("horizontalScrollSpeed=150", fileText ())
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Equal((40, 150), speeds ())

    Ctx.ForTests.resetToDefaults ()
    Assert.Equal((100, 100), speeds ())

let private reverses () = Ctx.isReverseVerticalScroll (), Ctx.isReverseHorizontalScroll ()

[<Fact>]
let ``a file with reverseScroll only reverses both, as before there were two`` () =
    loadEmpty ()
    for id in [ DataID.reverseScroll; DataID.reverseHorizontalScroll ] do
        Assert.Equal(Some "False", Ctx.ForTests.defaultSetting id)
    Assert.Equal((false, false), reverses ())

    reloadLines [ "reverseScroll=true" ]
    Assert.Equal((true, true), reverses ())
    // An invalid one too
    reloadLines [ "reverseHorizontalScroll=yes"; "reverseScroll=true" ]
    Assert.Equal((true, true), reverses ())
    reloadLines [ "reverseHorizontalScroll=" ]
    Assert.Equal((false, false), reverses ())
    // Whatever their order
    reloadLines [ "reverseHorizontalScroll=false"; "reverseScroll=true" ]
    Assert.Equal((true, false), reverses ())
    reloadLines [ "reverseHorizontalScroll=true" ]
    Assert.Equal((false, true), reverses ())

[<Fact>]
let ``one of them changed in a file with reverseScroll only stays so when it is read again`` () =
    for before in [ true; false ] do
        for vertical, horizontal in [ not before, before; before, not before; not before, not before ] do
            loadEmpty ()
            reloadLines [ "# mine"; sprintf "reverseScroll=%b # both" before ]
            // Nothing written for the one not in the file as long as they are not changed
            Ctx.storeProperties ()
            Assert.DoesNotContain("reverseHorizontalScroll", fileText ())

            setReverse vertical horizontal
            Ctx.storeProperties ()
            Assert.Contains(sprintf "reverseScroll=%O # both" vertical, fileText ())
            Assert.Contains(sprintf "reverseHorizontalScroll=%O" horizontal, fileText ())
            // Set to others meanwhile: read from the file
            setReverse (not vertical) (not horizontal)
            Assert.True(Ctx.ForTests.reloadProperties ())
            Assert.Equal((vertical, horizontal), reverses ())

[<Fact>]
let ``Reset sets back both reverse scrolls of a file with reverseScroll only`` () =
    loadEmpty ()
    reloadLines [ "reverseScroll=true" ]
    Ctx.ForTests.resetToDefaults ()
    Assert.Equal((false, false), reverses ())
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Equal((false, false), reverses ())
