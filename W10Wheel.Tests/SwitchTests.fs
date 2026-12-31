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

let private fileOf (name: string) = Properties.getPath name
let private write (name: string) (lines: string list) = File.WriteAllLines(fileOf name, lines)
let private read (name: string) = File.ReadAllText(fileOf name)

let private deleteFiles () =
    for f in Directory.GetFiles(Properties.USER_DIR) do
        File.SetAttributes(f, FileAttributes.Normal)
        File.Delete(f)

// The properties files (name, lines), those of the first selected and loaded; none left after test
let private withFiles (files: (string * string list) list) (test: unit -> unit) =
    reset DataID.RightDrag DataID.None
    let language = Ctx.getUILanguage ()
    deleteFiles ()
    try
        for name, lines in files do write name lines
        Ctx.setSelectedProperties (fst files.Head)
        Ctx.loadProperties ()
        test ()
    finally
        deleteFiles ()
        write Properties.DEFAULT_DEF [ "uiLanguage=" + language ]
        Ctx.setSelectedProperties Properties.DEFAULT_DEF
        Ctx.loadProperties ()
        deleteFiles ()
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

// A file opened by another program that shares nothing: neither read nor written
let private locked (path: string) =
    new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)

let private GAME = "Game"
let private selected () = Ctx.getSelectedProperties ()

let private NOT_SAVED = "The changes could not be saved"
let private NOT_READ = "The properties file could not be read"

let private HOOK_ERROR = "Failed keyboard hook install"
let private KEYBOARD_ON = [ "uiLanguage=en"; "keyboardHook=True"; "targetVKCode=VK_PAUSE"; "pollTimeout=400" ]

[<Fact>]
let ``the error of the keyboard hook of a reload is shown once all is applied and the dialog refreshed`` () =
    withFiles [ Properties.DEFAULT_DEF, [ "uiLanguage=en"; "keyboardHook=False"; "pollTimeout=250" ] ] (fun () ->
        withDialog (fun d ->
            write Properties.DEFAULT_DEF KEYBOARD_ON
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
            Assert.Equal<string list>(KEYBOARD_ON, File.ReadAllLines(fileOf Properties.DEFAULT_DEF) |> List.ofArray)))

[<Fact>]
let ``the error of the keyboard hook of a load is shown without the settings dialog too`` () =
    withFiles [ Properties.DEFAULT_DEF, [ "uiLanguage=en" ] ] (fun () ->
        write Properties.DEFAULT_DEF KEYBOARD_ON
        keyboardHookFails <- true
        Ctx.reloadProperties ()
        Assert.StartsWith(HOOK_ERROR, Assert.Single(takeErrorsShown ()))
        Assert.Null(errorOwner)
        Assert.Equal(400, Ctx.getPollTimeout ())

        // At startup: kept until the message loop runs
        Ctx.loadProperties ()
        Assert.Empty(takeErrorsShown ())
        Ctx.showStartupLoadError ()
        Assert.StartsWith(HOOK_ERROR, Assert.Single(takeErrorsShown ()))
        // Once
        Ctx.showStartupLoadError ()
        Assert.Empty(takeErrorsShown ()))

[<Fact>]
let ``Reset to defaults removes the keyboard hook, with no error`` () =
    withFiles [ Properties.DEFAULT_DEF, KEYBOARD_ON ] (fun () ->
        Assert.True(keyboardHooked)
        keyboardHookFails <- true
        Ctx.ForTests.resetToDefaults ()
        Assert.False(keyboardHooked)
        Assert.False(Ctx.isKeyboardHook ())
        Assert.Empty(takeErrorsShown ()))

