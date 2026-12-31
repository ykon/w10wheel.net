module SwitchTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The properties switched while W10Wheel runs (the settings dialog, the tray menu, --sendLoadProp),
// and the errors of a load. In the folder of the tests (Harness.reset sets it), with the errors and
// the questions not shown (Harness). No command is sent: it would reach the W10Wheel running.

open System
open System.IO
open System.Runtime.ExceptionServices
open System.Threading
open System.Windows.Forms
open Xunit
open Harness

let private runOnSta (action: unit -> unit) =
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

let private pumpFor (ms: int) =
    let until = DateTime.UtcNow.AddMilliseconds(float ms)
    Application.DoEvents()
    while DateTime.UtcNow < until do
        Thread.Sleep(5)
        Application.DoEvents()

let private pump () = pumpFor 50

let rec private all (c: Control) : Control seq =
    seq {
        yield c
        for child in c.Controls do yield! all child }

// The settings file with these profiles (name, settings), the first one selected; nothing left after test
let private withFiles (profiles: (string * string list) list) (test: unit -> unit) =
    reset DataID.RightDrag DataID.None
    deleteFiles ()
    try
        for name, lines in profiles do writeProfile name lines
        loadProfile (fst profiles.Head)
        test ()
    finally
        loadEmpty ()
        reset DataID.RightDrag DataID.None

// The settings dialog of W10Wheel, shown hidden
let private withDialog (test: SettingsForm.SettingsDialog -> unit) =
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = Ctx.ForTests.newSettingsDialog ()
        d.Show()
        try
            pump ()
            test d
        finally
            d.Form.Dispose())

let private numbers (d: SettingsForm.SettingsDialog) =
    all d.Form |> Seq.choose (function :? NumericUpDown as n -> Some n | _ -> None) |> List.ofSeq
// The box of pollTimeout: the only one from 50
let private timeoutBox (d: SettingsForm.SettingsDialog) = numbers d |> List.find (fun n -> n.Minimum = 50M)
let private typeIn (n: NumericUpDown) (text: string) =
    (n.Controls |> Seq.cast<Control> |> Seq.pick (function :? TextBox as t -> Some t | _ -> None)).Text <- text

// A message box takes the focus from the dialog: the number being typed is set (its value read)
let private loseFocus (d: SettingsForm.SettingsDialog) =
    for n in numbers d do n.Value |> ignore

[<System.Runtime.InteropServices.DllImport("user32.dll")>]
extern bool private EnableWindow(nativeint hWnd, bool enable)

let private WM_LBUTTONDOWN = 0x0201u
let private WM_LBUTTONUP = 0x0202u
let private at (x: int) (y: int) = nativeint ((y <<< 16) ||| x)
let private send (c: Control) (msg: uint32) (lParam: nativeint) =
    WinAPI.SendMessage(c.Handle, msg, (if msg = WM_LBUTTONDOWN then nativeint 1 else IntPtr.Zero), lParam) |> ignore

let private GAME = "Game"
let private selected () = Ctx.getSelectedProperties ()

let private HOOK_ERROR = "Failed keyboard hook install"
let private KEYBOARD_ON = [ "uiLanguage=en"; "keyboardHook=true"; "targetVKCode=VK_PAUSE"; "pollTimeout=400" ]

[<Fact>]
let ``the error of the keyboard hook of a reload is shown once all is applied and the dialog refreshed`` () =
    withFiles [ DEFAULT, [ "uiLanguage=en"; "keyboardHook=false"; "pollTimeout=250" ] ] (fun () ->
        withDialog (fun d ->
            writeProfile DEFAULT KEYBOARD_ON
            keyboardHookFails <- true
            // Being typed when the file is read again: dropped, not stored in it
            typeIn (timeoutBox d) "123"
            let mutable seen = None
            whileErrorShown <- (fun () ->
                loseFocus d
                seen <- Some(Ctx.getPollTimeout (), timeoutBox d |> fun n -> n.Value))
            Ctx.reloadProperties ()
            // Not in the middle of the load, nor before the dialog is refreshed
            Assert.Equal(None, seen)
            pumpFor 500
            Assert.Equal(Some(400, 400M), seen)
            let shown = Assert.Single(takeErrorsShown ())
            Assert.StartsWith(HOOK_ERROR, shown)
            // In front of the dialog
            Assert.Same(d.Form, errorOwner)
            Assert.False(Ctx.isKeyboardHook ())
            Assert.Equal<string list>(KEYBOARD_ON, storedSettings DEFAULT)))

