module RemapTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.IO
open System.Runtime.ExceptionServices
open System.Threading
open System.Windows.Forms
open Xunit
open Harness
open WinAPI.Message

let private eq (expected: Decision) (actual: Decision) = Assert.Equal(expected, actual)
let private isScrolling () = Harness.isScrolling ()
let private notScrolling () = Assert.False(Harness.isScrolling ())

// Scroll mode starts in the hook (the LR trigger's too): at once
let private scrolling () = Assert.True(Harness.isScrolling ())

let private sentInputs (count: int) = takeSent count 1000

let private sentButtons (count: int) =
    sentInputs count |> List.choose buttonOfInput

let private sendInjected (msg: int) (mouseData: uint32) =
    let info = mouseInfo 10 10 mouseData 1u 100u 0UL
    let res = Dispatcher.mouseProc 0 (nativeint msg) info
    if res = nativeint 1 then Suppress else Pass

let private mkTargets (pairs: (int * Remap.Target) list) =
    let arr = Array.create Remap.BUTTON_COUNT Remap.Target.NoChange
    for i, t in pairs do
        arr.[i] <- t
    arr

let private setRemap (enabled: bool) (pairs: (int * Remap.Target) list) =
    Remap.ForTests.setConfig { enabled = enabled; targets = mkTargets pairs }

let private cleanRemapFile () =
    let path = Remap.getFilePath ()
    if File.Exists(path) then
        File.SetAttributes(path, FileAttributes.Normal)
        File.Delete(path)

[<Fact>]
let ``remap target texts do not translate the trigger names`` () =
    // The Middle trigger's name stays English in the trigger list
    Assert.Equal("Middle", Locale.convLang DataID.Japanese "Middle")
    Assert.Equal("中", Locale.convRemapTarget DataID.Japanese "Middle")
    Assert.Equal("左", Locale.convRemapTarget DataID.Japanese "Left")
    Assert.Equal("右", Locale.convRemapTarget DataID.Japanese "Right")
    Assert.Equal("X1 (戻る)", Locale.convRemapTarget DataID.Japanese "X1 (Back)")
    Assert.Equal("Middle", Locale.convRemapTarget DataID.English "Middle")

[<Fact>]
let ``validation requires Left and Right buttons to be assigned`` () =
    Remap.ForTests.reset ()
    Assert.Equal(None, Remap.validate (mkTargets []))
    Assert.Equal(None, Remap.validate (mkTargets [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1 ]))
    Assert.Equal(None, Remap.validate (mkTargets [ 1, Remap.Target.Disabled; 3, Remap.Target.Button 1 ]))
    Assert.Equal(None, Remap.validate (mkTargets [ 0, Remap.Target.Disabled; 4, Remap.Target.Button 0 ]))
    Assert.Equal(None, Remap.validate (mkTargets [ 0, Remap.Target.Button 0; 1, Remap.Target.Button 1 ]))

    Assert.Equal(Some "No Left button", Remap.validate (mkTargets [ 0, Remap.Target.Button 2 ]))
    Assert.Equal(Some "No Right button", Remap.validate (mkTargets [ 1, Remap.Target.Button 2 ]))
    Assert.Equal(Some "No Right button", Remap.validate (mkTargets [ 1, Remap.Target.Disabled ]))
    Assert.Equal(Some "No Left or Right button",
                 Remap.validate (mkTargets [ 0, Remap.Target.Disabled; 1, Remap.Target.Disabled ]))

    // Single scroll triggers consume their physical button, so only that button providing Left/Right is invalid
    let leftViaMiddle = mkTargets [ 0, Remap.Target.Disabled; 2, Remap.Target.Button 0 ]
    let rightViaX1 = mkTargets [ 1, Remap.Target.Disabled; 3, Remap.Target.Button 1 ]
    let leftViaX2 = mkTargets [ 0, Remap.Target.Disabled; 4, Remap.Target.Button 0 ]
    let leftViaX1 = mkTargets [ 0, Remap.Target.Disabled; 3, Remap.Target.Button 0 ]
    Assert.Equal(Some "Middle Button conflicts with the trigger",
                 Remap.validateForTrigger Mouse.MiddleTrigger leftViaMiddle)
    Assert.Equal(Some "X1 Button conflicts with the trigger",
                 Remap.validateForTrigger Mouse.X1Trigger rightViaX1)
    Assert.Equal(Some "X2 Button conflicts with the trigger",
                 Remap.validateForTrigger Mouse.X2Trigger leftViaX2)
    Assert.Equal(None, Remap.validateForTrigger Mouse.MiddleTrigger leftViaX1)
    Assert.Equal(None, Remap.validateForTrigger Mouse.MiddleDragTrigger leftViaMiddle)
    Assert.Equal(None, Remap.validateForTrigger Mouse.LRTrigger leftViaMiddle)

    // Disabled config skips Left/Right assignment validation; enabled config still enforces it
    let disabledBoth: Remap.Config = { enabled = false; targets = mkTargets [ 0, Remap.Target.Disabled; 1, Remap.Target.Disabled ] }
    Assert.Equal(None, Remap.validateConfig disabledBoth)
    Assert.Equal(Some "No Left or Right button", Remap.validateConfig { disabledBoth with enabled = true })