[<Fact>]
let ``no switch until the error of the keyboard hook is closed`` () =
    withFiles [ Properties.DEFAULT_DEF, [ "uiLanguage=en"; "keyboardHook=False"; "pollTimeout=250" ]
                GAME, KEYBOARD_ON; "Test", [ "uiLanguage=en" ] ] (fun () ->
        File.WriteAllLines(Properties.getExclusionsPath GAME, [| EXCLUDED_PROGRAM |])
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
        write "Test" KEYBOARD_ON
        let mutable blocked = false
        whileErrorShown <- (fun () ->
            blocked <- Ctx.isSwitchBlocked ()
            failwith "shown")
        Assert.ThrowsAny<exn>(fun () -> Ctx.reloadProperties ()) |> ignore
        Assert.True(blocked)
        Assert.False(Ctx.isSwitchBlocked ())
        blocked <- false
        Ctx.loadProperties ()
        Assert.False(Ctx.isSwitchBlocked ())
        Assert.ThrowsAny<exn>(fun () -> Ctx.showStartupLoadError ()) |> ignore
        Assert.True(blocked)
        Assert.False(Ctx.isSwitchBlocked ()))

[<Fact>]
let ``a switch loads the settings and the lists of the properties, the changes stored in those before`` () =
    withFiles [ Properties.DEFAULT_DEF, [ "uiLanguage=en"; "pollTimeout=250" ]
                GAME, [ "uiLanguage=ja"; "pollTimeout=400"; "firstTrigger=MiddleTrigger" ] ] (fun () ->
        File.WriteAllLines(Properties.getExclusionsPath GAME, [| EXCLUDED_PROGRAM |])
        File.WriteAllLines(Properties.getListPath Properties.HSCROLL_EXT GAME, [| HSCROLL_PROGRAM; EXCLUDED_PROGRAM |])
        Ctx.ForTests.setNumber DataID.pollTimeout 300
        Ctx.switchPropertiesTo GAME
        Assert.Equal(GAME, selected ())
        Assert.Equal(400, Ctx.getPollTimeout ())
        Assert.Equal(DataID.Japanese, Ctx.getUILanguage ())
        Assert.Equal<string list>([ EXCLUDED_PROGRAM ], List.ofSeq (Ctx.getExcludedPrograms ()))
        Assert.Equal<string list>([ HSCROLL_PROGRAM; EXCLUDED_PROGRAM ], List.ofSeq (Ctx.getHScrollPrograms ()))
        Assert.Contains("pollTimeout=300", read Properties.DEFAULT_DEF)
        Assert.Contains("pollTimeout=400", read GAME)
        Assert.Empty(takeDialogsShown ()))

[<Fact>]
let ``nothing changes if the properties cannot be read, Default needs no file`` () =
    withFiles [ GAME, [ "uiLanguage=en"; "pollTimeout=400" ]; "Test", [ "uiLanguage=en"; "pollTimeout=250" ] ] (fun () ->
        let unchanged () =
            Assert.Equal(GAME, selected ())
            Assert.Equal(400, Ctx.getPollTimeout ())
            Assert.Equal<string list>([ NOT_READ ], takeDialogsShown ())
            Assert.False(Ctx.isSwitchBlocked ())
        do
            use _f = locked (fileOf "Test")
            Ctx.switchPropertiesTo "Test"
        unchanged ()
        // Deleted since it was in the list
        Ctx.switchPropertiesTo "Gone"
        unchanged ()

        // A list that cannot be read: switched, with a warning
        File.WriteAllLines(Properties.getExclusionsPath "Test", [| EXCLUDED_PROGRAM |])
        do
            use _f = locked (Properties.getExclusionsPath "Test")
            Ctx.switchPropertiesTo "Test"
        Assert.Equal("Test", selected ())
        Assert.Empty(Ctx.getExcludedPrograms ())
        Assert.Equal(Some "The exclusions file could not be read: changes are not saved", Ctx.ForTests.storeStatus ())
        Assert.Empty(takeDialogsShown ())

        Ctx.switchPropertiesTo Properties.DEFAULT_DEF
        Assert.Equal(Properties.DEFAULT_DEF, selected ())
        Assert.False(File.Exists(fileOf Properties.DEFAULT_DEF)))

[<Fact>]
let ``a switch to the properties selected does not read them again`` () =
    withFiles [ GAME, [ "uiLanguage=en"; "pollTimeout=400" ] ] (fun () ->
        write GAME [ "uiLanguage=en"; "pollTimeout=250" ]
        Ctx.switchPropertiesTo GAME
        Assert.Equal(400, Ctx.getPollTimeout ()))

