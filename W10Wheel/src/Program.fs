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
    if not (tryLock (if waitForLock then 300 else 0)) then
        messageDoubleLaunch()
        Environment.Exit(1)
    elif waitForLock then
        // Read again: the old instance may have stored a change after they were read (e.g. a number
        // of the settings dialog, stored 300 ms after it)
        Ctx.loadPropertiesFileOnly ()

// Whether to restart as administrator (see MessageForm.askRestartAsAdmin: a dialog of its own, dark
// as the settings dialog)
let private askRestartAsAdmin (): bool =
    let restart, dontAsk = MessageForm.askRestartAsAdmin convLangP Dialog.shellOpen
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

    // Release any remapped buttons still held before stopping input sending and unhooking
    Windows.releaseRemappedDowns()

    // No more downs are resent: the hooks are removed next (see Windows.beginClose)
    Windows.beginClose()
    WinHook.unhook()

    // Cancel an LR trigger wait: after its timeout it would resend a down whose up does not
    // come any more (the hook is removed)
    EventWaiter.cancel () |> ignore

    // Exiting while scrolling (e.g. --sendExit): restore the cursor and unregister RawInput.
    // This also waits for a scroll start in progress and refuses later ones.
    Ctx.closeScrollMode()

    // Wait for the sender to handle what is queued (also a resent click being sent, or an up it
    // has taken already: their ups are sent), send the ups still queued and stop sending
    Windows.closeInput()

    // The settings are not stored: the settings dialog stores each change at once (a number 300 ms
    // after its last change), and one that could not be stored then would mostly fail again
    PreventMultiInstance.unlock()

let mutable private exited = false

// Called when the message loop ends and when the session ends (SessionEvents, WM_ENDSESSION), both
// on the thread of the message loop: done once. The end of the session is not handled in the middle
// of the exit (nothing in it handles messages, see Windows.closeInput), so it finds the exit done,
// and the process does not end while the properties are stored.
let private procExit () =
    if not exited then
        exited <- true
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
    // Default is always valid (its file is not written until a setting is changed). Other properties are selected by the name of their file (the case may differ).
    let found = if name = Properties.DEFAULT_DEF then Some name else Properties.findName name
    match found with
    | Some n -> Ctx.setSelectedProperties n
    | None ->
        Ctx.loadPropertiesFileOnly ()
        Dialog.errorMessage (sprintf "%s: %s" (convLangP "Properties does not exist") name) (convLangP "Error")

let private unknownCommand name =
    Ctx.loadPropertiesFileOnly ()
    Dialog.errorMessage (sprintf "%s: %s" (convLangP "Unknown Command") name) (convLangP "Command Error")
    Environment.Exit(1)

let private procArgv (argv: string[]) =
    Debug.WriteLine("procArgv")

    // Some(false) if the command could not be sent (SendInput failed)
    let sent =
        match argv |> Array.toList with
        | "--sendExit" :: _ -> Some(W10Message.sendExit ())
        | "--sendPassMode" :: rest -> Some(W10Message.sendPassMode (getBool(rest)))
        | "--sendReloadProp" :: _ -> Some(W10Message.sendReloadProp ())
        | "--sendInitState" :: _ -> Some(W10Message.sendInitState ())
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

    sent |> Option.iter (fun ok ->
        if ok then
            Thread.Sleep(1000)
            Environment.Exit(0)
        else
            Environment.Exit(1))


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

    Ctx.loadProperties false
    Remap.load ()
    Ctx.setSystemTray ()
    match WinHook.setMouseHook () with
    | Some(err) ->
        Ctx.hideSystemTray ()
        Dialog.errorMessage (sprintf "%s: %s" (convLang "Failed mouse hook install") err) (convLang "Error")
        Environment.Exit(1)
    | None -> ()
    // The hooks are installed again after a resume or an unlock (see Ctx.reinstallHooks). The exit
    // is done at the end of the session (WM_ENDSESSION: not at the query, the shutdown can still be
    // canceled there, and W10Wheel kept running).
    SessionEvents.start procExit

    // Shown when the message loop runs (after the hooks and the tray icon)
    if openSettings then Ctx.showSettingsDialog ()
    if openRemapSettings then Ctx.showRemapDialog ()

    Application.Run()
    Debug.WriteLine("Exit message loop")
    // The exit before the window of SessionEvents is destroyed: the end of the session that comes
    // meanwhile waits for it (nothing in it handles messages, see Windows.closeInput), and Windows
    // waits for the window's answer, so the process is not ended before the properties are stored.
    // Destroyed first, the window would not be there to answer (the message would fail at once).
    procExit()
    SessionEvents.stop ()
    0