[<Fact>]
let ``persistence loads defaults, round-trips valid files, handles errors, and stays independent of properties`` () =
    reset DataID.RightDrag DataID.None
    cleanRemapFile ()

    // Missing file: default disabled config, no error, file not created
    Remap.load ()
    Assert.False(Remap.isActive ())
    Assert.Equal(None, Remap.getLoadError ())
    Assert.Equal(None, Remap.getStoreError ())
    Assert.False(File.Exists(Remap.getFilePath ()))

    // Save and reload round-trip
    let cfg: Remap.Config =
        { enabled = true
          targets = mkTargets [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1; 3, Remap.Target.Disabled ] }
    Assert.True((Remap.ForTests.applyAndSave cfg).IsOk)
    Assert.True(File.Exists(Remap.getFilePath ()))
    Remap.ForTests.reset ()
    Remap.load ()
    let loaded = Remap.getConfig ()
    Assert.True(loaded.enabled)
    Assert.Equal<Remap.Target[]>(cfg.targets, loaded.targets)
    Assert.True(Remap.isActive ())
    Assert.Equal(None, Remap.getLoadError ())

    // Independence from properties load/reload/store. Without the file another test may have left:
    // its trigger could be in conflict with the remap.
    File.Delete(Properties.getPath Properties.DEFAULT_DEF)
    Ctx.setSelectedProperties Properties.DEFAULT_DEF
    Ctx.loadProperties ()
    Assert.True(Ctx.ForTests.reloadProperties ())
    Ctx.storeProperties ()
    Assert.Equal<Remap.Target[]>(cfg.targets, (Remap.getConfig ()).targets)
    Assert.True((Remap.getConfig ()).enabled)

    // Invalid value in file -> disabled + InvalidFile
    File.WriteAllText(Remap.getFilePath (), "enabled=true\nright=Middle\n")
    Remap.load ()
    Assert.False(Remap.isActive ())
    match Remap.getLoadError () with
    | Some(Remap.InvalidFile _) -> ()
    | other -> failwithf "expected InvalidFile, got %A" other

    File.WriteAllText(Remap.getFilePath (), "enabled=true\nleft=Unknown\n")
    Remap.load ()
    Assert.False(Remap.isActive ())
    match Remap.getLoadError () with
    | Some(Remap.InvalidFile _) -> ()
    | other -> failwithf "expected InvalidFile, got %A" other

    // Locked file -> disabled + ReadError
    do
        use _fs = new FileStream(Remap.getFilePath (), FileMode.Open, FileAccess.Read, FileShare.None)
        Remap.load ()
        Assert.False(Remap.isActive ())
        match Remap.getLoadError () with
        | Some(Remap.ReadError _) -> ()
        | other -> failwithf "expected ReadError, got %A" other

    // Read-only file -> applyAndSave returns Error and sets storeError
    File.SetAttributes(Remap.getFilePath (), FileAttributes.ReadOnly)
    try
        let res = Remap.ForTests.applyAndSave cfg
        Assert.True(res.IsError)
        Assert.True((Remap.getStoreError ()).IsSome)
    finally
        cleanRemapFile ()

[<Fact>]
let ``direct remapping swaps, disables, and avoids loops`` () =
    reset DataID.None DataID.None
    setRemap true [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1; 3, Remap.Target.Disabled; 4, Remap.Target.Button 1 ]

    // Right -> Middle
    eq Suppress (down Right 10 10 100)
    let rDown = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, true) ], rDown |> List.choose buttonOfInput)
    eq Pass (receive rDown.Head)
    eq Suppress (up Right 10 10 120)
    let rUp = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, false) ], rUp |> List.choose buttonOfInput)
    eq Pass (receive rUp.Head)

    // Middle -> Right
    eq Suppress (down Middle 10 10 200)
    let mDown = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, true) ], mDown |> List.choose buttonOfInput)
    eq Pass (receive mDown.Head)
    eq Suppress (up Middle 10 10 220)
    let mUp = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], mUp |> List.choose buttonOfInput)
    eq Pass (receive mUp.Head)

    // X1 -> Disabled (nothing sent)
    eq Suppress (down X1 10 10 300)
    eq Suppress (up X1 10 10 320)
    Assert.True(noneSent 50)

    // X2 -> Right
    eq Suppress (down X2 10 10 400)
    let x2Down = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, true) ], x2Down |> List.choose buttonOfInput)
    eq Pass (receive x2Down.Head)
    eq Suppress (up X2 10 10 420)
    let x2Up = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], x2Up |> List.choose buttonOfInput)
    eq Pass (receive x2Up.Head)

[<Fact>]
let ``applying the mapping ends the presses held as remapped`` () =
    let receiveAll (inputs: WinAPI.MINPUT list) = inputs |> List.iter (fun i -> eq Pass (receive i))

    // 1. Turned off while X1 -> Right is held: Right is released at once, the X1 up is dropped,
    //    and the buttons pass as before remapping
    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down X1 10 10 100)
    eq Pass (receive (sentInputs 1).Head)
    setRemap false []
    Assert.False(Remap.isActive ())
    let released = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], released |> List.choose buttonOfInput)
    receiveAll released
    eq Suppress (up X1 10 10 150)
    Assert.True(noneSent 100)
    eq Pass (down X1 10 10 200)
    eq Pass (up X1 10 10 250)

    // 2. Another target applied while held: the old target is released, the press is not continued
    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down X1 10 10 100)
    eq Pass (receive (sentInputs 1).Head)
    setRemap true [ 3, Remap.Target.Button 2 ]
    let released2 = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], released2 |> List.choose buttonOfInput)
    receiveAll released2
    eq Suppress (up X1 10 10 150)
    Assert.True(noneSent 100)
    eq Suppress (down X1 10 10 200)
    Assert.Equal<(Button * bool) list>([ (Middle, true) ], sentButtons 1)

    // 3. The LR trigger's resent down (Left -> Middle) held when turned off: Middle is released, the
    //    up resent for the Left up is dropped
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Button 2; 2, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    Assert.True(waitTimesOut ())
    let lDown = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, true) ], lDown |> List.choose buttonOfInput)
    receiveAll lDown
    setRemap false []
    let released3 = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, false) ], released3 |> List.choose buttonOfInput)
    receiveAll released3
    eq Suppress (up Left 10 10 400)
    Assert.True(noneSent 100)

    // 4. Turned off by a trigger that conflicts (X1 single trigger, the only Left): as Apply
    reset DataID.None DataID.None
    setRemap true [ 0, Remap.Target.Button 3; 3, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    eq Pass (receive (sentInputs 1).Head)
    Ctx.ForTests.setTrigger DataID.X1
    Assert.True(Remap.isSuspendedByTriggerConflict ())
    Assert.Equal(Some "Remapping is paused: X1 Button conflicts with the trigger", Remap.getPausedMessage ())
    let released4 = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (X1, false) ], released4 |> List.choose buttonOfInput)
    receiveAll released4
    eq Suppress (up Left 10 10 150)
    Assert.True(noneSent 100)

    // 5. The LR trigger's resent down of a button not remapped (Left) held when another button's
    //    mapping is applied: not reset, the Left up passes
    reset DataID.LR DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down Left 10 10 100)
    Assert.True(waitTimesOut ())
    let lDown5 = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, true) ], lDown5 |> List.choose buttonOfInput)
    receiveAll lDown5
    setRemap true [ 3, Remap.Target.Button 2 ]
    Assert.True(noneSent 100)
    eq Pass (up Left 10 10 400)
    Assert.True(noneSent 100)