[<Fact>]
let ``the names are looked up in the list of the files only`` () =
    withFiles [ GAME, []; "a b", []; " ", []; "default", []; "sub", [] ] (fun () ->
        let found = Properties.findListed
        Assert.Equal(Some GAME, found "Game")
        Assert.Equal(Some GAME, found "gAME")
        Assert.Equal(Some "a b", found "A b")
        // Never the file of that name
        for name in [ "Default"; "default"; "DEFAULT" ] do Assert.Equal(Some "Default", found name)
        for name in [ "Missing"; ""; " "; "  "; "\t"; "Gam"; "Game "; ".W10Wheel.Game.properties" ] do
            Assert.Equal(None, found name)

        // The files these would be the paths of exist
        let dir = Directory.CreateDirectory(Path.Combine(Properties.USER_DIR, ".W10Wheel.x"))
        try
            for name in [ @"x\..\.W10Wheel.Game"; "x/../.W10Wheel.Game"; @"x\y" ] do
                File.WriteAllText(fileOf @"x\y", "")
                Assert.True(File.Exists(fileOf name))
                Assert.Equal(None, found name)
        finally
            dir.Delete(true)

        // The list not read: Default only
        let userDir = Properties.USER_DIR
        try
            Properties.USER_DIR <- Path.Combine(userDir, "missing")
            Assert.Equal(None, found GAME)
            Assert.Equal(Some "Default", found "default")
        finally
            Properties.USER_DIR <- userDir)

[<Fact>]
let ``the changes that cannot be stored are asked about, nothing else switches meanwhile`` () =
    withFiles [ GAME, [ "uiLanguage=en"; "pollTimeout=400" ]
                "Test", [ "uiLanguage=en"; "pollTimeout=250" ] ] (fun () ->
        File.SetAttributes(fileOf GAME, FileAttributes.ReadOnly)
        Ctx.ForTests.setNumber DataID.pollTimeout 300
        let mutable blocked = []
        let answer (ok: bool) =
            answerDialog <- (fun _ ->
                blocked <- Ctx.isSwitchBlocked () :: blocked
                Ctx.switchPropertiesTo Properties.DEFAULT_DEF
                Assert.Equal(GAME, selected ())
                ok)
        // Canceled
        answer false
        Ctx.switchPropertiesTo "Test"
        Assert.Equal(GAME, selected ())
        Assert.Equal(300, Ctx.getPollTimeout ())
        Assert.Equal<string list>([ NOT_SAVED ], takeDialogsShown ())
        Assert.False(Ctx.isSwitchBlocked ())

        // While the error of the load is shown too
        answer true
        do
            use _f = locked (fileOf "Test")
            Ctx.switchPropertiesTo "Test"
        Assert.Equal(GAME, selected ())
        Assert.Equal<string list>([ NOT_SAVED; NOT_READ ], takeDialogsShown ())
        Assert.Equal<bool list>([ true; true; true ], blocked)
        Assert.False(Ctx.isSwitchBlocked ())

        // Ended by an exception
        answerDialog <- (fun _ -> failwith "shown")
        Assert.ThrowsAny<exn>(fun () -> Ctx.switchPropertiesTo "Test") |> ignore
        Assert.False(Ctx.isSwitchBlocked ())

        answer true
        Ctx.switchPropertiesTo "Test"
        Assert.Equal("Test", selected ())
        Assert.Equal(250, Ctx.getPollTimeout ())
        Assert.Contains("pollTimeout=400", read GAME))