[<Fact>]
let ``the error of the keyboard hook of a load is shown without the settings dialog too`` () =
    withFiles [ DEFAULT, [ "uiLanguage=en" ] ] (fun () ->
        writeProfile DEFAULT KEYBOARD_ON
        keyboardHookFails <- true
        Ctx.reloadProperties ()
        Assert.StartsWith(HOOK_ERROR, Assert.Single(takeErrorsShown ()))
        Assert.Null(errorOwner)
        Assert.Equal(400, Ctx.getPollTimeout ())

        // At startup: kept until the message loop runs
        loadProfile DEFAULT
        Assert.Empty(takeErrorsShown ())
        Ctx.showStartupLoadError ()
        Assert.StartsWith(HOOK_ERROR, Assert.Single(takeErrorsShown ()))
        // Once
        Ctx.showStartupLoadError ()
        Assert.Empty(takeErrorsShown ()))

[<Fact>]
let ``Reset to defaults removes the keyboard hook, with no error`` () =
    withFiles [ DEFAULT, KEYBOARD_ON ] (fun () ->
        Assert.True(keyboardHooked)
        keyboardHookFails <- true
        Ctx.ForTests.resetToDefaults ()
        Assert.False(keyboardHooked)
        Assert.False(Ctx.isKeyboardHook ())
        Assert.Empty(takeErrorsShown ()))

[<Fact>]
let ``no switch until the error of the keyboard hook is closed`` () =
    withFiles [ DEFAULT, [ "uiLanguage=en"; "keyboardHook=false"; "pollTimeout=250" ]
                GAME, KEYBOARD_ON; "Test", [ "uiLanguage=en" ] ] (fun () ->
        writeList GAME Settings.EXCLUSIONS [| EXCLUDED_PROGRAM |]
        loadProfile DEFAULT
        withDialog (fun d ->
            keyboardHookFails <- true
            let mutable seen = None
            whileErrorShown <- (fun () ->
                Ctx.switchPropertiesTo "Test"
                seen <- Some(selected (), Ctx.getPollTimeout (), (timeoutBox d).Value,
                             List.ofSeq (Ctx.getExcludedPrograms ()), Ctx.isSwitchBlocked ()))
            Ctx.switchPropertiesTo GAME
            // From the end of the load, the error not shown yet
            Assert.Equal(None, seen)
            Assert.True(Ctx.isSwitchBlocked ())
            pump ()
            Assert.Equal(Some(GAME, 400, 400M, [ EXCLUDED_PROGRAM ], true), seen)
            Assert.Single(takeErrorsShown ()) |> ignore

            // Closed
            whileErrorShown <- ignore
            Assert.False(Ctx.isSwitchBlocked ())
            Ctx.switchPropertiesTo "Test"
            Assert.Equal("Test", selected ()))

        // Without the dialog, at startup too; released also if showing it fails
        keyboardHookFails <- true
        writeProfile "Test" KEYBOARD_ON
        let mutable blocked = false
        whileErrorShown <- (fun () ->
            blocked <- Ctx.isSwitchBlocked ()
            failwith "shown")
        Assert.ThrowsAny<exn>(fun () -> Ctx.reloadProperties ()) |> ignore
        Assert.True(blocked)
        Assert.False(Ctx.isSwitchBlocked ())
        blocked <- false
        loadProfile "Test"
        Assert.False(Ctx.isSwitchBlocked ())
        Assert.ThrowsAny<exn>(fun () -> Ctx.showStartupLoadError ()) |> ignore
        Assert.True(blocked)
        Assert.False(Ctx.isSwitchBlocked ()))