[<Fact>]
let ``remap is inactive when non-admin, disabled, or for injected inputs`` () =
    reset DataID.None DataID.None
    setRemap true [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1 ]

    // Non-admin passes physical button directly
    setAdmin false
    Assert.False(Remap.isActive ())
    eq Pass (down Right 10 10 100)
    eq Pass (up Right 10 10 120)
    Assert.True(noneSent 50)

    // Admin + disabled remap passes directly
    setAdmin true
    setRemap false [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1 ]
    Assert.False(Remap.isActive ())
    eq Pass (down Right 10 10 200)
    eq Pass (up Right 10 10 220)
    Assert.True(noneSent 50)

    // Active + other software injected event passes unremapped
    setRemap true [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1 ]
    eq Pass (sendInjected WM_RBUTTONDOWN 0u)
    eq Pass (sendInjected WM_RBUTTONUP 0u)
    Assert.True(noneSent 50)

[<Fact>]
let ``RightDragTrigger with Right and Middle swapped scrolls on drag and remaps click`` () =
    reset DataID.RightDrag DataID.None
    setRemap true [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1 ]

    // Dragging Right scrolls and sends no remapped click
    eq Suppress (down Right 10 10 100)
    scrolling ()
    eq Suppress (move 20 10 120)
    eq Suppress (up Right 20 10 150)
    notScrolling ()
    Assert.True(noneSent 50)

    // Clicking Right without dragging ends scroll and sends Middle click
    eq Suppress (down Right 10 10 200)
    scrolling ()
    eq Suppress (up Right 10 10 250)
    notScrolling ()
    let sent = sentInputs 2
    Assert.Equal<(Button * bool) list>([ (Middle, true); (Middle, false) ], sent |> List.choose buttonOfInput)
    Assert.Equal<Decision list>([ Pass; Pass ], sent |> List.map receive)

    // Middle (not trigger) remaps directly to Right
    eq Suppress (down Middle 10 10 300)
    eq Pass (receive (sentInputs 1).Head)
    eq Suppress (up Middle 10 10 320)
    let mUp = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], mUp |> List.choose buttonOfInput)
    eq Pass (receive mUp.Head)

[<Fact>]
let ``LRTrigger remaps resent downs, ups, and clicks after wait ends`` () =
    reset DataID.LR DataID.None
    setRemap true [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1 ]

    // LR simultaneous press still scrolls without remap clicks
    eq Suppress (down Left 10 10 100)
    eq Suppress (down Right 10 10 120)
    scrolling ()
    eq Suppress (up Left 10 10 400)
    eq Suppress (up Right 10 10 420)
    notScrolling ()
    Assert.True(noneSent 50)

    // Right timeout resends MiddleDown, physical RightUp resends MiddleUp
    eq Suppress (down Right 10 10 500)
    Assert.True(waitTimesOut ())
    let downs = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, true) ], downs |> List.choose buttonOfInput)
    eq Pass (receive downs.Head)
    eq Suppress (up Right 10 10 800)
    let ups = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, false) ], ups |> List.choose buttonOfInput)
    eq Pass (receive ups.Head)

    // Right quick click at different point (resendDownUp) sends MiddleDown + MiddleUp
    eq Suppress (down Right 10 10 900)
    eq Suppress (up Right 20 20 920)
    let du = sentInputs 2
    Assert.Equal<(Button * bool) list>([ (Middle, true); (Middle, false) ], du |> List.choose buttonOfInput)
    Assert.Equal<Decision list>([ Pass; Pass ], du |> List.map receive)

[<Fact>]
let ``LRTrigger with Right Disabled suppresses resent output while still acting as trigger`` () =
    reset DataID.LR DataID.None
    setRemap true [ 1, Remap.Target.Disabled; 3, Remap.Target.Button 1 ]

    // Right timeout sends nothing; physical RightUp sends nothing
    eq Suppress (down Right 10 10 100)
    Assert.True(waitTimesOut ())
    Assert.True(noneSent 50)
    eq Suppress (up Right 10 10 400)
    Assert.True(noneSent 50)

    // Right still participates in LR simultaneous press
    eq Suppress (down Left 10 10 500)
    eq Suppress (down Right 10 10 520)
    scrolling ()

