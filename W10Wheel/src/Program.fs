(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.Diagnostics
open System.Threading
open System.Windows.Forms

let private convLang msg =
    Ctx.convLang msg

// Before loadProperties()
let private convLangP msg =
    Ctx.convLangWithProp msg

let private messageDoubleLaunch () =
    MessageBox.Show(convLangP "W10Wheel is already running. This instance will exit.", convLangP "Error", MessageBoxButtons.OK, MessageBoxIcon.Error) |> ignore

// Started by a restart as administrator (Ctx.RESTART_ADMIN_ARG): the old instance is exiting
let mutable private waitForLock = false
// Restarted from the settings dialog (Ctx.OPEN_SETTINGS_ARG): it is opened again once running
let mutable private openSettings = false
// Restarted from the remap settings dialog (Ctx.OPEN_REMAP_ARG): it is opened again once running
let mutable private openRemapSettings = false

// The lock of the old instance is waited for after a restart (30 s at most): it is released when
// the old one has exited (it stored the properties before starting this one, Ctx.restartAsAdminWith)
let private checkDoubleLaunch () =
    let rec tryLock (left: int) =
        PreventMultiInstance.tryLock() || (left > 0 && (Thread.Sleep(100); tryLock (left - 1)))
    let locked =
        try
            tryLock (if waitForLock then 300 else 0)
        with e ->
            Dialog.errorMessage (convLangP "The lock file could not be opened" + "\n\n" + e.Message) (convLangP "Error")
            Environment.Exit(1)
            false
    if not locked then
        messageDoubleLaunch()
        Environment.Exit(1)
    elif waitForLock then
        // Read again: the old instance may have stored a change after they were read (e.g. a number
        // of the settings dialog, stored 300 ms after it)
        Ctx.loadPropertiesFileOnly ()

// Whether to restart as administrator (see MessageForm.askRestartAsAdmin: a dialog of its own, dark
// as the settings dialog)
let private askRestartAsAdmin (): bool =
    let restart, dontAsk = MessageForm.askRestartAsAdmin convLangP Ctx.openReadmeWithProp
    if dontAsk then Ctx.storeNoAdminCheck ()
    restart

// Starts this program as administrator (UAC) with the selected properties (procArgv has checked
// the argument: Default if it does not exist, and the commands have exited). Before the hooks and
// the tray icon: this instance exits at once if it has been started, and the new one waits for its
// lock (see checkDoubleLaunch). Nothing to undo if not.
let private restartAsAdmin (): bool =
    match Ctx.startAsAdmin None with
    | Ctx.AdminStarted -> true
    | Ctx.AdminCanceled -> false
    | Ctx.AdminFailed e ->
        Dialog.errorMessageE e
        false

let private checkAdmin () =
    if not (Ctx.isAdmin ()) && Ctx.isAdminCheckWithProp () && askRestartAsAdmin () && restartAsAdmin () then
        Environment.Exit(0)

let private closeAll () =
    Debug.WriteLine("procExit")

    // On the input thread, which has the state of the triggers and the hooks
    InputThread.invoke (fun () ->
        // Release any remapped buttons still held before stopping input sending and unhooking
        Windows.releaseRemappedDowns()

        // No more downs are resent: the hooks are removed next (see Windows.beginClose)
        Windows.beginClose()
        WinHook.unhook()

        // Cancel a double trigger's wait: after its timeout it would resend a down whose up does
        // not come any more (the hook is removed)
        EventWaiter.cancel () |> ignore

        // Exiting while scrolling (e.g. --sendExit): restore the cursor and unregister RawInput.
        // This also refuses later scroll starts.
        Ctx.closeScrollMode()

        // Wait for the sender to handle what is queued (also a resent click being sent, or an up
        // it has taken already: their ups are sent), send the ups still queued and stop sending
        Windows.closeInput())

    // Its windows (RawInput, the timer of the wait) go with it
    InputThread.stop ()

    // The settings are not stored: the settings dialog stores each change at once (a number 300 ms
    // after its last change), and one that could not be stored then would mostly fail again
    PreventMultiInstance.unlock()

// Called when the message loop ends (Exit, --sendExit, a restart as administrator, W10Wheel closed
// by the Restart Manager: SessionEvents). Not when the session ends: the process is ended with it,
// and nothing of the exit matters then (the buttons, the cursor and the lock end with the session,
// and the settings are stored as they change).
let private procExit () =
    closeAll ()

let private getBool (sl: string list): bool =
    try
        match sl with
        | s :: _ -> Boolean.Parse(s)
        | _ -> true
    with
        | :? FormatException as e ->
            Dialog.errorMessageE e
            Environment.Exit(1)
            false

// The errors of the arguments are shown in the language of the properties (Default: no other
// is selected then)
let private setSelectedProperties name =
    // Selected by the name of their file (the case may differ)
    match Properties.findName name with
    | Some n -> Ctx.setSelectedProperties n
    | None ->
        Ctx.loadPropertiesFileOnly ()
        Dialog.errorMessage (sprintf "%s: %s" (convLangP "Properties does not exist") name) (convLangP "Error")

let private unknownCommand name =
    Ctx.loadPropertiesFileOnly ()
    Dialog.errorMessage (sprintf "%s: %s" (convLangP "Unknown Command") name) (convLangP "Command Error")
    Environment.Exit(1)

// --sendLoadProp without a name: not taken for Default (an argument forgotten would not be noticed)
let private noPropertiesName () =
    Ctx.loadPropertiesFileOnly ()
    Dialog.errorMessage (convLangP "Specify the name of the properties") (convLangP "Command Error")
    Environment.Exit(1)

let private procArgv (argv: string[]) =
    Debug.WriteLine("procArgv")

    // Some(false) if no W10Wheel running has taken the command (none running: nothing is shown,
    // the exit code tells it). Sent as a window message (see W10Message), answered once taken.
    let sent =
        match argv |> Array.toList with
        | "--sendExit" :: _ -> Some(W10Message.sendExit ())
        // In any case, as true and false are read
        | "--sendPause" :: arg :: _ when arg.Equals("toggle", StringComparison.OrdinalIgnoreCase) ->
            Some(W10Message.sendPauseToggle ())
        | "--sendPause" :: rest -> Some(W10Message.sendPause (getBool(rest)))
        | "--sendReloadProp" :: _ -> Some(W10Message.sendReloadProp ())
        | "--sendInitState" :: _ -> Some(W10Message.sendInitState ())
        | "--sendLoadProp" :: name :: _ when not (String.IsNullOrWhiteSpace(name)) -> Some(W10Message.sendLoadProp name)
        | "--sendLoadProp" :: _ -> noPropertiesName (); None
        // Not a command for the users: the old instance is exiting (see checkDoubleLaunch)
        | Ctx.RESTART_ADMIN_ARG :: rest ->
            waitForLock <- true
            let rest =
                match rest with
                | Ctx.OPEN_SETTINGS_ARG :: r ->
                    openSettings <- true
                    r
                | Ctx.OPEN_REMAP_ARG :: r ->
                    openRemapSettings <- true
                    r
                | r -> r
            rest |> List.tryHead |> Option.iter setSelectedProperties
            None
        | name :: _ when name.StartsWith("--") -> unknownCommand name; None
        | name :: _ -> setSelectedProperties name; None
        | _ -> None

    sent |> Option.iter (fun ok -> Environment.Exit(if ok then 0 else 1))


// (Internal: the tests set them as the program does.)
let internal initSetFunctions () =
    Dispatcher.setMouseDispatcher ()
    Dispatcher.setKeyboardDispatcher ()
    EventHandler.setChangeTrigger ()
    Windows.setSendWheelRaw ()
    Windows.setInitScroll ()
    EventWaiter.setOfferEW ()
    Windows.setForgetPresses ()
    Windows.setResetRemapState ()
    EventHandler.setInitStateMEH ()
    KEventHandler.setInitStateKEH ()
    KEventHandler.setChangeTrigger ()

[<STAThread>]
[<EntryPoint>]
let main argv =
    // Before any window or message box (procArgv can show one): without it, they are drawn in the
    // classic style
    Application.EnableVisualStyles()
    // The texts of the controls drawn with GDI (TextRenderer), not GDI+ (true is still the default):
    // better on high DPI and with Japanese fonts, and measured as SettingsForm measures them
    Application.SetCompatibleTextRenderingDefault(false)
    // The controls drawn as in .NET 11 (rounded, larger check boxes), not Classic (the default).
    // Net11, not Latest: the look does not change with a newer .NET. SettingsForm adjusts the
    // widths for it (isModernStyles).
    Application.SetDefaultVisualStylesMode(VisualStylesMode.Net11)
    // Dark or light as the apps mode of Windows (the settings dialog, the tray menu, the input
    // box). SystemColors then return the colors of the mode, which SettingsForm uses. The message
    // boxes (MessageBox, drawn by Windows) stay light. The mode at startup is kept until exit:
    // WinForms does not follow a change of the mode while running (SystemColors keep the colors of
    // the startup mode), but with SystemColorMode.System, IsDarkModeEnabled reads the mode of
    // Windows each time, so the controls drawn after a change (buttons, check boxes, some number
    // boxes) took the new mode on the background of the old one. Restarting applies a new mode.
    // (Application.SystemColorMode is Classic before Windows 11 and with a high contrast theme, as
    // SystemColorMode.System was.)
    Application.SetColorMode(
        if Application.SystemColorMode = SystemColorMode.Dark then SystemColorMode.Dark else SystemColorMode.Classic)
    // Also before any window: the windows of the modules (Ctx.notifyIcon, RawInput.messageWindow)
    // are created when the modules are first used, after this. Without it (no manifest either),
    // the menu and the dialogs are stretched and blurred on a scaled display. Scrolling does not
    // depend on it: the hook coordinates are physical and RawInput moves are relative.
    Application.SetHighDpiMode(HighDpiMode.PerMonitorV2) |> ignore
    procArgv argv

    Ctx.loadPropertiesFileOnly ()
    checkDoubleLaunch ()
    checkAdmin ()

    initSetFunctions ()

    // The input thread first: the hooks are installed on it (the load installs the keyboard hook),
    // with the window of RawInput (InputThread)
    InputThread.start (fun () -> RawInput.createWindow ())

    Ctx.loadProperties ()
    Remap.load ()
    Ctx.setSystemTray ()
    match InputThread.invoke WinHook.setMouseHook with
    | Some(err) ->
        // The keyboard hook (the load installed it) is removed before the error is shown: the trigger
        // key would be suppressed until it is closed
        InputThread.invoke WinHook.unhook
        Ctx.hideSystemTray ()
        Dialog.errorMessage (sprintf "%s: %s" (convLang "Failed mouse hook install") err) (convLang "Error")
        Environment.Exit(1)
    | None -> ()
    // The hooks are installed again after a resume or an unlock (see Ctx.reinstallHooks)
    SessionEvents.start ()

    // Not if Exit was asked already (e.g. by the Restart Manager, handled while starting): it ended
    // no loop, this one would run on. Nor the dialogs: they would only be shown for the exit.
    if not (Ctx.isExitRequested ()) then
        // The commands (--sendExit...) taken once all is ready: they run from the message loop
        W10Message.createWindow () |> Option.iter (fun err -> Debug.WriteLine("W10Message.createWindow: " + err))

        // Shown when the message loop runs (after the hooks and the tray icon)
        Ctx.showStartupLoadError ()
        if openSettings then Ctx.showSettingsDialog ()
        if openRemapSettings then Ctx.showRemapDialog ()

        // Again: maybe asked while they were made
        if not (Ctx.isExitRequested ()) then
            Application.Run()
    Debug.WriteLine("Exit message loop")
    // First: no command is taken while exiting (one taken now would not run: the loop has ended)
    W10Message.destroyWindow ()
    SessionEvents.stop ()
    procExit()
    0