[<Fact>]
let ``a switch loads the settings and the lists of the properties, the changes stored in those before`` () =
    withFiles [ DEFAULT, [ "uiLanguage=en"; "pollTimeout=250" ]
                GAME, [ "uiLanguage=ja"; "pollTimeout=400"; "firstTrigger=MiddleTrigger" ] ] (fun () ->
        writeList GAME Settings.EXCLUSIONS [| EXCLUDED_PROGRAM |]
        writeList GAME Settings.HSCROLL [| HSCROLL_PROGRAM; EXCLUDED_PROGRAM |]
        loadProfile DEFAULT
        Ctx.ForTests.setNumber DataID.pollTimeout 300
        Ctx.switchPropertiesTo GAME
        Assert.Equal(GAME, selected ())
        Assert.Equal(400, Ctx.getPollTimeout ())
        Assert.Equal(DataID.Japanese, Ctx.getUILanguage ())
        Assert.Equal<string list>([ EXCLUDED_PROGRAM ], List.ofSeq (Ctx.getExcludedPrograms ()))
        // Whatever the case of the folder of Windows
        Assert.Equal<string>([| HSCROLL_PROGRAM; EXCLUDED_PROGRAM |], Ctx.getHScrollPrograms (), Apps.entryComparer)
        Assert.Contains("pollTimeout=300", storedSettings DEFAULT)
        Assert.Contains("pollTimeout=400", storedSettings GAME)
        Assert.Empty(takeDialogsShown ()))

[<Fact>]
let ``a switch reads no file, not even one that has changed or cannot be read`` () =
    withFiles [ GAME, [ "uiLanguage=en"; "pollTimeout=400" ]; "Test", [ "uiLanguage=en"; "pollTimeout=250" ] ] (fun () ->
        do
            use _f = lockSettings ()
            Ctx.switchPropertiesTo "Test"
            Assert.Equal("Test", selected ())
            Assert.Equal(250, Ctx.getPollTimeout ())
        // Default is not in the file
        Ctx.switchPropertiesTo DEFAULT
        Assert.Equal(DEFAULT, selected ())
        Assert.Equal(200, Ctx.getPollTimeout ())
        writeProfile GAME [ "uiLanguage=en"; "pollTimeout=300" ]
        Ctx.switchPropertiesTo GAME
        Assert.Equal(400, Ctx.getPollTimeout ())

        // One that is not there any more (e.g. chosen in a list made before a reload)
        for name in [ "Gone"; "test" ] do
            Ctx.switchPropertiesTo name
            Assert.Equal(GAME, selected ())
        // After a Reload that failed too
        do
            use _f = lockSettings ()
            Assert.False(Ctx.ForTests.reloadProperties ())
        Ctx.switchPropertiesTo "Test"
        Assert.Equal("Test", selected ())
        Assert.Empty(takeDialogsShown ())
        Assert.Empty(takeErrorsShown ())
        Assert.False(Ctx.isSwitchBlocked ()))

[<Fact>]
let ``a reload selects the profile as it is in the file, Default if it is not there any more`` () =
    withFiles [ GAME, [ "uiLanguage=en"; "pollTimeout=400" ] ] (fun () ->
        deleteFiles ()
        writeProfile "GAME" [ "uiLanguage=en"; "pollTimeout=350" ]
        Ctx.reloadProperties ()
        Assert.Equal("GAME", selected ())
        Assert.Equal(350, Ctx.getPollTimeout ())
        deleteFiles ()
        writeProfile "Test" [ "pollTimeout=300" ]
        Ctx.reloadProperties ()
        Assert.Equal(DEFAULT, selected ())
        Assert.Equal(200, Ctx.getPollTimeout ()))

[<Fact>]
let ``the names are looked up in the profiles of the file only`` () =
    withFiles [ GAME, []; "a b", [] ] (fun () ->
        editSettings (fun root ->
            for name in [ " "; "default"; @"x\y" ] do root.["profiles"].[name] <- Text.Json.Nodes.JsonObject())
        loadProfile GAME
        let found = Ctx.findProperties
        Assert.Equal(Some GAME, found "Game")
        Assert.Equal(Some GAME, found "gAME")
        Assert.Equal(Some "a b", found "A b")
        for name in [ "Default"; "default"; "DEFAULT" ] do Assert.Equal(Some DEFAULT, found name)
        for name in [ "Missing"; ""; " "; "  "; "\t"; "Gam"; "Game "; @"x\y"; @"x\..\Game" ] do
            Assert.Equal(None, found name))