[<Fact>]
let ``LRTrigger with X1 remapped to Left lets X1Up end wait and release Left`` () =
    reset DataID.LR DataID.None
    Ctx.ForTests.setNumber DataID.pollTimeout 3000
    setRemap true [ 0, Remap.Target.Button 3; 3, Remap.Target.Button 0 ]

    // Hold X1 (remapped to LeftDown)
    eq Suppress (down X1 10 10 100)
    let x1Down = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, true) ], x1Down |> List.choose buttonOfInput)
    eq Pass (receive x1Down.Head)

    // Press Right (starts LR wait), then release X1 (must not be dropped as lone up: ends wait & sends LeftUp)
    eq Suppress (down Right 10 10 120)
    eq Suppress (up X1 10 10 150)
    let sent = sentInputs 2
    let pairs = sent |> List.choose buttonOfInput
    Assert.Contains((Left, false), pairs)
    Assert.Contains((Right, true), pairs)
    for inp in sent do
        eq Pass (receive inp)
    // Right, not remapped, was resent as itself: its up passes
    eq Pass (up Right 10 10 200)
    Assert.True(noneSent 50)

[<Fact>]
let ``Send MiddleClick is never remapped`` () =
    reset DataID.Middle DataID.None
    Ctx.ForTests.setSendMiddleClick true
    setRemap true [ 2, Remap.Target.Button 3 ]
    setKeyDown 0x10 true // VK_SHIFT

    eq Suppress (down Middle 10 10 100)
    eq Suppress (up Middle 10 10 120)
    let sent = sentInputs 2
    Assert.Equal<(Button * bool) list>([ (Middle, true); (Middle, false) ], sent |> List.choose buttonOfInput)
    Assert.Equal<Decision list>([ Pass; Pass ], sent |> List.map receive)

[<Fact>]
let ``excluded programs disable scrolling while still applying remap`` () =
    reset DataID.RightDrag DataID.None
    exclude ()
    addExcludedPoint 100 100
    setRemap true [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1 ]

    eq Suppress (down Right 100 100 100)
    notScrolling ()
    let rDown = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, true) ], rDown |> List.choose buttonOfInput)
    eq Pass (receive rDown.Head)

    eq Suppress (up Right 100 100 150)
    let rUp = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, false) ], rUp |> List.choose buttonOfInput)
    eq Pass (receive rUp.Head)

[<Fact>]
let ``disabled button still exits released scroll mode without sending input`` () =
    reset DataID.Middle DataID.None
    setRemap true [ 3, Remap.Target.Disabled ]

    eq Suppress (down Middle 10 10 100)
    scrolling ()
    eq Suppress (up Middle 10 10 120)
    Assert.True(isScrolling ())

    eq Suppress (down X1 10 10 300)
    notScrolling ()
    eq Suppress (up X1 10 10 320)
    Assert.True(noneSent 50)

[<Fact>]
let ``held remapped buttons release their original target on config change, Pause, inputLost, or exit`` () =
    // 1. Config change while X1 -> Right is held: released at the change (see also "applying the
    //    mapping ends the presses held as remapped")
    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down X1 10 10 100)
    eq Pass (receive (sentInputs 1).Head)
    setRemap false []
    Assert.Equal<(Button * bool) list>([ (Right, false) ], sentButtons 1)
    eq Suppress (up X1 10 10 150)

    // 2. Pause turned on while X1 -> Right is held directly: released at once (the mouse hook
    //    is removed while paused, it does not see the X1 up)
    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down X1 10 10 100)
    eq Pass (receive (sentInputs 1).Head)
    setPaused true
    Assert.Equal<(Button * bool) list>([ (Right, false) ], sentButtons 1)

    // 3. Pause turned on after LR-trigger remapped Down (Left -> Middle) passed: as 2
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Button 2; 2, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    Assert.True(waitTimesOut ())
    let lDown = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, true) ], lDown |> List.choose buttonOfInput)
    eq Pass (receive lDown.Head)
    setPaused true
    Assert.Equal<(Button * bool) list>([ (Middle, false) ], sentButtons 1)

    // 4. releaseRemappedDowns at exit and inputLost
    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down X1 10 10 100)
    eq Pass (receive (sentInputs 1).Head)
    Windows.releaseRemappedDowns ()
    Assert.Equal<(Button * bool) list>([ (Right, false) ], sentButtons 1)

    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down X1 10 10 100)
    eq Pass (receive (sentInputs 1).Head)
    Ctx.inputLost ()
    Assert.Equal<(Button * bool) list>([ (Right, false) ], sentButtons 1)

    // 5. Multiple physical buttons mapped to same target (1:1 behavior)
    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Pass (down Right 10 10 100)
    eq Suppress (down X1 10 10 110)
    eq Pass (receive (sentInputs 1).Head)
    eq Suppress (up X1 10 10 120)
    Assert.Equal<(Button * bool) list>([ (Right, false) ], sentButtons 1)
    eq Pass (up Right 10 10 130)

