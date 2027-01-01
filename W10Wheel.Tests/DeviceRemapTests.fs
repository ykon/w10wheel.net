module DeviceRemapTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The mappings of the devices: a trackball with its own, a mouse with the common one, and what is in
// the file of the devices (Remap, DeviceSettings)

open System
open System.IO
open Xunit
open Harness

let private BALL = nativeint 101
let private MOUSE = nativeint 202
let private BALL_ID = @"HID\VID_0001&PID_0001&REV_0100"
let private MOUSE_ID = @"HID\VID_0002&PID_0002&REV_0100"
let private always = WinAPI.RawInput.RIDEV_INPUTSINK ||| WinAPI.RawInput.RIDEV_DEVNOTIFY

let private eq (expected: Decision) (actual: Decision) = Assert.Equal(expected, actual)
let private targets (pairs: (int * Remap.Target) list) =
    Array.init Remap.BUTTON_COUNT (fun i -> pairs |> List.tryFind (fst >> (=) i) |> Option.map snd |> Option.defaultValue Remap.Target.NoChange)
let private to' (button: int) = Remap.Target.Button button
let private setCommon (enabled: bool) pairs = Remap.ForTests.setConfig { enabled = enabled; targets = targets pairs }
let private section (id: string) = sprintf "[%s]" id

