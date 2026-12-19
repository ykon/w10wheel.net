module NotchSoundTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The notch sound (NotchSound): its clicks as synthesized, and the notches of Real Wheel Mode played
// (Host.playNotches, recorded by the harness: nothing is played)

open System
open Xunit
open Harness

let private kinds = [ NotchSound.Ratchet; NotchSound.Click; NotchSound.Plastic ]

let private wheels (flag: int) (inputs: WinAPI.MINPUT list): int =
    inputs |> List.filter (fun i -> int i.mi.dwFlags &&& flag <> 0) |> List.length

// A scroll of the middle trigger with the moves (as RawInput gives them): the vertical and the
// horizontal wheel inputs sent
let private scroll (moves: (int * int) list): int * int =
    down Middle 100 100 100 |> ignore
    Assert.True(isScrolling ())
    for dx, dy in moves do
        Windows.ForTests.sendWheelRaw dx dy
    up Middle 100 100 1000 |> ignore
    Assert.False(isScrolling ())
    let sent = takeSent Int32.MaxValue 200
    wheels WinAPI.Event.MOUSEEVENTF_WHEEL sent, wheels WinAPI.Event.MOUSEEVENTF_HWHEEL sent

[<Fact>]
let ``each click is synthesized the same every time, its peak at the full scale`` () =
    for k in kinds do
        let click = NotchSound.synthesize k
        Assert.Equal<float[]>(click, NotchSound.synthesize k)
        Assert.Equal(1.0, click |> Array.map abs |> Array.max, 9)
        // No more than 20 ms (a notch of a fast move is not cut much by the next one)
        Assert.InRange(click.Length, 1, NotchSound.SAMPLE_RATE / 50)
    Assert.NotEqual<float[]>(NotchSound.synthesize NotchSound.Ratchet, NotchSound.synthesize NotchSound.Click)

[<Fact>]
let ``the clicks of the notches of a move are CLICK_INTERVAL_MS apart in one sound`` () =
    let click = NotchSound.synthesize NotchSound.Click
    let interval = int (float NotchSound.SAMPLE_RATE * NotchSound.CLICK_INTERVAL_MS / 1000.0)
    let three = NotchSound.clicks click 3
    Assert.Equal(2 * interval + click.Length, three.Length)
    Assert.Equal<float[]>(click, NotchSound.clicks click 1)
    Assert.Equal<float[]>(click, three.[2 * interval ..])

[<Fact>]
let ``the WAV image is 16-bit mono PCM at the amplitude of the volume`` () =
    let click = NotchSound.synthesize NotchSound.Ratchet
    let image = NotchSound.wavImage click (NotchSound.amplitudeOfVolume 50)
    Assert.Equal("RIFF", Text.Encoding.ASCII.GetString(image, 0, 4))
    Assert.Equal(36 + click.Length * 2, BitConverter.ToInt32(image, 4))
    Assert.Equal("WAVE", Text.Encoding.ASCII.GetString(image, 8, 4))
    Assert.Equal(1s, BitConverter.ToInt16(image, 20))
    Assert.Equal(1s, BitConverter.ToInt16(image, 22))
    Assert.Equal(NotchSound.SAMPLE_RATE, BitConverter.ToInt32(image, 24))
    Assert.Equal(16s, BitConverter.ToInt16(image, 34))
    Assert.Equal("data", Text.Encoding.ASCII.GetString(image, 36, 4))
    Assert.Equal(click.Length * 2, BitConverter.ToInt32(image, 40))
    Assert.Equal(44 + click.Length * 2, image.Length)
    // 50: a quarter of the full scale (the square of the volume)
    let peak = Array.init click.Length (fun i -> abs (int (BitConverter.ToInt16(image, 44 + i * 2)))) |> Array.max
    Assert.Equal(8192, peak)
    Assert.Equal(1.0, NotchSound.amplitudeOfVolume 100)
    Assert.Equal(0.0001, NotchSound.amplitudeOfVolume 1, 9)

[<Fact>]
let ``the sounds are named as in the properties`` () =
    for k in kinds do
        Assert.Equal(k, NotchSound.getKindOfName k.Name)
    Assert.Throws<ArgumentException>(fun () -> NotchSound.getKindOfName "Bell" |> ignore) |> ignore

[<Fact>]
let ``in Real Wheel Mode, the notch sound plays the notches of each move of the vertical wheel`` () =
    reset DataID.Middle DataID.None
    Ctx.ForTests.setBoolean DataID.realWheelMode true
    Ctx.ForTests.setNumber DataID.vWheelMove 10
    Ctx.ForTests.setBoolean DataID.notchSound true
    // Half of a notch counted at the start: 5 + 40 makes 4 notches, 5 + 5 one, 3 none
    let v, _ = scroll [ 0, 40; 0, 5; 0, 3 ]
    Assert.Equal(5, v)
    Assert.Equal<int list>([ 4; 1 ], takeNotchesPlayed ())