[<Fact>]
let ``the dialog of the devices opens and retexts cleanly for non-admin and admin states`` () =
    let runOnSta (action: unit -> unit) =
        let mutable err: exn option = None
        let t = new Thread(fun () ->
            try action ()
            with e -> err <- Some e)
        t.SetApartmentState(ApartmentState.STA)
        t.Start()
        t.Join()
        match err with
        | Some e -> ExceptionDispatchInfo.Capture(e).Throw()
        | None -> ()

    reset DataID.RightDrag DataID.None
    // Shown with nothing seen on the desktop and never activated (the user's work goes on)
    DeviceForm.showHiddenForTests <- true
    try
      runOnSta (fun () ->
        let checkLayout (dlg: DeviceForm.DeviceDialog) (expectedTexts: string[]) =
            // Not activated: no form of W10Wheel is the active window
            Assert.Null(Form.ActiveForm)
            let actual = dlg.ComboBoxBoundsAndTexts ()
            Assert.Equal(Remap.BUTTON_COUNT, actual.Length)
            for i in 0 .. Remap.BUTTON_COUNT - 1 do
                let text, fitsCard, fitsForm, noOverlap, flushRight = actual.[i]
                Assert.Equal(expectedTexts.[i], text)
                Assert.True(fitsCard, sprintf "ComboBox %d clipped by card" i)
                Assert.True(fitsForm, sprintf "ComboBox %d clipped by form" i)
                Assert.True(noOverlap, sprintf "ComboBox %d overlapped label" i)
                Assert.True(flushRight, sprintf "ComboBox %d not aligned to right edge of card" i)

        // Non-admin with default config (Japanese)
        let nonAdminWidthJa =
            use dlg = new DeviceForm.DeviceDialog(Locale.convLang DataID.Japanese, Locale.convRemapTarget DataID.Japanese, (fun () -> false), ignore, (fun () -> false))
            dlg.Show DeviceForm.Tab.Remapping
            Application.DoEvents ()
            checkLayout dlg [| ""; ""; ""; ""; "" |]
            dlg.RetextLater ()
            dlg.RefreshAdminState ()
            Application.DoEvents ()
            checkLayout dlg [| ""; ""; ""; ""; "" |]
            dlg.DialogWidth ()

        // Non-admin with default config (English)
        let nonAdminWidthEn =
            use dlg = new DeviceForm.DeviceDialog(Locale.convLang DataID.English, Locale.convRemapTarget DataID.English, (fun () -> false), ignore, (fun () -> false))
            dlg.Show DeviceForm.Tab.Remapping
            Application.DoEvents ()
            checkLayout dlg [| ""; ""; ""; ""; "" |]
            dlg.DialogWidth ()

        // Admin with active remap config (English and Japanese, including X1/X2 labels)
        setRemap true [ 1, Remap.Target.Button 3; 2, Remap.Target.Button 4; 3, Remap.Target.Button 1; 4, Remap.Target.Button 2 ]
        let adminWidthEn =
            use dlg = new DeviceForm.DeviceDialog(Locale.convLang DataID.English, Locale.convRemapTarget DataID.English, (fun () -> true), ignore, (fun () -> false))
            dlg.Show DeviceForm.Tab.Remapping
            Application.DoEvents ()
            checkLayout dlg [| ""; "X1 (Back)"; "X2 (Forward)"; "Right"; "Middle" |]
            dlg.RetextLater ()
            Application.DoEvents ()
            dlg.DialogWidth ()

        let adminWidthJa =
            use dlg = new DeviceForm.DeviceDialog(Locale.convLang DataID.Japanese, Locale.convRemapTarget DataID.Japanese, (fun () -> true), ignore, (fun () -> false))
            dlg.Show DeviceForm.Tab.Remapping
            Application.DoEvents ()
            checkLayout dlg [| ""; "X1 (戻る)"; "X2 (進む)"; "右"; "中" |]
            let initialWidth = dlg.DialogWidth ()
            dlg.SelectDisable 0
            dlg.SelectDisable 1
            Application.DoEvents ()
            Assert.Equal(initialWidth, dlg.DialogWidth ())
            dlg.SelectDisable 3
            Application.DoEvents ()
            Assert.Equal(initialWidth, dlg.DialogWidth ())
            checkLayout dlg [| "無効"; "無効"; "X2 (進む)"; "無効"; "中" |]
            initialWidth

        Assert.Equal(adminWidthJa, nonAdminWidthJa)
        Assert.Equal(adminWidthEn, nonAdminWidthEn)

        // Trigger conflict state + RefreshState keep exact same width and update paused status
        Ctx.ForTests.setTrigger DataID.LR
        setRemap true [ 0, Remap.Target.Disabled; 2, Remap.Target.Button 0 ]
        use conflictDlg = new DeviceForm.DeviceDialog(Locale.convLang DataID.Japanese, Locale.convRemapTarget DataID.Japanese, (fun () -> true), ignore, (fun () -> false))
        conflictDlg.Show DeviceForm.Tab.Remapping
        Application.DoEvents ()
        Assert.Equal(adminWidthJa, conflictDlg.DialogWidth ())
        Assert.Equal("「適用」を押すと設定を保存して反映します", conflictDlg.StatusText ())
        Ctx.ForTests.setTrigger DataID.Middle
        conflictDlg.RefreshState ()
        Application.DoEvents ()
        Assert.Equal(adminWidthJa, conflictDlg.DialogWidth ())
        Assert.Equal("リマップ停止中: 中ボタンはトリガーと競合しています", conflictDlg.StatusText ())
        Ctx.ForTests.setTrigger DataID.LR
        conflictDlg.RefreshState ()
        Application.DoEvents ()
        Assert.Equal(adminWidthJa, conflictDlg.DialogWidth ())
        Assert.Equal("「適用」を押すと設定を保存して反映します", conflictDlg.StatusText ()))
    finally
        DeviceForm.showHiddenForTests <- false