[<Fact>]
let ``the changes that cannot be stored are kept by a switch, with no question, and stored later`` () =
    withFiles [ GAME, [ "uiLanguage=en"; "pollTimeout=400" ]
                "Test", [ "uiLanguage=en"; "pollTimeout=250" ] ] (fun () ->
        setSettingsReadOnly true
        Ctx.ForTests.setNumber DataID.pollTimeout 300
        Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
        Ctx.switchPropertiesTo "Test"
        Assert.Equal("Test", selected ())
        Assert.Equal(250, Ctx.getPollTimeout ())
        Assert.Empty(Ctx.getExcludedPrograms ())
        Assert.Empty(takeDialogsShown ())
        Assert.True((Ctx.ForTests.storeStatus ()).IsSome)
        Assert.Contains("pollTimeout=400", storedSettings GAME)
        Ctx.switchPropertiesTo GAME
        Assert.Equal(300, Ctx.getPollTimeout ())
        Assert.Equal<string[]>([| EXCLUDED_PROGRAM |], Ctx.getExcludedPrograms ())
        Ctx.switchPropertiesTo "Test"
        setSettingsReadOnly false
        // With any change
        Ctx.ForTests.setNumber DataID.pollTimeout 260
        Ctx.storeProperties ()
        Assert.Equal(None, Ctx.ForTests.storeStatus ())
        Assert.Contains("pollTimeout=300", storedSettings GAME)
        Assert.Equal<string[]>([| EXCLUDED_PROGRAM |], storedList GAME Settings.EXCLUSIONS)
        Assert.Contains("pollTimeout=260", storedSettings "Test"))

[<Fact>]
let ``no switch while something is being done in the settings dialog, or UAC is answered`` () =
    withFiles [ DEFAULT, [ "uiLanguage=en" ]; GAME, [ "uiLanguage=en" ] ] (fun () ->
        let refused () =
            Assert.True(Ctx.isSwitchBlocked ())
            Ctx.switchPropertiesTo GAME
            Assert.Equal(DEFAULT, selected ())
        Ctx.ForTests.setRestarting true
        try refused () finally Ctx.ForTests.setRestarting false
        Assert.False(Ctx.isSwitchBlocked ())

        withDialog (fun d ->
            // Only open
            Assert.False(Ctx.isSwitchBlocked ())

            // Disabled by Windows, as while a dialog is open over it
            EnableWindow(d.Form.Handle, false) |> ignore
            try refused () finally EnableWindow(d.Form.Handle, true) |> ignore
            Assert.False(Ctx.isSwitchBlocked ())

            d.SelectPage "Scroll"
            pump ()
            let slider = all d.Form |> Seq.pick (function :? SliderBox.SliderBox as s when s.Visible -> Some s | _ -> None)
            send slider WM_LBUTTONDOWN (at (slider.Width / 2) (slider.Height / 2))
            Assert.True(slider.Dragging)
            refused ()
            send slider WM_LBUTTONUP (at (slider.Width / 2) (slider.Height / 2))
            Assert.False(Ctx.isSwitchBlocked ())

            let number = numbers d |> List.find (fun n -> n.Visible)
            let buttons = number.Controls |> Seq.cast<Control> |> Seq.find (fun c -> not (c :? TextBox))
            send buttons WM_LBUTTONDOWN (at (buttons.Width / 4) (buttons.Height / 4))
            refused ()
            send buttons WM_LBUTTONUP (at (buttons.Width / 4) (buttons.Height / 4))
            Assert.False(Ctx.isSwitchBlocked ())

            Ctx.switchPropertiesTo GAME
            Assert.Equal(GAME, selected ())))

[<Fact>]
let ``a number being typed or not stored yet goes to the properties before the switch`` () =
    withFiles [ GAME, [ "uiLanguage=en"; "pollTimeout=400" ]
                "Test", [ "uiLanguage=en"; "pollTimeout=250" ] ] (fun () ->
        withDialog (fun d ->
            let box = timeoutBox d
            typeIn box "123"
            Ctx.switchPropertiesTo "Test"
            Assert.Contains("pollTimeout=123", storedSettings GAME)
            pumpFor 500
            Assert.Equal(250M, box.Value)
            Assert.Equal(250, Ctx.getPollTimeout ())
            Assert.Equal<string list>([ "uiLanguage=en"; "pollTimeout=250" ], storedSettings "Test")

            // Changed, its store waiting, to Default not in the file: it is not made
            box.Value <- 260M
            Assert.Contains("pollTimeout=250", storedSettings "Test")
            Ctx.switchPropertiesTo DEFAULT
            Assert.Contains("pollTimeout=260", storedSettings "Test")
            pumpFor 500
            Assert.Equal(DEFAULT, selected ())
            Assert.Equal<string list>([ GAME; "Test" ], storedProfiles ())))