// Right and Middle exchanged on the ball, X1 a right click on the others
let private ballOwn = [ section BALL_ID; "remap=own"; "right=Middle"; "middle=Right" ]
let private setup (trigger: string) (lines: string list) =
    reset trigger DataID.None
    connect BALL BALL_ID
    connect MOUSE MOUSE_ID
    setCommon true [ 3, to' 1 ]
    setDevices lines

let private assertSent (expected: (Button * bool) list) =
    let sent = takeSent expected.Length 2000 @ takeSent Int32.MaxValue 40
    Assert.Equal<(Button * bool) list>(expected, sent |> List.choose buttonOfInput)
    // Back to the hook: they pass
    for i in sent do eq Pass (receive i)

let private deviceMap (id: string) = Remap.getDevices () |> Array.find (fun d -> DeviceSettings.sameId d.id id)
let private stopped (id: string) = (deviceMap id).stopped

// The input

[<Fact>]
let ``RawInput is received always while a device does not use the common mapping, only when a mapping works`` () =
    reset DataID.LR DataID.None
    connect BALL BALL_ID
    setCommon true [ 3, to' 1 ]
    Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
    setDevices ballOwn
    Assert.Equal(always, rawRegistered)
    setPaused true
    Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
    setPaused false
    Assert.Equal(always, rawRegistered)
    setCommon false [ 3, to' 1 ]
    Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
    setCommon true []
    Assert.Equal(always, rawRegistered)
    setAdmin false
    Remap.devicesChanged ()
    Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
    // The device that is not remapped, and nothing else is
    setAdmin true
    setDevices [ section BALL_ID; "remap=none" ]
    Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
    setCommon true [ 3, to' 1 ]
    Assert.Equal(always, rawRegistered)

[<Fact>]
let ``each device has its mapping, used in turn`` () =
    setup DataID.None ballOwn
    for t in [ 1000; 3000 ] do
        eq Suppress (downBy BALL Right 10 10 t)
        eq Suppress (upBy BALL Right 10 10 (t + 50))
        assertSent [ Middle, true; Middle, false ]
        // The common mapping: only X1
        eq Pass (downBy MOUSE Right 10 10 (t + 500))
        eq Pass (upBy MOUSE Right 10 10 (t + 550))
        eq Suppress (downBy MOUSE X1 10 10 (t + 600))
        eq Suppress (upBy MOUSE X1 10 10 (t + 650))
        assertSent [ Right, true; Right, false ]
        // Not mixed with the common one
        eq Pass (downBy BALL X1 10 10 (t + 1000))
        eq Pass (upBy BALL X1 10 10 (t + 1050))
        assertSent []

[<Fact>]
let ``a device not remapped, one not known, and the clicks of other software`` () =
    setup DataID.None [ section BALL_ID; "remap=none" ]
    eq Pass (downBy BALL X1 10 10 1000)
    eq Pass (upBy BALL X1 10 10 1050)
    // As a precision touchpad (0): the common mapping
    eq Suppress (downBy IntPtr.Zero X1 10 10 2000)
    eq Suppress (upBy IntPtr.Zero X1 10 10 2050)
    assertSent [ Right, true; Right, false ]
    let info = mouseInfo 10 10 0x10000u 1u 3000u 0UL
    Assert.NotEqual(nativeint 1, Dispatcher.mouseProc 0 (nativeint WinAPI.Message.WM_XBUTTONDOWN) info)
    assertSent []

[<Fact>]
let ``the up releases what the down sent, whichever device it is taken for`` () =
    setup DataID.None ballOwn
    eq Suppress (downBy BALL Middle 10 10 1000)
    assertSent [ Right, true ]
    eq Suppress (upBy MOUSE Middle 10 10 1200)
    assertSent [ Right, false ]
    // The other device presses the same button meanwhile: the target held is released first
    eq Suppress (downBy BALL Middle 10 10 2000)
    assertSent [ Right, true ]
    eq Pass (downBy MOUSE Middle 10 10 2200)
    assertSent [ Right, false ]
    eq Pass (upBy MOUSE Middle 10 10 2300)

[<Fact>]
let ``a click held back by the double trigger is resent by the mapping of its device`` () =
    setup DataID.LR [ section BALL_ID; "remap=own"; "left=Right"; "right=Left" ]
    // By a move, of the other one too
    eq Suppress (downBy BALL Left 10 10 1000)
    eq Suppress (moveBy MOUSE (11, 10) (1, 0) 1010)
    assertSent [ Right, true ]
    eq Suppress (upBy BALL Left 10 10 1400)
    assertSent [ Right, false ]
    // By the timeout
    eq Suppress (downBy BALL Left 10 10 2000)
    Assert.True(waitTimesOut ())
    assertSent [ Right, true ]
    eq Suppress (upBy BALL Left 10 10 2400)
    assertSent [ Right, false ]
    // The whole click
    eq Suppress (downBy BALL Left 10 10 3000)
    eq Suppress (upBy BALL Left 10 10 3050)
    assertSent [ Right, true; Right, false ]
    eq Suppress (downBy MOUSE Left 10 10 4000)
    eq Suppress (upBy MOUSE Left 10 10 4050)
    assertSent [ Left, true; Left, false ]
    // Its up elsewhere
    eq Suppress (downBy BALL Left 10 10 5000)
    eq Suppress (upBy BALL Left 12 10 5050)
    assertSent [ Right, true; Right, false ]

[<Fact>]
let ``a click held back follows the mapping applied meanwhile`` () =
    setup DataID.LR [ section BALL_ID; "remap=own"; "left=Right"; "right=Left" ]
    eq Suppress (downBy BALL Left 10 10 1000)
    setDevices [ section BALL_ID; "remap=own"; "left=Middle"; "x1=Left" ]
    Assert.True(waitTimesOut ())
    assertSent [ Middle, true ]
    // Sent: what was sent is released, whatever the mapping is
    setDevices []
    assertSent [ Middle, false ]
    eq Suppress (upBy BALL Left 10 10 1400)
    assertSent []

[<Fact>]
let ``a click held back follows the mapping turned on meanwhile in the dialog`` () =
    setup "LRTrigger" [ section BALL_ID; "remap=own"; "left=Right"; "right=Left" ]
    setCommon false []
    Devices.setShown true
    eq Suppress (downBy BALL Left 10 10 1000)
    setCommon true []
    eq Suppress (upBy BALL Left 10 10 1050)
    assertSent [ Right, true; Right, false ]
    Devices.setShown false

[<Fact>]
let ``the click of a drag trigger is resent by the mapping of its device`` () =
    setup DataID.MiddleDrag ballOwn
    eq Suppress (downBy BALL Middle 10 10 1000)
    Assert.True(isScrolling ())
    eq Suppress (upBy BALL Middle 10 10 1100)
    assertSent [ Right, true; Right, false ]
    eq Suppress (downBy MOUSE Middle 10 10 2000)
    eq Suppress (upBy MOUSE Middle 10 10 2100)
    assertSent [ Middle, true; Middle, false ]

[<Fact>]
let ``the moves are not held back for the mappings only`` () =
    setup DataID.LR ballOwn
    eq Suppress (downBy MOUSE Left 10 10 1000)
    // In the hook, before its input: the wait ends
    eq Suppress (move 20 10 1020)
    assertSent [ Left, true ]
    eq Pass (upBy MOUSE Left 20 10 1400)

[<Fact>]
let ``a device removed releases what its mapping holds`` () =
    setup DataID.None ballOwn
    eq Suppress (downBy BALL Middle 10 10 1000)
    assertSent [ Right, true ]
    disconnect BALL
    assertSent [ Right, false ]
    connect BALL BALL_ID
    eq Suppress (downBy BALL Middle 10 10 2000)
    eq Suppress (upBy BALL Middle 10 10 2100)
    assertSent [ Right, true; Right, false ]

[<Fact>]
let ``with RawInput that cannot be registered, all the devices have the common mapping`` () =
    reset DataID.None DataID.None
    rawInputFails <- true
    setCommon true [ 3, to' 1 ]
    setDevices ballOwn
    eq Suppress (down X1 10 10 1000)
    eq Suppress (up X1 10 10 1050)
    assertSent [ Right, true; Right, false ]
    eq Pass (down Middle 10 10 2000)
    eq Pass (up Middle 10 10 2050)

[<Fact>]
let ``a device turned off is not remapped, by its own mapping or the common one`` () =
    let off (lines: string list) = section MOUSE_ID :: "scroll=false" :: lines
    for lines in [ []; [ "remap=own"; "middle=X1"; "x1=Middle" ]; [ "remap=none" ] ] do
        setup DataID.Middle (off lines)
        for button in [ X1; Middle ] do
            eq Pass (downBy MOUSE button 10 10 1000)
            Assert.False(isScrolling ())
            eq Pass (upBy MOUSE button 10 10 1100)
        assertSent []
        // The others are
        eq Suppress (downBy BALL X1 10 10 1500)
        eq Suppress (upBy BALL X1 10 10 1600)
        assertSent [ Right, true; Right, false ]
    setup DataID.Middle (off [ "remap=own"; "middle=X1" ])
    eq Suppress (downBy BALL Middle 10 10 2000)
    Assert.True(isScrolling ())
    // Dropped, not remapped
    eq Suppress (downBy MOUSE Middle 10 10 2100)
    eq Suppress (upBy MOUSE Middle 10 10 2150)
    eq Suppress (upBy BALL Middle 10 10 2900)
    Assert.False(isScrolling ())
    assertSent []

[<Fact>]
let ``what a device holds is released when it is turned off, its mapping works again when it is turned on`` () =
    for lines, button, target in [ [], X1, Right; ballOwn, Middle, Right ] do
        setup DataID.LR lines
        eq Suppress (downBy BALL button 10 10 1000)
        assertSent [ target, true ]
        Ctx.ForTests.setDeviceScroll BALL_ID false
        assertSent [ target, false ]
        eq Suppress (upBy BALL button 10 10 1100)
        assertSent []
        // Pressed while it is off, released after: as it was pressed
        eq Pass (downBy BALL button 10 10 2000)
        Ctx.ForTests.setDeviceScroll BALL_ID true
        eq Pass (upBy BALL button 10 10 2100)
        assertSent []
        eq Suppress (downBy BALL button 10 10 3000)
        eq Suppress (upBy BALL button 10 10 3100)
        assertSent [ target, true; target, false ]

// The conflicts with the trigger

[<Fact>]
let ``a trigger that takes the left button of a device stops only its mapping`` () =
    // The ball: Middle is its left button
    setup DataID.None [ section BALL_ID; "remap=own"; "left=Middle"; "middle=Left" ]
    eq Suppress (downBy BALL Left 10 10 1000)
    assertSent [ Middle, true ]
    Ctx.ForTests.setTrigger DataID.Middle
    // What it holds is released, and its up dropped
    assertSent [ Middle, false ]
    eq Suppress (upBy BALL Left 10 10 1100)
    assertSent []
    Assert.Equal(Some(Remap.Stopped.ByTrigger 2), stopped BALL_ID)
    Assert.Equal(None, Remap.getPausedMessage ())
    Assert.True(Remap.isActive ())
    eq Pass (downBy BALL Left 10 10 2000)
    eq Pass (upBy BALL Left 10 10 2100)
    eq Suppress (downBy MOUSE X1 10 10 2200)
    eq Suppress (upBy MOUSE X1 10 10 2300)
    assertSent [ Right, true; Right, false ]
    Ctx.ForTests.setTrigger DataID.LR
    Assert.Equal(None, stopped BALL_ID)

[<Fact>]
let ``the common mapping stopped by the trigger does not stop that of a device`` () =
    setup DataID.LR ballOwn
    setCommon true [ 0, to' 3; 3, to' 0 ]
    Ctx.ForTests.setTrigger DataID.X1
    Assert.True(Remap.isSuspendedByTriggerConflict ())
    Assert.Equal(None, stopped BALL_ID)
    eq Pass (downBy MOUSE Left 10 10 1000)
    eq Pass (upBy MOUSE Left 10 10 1100)
    eq Suppress (downBy BALL Middle 10 10 2000)
    eq Suppress (upBy BALL Middle 10 10 2100)
    assertSent [ Right, true; Right, false ]

[<Fact>]
let ``the trigger does not stop the mapping of a device turned off, but when it is turned on`` () =
    let lines (scroll: string list) = section BALL_ID :: scroll @ [ "remap=own"; "left=Middle"; "middle=Left" ]
    setup DataID.Middle (lines [ "scroll=false" ])
    Assert.Equal(None, stopped BALL_ID)
    eq Pass (downBy BALL Middle 10 10 1000)
    eq Pass (upBy BALL Middle 10 10 1100)
    assertSent []
    Ctx.ForTests.setDeviceScroll BALL_ID true
    Assert.Equal(Some(Remap.Stopped.ByTrigger 2), stopped BALL_ID)
    Ctx.ForTests.setDeviceScroll BALL_ID false
    Assert.Equal(None, stopped BALL_ID)
    // The common mapping: always without the button of the trigger
    setDevices [ section BALL_ID; "scroll=false" ]
    Ctx.ForTests.setTrigger DataID.LR
    setCommon true [ 0, to' 2; 2, to' 0 ]
    Ctx.ForTests.setTrigger DataID.Middle
    Assert.True(Remap.isSuspendedByTriggerConflict ())
    eq Pass (downBy BALL Left 10 10 5000)
    eq Pass (upBy BALL Left 10 10 5100)

// The settings file

// It has these mappings, loaded as at a start
let private withFiles (trigger: string) (common: string list) (devices: string list) (test: unit -> unit) =
    reset trigger DataID.None
    deleteFiles ()
    try
        writeRemap common
        writeDevices devices
        connect BALL BALL_ID
        connect MOUSE MOUSE_ID
        Ctx.ForTests.loadDevices ()
        test ()
    finally
        deleteFiles ()
        reset DataID.Middle DataID.None

let private own (id: string) pairs: Remap.DeviceChange = { id = id; choice = Remap.Choice.Own; targets = targets pairs }
let private choose (id: string) (choice: Remap.Choice): Remap.DeviceChange = { id = id; choice = choice; targets = targets [] }
let private ok (res: Result<unit, Remap.ApplyError>) = Assert.True(res.IsOk, sprintf "%A" res)

[<Fact>]
let ``the mapping of a device is read, any case`` () =
    withFiles DataID.LR [ "enabled=true" ]
        [ section BALL_ID; "remap=OWN"; "left=right"; "right=LEFT"; "x1=disabled"; "x2=X2"
          section MOUSE_ID; "remap=none"; "left=Right" ] (fun () ->
        let d = deviceMap BALL_ID
        Assert.Equal(Remap.Choice.Own, d.choice)
        Assert.Equal<Remap.Target[]>(targets [ 0, to' 1; 1, to' 0; 3, Remap.Target.Disabled ], d.targets)
        Assert.True(d.isActive)
        let d = deviceMap MOUSE_ID
        Assert.Equal(Remap.Choice.Off, d.choice)
        Assert.Equal<Remap.Target[]>(targets [], d.targets)
        Assert.False(d.isActive))

[<Fact>]
let ``a device whose settings are not valid is not remapped, the common mapping and the others are`` () =
    withFiles DataID.None [ "enabled=true"; "x1=Right" ]
        [ section BALL_ID; "remap=own"; "right=Midle"; "middle=Right"
          section MOUSE_ID; "remap=yes"; "left=Right"
          section "ID3"; "remap=own"; "left=Right" ] (fun () ->
        Assert.Equal(Some Remap.Stopped.InvalidFile, stopped BALL_ID)
        Assert.True((deviceMap BALL_ID).hasInvalidValue)
        Assert.Equal(Some(Remap.Stopped.NoButton "No Left button"), stopped "ID3")
        Assert.False((deviceMap "ID3").hasInvalidValue)
        // The choice not valid: as if not set
        Assert.Equal(2, (Remap.getDevices ()).Length)
        eq Pass (downBy BALL Middle 10 10 1000)
        eq Pass (upBy BALL Middle 10 10 1050)
        eq Pass (downBy BALL X1 10 10 1100)
        eq Pass (upBy BALL X1 10 10 1150)
        eq Suppress (downBy MOUSE X1 10 10 2000)
        eq Suppress (upBy MOUSE X1 10 10 2050)
        assertSent [ Right, true; Right, false ])

[<Fact>]
let ``Left and Right are not looked for in the file while remapping is off`` () =
    withFiles DataID.None [] [ section BALL_ID; "remap=own"; "left=Right" ] (fun () ->
        Assert.Equal(None, stopped BALL_ID)
        // Turned on: all are looked at
        let config: Remap.Config = { enabled = true; targets = targets [] }
        Assert.Equal<(string option * string) list>([ Some BALL_ID, "No Left button" ], Remap.validateChanges config [])
        Assert.True((Remap.apply config []).IsError)
        Assert.Empty(storedRemap ())
        ok (Remap.apply config [ own BALL_ID [ 0, to' 1; 1, to' 0 ] ])
        Assert.True((deviceMap BALL_ID).isActive))

[<Fact>]
let ``only the changes of a mapping are written`` () =
    let others = [ section "ID3"; "remap=own"; "left=what"; "new=1" ]
    // What is not valid in the common one too
    let common = [ "enabled=yes"; "x1=Right" ]
    withFiles DataID.LR common (others @ [ section BALL_ID; "scroll=false"; "x2=what"; "new=2" ]) (fun () ->
        Assert.True(Remap.isConfigInvalid ())
        let config = Remap.getConfig ()
        ok (Remap.apply config [ own BALL_ID [ 1, to' 2; 2, to' 1; 3, to' 3 ]; own MOUSE_ID [] ])
        Assert.Equal<string list>(
            others @ [ section BALL_ID; "scroll=false"; "new=2"; "remap=own"; "right=Middle"; "middle=Right"
                       section MOUSE_ID; "remap=own" ], storedDevices ())
        // The common one has not changed: not written
        Assert.Equal<string list>(common, storedRemap ())
        Assert.True(Remap.isConfigInvalid ())
        // No own mapping any more: its targets are not kept
        ok (Remap.apply config [ choose BALL_ID Remap.Choice.Off; choose MOUSE_ID Remap.Choice.Common ])
        Assert.Equal<string list>(others @ [ section BALL_ID; "scroll=false"; "new=2"; "remap=none" ], storedDevices ())
        // As read at a start
        let before = Remap.getDevices ()
        Ctx.ForTests.loadDevices ()
        Assert.Equal<Remap.DeviceMap[]>(before, Remap.getDevices ())
        // The common one changed: all its values
        ok (Remap.apply { enabled = true; targets = targets [ 4, to' 2 ] } [])
        Assert.Equal<string list>([ "enabled=true"; "x1=NoChange"; "left=NoChange"; "right=NoChange"; "middle=NoChange"; "x2=Middle" ],
                                  storedRemap ())
        Assert.False(Remap.isConfigInvalid ()))

[<Fact>]
let ``the devices are not in the file when none is set any more`` () =
    withFiles DataID.LR [] (ballOwn) (fun () ->
        ok (Remap.apply (Remap.getConfig ()) [ choose BALL_ID Remap.Choice.Common ])
        Assert.DoesNotContain("devices", File.ReadAllText(settingsPath ()))
        Assert.Empty(Remap.getDevices ()))

[<Fact>]
let ``a switch of a device keeps its mapping, and a mapping its switch`` () =
    withFiles DataID.LR [ "enabled=true" ] ballOwn (fun () ->
        Ctx.ForTests.setDeviceScroll BALL_ID false
        Settings.store ()
        Assert.Equal<string list>(ballOwn @ [ "scroll=false" ], storedDevices ())
        ok (Remap.apply (Remap.getConfig ()) [ choose BALL_ID Remap.Choice.Off ])
        Assert.True(DeviceSettings.isExcluded BALL_ID)
        Assert.Equal<string list>([ section BALL_ID; "remap=none"; "scroll=false" ], storedDevices ()))

[<Fact>]
let ``nothing is applied if the file cannot be written, then all at once with what could not be stored`` () =
    withFiles DataID.LR [ "enabled=false" ] ballOwn (fun () ->
        let config: Remap.Config = { enabled = true; targets = targets [ 3, to' 1 ] }
        let changes = [ own BALL_ID [ 2, to' 3 ] ]
        setSettingsReadOnly true
        Ctx.ForTests.setDeviceScroll MOUSE_ID false
        Settings.store ()
        let before = File.ReadAllText(settingsPath ())
        match Remap.apply config changes with
        | Error(Remap.ApplyError.NotStored _) -> ()
        | res -> failwithf "%A" res
        Assert.False((Remap.getConfig ()).enabled)
        Assert.Equal<Remap.Target[]>(targets [], (Remap.getConfig ()).targets)
        Assert.Equal<Remap.Target[]>(targets [ 1, to' 2; 2, to' 1 ], (deviceMap BALL_ID).targets)
        Assert.Equal(before, File.ReadAllText(settingsPath ()))
        // Nor with the next store
        setSettingsReadOnly false
        Settings.store ()
        Assert.Equal<string list>(ballOwn @ [ section MOUSE_ID; "scroll=false" ], storedDevices ())
        setSettingsReadOnly true
        Ctx.ForTests.setDeviceScroll BALL_ID false
        Settings.store ()
        setSettingsReadOnly false
        ok (Remap.apply config changes)
        Assert.True((Remap.getConfig ()).enabled)
        Assert.Equal<string list>([ section BALL_ID; "remap=own"; "middle=X1"; "scroll=false"; section MOUSE_ID; "scroll=false" ],
                                  storedDevices ())
        Assert.Contains("x1=Right", storedRemap ()))

[<Fact>]
let ``nothing is applied while the file could not be read`` () =
    withFiles DataID.LR [ "enabled=true"; "x1=Right" ] ballOwn (fun () ->
        do
            use _f = lockSettings ()
            // As at a start
            Settings.ForTests.reset ()
            Ctx.ForTests.loadDevices ()
        Assert.False((Remap.getConfig ()).enabled)
        Assert.Empty(Remap.getDevices ())
        let before = File.ReadAllText(settingsPath ())
        match Remap.apply (Remap.getConfig ()) [ choose MOUSE_ID Remap.Choice.Off ] with
        | Error(Remap.ApplyError.NotStored _) -> ()
        | res -> failwithf "%A" res
        Assert.Equal(before, File.ReadAllText(settingsPath ()))
        Ctx.ForTests.loadDevices ()
        Assert.True((Remap.getConfig ()).enabled)
        Assert.Equal(1, (Remap.getDevices ()).Length))

// The profile of the test has its trigger: a reload loads it too
let private withReload (trigger: string) common devices (test: unit -> unit) =
    withFiles trigger common devices (fun () ->
        writeProfile DEFAULT [ "firstTrigger=" + trigger; "uiLanguage=en" ]
        loadProfile DEFAULT
        try test () finally loadEmpty ())

[<Fact>]
let ``a reload reads the mappings and the devices too, and a switch does not`` () =
    withReload DataID.None [ "enabled=true"; "x1=Right" ] ballOwn (fun () ->
        writeRemap [ "enabled=true"; "x1=Middle" ]
        writeDevices [ section BALL_ID; "scroll=false"; "remap=none" ]
        writeProfile "Game" [ "firstTrigger=None" ]
        Assert.Equal(to' 1, (Remap.getConfig ()).targets.[3])
        Ctx.reloadProperties ()
        Assert.Equal(to' 2, (Remap.getConfig ()).targets.[3])
        Assert.Equal(Remap.Choice.Off, (deviceMap BALL_ID).choice)
        Assert.True(DeviceSettings.isExcluded BALL_ID)
        writeRemap []
        writeDevices []
        Ctx.switchPropertiesTo "Game"
        Assert.Equal("Game", Ctx.getSelectedProperties ())
        Assert.Equal(to' 2, (Remap.getConfig ()).targets.[3])
        Assert.True(DeviceSettings.isExcluded BALL_ID)
        // Not read: as they were
        do
            use _f = lockSettings ()
            Ctx.reloadProperties ()
        Assert.True((Remap.getConfig ()).enabled)
        Assert.True(DeviceSettings.isExcluded BALL_ID)
        Ctx.reloadProperties ()
        Assert.False((Remap.getConfig ()).enabled)
        Assert.False(DeviceSettings.hasExcluded ()))

[<Fact>]
let ``a reload releases the buttons held as remapped, also with nothing changed`` () =
    withReload DataID.None [ "enabled=true"; "x1=Right" ] [] (fun () ->
        eq Suppress (downBy MOUSE X1 10 10 1000)
        assertSent [ Right, true ]
        Ctx.reloadProperties ()
        assertSent [ Right, false ]
        eq Suppress (upBy MOUSE X1 10 10 1100)
        assertSent [])

[<Fact>]
let ``a reload ends the wait of a double trigger, its device not used for scrolling any more`` () =
    withReload DataID.LR [] [] (fun () ->
        eq Suppress (downBy BALL Left 10 10 1000)
        Assert.True(waitTimerRunning ())
        writeDevices [ section BALL_ID; "scroll=false" ]
        Ctx.reloadProperties ()
        Assert.False(waitTimerRunning ())
        assertSent [ Left, true ]
        eq Pass (downBy BALL Right 10 10 1050)
        Assert.False(Ctx.isScrollMode ())
        eq Pass (upBy BALL Right 10 10 1100)
        eq Pass (upBy BALL Left 10 10 1150))

[<Fact>]
let ``a reload ends scroll mode, its trigger's up suppressed`` () =
    withReload DataID.Middle [] [] (fun () ->
        eq Suppress (downBy BALL Middle 10 10 1000)
        Assert.True(Ctx.isScrollMode ())
        Ctx.reloadProperties ()
        Assert.False(Ctx.isScrollMode ())
        eq Suppress (upBy BALL Middle 10 10 1100))

[<Fact>]
let ``what stops the changes is found for each device, not what was not changed`` () =
    withFiles DataID.LR [ "enabled=true"; "left=X1"; "x1=Left" ]
        [ section BALL_ID; "remap=own"; "left=Middle"; "middle=Left"
          section "ID3"; "remap=own"; "left=what" ] (fun () ->
        Ctx.ForTests.setTrigger DataID.Middle
        let check (enabled: bool) common changes expected =
            let config: Remap.Config = { enabled = enabled; targets = common }
            Assert.Equal<(string option * string) list>(expected, Remap.validateChanges config changes)
        let common = (Remap.getConfig ()).targets
        // The ball is stopped, not changed
        check true common [ own MOUSE_ID [ 3, to' 1 ] ] []
        check true common [ own MOUSE_ID [ 0, to' 1 ] ] [ Some MOUSE_ID, "No Left button" ]
        check true (targets [ 0, to' 1 ]) [ own BALL_ID [ 0, to' 2; 2, to' 0 ] ]
              [ None, "No Left button"; Some BALL_ID, "Middle Button conflicts with the trigger" ]
        check false (targets [ 0, to' 1 ]) [ own BALL_ID [ 0, to' 2 ] ] []
        // The common one stopped, not changed either
        Ctx.ForTests.setTrigger DataID.X1
        Assert.True(Remap.isSuspendedByTriggerConflict ())
        check true common [ own MOUSE_ID [ 2, to' 1 ] ] []
        // Turned on: all but the one not valid
        ok (Remap.apply { enabled = false; targets = common } [])
        check true common [] [ None, "X1 Button conflicts with the trigger" ]
        Ctx.ForTests.setTrigger DataID.Middle
        check true common [] [ Some BALL_ID, "Middle Button conflicts with the trigger" ]
        check true common [ choose BALL_ID Remap.Choice.Off ] []
        // Nor one turned off, changed or not
        Ctx.ForTests.setDeviceScroll BALL_ID false
        check true common [] []
        check true common [ own BALL_ID [ 0, to' 1 ] ] []
        ok (Remap.apply { enabled = true; targets = common } [])
        Ctx.ForTests.setDeviceScroll BALL_ID true
        Assert.Equal(Some(Remap.Stopped.ByTrigger 2), stopped BALL_ID))

[<Fact>]
let ``with no mapping working, the trigger of another device ends the scroll mode of one removed`` () =
    // The mapping of the device is suspended by the trigger, the common one is empty: RawInput is
    // not received always, no device is told apart, and no input is dropped
    for trigger, button, name in [ DataID.Middle, Middle, "middle"; DataID.X1, X1, "x1" ] do
        setup trigger [ section BALL_ID; "remap=own"; "left=" + name; name + "=Left" ]
        setCommon true []
        Assert.True((stopped BALL_ID).IsSome)
        Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
        eq Suppress (downBy BALL button 10 10 1000)
        Assert.True(Ctx.isScrollMode ())
        disconnect BALL
        Assert.True(Ctx.isScrollMode ())
        eq Suppress (downBy MOUSE button 10 10 3000)
        Assert.False(Ctx.isScrollMode ())
        eq Suppress (upBy MOUSE button 10 10 3100)
        eq Pass (moveBy MOUSE (20, 20) (10, 10) 3200)