[<Fact>]
let ``single scroll trigger conflict blocks save, suspends remap on trigger switch or reload, and resumes when resolved`` () =
    reset DataID.Middle DataID.None
    cleanRemapFile ()
    try
        let conflictCfg: Remap.Config =
            { enabled = true
              targets = mkTargets [ 0, Remap.Target.Disabled; 2, Remap.Target.Button 0 ] }

        // Blocked while MiddleTrigger is active when enabled = true
        Assert.True((Remap.ForTests.applyAndSave conflictCfg).IsError)
        Assert.False(Remap.isActive ())

        // Saving with enabled = false succeeds even when targets conflict; reload keeps targets cleanly
        Assert.True((Remap.ForTests.applyAndSave { conflictCfg with enabled = false }).IsOk)
        Assert.False(Remap.isActive ())
        Assert.False(Remap.isSuspendedByTriggerConflict ())
        Remap.ForTests.reset ()
        Ctx.ForTests.setTrigger DataID.Middle
        Remap.load ()
        Assert.Equal(None, Remap.getLoadError ())
        Assert.False((Remap.getConfig ()).enabled)
        Assert.Equal(Remap.Target.Disabled, (Remap.getConfig ()).targets.[0])
        Assert.Equal(Remap.Target.Button 0, (Remap.getConfig ()).targets.[2])
        Assert.False(Remap.isActive ())
        Assert.False(Remap.isSuspendedByTriggerConflict ())
        Assert.True((Remap.ForTests.applyAndSave conflictCfg).IsError)

        // Allowed under LRTrigger
        Ctx.ForTests.setTrigger DataID.LR
        Assert.True((Remap.ForTests.applyAndSave conflictCfg).IsOk)
        Assert.True(Remap.isActive ())
        Assert.False(Remap.isSuspendedByTriggerConflict ())

        // Switching to MiddleTrigger suspends remap cleanly; physical Left passes directly
        Ctx.ForTests.setTrigger DataID.Middle
        Assert.False(Remap.isActive ())
        Assert.True(Remap.isSuspendedByTriggerConflict ())
        eq Pass (down Left 10 10 100)
        eq Pass (up Left 10 10 120)
        Assert.True(noneSent 50)

        // Reloading under MiddleTrigger preserves config, keeps no load error, and stays suspended
        Remap.ForTests.reset ()
        Ctx.ForTests.setTrigger DataID.Middle
        Remap.load ()
        Assert.Equal(None, Remap.getLoadError ())
        Assert.True((Remap.getConfig ()).enabled)
        Assert.Equal(Remap.Target.Disabled, (Remap.getConfig ()).targets.[0])
        Assert.Equal(Remap.Target.Button 0, (Remap.getConfig ()).targets.[2])
        Assert.False(Remap.isActive ())
        Assert.True(Remap.isSuspendedByTriggerConflict ())

        // Resolving trigger conflict resumes remapping automatically
        Ctx.ForTests.setTrigger DataID.LR
        Assert.True(Remap.isActive ())
        Assert.False(Remap.isSuspendedByTriggerConflict ())
        Assert.Equal(None, Remap.getPausedMessage ())
    finally
        cleanRemapFile ()

[<Fact>]
let ``LR trigger resent remapped button is released on inputLost, exit, and when still queued`` () =
    // 1. After timeout + Right Down passed, inputLost sends Right Up and later Left Up passes once
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Button 1; 1, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    Assert.True(waitTimesOut ())
    let lDown1 = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, true) ], lDown1 |> List.choose buttonOfInput)
    eq Pass (receive lDown1.Head)
    Ctx.inputLost ()
    let rel1 = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], rel1 |> List.choose buttonOfInput)
    eq Pass (receive rel1.Head)
    eq Pass (up Left 10 10 400)
    Assert.True(noneSent 50)

    // 2. Same state at exit (releaseRemappedDowns) sends Right Up cleanly
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Button 1; 1, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    Assert.True(waitTimesOut ())
    let lDown2 = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, true) ], lDown2 |> List.choose buttonOfInput)
    eq Pass (receive lDown2.Head)
    Windows.releaseRemappedDowns ()
    let rel2 = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], rel2 |> List.choose buttonOfInput)
    eq Pass (receive rel2.Head)

    // 3. Sender held while timeout queues Right Down; inputLost queues Right Up behind it
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Button 1; 1, Remap.Target.Button 0 ]
    holdSender ()
    eq Suppress (down Left 10 10 100)
    Assert.True(waitTimesOut ())
    Ctx.inputLost ()
    releaseSender ()
    let sent3 = sentInputs 2
    Assert.Equal<(Button * bool) list>([ (Right, true); (Right, false) ], sent3 |> List.choose buttonOfInput)
    Assert.Equal<Decision list>([ Pass; Pass ], sent3 |> List.map receive)

    // 4. The mapping changed while the remapped LR press is held: its target is released at the
    //    change (the press is not continued), then a new press (the up was missed) uses the new one
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Button 1; 1, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    Assert.True(waitTimesOut ())
    let downR = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, true) ], downR |> List.choose buttonOfInput)
    eq Pass (receive downR.Head)
    setRemap true [ 0, Remap.Target.Button 2; 2, Remap.Target.Button 0 ]
    let relR = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], relR |> List.choose buttonOfInput)
    eq Pass (receive relR.Head)
    eq Suppress (down Left 10 10 400)
    Assert.True(waitTimesOut ())
    let downM = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, true) ], downM |> List.choose buttonOfInput)
    eq Pass (receive downM.Head)
    Ctx.inputLost ()
    let relM = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, false) ], relM |> List.choose buttonOfInput)
    eq Pass (receive relM.Head)