[<Fact>]
let ``no switch while something is being done in the settings dialog, or UAC is answered`` () =
    withFiles [ Properties.DEFAULT_DEF, [ "uiLanguage=en" ]; GAME, [ "uiLanguage=en" ] ] (fun () ->
        let refused () =
            Assert.True(Ctx.isSwitchBlocked ())
            Ctx.switchPropertiesTo GAME
            Assert.Equal(Properties.DEFAULT_DEF, selected ())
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
            Assert.Contains("pollTimeout=123", read GAME)
            pumpFor 500
            Assert.Equal(250M, box.Value)
            Assert.Equal(250, Ctx.getPollTimeout ())
            Assert.Equal<string[]>([| "uiLanguage=en"; "pollTimeout=250" |], File.ReadAllLines(fileOf "Test"))

            // Changed, its store waiting, to Default without a file: it is not made
            box.Value <- 260M
            Assert.Contains("pollTimeout=250", read "Test")
            Ctx.switchPropertiesTo Properties.DEFAULT_DEF
            Assert.Contains("pollTimeout=260", read "Test")
            pumpFor 500
            Assert.Equal(Properties.DEFAULT_DEF, selected ())
            Assert.False(File.Exists(fileOf Properties.DEFAULT_DEF))

            // A switch that fails: set and stored all the same
            Ctx.switchPropertiesTo "Test"
            pump ()
            typeIn box "270"
            do
                use _f = locked (fileOf GAME)
                Ctx.switchPropertiesTo GAME
                loseFocus d
            pumpFor 500
            Assert.Equal<string list>([ NOT_READ ], takeDialogsShown ())
            Assert.Equal("Test", selected ())
            Assert.Equal(270, Ctx.getPollTimeout ())
            Assert.Equal(270M, box.Value)
            Assert.Contains("pollTimeout=270", read "Test")))

[<Fact>]
let ``a number being typed is dropped by a reload at once, not stored by what comes before the refresh`` () =
    withFiles [ GAME, [ "uiLanguage=en"; "pollTimeout=400" ]
                "Test", [ "uiLanguage=en"; "pollTimeout=250" ] ] (fun () ->
        withDialog (fun d ->
            let box = timeoutBox d
            // The file edited, read again (--sendReloadProp) with a number typed in the dialog
            let reload () =
                typeIn box "123"
                write GAME [ "uiLanguage=en"; "pollTimeout=350" ]
                Ctx.reloadProperties ()
            let kept () = Assert.Equal<string[]>([| "uiLanguage=en"; "pollTimeout=350" |], File.ReadAllLines(fileOf GAME))

            // --sendLoadProp taken with it: run before the dialog is refreshed (its messages not
            // handled in between)
            reload ()
            Ctx.switchPropertiesTo "Test"
            kept ()
            pumpFor 500
            kept ()
            Assert.Equal("Test", selected ())
            Assert.Equal(250M, box.Value)
            Assert.Contains("pollTimeout=250", read "Test")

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

            // Nothing is dropped if the file cannot be read
            d.Show()
            pump ()
            typeIn box "123"
            do
                use _f = locked (fileOf GAME)
                Ctx.reloadProperties ()
            Ctx.switchPropertiesTo "Test"
            Assert.Contains("pollTimeout=123", read GAME)))

[<Fact>]
let ``a change waiting to be stored is dropped by a reload`` () =
    withFiles [ GAME, [ "uiLanguage=en" ] ] (fun () ->
        Ctx.switchPropertiesTo Properties.DEFAULT_DEF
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
            Assert.False(File.Exists(fileOf Properties.DEFAULT_DEF))
            Assert.DoesNotContain("322", read GAME)
            Ctx.switchPropertiesTo Properties.DEFAULT_DEF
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
            Assert.Contains("pollTimeout=323", read Properties.DEFAULT_DEF)

            // Also before the dialog is refreshed
            Ctx.reloadProperties ()
            box.Value <- 324M
            pumpFor 500
            Assert.Equal(2, stores.Value)
            Assert.Equal(324M, box.Value)
            Assert.Contains("pollTimeout=324", read Properties.DEFAULT_DEF)))

[<Fact>]
let ``Default without a file is not made by leaving it unchanged`` () =
    withFiles [ GAME, [ "uiLanguage=en" ] ] (fun () ->
        let noFile () = Assert.False(File.Exists(fileOf Properties.DEFAULT_DEF))
        Ctx.switchPropertiesTo Properties.DEFAULT_DEF
        Ctx.switchPropertiesTo GAME
        Assert.Equal(GAME, selected ())
        noFile ()

        // The lists of programs have files of their own
        Ctx.switchPropertiesTo Properties.DEFAULT_DEF
        Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
        Ctx.switchPropertiesTo GAME
        Assert.Equal<string[]>([| EXCLUDED_PROGRAM |], File.ReadAllLines(Properties.getExclusionsPath Properties.DEFAULT_DEF))
        noFile ()

        // Changed: all the settings are written
        Ctx.switchPropertiesTo Properties.DEFAULT_DEF
        Assert.Equal<string[]>([| EXCLUDED_PROGRAM |], Ctx.getExcludedPrograms ())
        Ctx.ForTests.setNumber DataID.pollTimeout 321
        Ctx.switchPropertiesTo GAME
        Assert.Contains("pollTimeout=321", read Properties.DEFAULT_DEF)
        Assert.Contains("verticalThreshold=", read Properties.DEFAULT_DEF))