[<Fact>]
let ``a number being typed is dropped by a reload at once, not stored by what comes before the refresh`` () =
    withFiles [ GAME, [ "uiLanguage=en"; "pollTimeout=400" ]
                "Test", [ "uiLanguage=en"; "pollTimeout=250" ] ] (fun () ->
        withDialog (fun d ->
            let box = timeoutBox d
            // The file edited, read again (--sendReloadProp) with a number typed in the dialog
            let reload () =
                typeIn box "123"
                writeProfile GAME [ "uiLanguage=en"; "pollTimeout=350" ]
                Ctx.reloadProperties ()
            let kept () = Assert.Equal<string list>([ "uiLanguage=en"; "pollTimeout=350" ], storedSettings GAME)

            // --sendLoadProp taken with it: run before the dialog is refreshed (its messages not
            // handled in between)
            reload ()
            Ctx.switchPropertiesTo "Test"
            kept ()
            pumpFor 500
            kept ()
            Assert.Equal("Test", selected ())
            Assert.Equal(250M, box.Value)
            Assert.Contains("pollTimeout=250", storedSettings "Test")

            // The dialog closed
            Ctx.switchPropertiesTo GAME
            pump ()
            reload ()
            d.Form.Close()
            kept ()
            pumpFor 500
            kept ()
            Assert.Equal(350, Ctx.getPollTimeout ())
            Assert.Equal(350M, box.Value)

            // Nothing is dropped if the file cannot be read: in use, not stored
            d.Show()
            pump ()
            typeIn box "123"
            do
                use _f = lockSettings ()
                Ctx.reloadProperties ()
            Ctx.switchPropertiesTo "Test"
            kept ()
            Ctx.switchPropertiesTo GAME
            Assert.Equal(123, Ctx.getPollTimeout ())))

[<Fact>]
let ``a change waiting to be stored is dropped by a reload`` () =
    withFiles [ GAME, [ "uiLanguage=en" ] ] (fun () ->
        Ctx.switchPropertiesTo DEFAULT
        let before = Ctx.getPollTimeout ()
        withDialog (fun d ->
            // The stores counted: one with nothing changed writes nothing, the file would not tell it
            let stores = ref 0
            d.Changed <- (fun () ->
                stores.Value <- stores.Value + 1
                Ctx.storeProperties ())
            let box = timeoutBox d
            box.Value <- 321M
            Ctx.reloadProperties ()
            pumpFor 500
            Assert.Equal(0, stores.Value)
            Assert.Equal(before, Ctx.getPollTimeout ())
            Assert.Equal(decimal before, box.Value)

            // With --sendLoadProp right after it
            box.Value <- 322M
            Ctx.reloadProperties ()
            Ctx.switchPropertiesTo GAME
            pumpFor 500
            Assert.Equal(0, stores.Value)
            Assert.Equal<string list>([ GAME ], storedProfiles ())
            Assert.DoesNotContain("pollTimeout=322", storedSettings GAME)
            Ctx.switchPropertiesTo DEFAULT
            pump ()

            // The language: stored once the texts are changed
            let languages = all d.Form |> Seq.pick (function :? ComboBox as c when c.Items.Contains "English" -> Some c | _ -> None)
            languages.SelectedIndex <- 1 - languages.SelectedIndex
            Ctx.reloadProperties ()
            pumpFor 500
            Assert.Equal(0, stores.Value)

            // Changed after the reload: stored
            box.Value <- 323M
            pumpFor 500
            Assert.Equal(1, stores.Value)
            Assert.Contains("pollTimeout=323", storedSettings DEFAULT)

            // Also before the dialog is refreshed
            Ctx.reloadProperties ()
            box.Value <- 324M
            pumpFor 500
            Assert.Equal(2, stores.Value)
            Assert.Equal(324M, box.Value)
            Assert.Contains("pollTimeout=324", storedSettings DEFAULT)))