[<Fact>]
let ``direct remap does not deliver Up when remapped Down fails SendInput or did not pass hook`` () =
    // 1. SendInput failure on remapped Right Down prevents Right Up from being sent on X1 Up
    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    setFailSendInput (fun input -> match buttonOfInput input with Some(Right, true) -> true | _ -> false)
    eq Suppress (down X1 10 10 100)
    Assert.True(noneSent 100)
    eq Suppress (up X1 10 10 150)
    Assert.True(noneSent 100)

    // 2. If remapped Down never passed the hook, its Release arriving at the hook is dropped
    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down X1 10 10 100)
    let rDown = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, true) ], rDown |> List.choose buttonOfInput)
    eq Suppress (up X1 10 10 150)
    let rUp = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], rUp |> List.choose buttonOfInput)
    eq Suppress (receive rUp.Head)

    // 3. Click completed before Pause still delivers when sender resumes after a Pause physical click
    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    holdSender ()
    eq Suppress (down X1 10 10 100)
    eq Suppress (up X1 10 10 120)
    setPaused true
    eq Pass (down X1 10 10 200)
    eq Pass (up X1 10 10 220)
    releaseSender ()
    let delayed = sentInputs 2
    Assert.Equal<(Button * bool) list>([ (Right, true); (Right, false) ], delayed |> List.choose buttonOfInput)
    Assert.Equal<Decision list>([ Pass; Pass ], delayed |> List.map receive)

[<Fact>]
let ``a button held by direct remapping whose up was missed is released by its next down, also a trigger's`` () =
    // X1 is the trigger and sent as Left: over an excluded program it is remapped (Left down), its
    // up missed; pressed again over another program, it starts the scroll, and Left is released then
    reset DataID.X1 DataID.None
    exclude ()
    addExcludedPoint 100 100
    setRemap true [ 3, Remap.Target.Button 0 ]
    eq Suppress (down X1 100 100 100)
    let lDown = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, true) ], lDown |> List.choose buttonOfInput)
    eq Pass (receive lDown.Head)

    eq Suppress (down X1 10 10 300)
    scrolling ()
    let released = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Left, false) ], released |> List.choose buttonOfInput)
    eq Pass (receive released.Head)
    eq Suppress (up X1 10 10 900)
    notScrolling ()
    Assert.True(noneSent 50)

[<Fact>]
let ``the LR trigger's down resent as another button whose up was missed is released by the next down`` () =
    // Left sent as Middle: the resent Middle down passed, the Left up missed. The next Left down
    // releases that Middle first (as for direct remapping), also if its own resent Middle down
    // cannot be sent; nothing is left for inputLost to release.
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Button 2; 2, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    Assert.True(waitTimesOut ())
    let downM = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, true) ], downM |> List.choose buttonOfInput)
    eq Pass (receive downM.Head)

    setFailSendInput (fun input -> match buttonOfInput input with Some(Middle, true) -> true | _ -> false)
    try
        eq Suppress (down Left 10 10 1000)
        let released = sentInputs 1
        Assert.Equal<(Button * bool) list>([ (Middle, false) ], released |> List.choose buttonOfInput)
        eq Pass (receive released.Head)
        Assert.True(waitTimesOut ())
        Assert.True(noneSent 50)
    finally
        setFailSendInput (fun _ -> false)

    Ctx.inputLost ()
    Assert.True(noneSent 50)

[<Fact>]
let ``a resent down dropped by the hook is not released at exit`` () =
    // Left sent as Right at the timeout, the Left up handled after the triggers' state was reset
    // (dropped as an up whose down did not reach the application; the reset of initState, without
    // the release of the remapped buttons) before the Right down came back: the hook drops that
    // down. Nothing of it is released afterwards (at exit the hooks are removed first, the up
    // would reach the application alone: a context menu).
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Button 1; 1, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    Assert.True(waitTimesOut ())
    let downR = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, true) ], downR |> List.choose buttonOfInput)
    Ctx.ForTests.resetTriggers ()
    up Left 10 10 200 |> ignore
    eq Suppress (receive downR.Head)
    Windows.releaseRemappedDowns ()
    Assert.True(noneSent 50)

[<Fact>]
let ``Esc and a click release a remapped button, its up missed or still to come`` () =
    let receiveAll (inputs: WinAPI.MINPUT list) = inputs |> List.iter (fun i -> eq Pass (receive i))
    let escClick (t: int) =
        setKeyDown WinAPI.VKey.VK_ESCAPE true
        eq Pass (down Left 10 10 t)
        eq Pass (up Left 10 10 (t + 50))
        setKeyDown WinAPI.VKey.VK_ESCAPE false

    // 1. X1 -> Right, the X1 up missed: Right is released; the next X1 press is remapped as usual,
    //    nothing more released for the old one
    reset DataID.Middle DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down X1 10 10 100)
    receiveAll (sentInputs 1)
    escClick 500
    let released = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], released |> List.choose buttonOfInput)
    receiveAll released
    eq Suppress (down X1 10 10 700)
    let again = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, true) ], again |> List.choose buttonOfInput)
    receiveAll again
    eq Suppress (up X1 10 10 750)
    Assert.Equal<(Button * bool) list>([ (Right, false) ], sentButtons 1)

    // 2. X1 still held: Right is released, and the X1 up, when it comes, is dropped
    reset DataID.Middle DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down X1 10 10 100)
    receiveAll (sentInputs 1)
    escClick 500
    let released2 = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], released2 |> List.choose buttonOfInput)
    receiveAll released2
    eq Suppress (up X1 10 10 700)
    Assert.True(noneSent 100)