[<Fact>]
let ``the notch sound plays nothing when it is disabled, out of Real Wheel Mode, or for the horizontal wheel`` () =
    reset DataID.Middle DataID.None
    Ctx.ForTests.setBoolean DataID.realWheelMode true
    Ctx.ForTests.setNumber DataID.vWheelMove 10
    let v, _ = scroll [ 0, 40 ]
    Assert.Equal(4, v)
    Assert.Empty(takeNotchesPlayed ())

    Ctx.ForTests.setBoolean DataID.notchSound true
    Ctx.ForTests.setBoolean DataID.realWheelMode false
    let v, _ = scroll [ 0, 40 ]
    Assert.Equal(1, v)
    Assert.Empty(takeNotchesPlayed ())

    Ctx.ForTests.setBoolean DataID.realWheelMode true
    Ctx.ForTests.setNumber DataID.horizontalThreshold 0
    Ctx.ForTests.setNumber DataID.hWheelMove 10
    let _, h = scroll [ 40, 0 ]
    Assert.Equal(4, h)
    Assert.Empty(takeNotchesPlayed ())

[<Fact>]
let ``a move sends no more than 256 notches, whatever it is`` () =
    reset DataID.Middle DataID.None
    Ctx.ForTests.setBoolean DataID.realWheelMode true
    Ctx.ForTests.setNumber DataID.horizontalThreshold 0
    Ctx.ForTests.setNumber DataID.vWheelMove 10
    Ctx.ForTests.setNumber DataID.hWheelMove 10
    // Half of a notch counted at the start: 5 + 3001 leaves 6, not the notches dropped
    Assert.Equal((256, 256), scroll [ 3001, 3001 ])
    Assert.Equal((256, 256), scroll [ 3001, 3001; 3, 3 ])
    Assert.Equal((257, 257), scroll [ 3001, 3001; 4, 4 ])
    for d in [ Int32.MinValue; Int32.MaxValue ] do
        Assert.Equal((256, 256), scroll [ d, d ])

// The Default properties loaded from the folder of the tests emptied (see StoreTests): the default
// values
let private loadEmpty () =
    reset DataID.Middle DataID.None
    for f in IO.Directory.GetFiles(Properties.USER_DIR) do
        IO.File.SetAttributes(f, IO.FileAttributes.Normal)
        IO.File.Delete(f)
    Ctx.setSelectedProperties Properties.DEFAULT_DEF
    Ctx.loadProperties true

// Their file written with these lines, then reloaded (the settings before are not reset)
let private reloadLines (lines: string list) =
    IO.File.WriteAllText(Properties.getPath Properties.DEFAULT_DEF, String.Join("\r\n", lines) + "\r\n")
    Assert.True(Ctx.ForTests.reloadProperties ())

let private settings () =
    NotchSound.isEnabled (), NotchSound.getKind (), NotchSound.getVolume ()

let private NOT_DEFAULTS = [ "notchSound=true"; "notchSoundType=Plastic"; "notchSoundVolume=80" ]

[<Fact>]
let ``the notch sound settings are loaded, an invalid one is its default, and Reset sets them back`` () =
    loadEmpty ()
    // The defaults kept at the start (Harness), before the tests changed any setting
    Assert.Equal(Some "False", Ctx.ForTests.defaultSetting DataID.notchSound)
    Assert.Equal(Some DataID.Ratchet, Ctx.ForTests.defaultSetting DataID.notchSoundType)
    Assert.Equal(Some "50", Ctx.ForTests.defaultSetting DataID.notchSoundVolume)
    Assert.Equal((false, NotchSound.Ratchet, 50), settings ())

    reloadLines NOT_DEFAULTS
    Assert.Equal((true, NotchSound.Plastic, 80), settings ())

    // Out of the range (1-100) or unknown: the default, not the value of the file before (each
    // reloaded over the values that are not the defaults)
    reloadLines [ "notchSound=true"; "notchSoundType=Bell"; "notchSoundVolume=0" ]
    Assert.Equal((true, NotchSound.Ratchet, 50), settings ())
    reloadLines NOT_DEFAULTS
    Assert.Equal((true, NotchSound.Plastic, 80), settings ())
    reloadLines [ "notchSound=yes"; "notchSoundType=Click"; "notchSoundVolume=101" ]
    Assert.Equal((false, NotchSound.Click, 50), settings ())

    // Stored as set, read back
    Ctx.ForTests.setBoolean DataID.notchSound true
    Ctx.ForTests.setNumber DataID.notchSoundVolume 1
    Ctx.storeProperties ()
    let text = IO.File.ReadAllText(Properties.getPath Properties.DEFAULT_DEF)
    Assert.Contains("notchSound=True", text)
    Assert.Contains("notchSoundType=Click", text)
    Assert.Contains("notchSoundVolume=1", text)
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Equal((true, NotchSound.Click, 1), settings ())

    Ctx.ForTests.resetToDefaults ()
    Assert.Equal((false, NotchSound.Ratchet, 50), settings ())