[<Fact>]
let ``Default is not written by leaving it unchanged, then only with what has changed`` () =
    withFiles [ GAME, [ "uiLanguage=en" ] ] (fun () ->
        let before = File.ReadAllText(settingsPath ())
        Ctx.switchPropertiesTo DEFAULT
        Ctx.switchPropertiesTo GAME
        Assert.Equal(GAME, selected ())
        Assert.Equal(before, File.ReadAllText(settingsPath ()))

        Ctx.switchPropertiesTo DEFAULT
        Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
        Ctx.switchPropertiesTo GAME
        Assert.Equal<string[]>([| EXCLUDED_PROGRAM |], storedList DEFAULT Settings.EXCLUSIONS)
        Assert.Empty(storedSettings DEFAULT)

        Ctx.switchPropertiesTo DEFAULT
        Assert.Equal<string[]>([| EXCLUDED_PROGRAM |], Ctx.getExcludedPrograms ())
        Ctx.ForTests.setNumber DataID.pollTimeout 321
        Ctx.switchPropertiesTo GAME
        Assert.Equal<string list>([ "pollTimeout=321" ], storedSettings DEFAULT))

[<Fact>]
let ``no reload while something is being done in a dialog, the change waiting kept, nor from its button`` () =
    withFiles [ GAME, [ "uiLanguage=en"; "pollTimeout=400" ] ] (fun () ->
        DeviceForm.showHiddenForTests <- true
        try
            withDialog (fun d ->
                Ctx.showDeviceDialog ()
                pump ()
                let devices = Ctx.ForTests.deviceDialog ()
                let reloadButton = all d.Form |> Seq.find (fun c -> (c :? Windows.Forms.Button) && c.Text = "Reload") :?> Windows.Forms.Button
                let send () = W10Message.ForTests.receive W10Message.W10_MESSAGE_RELOAD_PROP
                // Refused, and not run if it was taken before
                let refused (busy: Form) =
                    EnableWindow(busy.Handle, false) |> ignore
                    try
                        Assert.True(Ctx.isReloadBlocked ())
                        Assert.Equal(0n, send ())
                        Ctx.reloadProperties ()
                        Assert.Equal(400, Ctx.getPollTimeout ())
                    finally
                        EnableWindow(busy.Handle, true) |> ignore
                try
                    writeProfile GAME [ "uiLanguage=en"; "pollTimeout=350" ]
                    refused d.Form
                    refused devices.Form
                    // Only that of the settings dialog keeps the profile from being switched
                    EnableWindow(devices.Form.Handle, false) |> ignore
                    Assert.False(Ctx.isSwitchBlocked ())

                    // The button, with a number just changed: stored as if it had not been pressed
                    let before = popupsShown
                    (timeoutBox d).Value <- 321M
                    reloadButton.PerformClick()
                    Assert.Equal(before + 1, popupsShown)
                    Assert.Equal(321, Ctx.getPollTimeout ())
                    pumpFor 500
                    Assert.Contains("pollTimeout=321", storedSettings GAME)

                    // Refused after one that failed: still not stored
                    EnableWindow(devices.Form.Handle, true) |> ignore
                    do
                        use _f = lockSettings ()
                        Ctx.reloadProperties ()
                    EnableWindow(devices.Form.Handle, false) |> ignore
                    reloadButton.PerformClick()
                    Ctx.ForTests.setNumber DataID.pollTimeout 322
                    Ctx.storeProperties ()
                    Assert.Contains("pollTimeout=321", storedSettings GAME)
                    EnableWindow(devices.Form.Handle, true) |> ignore

                    // UAC answered: nothing to be shown either
                    Ctx.ForTests.setRestarting true
                    Assert.False(Ctx.ForTests.canReloadFromDialog ())
                    Ctx.ForTests.setRestarting false
                    Assert.False(Ctx.isReloadBlocked ())
                    // Its own button holds the mouse while it is clicked
                    reloadButton.Capture <- true
                    Assert.True(Ctx.isReloadBlocked ())
                    Assert.True(Ctx.ForTests.canReloadFromDialog ())
                    reloadButton.Capture <- false
                    writeProfile GAME [ "uiLanguage=en"; "pollTimeout=360" ]
                    Assert.Equal(1n, send ())
                    pump ()
                    Assert.Equal(360, Ctx.getPollTimeout ())
                    writeProfile GAME [ "uiLanguage=en"; "pollTimeout=370" ]
                    reloadButton.PerformClick()
                    Assert.Equal(370, Ctx.getPollTimeout ())
                finally
                    (devices :> IDisposable).Dispose()
                    Ctx.ForTests.forgetDialogs ())
        finally
            DeviceForm.showHiddenForTests <- false)

