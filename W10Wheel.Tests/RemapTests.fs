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

let private waitUntil (cond: unit -> bool) =
    let deadline = DateTime.UtcNow.AddSeconds(1.0)
    while not (cond ()) && DateTime.UtcNow < deadline do
        Thread.Sleep(5)
    cond ()

let private scrolling () = Assert.True(waitUntil Harness.isScrolling)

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
let ``validation requires Left and Right buttons to be assigned`` () =
    Assert.Equal(None, Remap.validate (mkTargets []))
    Assert.Equal(None, Remap.validate (mkTargets [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1 ]))
    Assert.Equal(None, Remap.validate (mkTargets [ 1, Remap.Target.Disabled; 3, Remap.Target.Button 1 ]))
    Assert.Equal(None, Remap.validate (mkTargets [ 0, Remap.Target.Disabled; 4, Remap.Target.Button 0 ]))
    Assert.Equal(None, Remap.validate (mkTargets [ 0, Remap.Target.Button 0; 1, Remap.Target.Button 1 ]))

    Assert.Equal(Some "Left button must be assigned", Remap.validate (mkTargets [ 0, Remap.Target.Button 2 ]))
    Assert.Equal(Some "Right button must be assigned", Remap.validate (mkTargets [ 1, Remap.Target.Button 2 ]))
    Assert.Equal(Some "Right button must be assigned", Remap.validate (mkTargets [ 1, Remap.Target.Disabled ]))
    Assert.Equal(Some "Left and Right buttons must both be assigned",
                 Remap.validate (mkTargets [ 0, Remap.Target.Disabled; 1, Remap.Target.Disabled ]))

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
    Assert.True((Remap.applyAndSave cfg).IsOk)
    Assert.True(File.Exists(Remap.getFilePath ()))
    Remap.ForTests.reset ()
    Remap.load ()
    let loaded = Remap.getConfig ()
    Assert.True(loaded.enabled)
    Assert.Equal<Remap.Target[]>(cfg.targets, loaded.targets)
    Assert.True(Remap.isActive ())
    Assert.Equal(None, Remap.getLoadError ())

    // Independence from properties load/reload/store
    Ctx.loadProperties true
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
        let res = Remap.applyAndSave cfg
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
    Assert.True(noneSent 300)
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
    eq Suppress (up Right 10 10 200)
    let rUp = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Right, false) ], rUp |> List.choose buttonOfInput)
    eq Pass (receive rUp.Head)

[<Fact>]
let ``Send MiddleClick is never remapped`` () =
    reset DataID.Middle DataID.None
    Ctx.ForTests.setSendMiddleClick true
    setRemap true [ 1, Remap.Target.Button 2; 2, Remap.Target.Button 1 ]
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
let ``held remapped buttons release their original target on config change, Pass Mode, inputLost, or exit`` () =
    // 1. Config change while X1 -> Right is held
    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down X1 10 10 100)
    eq Pass (receive (sentInputs 1).Head)
    setRemap false []
    eq Suppress (up X1 10 10 150)
    Assert.Equal<(Button * bool) list>([ (Right, false) ], sentButtons 1)

    // 2. Pass Mode turned on while X1 -> Right is held directly
    reset DataID.None DataID.None
    setRemap true [ 3, Remap.Target.Button 1 ]
    eq Suppress (down X1 10 10 100)
    eq Pass (receive (sentInputs 1).Head)
    setPassMode true
    eq Suppress (up X1 10 10 150)
    Assert.Equal<(Button * bool) list>([ (Right, false) ], sentButtons 1)

    // 3. Pass Mode turned on after LR-trigger remapped Down (Left -> Middle) passed
    reset DataID.LR DataID.None
    setRemap true [ 0, Remap.Target.Button 2; 2, Remap.Target.Button 0 ]
    eq Suppress (down Left 10 10 100)
    let lDown = sentInputs 1
    Assert.Equal<(Button * bool) list>([ (Middle, true) ], lDown |> List.choose buttonOfInput)
    eq Pass (receive lDown.Head)
    setPassMode true
    eq Suppress (up Left 10 10 400)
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
let ``RemapDialog opens and retexts cleanly for non-admin and admin states`` () =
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
    runOnSta (fun () ->
        let checkLayout (dlg: RemapForm.RemapDialog) (expectedTexts: string[]) =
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
            use dlg = new RemapForm.RemapDialog(Locale.convLang DataID.Japanese, (fun () -> false), ignore, (fun () -> false))
            dlg.Show ()
            Application.DoEvents ()
            checkLayout dlg [| ""; ""; ""; ""; "" |]
            dlg.RetextLater ()
            dlg.RefreshAdminState ()
            Application.DoEvents ()
            checkLayout dlg [| ""; ""; ""; ""; "" |]
            dlg.DialogWidth ()

        // Non-admin with default config (English)
        let nonAdminWidthEn =
            use dlg = new RemapForm.RemapDialog(Locale.convLang DataID.English, (fun () -> false), ignore, (fun () -> false))
            dlg.Show ()
            Application.DoEvents ()
            checkLayout dlg [| ""; ""; ""; ""; "" |]
            dlg.DialogWidth ()

        // Admin with active remap config (English and Japanese, including X1/X2 labels)
        setRemap true [ 1, Remap.Target.Button 3; 2, Remap.Target.Button 4; 3, Remap.Target.Button 1; 4, Remap.Target.Button 2 ]
        let adminWidthEn =
            use dlg = new RemapForm.RemapDialog(Locale.convLang DataID.English, (fun () -> true), ignore, (fun () -> false))
            dlg.Show ()
            Application.DoEvents ()
            checkLayout dlg [| ""; "X1 (Back)"; "X2 (Forward)"; "Right"; "Middle" |]
            dlg.RetextLater ()
            Application.DoEvents ()
            dlg.DialogWidth ()

        let adminWidthJa =
            use dlg = new RemapForm.RemapDialog(Locale.convLang DataID.Japanese, (fun () -> true), ignore, (fun () -> false))
            dlg.Show ()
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
        Assert.Equal(adminWidthEn, nonAdminWidthEn))