[<Fact>]
let ``the up of an LR down resent as Disabled or released by a mapping change queues nothing`` () =
    // Left Disabled: its timeout sends nothing; the mapping turned off while it is held keeps its
    // target, so that its up queues nothing (not a Left up for a down never sent: the sender would
    // drop it, and it would stay queued, releasesQueued)
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Disabled; 3, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    Assert.True(waitTimesOut ())
    Assert.True(noneSent 50)
    setRemap false []
    // (Those left by earlier tests are kept: compared before and after)
    let before = Windows.ForTests.releasesQueued 0
    eq Suppress (up Left 10 10 400)
    Assert.True(noneSent 50)
    Assert.Equal<int list>(before, Windows.ForTests.releasesQueued 0)

    // Left sent as Middle, the mapping turned off while it is held: Middle released then; the Left
    // up after it queues nothing either (released already: its target is marked so)
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Button 2; 2, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    Assert.True(waitTimesOut ())
    let downM = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, true) ], downM |> List.choose buttonOfInput)
    eq Pass (receive downM.Head)
    setRemap false []
    let released = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, false) ], released |> List.choose buttonOfInput)
    eq Pass (receive released.Head)
    let before2 = Windows.ForTests.releasesQueued 0
    eq Suppress (up Left 10 10 400)
    Assert.True(noneSent 50)
    Assert.Equal<int list>(before2, Windows.ForTests.releasesQueued 0)

[<Fact>]
let ``remapping turned off while a remapped down is queued: the physical up does not pass alone`` () =
    // Right sent as Middle, its Middle down still queued when remapping is turned off: Middle is
    // released after it, and the physical Right up released between them is dropped (an up whose
    // down did not reach the application, e.g. a context menu)
    reset DataID.None DataID.None
    setRemap true [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1 ]
    holdSender ()
    eq Suppress (down Right 10 10 100)
    setRemap false []
    releaseSender ()
    let sent = sentInputs 2
    Assert.Equal<(Button * bool) list>([ (Middle, true); (Middle, false) ], sent |> List.choose buttonOfInput)
    eq Pass (receive sent.[0])
    eq Suppress (up Right 10 10 150)
    eq Pass (receive sent.[1])
    Assert.True(noneSent 50)
    // The next press passes as it is
    eq Pass (down Right 10 10 200)
    eq Pass (up Right 10 10 250)

[<Fact>]
let ``after Pause, the LR trigger's button held as another button is released and its up passes`` () =
    // Left sent as Middle (the wait ended by a move): Middle held. Pause turned on releases
    // Middle at once (the mouse hook is removed while paused, as at the exit). Turned off with Left
    // still held, then Right pressed (its wait) and Left released: Left is not held as Middle any
    // more (forgotten), nothing more of it is sent
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Button 2; 2, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    eq Suppress (move 20 10 110)
    let held = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, true) ], held |> List.choose buttonOfInput)
    eq Pass (receive held.Head)
    setPaused true
    let released = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, false) ], released |> List.choose buttonOfInput)
    // The Middle up is not passed back to the hook: removed while paused, it does not see it
    setPaused false
    Ctx.ForTests.setNumber DataID.pollTimeout 500
    eq Suppress (down Right 20 10 120)
    up Left 20 10 130 |> ignore
    let sent = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, true) ], sent |> List.choose buttonOfInput)
    eq Pass (receive sent.Head)
    eq Pass (up Right 20 10 150)
    Assert.True(noneSent 50)

[<Fact>]
let ``a Reload updates the open remap dialog: the trigger's conflict and the language, the edits kept`` () =
    // As --sendReloadProp: the properties file changed (the trigger and the language) and read again
    // while the remap dialog of the menu is open with an edit that conflicts with the trigger
    let runOnSta (action: unit -> unit) =
        let mutable err: exn option = None
        let t = new Thread(fun () ->
            try action ()
            with e -> err <- Some e)
        t.SetApartmentState(ApartmentState.STA)
        t.Start()
        t.Join()
        match err with
        | Some e -> ExceptionDispatchInfo.Capture(e).Throw()
        | None -> ()

    reset DataID.Middle DataID.None
    cleanRemapFile ()
    let propertiesPath = Properties.getPath Properties.DEFAULT_DEF
    let language = Ctx.getUILanguage ()
    let writeProperties (trigger: string) (lang: string) =
        File.WriteAllLines(propertiesPath, [| "firstTrigger=" + trigger; "uiLanguage=" + lang |])
    writeProperties "MiddleTrigger" DataID.English
    Ctx.setSelectedProperties Properties.DEFAULT_DEF
    Ctx.loadProperties ()
    // Enabled, nothing mapped: the edit below is the dialog's only
    setRemap true []
    DeviceForm.showHiddenForTests <- true
    try
        runOnSta (fun () ->
            Ctx.showDeviceDialog ()
            Application.DoEvents ()
            let dlg = Ctx.ForTests.deviceDialog ()
            try
                // Left disabled and Middle sent as Left: the Middle trigger takes Middle, no Left left
                dlg.SelectDisable 0
                dlg.SelectTarget 2 (Remap.Target.Button 0)
                Application.DoEvents ()
                Assert.False(dlg.ApplyEnabled ())
                Assert.Equal(Remap.conflictMessage 2, dlg.StatusText ())

                writeProperties "RightDragTrigger" DataID.Japanese
                Assert.True(Ctx.ForTests.reloadProperties ())
                Application.DoEvents ()

                // No conflict any more: Apply enabled, the status in Japanese, the edit kept
                Assert.True(dlg.ApplyEnabled ())
                Assert.Equal("「適用」を押すと設定を保存して反映します", dlg.StatusText ())
                let texts = dlg.ComboBoxBoundsAndTexts () |> Array.map (fun (t, _, _, _, _) -> t)
                let ja (t: Remap.Target) = Locale.convRemapTarget DataID.Japanese (Remap.targetLabel t)
                Assert.Equal(ja Remap.Target.Disabled, texts.[0])
                Assert.Equal(ja (Remap.Target.Button 0), texts.[2])
            finally
                (dlg :> IDisposable).Dispose())
    finally
        DeviceForm.showHiddenForTests <- false
        // The language as before for the other tests, and no file left
        writeProperties "RightDragTrigger" language
        Ctx.ForTests.reloadProperties () |> ignore
        File.Delete(propertiesPath)
        cleanRemapFile ()