[<Fact>]
let ``no switch until the error of the settings not read at startup is closed, nor after`` () =
    withFiles [ GAME, [ "uiLanguage=en" ]; "Test", [ "uiLanguage=en" ] ] (fun () ->
        Settings.ForTests.reset ()
        do
            use _f = lockSettings ()
            loadProfile GAME
        let mutable blocked = false
        whileErrorShown <- (fun () ->
            blocked <- Ctx.isSwitchBlocked ()
            Ctx.switchPropertiesTo "Test")
        Ctx.showStartupLoadError ()
        Assert.True(blocked)
        Assert.Equal(GAME, selected ())
        Assert.Contains(settingsPath (), Assert.Single(takeErrorsShown ()))
        Assert.False(Ctx.isSwitchBlocked ())
        // The others are not known until it is read
        for name in [ "Test"; DEFAULT ] do
            Ctx.switchPropertiesTo name
            Assert.Equal(GAME, selected ())
        Ctx.reloadProperties ()
        Ctx.switchPropertiesTo "Test"
        Assert.Equal("Test", selected ()))

[<Fact>]
let ``Add and Delete are grayed while the settings file cannot be read`` () =
    withFiles [ GAME, [ "uiLanguage=en" ]; DEFAULT, [ "uiLanguage=en" ] ] (fun () ->
        withDialog (fun d ->
            let enabled () =
                pump ()
                [ for text in [ "Add"; "Delete"; "Reload" ] ->
                    (all d.Form |> Seq.pick (fun c -> if (c :? Windows.Forms.Button) && c.Text = text then Some c else None)).Enabled ]
            Assert.Equal<bool list>([ true; true; true ], enabled ())
            do
                use _f = lockSettings ()
                Ctx.reloadProperties ()
            Assert.Equal<bool list>([ false; false; true ], enabled ())
            Ctx.reloadProperties ()
            Assert.Equal<bool list>([ true; true; true ], enabled ())
            Ctx.switchPropertiesTo DEFAULT
            Assert.Equal<bool list>([ true; false; true ], enabled ())))

// What --sendLoadProp has W10Wheel do later (W10Message), None if it is refused
let private take (name: string) = W10Message.ForTests.withLoadPropData name W10Message.ForTests.takeLoadProp

[<Fact>]
let ``the commands taken are run in their order, the last one stays`` () =
    withFiles [ DEFAULT, [ "uiLanguage=en" ]; GAME, [ "uiLanguage=en" ]
                "Test", [ "uiLanguage=en" ] ] (fun () ->
        for names, expected in [ [ "test"; "gAME" ], GAME
                                 // Selected now, not when it is run
                                 [ "Test"; GAME ], GAME; [ GAME ], GAME
                                 [ GAME; "default" ], DEFAULT ] do
            let runs = names |> List.map (fun name -> (take name).Value)
            for run in runs do run ()
            Assert.Equal(expected, selected ())
        for name in [ "Missing"; @"..\Game" ] do Assert.True((take name).IsNone)
        // The answers of the window
        let receive name = W10Message.ForTests.withLoadPropData name W10Message.ForTests.receiveCopyData
        Assert.Equal(IntPtr.Zero, receive "Missing")
        Assert.Equal(nativeint 1, receive "game")
        Assert.Equal(GAME, selected ()))

[<Fact>]
let ``a command is refused, or does nothing once taken, while the properties cannot be switched`` () =
    withFiles [ DEFAULT, [ "uiLanguage=en" ]; GAME, [ "uiLanguage=en" ] ] (fun () ->
        let run = (take GAME).Value
        Ctx.ForTests.setRestarting true
        try
            Assert.True((take GAME).IsNone)
            // The selected ones too
            Assert.True((take DEFAULT).IsNone)
            run ()
            Assert.Equal(DEFAULT, selected ())
        finally
            Ctx.ForTests.setRestarting false
        // Not kept
        Assert.Equal(DEFAULT, selected ())
        (take GAME).Value ()
        Assert.Equal(GAME, selected ()))

// The tray menu as it is when it opens, without showing it
let private withTrayMenu (test: ContextMenuStrip -> (unit -> unit) -> unit) =
    runOnSta (fun () ->
        use menu = Ctx.ForTests.newTrayMenu ()
        let opens () =
            typeof<ToolStripDropDown>.GetMethod("OnOpening", Reflection.BindingFlags.Instance ||| Reflection.BindingFlags.NonPublic)
                .Invoke(menu, [| ComponentModel.CancelEventArgs() |]) |> ignore
        try test menu opens finally Ctx.ForTests.removeTrayMenu ())