[<Fact>]
let ``no switch until the error of the properties not read at startup is closed`` () =
    withFiles [ GAME, [ "uiLanguage=en" ]; "Test", [ "uiLanguage=en" ] ] (fun () ->
        do
            use _f = locked (fileOf GAME)
            Ctx.loadProperties ()
        let mutable blocked = false
        whileErrorShown <- (fun () ->
            blocked <- Ctx.isSwitchBlocked ()
            Ctx.switchPropertiesTo "Test")
        Ctx.showStartupLoadError ()
        Assert.True(blocked)
        Assert.Equal(GAME, selected ())
        Assert.Contains(GAME, Assert.Single(takeErrorsShown ()))
        Assert.False(Ctx.isSwitchBlocked ())
        Ctx.switchPropertiesTo "Test"
        Assert.Equal("Test", selected ()))

// What --sendLoadProp has W10Wheel do later (W10Message), None if it is refused
let private take (name: string) = W10Message.ForTests.withLoadPropData name W10Message.ForTests.takeLoadProp

[<Fact>]
let ``the commands taken are run in their order, the last one stays`` () =
    withFiles [ Properties.DEFAULT_DEF, [ "uiLanguage=en" ]; GAME, [ "uiLanguage=en" ]
                "Test", [ "uiLanguage=en" ] ] (fun () ->
        for names, expected in [ [ "test"; "gAME" ], GAME
                                 // Selected now, not when it is run
                                 [ "Test"; GAME ], GAME; [ GAME ], GAME
                                 [ GAME; "default" ], Properties.DEFAULT_DEF ] do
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
    withFiles [ Properties.DEFAULT_DEF, [ "uiLanguage=en" ]; GAME, [ "uiLanguage=en" ] ] (fun () ->
        let run = (take GAME).Value
        Ctx.ForTests.setRestarting true
        try
            Assert.True((take GAME).IsNone)
            // The selected ones too
            Assert.True((take Properties.DEFAULT_DEF).IsNone)
            run ()
            Assert.Equal(Properties.DEFAULT_DEF, selected ())
        finally
            Ctx.ForTests.setRestarting false
        // Not kept
        Assert.Equal(Properties.DEFAULT_DEF, selected ())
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
    withFiles [ Properties.DEFAULT_DEF, [ "uiLanguage=en" ] ] (fun () ->
        withTrayMenu (fun menu opens ->
            let sub = submenuOf menu
            opens ()
            // Only Default: not shown
            Assert.False(sub.Available)

            for name in [ "Test"; "a & b"; "Pause"; GAME ] do write name [ "uiLanguage=en" ]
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

            // The files deleted outside W10Wheel: still shown, none checked
            for name in [ "Test"; "a & b"; "Pause"; GAME ] do File.Delete(fileOf name)
            opens ()
            Assert.True(sub.Available)
            Assert.Equal<(string * bool) list>([ "Default", false ], shownIn menu)

            // The list not read: Default and those selected
            let userDir = Properties.USER_DIR
            try
                Properties.USER_DIR <- Path.Combine(userDir, "missing")
                opens ()
                Assert.Equal<(string * bool) list>([ "Default", false; "a && b", true ], shownIn menu)
                Ctx.setSelectedProperties Properties.DEFAULT_DEF
                opens ()
                Assert.False(sub.Available)
            finally
                Properties.USER_DIR <- userDir))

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

            // During the error of a switch
            let mutable during = []
            answerDialog <- (fun _ ->
                during <- enabled ()
                true)
            do
                use _f = locked (fileOf "Test")
                Ctx.switchPropertiesTo "Test"
            Assert.Equal<bool list>([ false; true; false; true; false; true ], during)
            Assert.Equal<bool list>(all, enabled ())))