let private itemsOf (items: ToolStripItemCollection) =
    items |> Seq.cast<ToolStripItem> |> Seq.choose (function :? ToolStripMenuItem as i -> Some i | _ -> None) |> List.ofSeq
let private submenuOf (menu: ContextMenuStrip) = (itemsOf menu.Items).[2]
let private shownIn (menu: ContextMenuStrip) =
    itemsOf (submenuOf menu).DropDownItems |> List.map (fun i -> i.Text, i.Checked)

[<Fact>]
let ``the submenu of the properties lists them, those selected checked`` () =
    withFiles [ DEFAULT, [ "uiLanguage=en" ] ] (fun () ->
        withTrayMenu (fun menu opens ->
            let sub = submenuOf menu
            opens ()
            // Only Default: not shown
            Assert.False(sub.Available)

            for name in [ "Test"; "a & b"; "Pause"; GAME ] do writeProfile name [ "uiLanguage=en" ]
            Ctx.reloadProperties ()
            opens ()
            Assert.True(sub.Available)
            Assert.True(sub.Enabled)
            Assert.Equal<string list>([ "Settings..."; "Device Settings..."; "Properties"; "Pause"; "About"; "Exit" ],
                                      itemsOf menu.Items |> List.map (fun i -> i.Text))
            Assert.Equal<(string * bool) list>(
                [ "Default", true; "a && b", false; GAME, false; "Pause", false; "Test", false ], shownIn menu)

            let old = itemsOf sub.DropDownItems
            let mutable disposed = 0
            for i in old do i.Disposed.Add(fun _ -> disposed <- disposed + 1)
            old.[1].PerformClick()
            Assert.Equal("a & b", selected ())
            opens ()
            Assert.Equal(old.Length, disposed)
            Assert.Equal<(string * bool) list>(
                [ "Default", false; "a && b", true; GAME, false; "Pause", false; "Test", false ], shownIn menu)

            // The language changed: only Default is translated, once it opens again
            Ctx.ForTests.setUILanguage DataID.Japanese
            Assert.Equal("設定ファイル", sub.Text)
            Assert.Equal("Pause", (itemsOf sub.DropDownItems).[3].Text)
            opens ()
            Assert.Equal<string list>([ "デフォルト"; "a && b"; GAME; "Pause"; "Test" ], shownIn menu |> List.map fst)
            Ctx.ForTests.setUILanguage DataID.English

            // Not read at startup: only the one selected
            Settings.ForTests.reset ()
            do
                use _f = lockSettings ()
                loadProfile "a & b"
            Ctx.ForTests.setUILanguage DataID.English
            opens ()
            Assert.Equal<(string * bool) list>([ "a && b", true ], shownIn menu)))

[<Fact>]
let ``the items that would act during a switch are grayed`` () =
    withFiles [ GAME, [ "uiLanguage=en" ]; "Test", [ "uiLanguage=en" ] ] (fun () ->
        withTrayMenu (fun menu opens ->
            let enabled () =
                opens ()
                itemsOf menu.Items |> List.map (fun i -> i.Enabled)
            let all = [ true; true; true; true; true; true ]
            Assert.Equal<bool list>(all, enabled ())

            // The settings dialog, not opened by the switch: only the submenu
            Ctx.ForTests.setRestarting true
            try
                Assert.Equal<bool list>([ true; true; false; true; true; true ], enabled ())
            finally
                Ctx.ForTests.setRestarting false

            // An item clicked once the switch is refused (e.g. the menu left open meanwhile)
            opens ()
            let test = (itemsOf (submenuOf menu).DropDownItems).[2]
            Ctx.ForTests.setRestarting true
            try test.PerformClick() finally Ctx.ForTests.setRestarting false
            Assert.Equal(GAME, selected ())

            // During the error of a load
            let mutable during = []
            whileErrorShown <- (fun () -> during <- enabled ())
            writeProfile "Test" KEYBOARD_ON
            Ctx.reloadProperties ()
            keyboardHookFails <- true
            Ctx.switchPropertiesTo "Test"
            Assert.Equal<bool list>([ false; true; false; true; false; true ], during)
            Assert.Equal<bool list>(all, enabled ())))
