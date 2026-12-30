module Ctx

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.Diagnostics
open System.Threading
open System.Windows.Forms
open System.Reflection
open System.IO
open System.Collections.Generic

open Mouse
open Keyboard

let private ICON_RUN_NAME = "TrayIcon-Run.ico"
let private ICON_STOP_NAME = "TrayIcon-Stop.ico"

let private selectedProperties: string ref = ref Properties.DEFAULT_DEF

let setSelectedProperties name =
    Volatile.Write(selectedProperties, name)

let getSelectedProperties () =
    Volatile.Read(&selectedProperties.contents)

// The default mouse trigger: RightDrag (easy to tell, and the left button is left as it is). LR
// until 2.9.1: a trigger stored in the properties file is kept.
let private firstTrigger: Trigger ref = ref RightDragTrigger
let private pollTimeout = ref 200
let private processPriority = ref ProcessPriority.AboveNormal
let private sendMiddleClick = ref false
// The modifier keys that, pressed with a drag trigger, keep it from being one (e.g. Alt with RightDrag
// for a window tool's Alt + right drag): Shift, Ctrl, Alt, Win (EventHandler.passModifierKeys)
let private ignoreDragWithShift = ref false
let private ignoreDragWithCtrl = ref false
let private ignoreDragWithAlt = ref false
let private ignoreDragWithWin = ref false
// Whether the hooks are installed again after a resume or an unlock (SessionEvents), first in the
// chain again: ahead of the mouse software that installs its hook again then (e.g. X-Mouse Button
// Control). Off, the software installed after W10Wheel keeps the input first (e.g. PowerToys Grab and
// Move, which needs its Alt + right drag).
let private reinstallHooksAfterResume = ref true

let private keyboardHook = ref false
// Whether to ask at startup to restart as administrator (when W10Wheel does not run as one)
let private adminCheck = ref true
let private targetVKCode = ref (Keyboard.getVKCode(DataID.VK_NONCONVERT))
let private uiLanguage = ref (Locale.getLanguage())

let isKeyboardHook () =
    Volatile.Read(&keyboardHook.contents)

let getTargetVKCode () =
    Volatile.Read(&targetVKCode.contents)

let isTriggerKey (ke: KeyboardEvent) =
    ke.VKCode = getTargetVKCode()

let isNoneTriggerKey () =
    getTargetVKCode() = 0

// A key that starts scroll mode: the setting on and a key (not None, from the properties of 2.8.x
// and before: Keyboard is shown unchecked then, and checking it sets the default key)
let isKeyboardTrigger () =
    isKeyboardHook() && not (isNoneTriggerKey())

let isSendMiddleClick () =
    Volatile.Read(&sendMiddleClick.contents)

let isIgnoreDragWithShift () = Volatile.Read(&ignoreDragWithShift.contents)
let isIgnoreDragWithCtrl () = Volatile.Read(&ignoreDragWithCtrl.contents)
let isIgnoreDragWithAlt () = Volatile.Read(&ignoreDragWithAlt.contents)
let isIgnoreDragWithWin () = Volatile.Read(&ignoreDragWithWin.contents)

let isReinstallHooksAfterResume () = Volatile.Read(&reinstallHooksAfterResume.contents)

let private notifyIcon = new System.Windows.Forms.NotifyIcon()

let getUILanguage () =
    Volatile.Read(&uiLanguage.contents)

let convLang (msg: string) =
    Debug.WriteLine("convLang: " + msg)
    Locale.convLang (getUILanguage()) msg

type MenuData = { engText: string }

(*
let private tagToEngText (item: ToolStripMenuItem): string =
    match item.Tag with
    | :? MenuData as tag -> tag.engText
    | _ -> raise (ArgumentException("Tag is not MenuTag."))
*)

let private resetMenuText (): unit =
    // The menu items (not the separators), each before its submenu
    let rec loop (items: ToolStripItemCollection): unit =
        for item in Seq.cast<ToolStripItem> items do
            match item with
            | :? ToolStripMenuItem as item ->
                // Only the items with an English text (Tag) are translated
                match item.Tag with
                | :? string as engText -> item.Text <- convLang engText
                | _ -> ()

                loop item.DropDownItems
            | _ -> ()

    loop notifyIcon.ContextMenuStrip.Items

let mutable private pauseMenuItem: ToolStripMenuItem = null

// With the name of the selected properties if not Default (e.g. "W10Wheel.NET - 実行中 (Left)"), at
// most 127 characters (NotifyIcon.Text throws above)
let private getTrayText b =
    let text = sprintf "%s - %s" AppDef.PROGRAM_NAME_NET (convLang (if b then "Stopped" else "Runnable"))
    let name = getSelectedProperties()
    let text = if name = Properties.DEFAULT_DEF then text else sprintf "%s (%s)" text name
    if text.Length > 127 then text.Substring(0, 124) + "..." else text

// At the size of the icons of the tray (16 at 100% ... 48 at 300%: the icon files have each), not
// the default size (32 at 96 DPI) that Windows would scale
let private getIcon (name: string) =
    use stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
    new Drawing.Icon(stream, SystemInformation.SmallIconSize)

// Made once: a new icon for every switch of Pause would not be released
let private trayIconRun = lazy (getIcon ICON_RUN_NAME)
let private trayIconStop = lazy (getIcon ICON_STOP_NAME)

let private getTrayIcon b =
    if b then trayIconStop.Value else trayIconRun.Value

let private changeNotifyIcon b =
    notifyIcon.Text <- (getTrayText b)
    notifyIcon.Icon <- (getTrayIcon b)

// Set to Scroll.SetPause after Scroll is defined (see below)
let mutable private setScrollPause: bool -> unit = (fun _ -> ())

// Set at the end of this file: resets the event handlers' state when Pause is turned on
let mutable private onPauseOn: unit -> unit = (fun () -> ())

// Set after reinstallHooks: the hooks follow Pause, as it is now (see onPauseSet below)
let mutable private onPauseSet: bool -> unit = (fun _ -> ())

// Set after reinstallHooks: the mouse hook installed for the end of a pause, the error if it could
// not be (see resumeMouseHook below)
let mutable private resumeMouseHook: unit -> string option = (fun () -> None)

// Incremented whenever Pause is turned on, and when the state is initialized (initState): the
// physical ups pass W10Wheel since. Recorded when inputs are queued: the sender (on its own thread)
// does not send the wheel events queued before, even if Pause has been turned off again by
// then. (The resent downs and ups are checked by the hook: Windows.dropResent.) Changed on the
// input thread only (the double trigger's wait is canceled there at the same time).
let private pauseGeneration = ref 0
let getPauseGeneration () = Volatile.Read(&pauseGeneration.contents)

let private newPauseGeneration () =
    Volatile.Write(pauseGeneration, pauseGeneration.Value + 1)

type private Pause() =
    [<VolatileField>] static let mutable mode = false

    // On the input thread, with no event handled in between (InputThread)
    static member SetModeCore (b: bool) =
        InputThread.invoke (fun () ->
            if b then newPauseGeneration ()
            mode <- b
            // The handlers' state reset before Scroll is told (setScrollPause), which leaves
            // scroll mode if this turned Pause on
            if b then onPauseOn()
            setScrollPause b)

    // On the UI thread (the tray menu and icon, and --sendPause, posted to it: W10Message). The
    // mouse hook is removed while paused (onPauseSet), as at the exit: nothing of the input goes
    // through W10Wheel. It is installed again before the pause ends (resumeMouseHook): if it cannot
    // be, the pause goes on (the menu item, unchecked by its click, checked again).
    static member Mode
        with get() = mode
        and set b =
            match (if b then None else resumeMouseHook ()) with
            | Some err ->
                // Before the message box: the menu shows the pause meanwhile
                pauseMenuItem.Checked <- mode
                Dialog.errorMessage (sprintf "%s: %s" (convLang "Failed mouse hook install") err) (convLang "Error")
            | None ->
                Pause.SetModeCore b
                changeNotifyIcon mode
                pauseMenuItem.Checked <- mode
                onPauseSet mode

    static member toggleMode () =
        Pause.Mode <- not mode

// What programs have in a list (e.g. their settings), looked up by their paths and by their AUMIDs,
// without case (Apps.entryComparer: as Windows compares them). Never changed: replaced as a whole by
// its list, the hooks read it as it is when they read it.
type ProgramLookup<'a>(entries: (string * 'a)[]) =
    let paths = Dictionary<string, 'a>(Apps.entryComparer)
    let apps = Dictionary<string, 'a>(Apps.entryComparer)
    do
        for (entry, value) in entries do
            match Apps.appIdOfEntry entry with
            | Some(id) -> apps.TryAdd(id, value) |> ignore
            | None -> paths.TryAdd(entry, value) |> ignore
    static let find (d: Dictionary<string, 'a>) (key: string) =
        match d.TryGetValue key with
        | true, value -> Some value
        | _ -> None

    // None (e.g. no program excluded, the default): nothing is looked up
    member _.HasAny = paths.Count > 0 || apps.Count > 0

    // No path (only apps): the paths of the windows are not looked up
    member _.HasPaths = paths.Count > 0

    member _.OfPath (path: string): 'a option = find paths path

    // No app: the AUMIDs of the windows are not looked up (only the paths)
    member _.HasApps = apps.Count > 0

    member _.OfApp (appId: string): 'a option = find apps appId

// A list of programs (e.g. those in whose windows the triggers do nothing), each in a file of its
// own (see ProgramListFile): their entries (Apps: the full paths of their .exe, and the apps by
// their AUMID) in the order they were added (as the settings dialog shows them).
type ProgramList(name: string) =
    [<VolatileField>]
    let mutable programs: string[] = [||]
    [<VolatileField>]
    let mutable lookup = ProgramLookup<unit>([||])

    // As Apps.normalizeEntry writes them. The empty ones and those already in are dropped.
    let setPrograms (entries: string[]) =
        let set = HashSet<string>(Apps.entryComparer)
        let es = entries |> Array.map Apps.normalizeEntry |> Array.filter (fun e -> e <> "" && set.Add e)
        programs <- es
        lookup <- ProgramLookup(es |> Array.map (fun e -> e, ()))

    member _.Programs = programs

    // On the input thread, which looks them up (InputThread)
    member _.SetPrograms (entries: string[]) =
        Debug.WriteLine(sprintf "set %s: %A" name entries)
        InputThread.invoke (fun () -> setPrograms entries)

    member _.Lookup = lookup

// The programs in whose windows the triggers do nothing
let exclusions = ProgramList("exclusions")

let getExcludedPrograms () = exclusions.Programs
let setExcludedPrograms (entries: string[]) = exclusions.SetPrograms entries

// The programs sent the horizontal scroll as WM_HSCROLL (H-Scroll Compatibility), which ignore
// WM_MOUSEHWHEEL (e.g. Explorer): see Windows.initHScroll
let hScrollPrograms = ProgramList("hscroll")

let getHScrollPrograms () = hScrollPrograms.Programs
let setHScrollPrograms (entries: string[]) = hScrollPrograms.SetPrograms entries

// The programs with settings of their own (ProgramSettings), in the order they were added, looked up
// when scroll mode starts (Windows.initScroll). Replaced as a whole, as ProgramList.
type ProgramSettingsList() =
    [<VolatileField>]
    let mutable programs: (string * ProgramSettings.Overrides)[] = [||]
    [<VolatileField>]
    let mutable lookup = ProgramLookup<ProgramSettings.Overrides>([||])

    member _.Programs = programs

    member _.SetPrograms (ps: (string * ProgramSettings.Overrides)[]) =
        Debug.WriteLine(sprintf "set programs: %A" ps)
        InputThread.invoke (fun () ->
            programs <- ps
            lookup <- ProgramLookup(ps))

    member _.Lookup = lookup

let programSettings = ProgramSettingsList()

// MouseWorks by Kensington (DefaultAccelThreshold, M5, M6, M7, M8, M9)
// http://www.nanayojapan.co.jp/support/help/tmh00017.htm

[<AbstractClass>]
type AccelMultiplier(name: string, dArray: double[]) =
    member self.Name = name
    member self.DArray = dArray

type M5() = inherit AccelMultiplier(DataID.M5, [|1.0; 1.3; 1.7; 2.0; 2.4; 2.7; 3.1; 3.4; 3.8; 4.1; 4.5; 4.8|])
type M6() = inherit AccelMultiplier(DataID.M6, [|1.2; 1.6; 2.0; 2.4; 2.8; 3.3; 3.7; 4.1; 4.5; 4.9; 5.4; 5.8|])
type M7() = inherit AccelMultiplier(DataID.M7, [|1.4; 1.8; 2.3; 2.8; 3.3; 3.8; 4.3; 4.8; 5.3; 5.8; 6.3; 6.7|])
type M8() = inherit AccelMultiplier(DataID.M8, [|1.6; 2.1; 2.7; 3.2; 3.8; 4.4; 4.9; 5.5; 6.0; 6.6; 7.2; 7.7|])
type M9() = inherit AccelMultiplier(DataID.M9, [|1.8; 2.4; 3.0; 3.6; 4.3; 4.9; 5.5; 6.2; 6.8; 7.4; 8.1; 8.7|])

let private getAccelMultiplierOfName name: AccelMultiplier =
    match name with
    | DataID.M5 -> (M5() :> AccelMultiplier)
    | DataID.M6 -> (M6() :> AccelMultiplier)
    | DataID.M7 -> (M7() :> AccelMultiplier)
    | DataID.M8 -> (M8() :> AccelMultiplier)
    | DataID.M9 -> (M9() :> AccelMultiplier)
    | e -> raise (ArgumentException(e))

let private DefaultAccelThreshold = [|1; 2; 3; 5; 7; 10; 14; 20; 30; 43; 63; 91|]

type private Accel() =
    [<VolatileField>] static let mutable table = true
    [<VolatileField>] static let mutable threshold: int[] = DefaultAccelThreshold
    [<VolatileField>] static let mutable multiplier: AccelMultiplier = M5() :> AccelMultiplier

    [<VolatileField>] static let mutable customDisabled = true
    [<VolatileField>] static let mutable customTable = false
    [<VolatileField>] static let mutable customThreshold: int[] = null
    [<VolatileField>] static let mutable customMultiplier: double[] = null

    static member Table
        with get() = table
        and set b = table <- b
    static member Threshold
        with get() = threshold
    static member Multiplier
        with get() = multiplier
        and set m = multiplier <- m
    static member CustomDisabled
        with get() = customDisabled
        and set b = customDisabled <- b
    static member CustomTable
        with get() = customTable
        and set b = customTable <- b
    static member CustomThreshold
        with get() = customThreshold
        and set a = customThreshold <- a
    static member CustomMultiplier
        with get() = customMultiplier
        and set a = customMultiplier <- a

let isAccelTable () =
    Accel.Table

let getAccelThreshold () =
    if not Accel.CustomDisabled && Accel.CustomTable then
        Accel.CustomThreshold
    else
        Accel.Threshold

let getAccelMultiplier () =
    if not Accel.CustomDisabled && Accel.CustomTable then
        Accel.CustomMultiplier
    else
        Accel.Multiplier.DArray

let private getFirstTrigger () =
    Volatile.Read(&firstTrigger.contents)

let private getProcessPriority () =
    Volatile.Read(&processPriority.contents)

let isTrigger (e: Trigger) =
    getFirstTrigger() = e

let isTriggerEvent (e: MouseEvent) =
    isTrigger(getTrigger e)

// The two buttons of the double trigger (Mouse.buttonOf), None for another trigger
let getPair () =
    getFirstTrigger().Pair

// An event of a button of the double trigger's pair
let isPairButton (me: MouseEvent) =
    match getPair() with
    | Some(a, b) -> let i = Mouse.buttonOf me in i = a || i = b
    | None -> false

// A down of the button starts the double trigger's wait (Trigger.StartsWait)
let isWaitStartEvent (me: MouseEvent) =
    getFirstTrigger().StartsWait (Mouse.buttonOf me)

let isDragTriggerEvent = function
    | LeftEvent(_) -> isTrigger(LeftDragTrigger)
    | RightEvent(_) -> isTrigger(RightDragTrigger)
    | MiddleEvent(_) -> isTrigger(MiddleDragTrigger)
    | X1Event(_) -> isTrigger(X1DragTrigger)
    | X2Event(_) -> isTrigger(X2DragTrigger)
    | _ -> raise (ArgumentException())

let isSingleTrigger () =
    getFirstTrigger().IsSingle

let isDoubleTrigger () =
    getFirstTrigger().IsDouble

let isDragTrigger () =
    getFirstTrigger().IsDrag

let isNoneTrigger () =
    getFirstTrigger().IsNone

type private Threshold() =
    [<VolatileField>] static let mutable vertical = 0
    [<VolatileField>] static let mutable horizontal = 75

    static member Vertical
        with get() = vertical
        and set n = vertical <- n
    static member Horizontal
        with get() = horizontal
        and set n = horizontal <- n

let getVerticalThreshold () = Threshold.Vertical
let getHorizontalThreshold () = Threshold.Horizontal

// The speed of the scroll in percent (not in Real Wheel Mode, see Windows.bySpeed)
type private Speed() =
    [<VolatileField>] static let mutable vertical = 100
    [<VolatileField>] static let mutable horizontal = 100

    static member Vertical
        with get() = vertical
        and set n = vertical <- n
    static member Horizontal
        with get() = horizontal
        and set n = horizontal <- n

let getVerticalScrollSpeed () = Speed.Vertical
let getHorizontalScrollSpeed () = Speed.Horizontal

type private RealWheel() =
    [<VolatileField>] static let mutable mode = false
    [<VolatileField>] static let mutable wheelDelta = 120
    [<VolatileField>] static let mutable vWheelMove = 60
    [<VolatileField>] static let mutable hWheelMove = 60
    [<VolatileField>] static let mutable quickFirst = false
    [<VolatileField>] static let mutable quickTurn = false

    static member Mode
        with get() = mode
        and set b = mode <- b
    static member WheelDelta
        with get() = wheelDelta
        and set n = wheelDelta <- n
    static member VWheelMove
        with get() = vWheelMove
        and set n = vWheelMove <- n
    static member HWheelMove
        with get() = hWheelMove
        and set n = hWheelMove <- n
    static member QuickFirst
        with get() = quickFirst
        and set b = quickFirst <- b
    static member QuickTurn
        with get() = quickTurn
        and set b = quickTurn <- b

let isRealWheelMode () =
    RealWheel.Mode

let getWheelDelta () =
    RealWheel.WheelDelta

let getVWheelMove () =
    RealWheel.VWheelMove

let getHWheelMove () =
    RealWheel.HWheelMove

let isQuickFirst () =
    RealWheel.QuickFirst

let isQuickTurn () =
    RealWheel.QuickTurn

// Windows.initScroll: whether the start point is known
let mutable private initScroll: (bool -> unit) = (fun _ -> ())

let setInitScroll (f: bool -> unit) =
    initScroll <- f

type private Scroll() =
    [<VolatileField>] static let mutable mode = false
    [<VolatileField>] static let mutable stime = 0u
    [<VolatileField>] static let mutable sx = 0
    [<VolatileField>] static let mutable sy = 0
    [<VolatileField>] static let mutable locktime = 200
    [<VolatileField>] static let mutable cursorChange = true
    [<VolatileField>] static let mutable reverse = false // of the vertical scroll
    [<VolatileField>] static let mutable reverseHorizontal = false
    [<VolatileField>] static let mutable horizontal = true
    [<VolatileField>] static let mutable draggedLock = false
    [<VolatileField>] static let mutable swap = false
    [<VolatileField>] static let mutable releasedMode = false
    [<VolatileField>] static let mutable closed = false // set at exit: no more scroll mode
    [<VolatileField>] static let mutable paused = false // paused: no scroll mode
    [<VolatileField>] static let mutable byKeyboard = false // started by the keyboard trigger
    // A wheel event has been sent since scroll mode started (Windows.sendInput): the press of
    // the drag trigger is a drag then, even if the cursor would not have moved
    [<VolatileField>] static let mutable scrolled = false
    // The move (pixels, each axis) that the press of a drag trigger must pass to be a drag: 0, any
    // move. The default lets a click with a slight move (e.g. a quick one) be a click. Within it, the
    // scroll is held (no wheel event sent, see Windows.sendWheelRaw) until the move passes it
    // (EventHandler.dragStart), so that its up resends the click as for no move.
    [<VolatileField>] static let mutable dragThreshold = 3
    [<VolatileField>] static let mutable held = false
    // The scroll modes started: that of now is known by it (Id)
    static let mutable starts = 0

    static let setStartPoint (x: int, y: int) =
        sx <- x
        sy <- y

    // Also called when not in scroll mode (e.g. initState, or the drag trigger clicked): only
    // what was done is undone (RawInput is registered in scroll mode only, see WinCursor.restore)
    static let exit () =
        if mode then Devices.endScroll()

        mode <- false
        releasedMode <- false
        held <- false
        Inertia.reset()

        WinCursor.restore() |> ignore

    // Not while in scroll mode: the handlers end it before, another trigger's included (for the
    // double trigger, EventWaiter.fromDown). Refused while exiting or paused. Scroll mode starts
    // and ends on the input thread only (the triggers, Pause, the resets, the exit): with no lock.
    static member Start (info: HookInfo) =
        InputThread.assertInputThread "Scroll.Start"
        if not closed && not paused && not mode then
            // Without RawInput, the moves would be suppressed with no scroll: refused
            if Devices.startScroll() then
                stime <- info.time
                setStartPoint(info.pt.x, info.pt.y)
                initScroll true

                if cursorChange && not (isDragTrigger()) then
                    WinCursor.changeV()

                byKeyboard <- false
                scrolled <- false
                held <- isDragTrigger() && dragThreshold > 0
                starts <- starts + 1
                mode <- true

    static member Start (info: KHookInfo) =
        InputThread.assertInputThread "Scroll.Start"
        if not closed && not paused && not mode then
            if Devices.startScroll() then
                stime <- info.time
                // Scrolls without it too: the wheel goes where the cursor is, whatever its point
                let pt = Host.getCursorPos ()
                setStartPoint(match pt with Some p -> (p.x, p.y) | None -> (0, 0))
                initScroll pt.IsSome

                if cursorChange then
                    WinCursor.changeV()

                byKeyboard <- true
                scrolled <- false
                held <- false
                starts <- starts + 1
                mode <- true

    static member Exit () = exit ()

    // At exit: leaves scroll mode and refuses later Starts, so that the cursor is restored and
    // RawInput is not registered again afterwards.
    static member Close () =
        closed <- true
        exit ()

    // While paused the event handlers see nothing (the mouse hook is removed), so scroll mode
    // could not be left.
    // Turning it on leaves scroll mode and refuses Starts until it is turned off. It is switched by
    // the UI thread only (the tray menu and icon, and --sendPause, which the window of the
    // commands posts to it: see W10Message.later), on the input thread (Pause.SetModeCore). Scroll mode is left if
    // this call turned it on (turnedOn): the handlers' state has been reset (onPauseOn), the
    // trigger could not end it.
    static member SetPause (turnedOn: bool) =
        let b = Pause.Mode
        paused <- b
        if b || turnedOn then
            exit ()

    static member CheckExit (time: uint32) =
        // Signed, as the wait of the double triggers (EventWaiter.expireIfDue): a time a little
        // before the start is not a long press
        let dt = int (time - stime)
        Debug.WriteLine(sprintf "scroll time: %d ms" dt)
        dt > locktime

    static member IsMode with get() = mode
    // 0 if not in scroll mode
    static member Id with get() = if mode then starts else 0
    static member ByKeyboard with get() = byKeyboard
    static member Scrolled
        with get() = scrolled
        and set b = scrolled <- b
    static member StartTime with get() = stime
    static member StartPoint with get() = (sx, sy)
    static member LockTime
        with get() = locktime
        and set n = locktime <- n
    static member CursorChange
        with get() = cursorChange
        and set b = cursorChange <- b
    static member Reverse
        with get() = reverse
        and set b = reverse <- b
    static member ReverseHorizontal
        with get() = reverseHorizontal
        and set b = reverseHorizontal <- b
    static member Horizontal
        with get() = horizontal
        and set b = horizontal <- b
    static member DraggedLock
        with get() = draggedLock
        and set b = draggedLock <- b
    static member Swap
        with get() = swap
        and set b = swap <- b
    static member ReleasedMode
        with get() = releasedMode
        and set b = releasedMode <- b
    static member DragThreshold
        with get() = dragThreshold
        and set n = dragThreshold <- n
    static member Held
        with get() = held
        and set b = held <- b

let isScrollMode () = Scroll.IsMode
let getScrollId () = Scroll.Id
let isScrolled () = Scroll.Scrolled
let setScrolled () = Scroll.Scrolled <- true
let getDragThreshold () = Scroll.DragThreshold
// The scroll of a drag trigger held until its move passes dragThreshold (see Scroll.Start), and
// let go (EventHandler.dragStart)
let isScrollHeld () = Scroll.Held
let releaseScrollHeld () = Scroll.Held <- false
let startScrollMode (info: HookInfo): unit = Scroll.Start info
let startScrollModeK (info: KHookInfo) = Scroll.Start info

// Also from the UI thread (a load: applyProperties, the exit): on the input thread
let exitScrollMode (): unit = InputThread.invoke (fun () -> Scroll.Exit())
let closeScrollMode (): unit = InputThread.invoke (fun () -> Scroll.Close())

// Pause.Mode (menu, tray icon and --sendPause) tells Scroll about Pause, and the devices (not told
// apart while paused)
setScrollPause <- (fun b ->
    Scroll.SetPause b
    Devices.setPaused Pause.Mode)

let checkExitScroll (time: uint32) = Scroll.CheckExit time
let getScrollStartPoint () = Scroll.StartPoint
let getScrollStartTime () = Scroll.StartTime
// Whether a time (of an event) is before the start of the scroll
let isBeforeScrollStart (time: uint32) = int (time - Scroll.StartTime) < 0
let getScrollLockTime () = Scroll.LockTime
let isCursorChange () = Scroll.CursorChange
let isReverseVerticalScroll () = Scroll.Reverse
let isReverseHorizontalScroll () = Scroll.ReverseHorizontal
let isHorizontalScroll () = Scroll.Horizontal
let isDraggedLock () = Scroll.DraggedLock
let isSwapScroll () = Scroll.Swap

let isReleasedScrollMode () = Scroll.ReleasedMode
let isPressedScrollMode () = Scroll.IsMode && not (Scroll.ReleasedMode)

// Pressed scroll mode started by a mouse trigger: the ups of mouse triggers end only this one.
// The keyboard trigger can start scroll mode while their buttons are pressed (e.g. while the double
// trigger waits); their ups are then suppressed like their downs.
let isPressedMouseScrollMode () = isPressedScrollMode() && not Scroll.ByKeyboard
let isKeyboardScrollMode () = Scroll.IsMode && Scroll.ByKeyboard
let isPressedKeyboardScrollMode () = isPressedScrollMode() && Scroll.ByKeyboard
let setReleasedScrollMode () = Scroll.ReleasedMode <- true

type VHAdjusterMethod =
    | Fixed
    | Switching

    member self.Name =
        Mouse.getUnionCaseName(self)

type private VHAdjuster() =
    [<VolatileField>] static let mutable mode = false
    [<VolatileField>] static let mutable _method: VHAdjusterMethod = Switching
    [<VolatileField>] static let mutable firstPreferVertical = true
    [<VolatileField>] static let mutable firstMinThreshold = 5
    [<VolatileField>] static let mutable switchingThreshold = 50

    static member Mode
        with get() = mode
        and set b = mode <- b
        
    static member Method
        with get() = _method
        and set m = _method <- m
        
    static member FirstPreferVertical
        with get() = firstPreferVertical
        and set b = firstPreferVertical <- b
        
    static member FirstMinThreshold
        with get() = firstMinThreshold
        and set n = firstMinThreshold <- n
        
    static member SwitchingThreshold
        with get() = switchingThreshold
        and set n = switchingThreshold <- n    

// Whether a scroll with these settings uses VH Adjuster: with the horizontal scroll only. For the scroll
// in progress: Windows.isVhAdjusting.
let usesVhAdjuster (settings: ProgramSettings.ScrollSettings) =
    settings.horizontal && VHAdjuster.Mode

// The settings of the scroll of all the programs, those that a program can have of its own
let commonScrollSettings (): ProgramSettings.ScrollSettings =
    { horizontal = isHorizontalScroll ()
      verticalSpeed = getVerticalScrollSpeed ()
      horizontalSpeed = getHorizontalScrollSpeed ()
      inertial = Inertia.isEnabled ()
      realWheel = isRealWheelMode () }

let private getVhAdjusterMethod () =
    VHAdjuster.Method

let isVhAdjusterSwitching () =
    getVhAdjusterMethod() = Switching

let isFirstPreferVertical () =
    VHAdjuster.FirstPreferVertical

let getFirstMinThreshold () =
    VHAdjuster.FirstMinThreshold

let getSwitchingThreshold () =
    VHAdjuster.SwitchingThreshold

// What is known of a key's press whose up has not come yet: one at a time, the last set kept.
// - Suppressed: its down was suppressed (e.g. to leave scroll mode, or the old trigger key when the
//   trigger changed): its repeats and its up are suppressed too, whatever the trigger is now.
// - Passed: its down passed W10Wheel (to the application): its repeats and its up pass too, even if
//   it has become the trigger since.
// - LoneUp: its down was suppressed when the state was initialized (Ctx.resetState): its up alone
//   is suppressed (the application did not get the down). Its next down ends it (a repeat cannot be
//   told from a new press, it is taken for one).
// The trigger key's own press (its down suppressed for its scroll) is not here: KEventHandler keeps
// it (lastEvent).
[<RequireQualifiedAccess>]
type private KeyState =
    | Idle
    | Suppressed
    | Passed
    | LoneUp

// What became of the down of a button's press, for its up (whose up has not come yet): one at a
// time, the last set kept. Reset at every physical down and up of the button (EventHandler.procDown,
// procUp): the press is new, or over.
// - Suppressed: its down was suppressed (e.g. to leave scroll mode, or the double trigger's
//   pair): its up is suppressed too.
// - Resent: its down was resent alone (the double trigger's wait timed out or was ended by a move
//   or the other button's up): its up passes, or is resent if that down has not passed as the
//   button itself (EventHandler.endResentDown).
// - Passed: its down passed (in the double trigger's pressed scroll mode, or over an excluded
//   window): its up passes.
[<RequireQualifiedAccess>]
type private ButtonState =
    | Idle
    | Suppressed
    | Resent
    | Passed

type LastFlags() =
    // What became of each button's down (ButtonState): left, right, middle, X1, X2. Also set by the
    // double trigger's wait (EventWaiter), on the same thread.
    static let buttons = Array.create Remap.BUTTON_COUNT ButtonState.Idle

    // What is known of each key's press whose up has not come yet (KeyState), by virtual-key code
    static let keys = Array.create 256 KeyState.Idle

    static let getButton (i: int) = Volatile.Read(&buttons.[i])
    static let setButton (i: int) (state: ButtonState) = Volatile.Write(&buttons.[i], state)

    // The button is in state, which it leaves (Idle)
    static let takeButton (i: int) (state: ButtonState) =
        if getButton i = state then
            setButton i ButtonState.Idle
            true
        else
            false

    // The button of a down (set) or an up (take)
    static let indexOf (me: MouseEvent) (isDown: bool) =
        let ok = if isDown then me.IsDown else me.IsUp
        if not ok then raise (ArgumentException())
        Mouse.buttonOf me

    static let isKey (vk: int) =
        vk >= 0 && vk < keys.Length

    // The key is in state, which it leaves (Idle)
    static let takeKey (vk: int) (state: KeyState) =
        if isKey vk && keys.[vk] = state then
            keys.[vk] <- KeyState.Idle
            true
        else
            false

    // The states of the buttons (ButtonState), at a reset (Ctx.resetState)
    static member InitButtons () =
        for i in 0 .. buttons.Length - 1 do setButton i ButtonState.Idle

    // At a reset (Ctx.resetState, KeysReset.LoneUp): the keys suppressed are suppressed for their up
    // alone (LoneUp), so that a key whose up was missed is not suppressed again, as the hook does for
    // the buttons (Windows.dropLoneUp). Not the keys passed (Passed), whose ups pass and reset them;
    // reset, a key still pressed would lose it (e.g. pressed over an excluded program: its repeats
    // would start scroll mode if it is the trigger, and its up would be suppressed). Whether a key
    // is still pressed cannot be told: GetAsyncKeyState may fail, and a key whose down was
    // suppressed is not pressed for it. A key whose up was missed passes its next down once.
    static member SuppressedKeysToLoneUp () =
        for vk in 0 .. keys.Length - 1 do
            if keys.[vk] = KeyState.Suppressed then keys.[vk] <- KeyState.LoneUp

    static member SetResent (down: MouseEvent): unit =
        setButton (indexOf down true) ButtonState.Resent

    static member GetAndReset_ResentDown (up: MouseEvent) =
        takeButton (indexOf up false) ButtonState.Resent

    static member SetPassed (down: MouseEvent): unit =
        setButton (indexOf down true) ButtonState.Passed

    static member GetAndReset_PassedDown (up: MouseEvent) =
        takeButton (indexOf up false) ButtonState.Passed

    static member SetSuppressed (down: MouseEvent): unit =
        setButton (indexOf down true) ButtonState.Suppressed

    static member SetSuppressed (down: KeyboardEvent) =
        match down with
        | KeyDown(_) -> if isKey down.VKCode then keys.[down.VKCode] <- KeyState.Suppressed
        | _ -> raise (ArgumentException())

    // The key's down was suppressed and its up has not come yet: its repeats are suppressed too
    static member IsSuppressedKey (vk: int): bool =
        isKey vk && keys.[vk] = KeyState.Suppressed

    // The keyboard trigger changed while the old key was pressed (its down was suppressed)
    static member SetSuppressedKey (vk: int) =
        if isKey vk then keys.[vk] <- KeyState.Suppressed

    static member SetPassedKey (vk: int) =
        if isKey vk then keys.[vk] <- KeyState.Passed

    // The key's down passed: its repeats and its up pass too, even if it is the trigger now
    static member IsPassedKey (vk: int): bool =
        isKey vk && keys.[vk] = KeyState.Passed

    static member GetAndReset_PassedKey (vk: int): bool =
        takeKey vk KeyState.Passed

    // A down of a key (LoneUp): its up is not alone any more
    static member ResetLoneUpKey (vk: int) =
        takeKey vk KeyState.LoneUp |> ignore

    // The up of a key whose down was suppressed before Init (LoneUp), with no down since; resets it
    static member GetAndReset_LoneUpKey (vk: int): bool =
        takeKey vk KeyState.LoneUp

    // The keyboard hook is removed, or keys were not seen (the session locked, or the old hook
    // removed by Windows: KEventHandler.hookLost): the ups will not be seen, or were missed
    static member ResetKeys () =
        Array.fill keys 0 keys.Length KeyState.Idle

    // The downs suppressed whose up has not come yet (left, right, middle, X1, X2); resets them
    static member TakeSuppressedDowns (): bool[] =
        Array.init buttons.Length (fun i -> takeButton i ButtonState.Suppressed)

    // The downs resent alone whose up has not come yet (left, right, middle, X1, X2); resets them
    static member TakeResentDowns (): bool[] =
        Array.init buttons.Length (fun i -> takeButton i ButtonState.Resent)

    static member GetAndReset_SuppressedDown (up: MouseEvent) =
        takeButton (indexOf up false) ButtonState.Suppressed

    static member GetAndReset_SuppressedDown (up: KeyboardEvent) =
        match up with
        | KeyUp(_) -> takeKey up.VKCode KeyState.Suppressed
        | _ -> raise (ArgumentException())

    // The down of the button of an event was suppressed and its up has not come yet
    static member IsSuppressedDown (me: MouseEvent): bool =
        match me with
        | LeftEvent(_) | RightEvent(_) | MiddleEvent(_) | X1Event(_) | X2Event(_) ->
            getButton (Mouse.buttonOf me) = ButtonState.Suppressed
        | _ -> false

    static member ResetButton (button: int) = setButton button ButtonState.Idle

    // The state of the press of the button of an event (ButtonState)
    static member ResetFor (me: MouseEvent) =
        match me with
        | LeftEvent(_) | RightEvent(_) | MiddleEvent(_) | X1Event(_) | X2Event(_) ->
            setButton (Mouse.buttonOf me) ButtonState.Idle
        | _ -> ()

    (*
    static member Reset (down: KeyboardEvent) =
        match down with
        | KeyDown(_) -> keys.[down.VKCode] <- KeyState.Idle
        | _ -> ()
    *)

let getPollTimeout () =
    Volatile.Read(&pollTimeout.contents)

let isPaused () =
    Pause.Mode

let setPaused b =
    Pause.Mode <- b

let togglePaused () =
    Pause.toggleMode ()

type HookInfo = WinAPI.MSLLHOOKSTRUCT
type KHookInfo = WinAPI.KBDLLHOOKSTRUCT

let private createMenuItem (data: MenuData): ToolStripMenuItem =
    let item = new ToolStripMenuItem(convLang(data.engText))
    //item.Tag <- data
    item.Tag <- data.engText
    item

let private createMenuItem_NonID text: ToolStripMenuItem =
    createMenuItem {engText = text}

(*
let private createMenuItem (text: string): ToolStripMenuItem =
    __createMenuItem text text

let private createMenuItem_id (text: string) (id: string): ToolStripMenuItem =
    __createMenuItem text id
*)

(*
let private createMenuItem_event (text: String) (onClick: EventHandler): ToolStripMenuItem =
    //new ToolStripMenuItem(text, null, onClick)
    let item = createMenuItem text
    item.Click.AddHandler(onClick)
    item
*)

(*
let private tagToID (item: ToolStripMenuItem): string =
    match item.Tag with
    | :? MenuData as data ->
        match data.id with
        | Some id -> id
        | None -> raise (ArgumentException("id is None."))
    | _ -> raise (ArgumentException("Tag is not MenuTag."))
*)

let private getBooleanOfName (name: string): bool =
    match name with
    | DataID.realWheelMode -> RealWheel.Mode
    | DataID.cursorChange -> Scroll.CursorChange
    | DataID.horizontalScroll -> Scroll.Horizontal
    | DataID.reverseScroll -> Scroll.Reverse
    | DataID.reverseHorizontalScroll -> Scroll.ReverseHorizontal
    | DataID.quickFirst -> RealWheel.QuickFirst
    | DataID.quickTurn -> RealWheel.QuickTurn
    | DataID.accelTable -> Accel.Table
    | DataID.customAccelTable -> Accel.CustomTable
    | DataID.draggedLock -> Scroll.DraggedLock
    | DataID.swapScroll -> Scroll.Swap
    | DataID.sendMiddleClick -> Volatile.Read(&sendMiddleClick.contents)
    | DataID.keyboardHook -> Volatile.Read(&keyboardHook.contents)
    | DataID.vhAdjusterMode -> VHAdjuster.Mode
    | DataID.firstPreferVertical -> VHAdjuster.FirstPreferVertical
    | DataID.pause -> Pause.Mode
    | DataID.adminCheck -> Volatile.Read(&adminCheck.contents)
    | DataID.notchSound -> NotchSound.isEnabled()
    | DataID.inertialScroll -> Inertia.isEnabled()
    | DataID.ignoreDragWithShift -> isIgnoreDragWithShift()
    | DataID.ignoreDragWithCtrl -> isIgnoreDragWithCtrl()
    | DataID.ignoreDragWithAlt -> isIgnoreDragWithAlt()
    | DataID.ignoreDragWithWin -> isIgnoreDragWithWin()
    | DataID.reinstallHooks -> isReinstallHooksAfterResume()
    | e -> raise (ArgumentException(e))

// The settings of the input written on the input thread (InputThread): a computation there (e.g.
// Windows.initAccelTable, which reads several) sees them as one state, never half changed
let private setBooleanOfName (name:string) (b:bool) =
    Debug.WriteLine(sprintf "setBoolean: %s = %s" name (b.ToString()))
    match name with
    // On the UI thread: its setter shows it in the tray (Pause.Mode)
    | DataID.pause -> Pause.Mode <- b
    | _ ->
        InputThread.invoke (fun () ->
            match name with
            | DataID.realWheelMode -> RealWheel.Mode <- b
            | DataID.cursorChange -> Scroll.CursorChange <- b
            | DataID.horizontalScroll -> Scroll.Horizontal <- b
            | DataID.reverseScroll -> Scroll.Reverse <- b
            | DataID.reverseHorizontalScroll -> Scroll.ReverseHorizontal <- b
            | DataID.quickFirst -> RealWheel.QuickFirst <- b
            | DataID.quickTurn -> RealWheel.QuickTurn <- b
            | DataID.accelTable -> Accel.Table <- b
            | DataID.customAccelTable -> Accel.CustomTable <- b
            | DataID.draggedLock -> Scroll.DraggedLock <- b
            | DataID.swapScroll -> Scroll.Swap <- b
            | DataID.sendMiddleClick -> Volatile.Write(sendMiddleClick, b)
            | DataID.keyboardHook -> Volatile.Write(keyboardHook, b)
            | DataID.vhAdjusterMode -> VHAdjuster.Mode <- b
            | DataID.firstPreferVertical -> VHAdjuster.FirstPreferVertical <- b
            | DataID.adminCheck -> Volatile.Write(adminCheck, b)
            | DataID.notchSound -> NotchSound.setEnabled b
            | DataID.inertialScroll -> Inertia.setEnabled b
            | DataID.ignoreDragWithShift -> Volatile.Write(ignoreDragWithShift, b)
            | DataID.ignoreDragWithCtrl -> Volatile.Write(ignoreDragWithCtrl, b)
            | DataID.ignoreDragWithAlt -> Volatile.Write(ignoreDragWithAlt, b)
            | DataID.ignoreDragWithWin -> Volatile.Write(ignoreDragWithWin, b)
            | DataID.reinstallHooks -> Volatile.Write(reinstallHooksAfterResume, b)
            | e -> raise (ArgumentException(e)))

(*
let private makeSetBooleanEvent (id: String): EventHandler =
    new EventHandler(
        fun (sender:obj) _ ->
            let item = sender :?> ToolStripMenuItem
            let b = item.Checked
            setBooleanOfName id b
    )
*)

let private makeSetBooleanEvent id =
    fun (sender: obj) (evt: EventArgs) ->
        let item = sender :?> ToolStripMenuItem
        let b = item.Checked
        setBooleanOfName id b

// The dialogs, made when they are opened first (not at startup: getSettingsDialog, getRemapDialog),
// then kept: closing hides them. Made again in another color mode (followColorMode).
let mutable private settingsDialog: SettingsForm.SettingsDialog option = None
let mutable private remapDialog: RemapForm.RemapDialog option = None

// The settings dialog shows the settings and the list of the properties again when they have been
// loaded (or a file added or deleted), then what is given is run (at once if it is not made yet)
let private refreshSettingsDialogThen (after: unit -> unit) =
    match settingsDialog with
    | Some dialog -> dialog.RefreshAllLater after
    | None -> after ()
let private refreshSettingsDialog () = refreshSettingsDialogThen ignore
// The settings shown again, nothing having been loaded (a number being typed kept)
let private refreshSettingsLater () = settingsDialog |> Option.iter (fun d -> d.RefreshLater())
// For a switch of the properties (switchProperties): the changes of the settings dialog stored
// (CommitChanges), whether something is being done in it (IsBusy), and the owner of the questions
let private commitSettingsDialog () = settingsDialog |> Option.iter (fun d -> d.CommitChanges())
let private isSettingsDialogBusy () = settingsDialog |> Option.exists (fun d -> d.IsBusy)
let private settingsDialogIfShown (): IWin32Window =
    match settingsDialog with
    | Some dialog -> dialog.OwnerIfShown
    | None -> null
// The texts when the language has changed
let private retextSettingsDialog () = settingsDialog |> Option.iter (fun d -> d.RetextLater())
let private retextRemapDialog () = remapDialog |> Option.iter (fun d -> d.RetextLater())
let private refreshRemapAdmin () = remapDialog |> Option.iter (fun d -> d.RefreshAdminState())
let private refreshRemapState () = remapDialog |> Option.iter (fun d -> d.RefreshState())

// Called with whether the trigger has changed (not on every properties load)
let mutable private changeTrigger: (bool -> unit) = (fun _ -> ())

let setChangeTrigger (f: bool -> unit) =
    changeTrigger <- f

// The last mouse trigger other than None (in this session, or the default): the settings dialog
// shows it while the trigger is None (Mouse unchecked) and sets it again when Mouse is checked
let mutable private lastMouseTrigger = getFirstTrigger()

// The trigger, the handlers of the events and the mapping changed together on the input thread: no
// event is handled in between with the one changed and not the others
let private setTrigger (text: string) =
    let res = Mouse.getTriggerOfStr text
    Debug.WriteLine("setTrigger: " + res.Name)
    let changed =
        InputThread.invoke (fun () ->
            let changed = res <> getFirstTrigger()
            Volatile.Write(firstTrigger, res)
            Remap.setScrollTrigger res
            changeTrigger changed
            changed)
    if not res.IsNone then lastMouseTrigger <- res

    if changed then refreshRemapState ()

let private addClick (item: ToolStripMenuItem) f =
    item.Click.Add (fun e -> f (e))
    item

let private addSeparator (col: ToolStripItemCollection) =
    col.Add(new ToolStripSeparator()) |> ignore

let private setAccelMultiplier name =
    Debug.WriteLine("setAccelMultiplier " + name)
    let m = getAccelMultiplierOfName name
    InputThread.invoke (fun () -> Accel.Multiplier <- m)

let private setPriority name =
    let p = ProcessPriority.getPriority name
    Debug.WriteLine("setPriority: " + p.Name)
    Volatile.Write(processPriority, p)
    ProcessPriority.setPriority p

let private getNumberOfName (name: string): int =
    match name with
    | DataID.pollTimeout -> Volatile.Read(&pollTimeout.contents)
    | DataID.scrollLocktime -> Scroll.LockTime
    | DataID.verticalThreshold -> Threshold.Vertical
    | DataID.horizontalThreshold -> Threshold.Horizontal
    | DataID.verticalScrollSpeed -> Speed.Vertical
    | DataID.horizontalScrollSpeed -> Speed.Horizontal
    | DataID.wheelDelta -> RealWheel.WheelDelta
    | DataID.vWheelMove -> RealWheel.VWheelMove
    | DataID.hWheelMove -> RealWheel.HWheelMove
    | DataID.firstMinThreshold -> VHAdjuster.FirstMinThreshold
    | DataID.switchingThreshold -> VHAdjuster.SwitchingThreshold
    | DataID.notchSoundVolume -> NotchSound.getVolume()
    | DataID.inertialScrollStrength -> Inertia.getStrength()
    | DataID.dragThreshold -> Scroll.DragThreshold
    | e -> raise (ArgumentException(e))

// On the input thread, as setBooleanOfName
let private setNumberOfName (name: string) (n: int): unit =
    Debug.WriteLine(sprintf "setNumber: %s = %d" name n)
    InputThread.invoke (fun () ->
        match name with
        | DataID.pollTimeout -> Volatile.Write(pollTimeout, n)
        | DataID.scrollLocktime -> Scroll.LockTime <- n
        | DataID.verticalThreshold -> Threshold.Vertical <- n
        | DataID.horizontalThreshold -> Threshold.Horizontal <- n
        | DataID.verticalScrollSpeed -> Speed.Vertical <- n
        | DataID.horizontalScrollSpeed -> Speed.Horizontal <- n
        | DataID.wheelDelta -> RealWheel.WheelDelta <- n
        | DataID.vWheelMove -> RealWheel.VWheelMove <- n
        | DataID.hWheelMove -> RealWheel.HWheelMove <- n
        | DataID.firstMinThreshold -> VHAdjuster.FirstMinThreshold <- n
        | DataID.switchingThreshold -> VHAdjuster.SwitchingThreshold <- n
        | DataID.notchSoundVolume -> NotchSound.setVolume n
        | DataID.inertialScrollStrength -> Inertia.setStrength n
        | DataID.dragThreshold -> Scroll.DragThreshold <- n
        | e -> raise (ArgumentException(e)))

let private getVhAdjusterMethodOfName name =
    match name with
    | DataID.Fixed -> Fixed
    | DataID.Switching -> Switching
    | _ -> raise (ArgumentException())

let private setVhAdjusterMethod name =
    Debug.WriteLine("setVhAdjusterMethod: " + name)
    let m = getVhAdjusterMethodOfName name
    InputThread.invoke (fun () -> VHAdjuster.Method <- m)

let private setNotchSoundType name =
    Debug.WriteLine("setNotchSoundType: " + name)
    NotchSound.setKind (NotchSound.getKindOfName name)

// Called with the old trigger key when the key changes (true), or when the keyboard hook is
// removed (false): see KEventHandler.changeTrigger
let mutable private changeKeyboardTrigger: int -> bool -> unit = (fun _ _ -> ())

let setChangeKeyboardTrigger f =
    changeKeyboardTrigger <- f

// Called when the keyboard hook has been replaced and Windows had removed the old one: see
// KEventHandler.hookLost
let mutable private keyboardHookLost: unit -> unit = (fun () -> ())

let setKeyboardHookLost f =
    keyboardHookLost <- f

// Called when the keyboard hook has been installed where there was none: see
// KEventHandler.hookInstalled
let mutable private keyboardHookInstalled: unit -> unit = (fun () -> ())

let setKeyboardHookInstalled f =
    keyboardHookInstalled <- f

// The key and the handler of the keys changed together on the input thread (as setTrigger)
let private setTargetVKCode name =
    Debug.WriteLine("setTargetVKCode: " + name)
    let code = Keyboard.getVKCode name
    InputThread.invoke (fun () ->
        let old = getTargetVKCode()
        Volatile.Write(targetVKCode, code)

        if code <> old then
            changeKeyboardTrigger old true)

// The settings as they were loaded, or last stored: only those changed since are stored
// (storeProperties)
let mutable private storedSettings = Properties.Properties()

// Whether the keyboard hook is to be installed for its setting (b): not without a trigger key (None:
// the keyboard is not used then, see isKeyboardTrigger), nor while paused
let private needsKeyboardHook (b: bool) =
    b && not (isNoneTriggerKey()) && not Pause.Mode

// The keyboard hook installed (again) if the keyboard trigger is on (b, needsKeyboardHook), else
// removed. Also removed while paused (Pause): nothing of the keyboard is seen then (the up of a key
// held when the pause starts passes alone; the trigger key held when it ends passes until its up,
// keyboardHookInstalled, the other keys pass anyway). Installed again when the pause ends
// (reinstallKeyboardHook). The mouse hook is removed too (see Pause.Mode).
// From the UI thread: the hook installed and the handler of the keys told on the input thread (the
// hook is called on the thread that installs it). The error if it could not be installed, not shown
// here: a load shows it once all its settings are applied (see loadReadWith).
let private tryKeyboardHookOf (b: bool): string option =
    let failed =
        InputThread.invoke (fun () ->
            let b = needsKeyboardHook b
            match WinHook.setOrUnsetKeyboardHook b with
            | WinHook.Failed err ->
                Volatile.Write(keyboardHook, false)
                changeKeyboardTrigger (getTargetVKCode()) false
                Some err
            // Replaced on every load (e.g. Reload after Windows removed it): keys may have been
            // missed only if Windows had removed the old one
            | WinHook.Replaced true -> keyboardHookLost (); None
            // Installed where there was none (e.g. at the end of a pause): the records of the keys
            // were reset when it was removed or could not be installed; a trigger key held now passes
            | WinHook.Installed -> keyboardHookInstalled (); None
            // Replaced seamlessly, the old one still installed: nothing was missed, nothing is
            // changed (a keyboard scroll goes on, unless a load ends it: applyProperties). Not
            // replaced (it could not be): the old one stays.
            | _ when b -> None
            | _ ->
                changeKeyboardTrigger (getTargetVKCode()) false
                None)
    // Not installed (there was none): off, as the settings dialog shows (refreshed after the
    // change or the load). Not stored (as stored too: the file keeps it, it is tried again at
    // the next start or load), as at a load: also before the error is shown, during which the
    // settings can be stored (e.g. a change in the dialog). Both before anything else on this
    // thread, which stores (storeProperties): a store sees both or neither (it would write the one
    // without the other).
    if failed.IsSome then storedSettings.SetBool(DataID.keyboardHook, false)
    failed

// In front of the settings dialog if it is shown: it may not be active (e.g. --sendReloadProp)
let private showErrorInFront (text: string) =
    Host.showErrorBox (settingsDialogIfShown ()) text (convLang "Error")

let private showKeyboardHookError (err: string) =
    showErrorInFront (sprintf "%s: %s" (convLang "Failed keyboard hook install") err)

// Not at a load: the failure shown at once
let private setKeyboardHookOf (b: bool) =
    tryKeyboardHookOf b |> Option.iter showKeyboardHookError

// Set at the end of this file: the mouse hook has been replaced, and Windows had removed the old one
let mutable private mouseHookLost: unit -> unit = (fun () -> ())

let private createPauseMenuItem () =
    let id = DataID.pause
    // Pause (also the command --sendPause)
    let item = createMenuItem_NonID "Pause"
    item.Click.AddHandler(new EventHandler(makeSetBooleanEvent id))
    item.CheckOnClick <- true
    pauseMenuItem <- item
    item

// The argument of the instance started as administrator by startAsAdmin: it waits for this one
// to exit (the instance lock, see Program.checkDoubleLaunch)
[<Literal>]
let RESTART_ADMIN_ARG = AppDef.RESTART_ADMIN_ARG
// After RESTART_ADMIN_ARG: the settings dialog is opened again (restarted from it)
[<Literal>]
let OPEN_SETTINGS_ARG = "--openSettings"
// After RESTART_ADMIN_ARG: the remap settings dialog is opened again (restarted from it)
[<Literal>]
let OPEN_REMAP_ARG = "--openRemapSettings"

type AdminStart =
    | AdminStarted
    | AdminCanceled  // UAC answered No
    | AdminFailed of exn

// ERROR_CANCELLED: the user answered No to UAC
[<Literal>]
let private ERROR_CANCELLED = 1223

// Starts W10Wheel as administrator (UAC) with the selected properties (a name has no quotes: see
// isValidPropertiesName and Properties.exists), and an optional dialog arg. Waits for
// the answer to UAC.
let startAsAdmin (openArg: string option): AdminStart =
    try
        let name = getSelectedProperties()
        let openPart = match openArg with Some arg -> " " + arg | None -> ""
        let args =
            RESTART_ADMIN_ARG + openPart
            + (if name = Properties.DEFAULT_DEF then "" else " \"" + name + "\"")
        let psi = ProcessStartInfo(Environment.ProcessPath, args, UseShellExecute = true, Verb = "runas",
                                   WorkingDirectory = Environment.CurrentDirectory)
        use p = Process.Start(psi)
        AdminStarted
    with
        | :? System.ComponentModel.Win32Exception as e when e.NativeErrorCode = ERROR_CANCELLED -> AdminCanceled
        | e -> AdminFailed e

let isAdmin () = Host.isAdmin ()

// Before exiting without the message loop (Environment.Exit): the icon would remain in the tray
let hideSystemTray () =
    notifyIcon.Visible <- false

// Exit asked: also before the message loop runs (e.g. W10Wheel closed by the Restart Manager while
// it starts, see SessionEvents), when Application.Exit ends no loop: the loop is not run then
// (Program.main), the exit is done at once
let mutable private exitRequested = false
let isExitRequested () = exitRequested

let exitAction () =
    exitRequested <- true
    notifyIcon.Visible <- false
    Application.Exit()

let private createExitMenuItem (): ToolStripMenuItem =
    let item = createMenuItem_NonID "Exit"
    item.Click.AddHandler(new EventHandler(fun _ _ -> exitAction()))
    item

let private NumberNames: string[] =
    [|DataID.pollTimeout; DataID.scrollLocktime;
      DataID.verticalThreshold; DataID.horizontalThreshold;
      DataID.verticalScrollSpeed; DataID.horizontalScrollSpeed;
      DataID.wheelDelta; DataID.vWheelMove; DataID.hWheelMove;
      DataID.firstMinThreshold; DataID.switchingThreshold;
      DataID.notchSoundVolume; DataID.inertialScrollStrength; DataID.dragThreshold|]

let private BooleanNames: string[] =
    [|DataID.realWheelMode; DataID.cursorChange;
     DataID.horizontalScroll; DataID.reverseScroll; DataID.reverseHorizontalScroll;
     DataID.quickFirst; DataID.quickTurn;
     DataID.accelTable; DataID.customAccelTable;
     DataID.draggedLock; DataID.swapScroll;
     DataID.sendMiddleClick; DataID.keyboardHook;
     DataID.vhAdjusterMode; DataID.firstPreferVertical;
     DataID.adminCheck; DataID.notchSound; DataID.inertialScroll;
     DataID.ignoreDragWithShift; DataID.ignoreDragWithCtrl;
     DataID.ignoreDragWithAlt; DataID.ignoreDragWithWin;
     DataID.reinstallHooks|]

let private isCreatedMenuItems (): bool =
    notifyIcon.ContextMenuStrip <> null

let private setUILanguage lang =
    Debug.WriteLine("setUILanguage: " + lang)
    let reset = lang <> getUILanguage()
    Volatile.Write(uiLanguage, lang)

    if reset then
        if isCreatedMenuItems() then
            resetMenuText()
            notifyIcon.Text <- getTrayText Pause.Mode
        // The dialogs whatever the menu (they exist only once opened, after the menu is made)
        retextSettingsDialog()
        retextRemapDialog()

let private prop = Properties.Properties()

// The settings before the first load (the default values), written as in a properties file
let private defaultProp = Properties.Properties()

// The custom table of the properties as read, or as set in the settings dialog (setCustomTable):
// shown there, and why it is not used
type private CustomTableState =
    | CustomNotWritten
    | CustomInvalid of string  // why (an English text)
    | CustomLoaded of int[] * double[]

let mutable private customTableState = CustomNotWritten

// The keys of the custom table in the properties
let private CustomTableKeys = [DataID.customAccelThreshold; DataID.customAccelMultiplier]
// reverseScroll was of both directions before reverseHorizontalScroll: a file without the horizontal
// one has it as the vertical one (setReverseHorizontalOfProperty)
let private ReverseKeys = [DataID.reverseScroll; DataID.reverseHorizontalScroll]

// Why a custom table cannot be used, as its lines are checked: the thresholds are looked up in
// ascending order (Windows.getNearestIndex), and a multiplier that is not a number (NaN, Infinity:
// parsed without error) would make the delta invalid
type internal CustomTableError =
    | LengthsDiffer
    | ThresholdsInvalid
    | MultipliersInvalid

let internal checkCustomTable (thresholds: int[]) (multipliers: double[]): CustomTableError option =
    let isAscending = thresholds |> Array.pairwise |> Array.forall (fun (a, b) -> a < b)
    if thresholds.Length <> multipliers.Length then Some LengthsDiffer
    elif not (thresholds |> Array.forall (fun n -> n >= 0) && isAscending) then Some ThresholdsInvalid
    elif not (multipliers |> Array.forall (fun d -> Double.IsFinite(d) && d >= 0.0)) then Some MultipliersInvalid
    else None

// The custom table as written in the file: invariant numbers separated by ", " (as in the Readme),
// a multiplier as the settings dialog shows it (SettingsForm.multiplierText)
let internal formatCustomTable (thresholds: int[]) (multipliers: double[]): string * string =
    let inv = Globalization.CultureInfo.InvariantCulture
    String.Join(", ", thresholds |> Array.map (fun n -> n.ToString(inv))),
    String.Join(", ", multipliers |> Array.map SettingsForm.multiplierText)

// Write the settings to p. The custom accel table too, if it is valid: its lines as they were read
// are not written again (the same numbers, as at the load: storedSettings), only when it is set
// (setCustomTable). Not valid or not written: the lines of the file stay as they are.
let private setSettings (p: Properties.Properties) =
    let set = fun key value -> p.[key] <- value

    set DataID.firstTrigger (getFirstTrigger().Name)
    set DataID.accelMultiplier (Accel.Multiplier.Name)
    set DataID.processPriority (getProcessPriority().Name)
    set DataID.targetVKCode (Keyboard.getName (getTargetVKCode()))
    set DataID.vhAdjusterMethod (getVhAdjusterMethod().Name)
    set DataID.uiLanguage (getUILanguage())
    set DataID.notchSoundType (NotchSound.getKind().Name)

    BooleanNames |> Array.iter (fun n -> p.SetBool(n, (getBooleanOfName n)))
    NumberNames |> Array.iter (fun n -> p.SetInt(n, (getNumberOfName n)))

    match customTableState with
    | CustomLoaded(t, m) ->
        let ts, ms = formatCustomTable t m
        set DataID.customAccelThreshold ts
        set DataID.customAccelMultiplier ms
    | _ -> ()

let private isInvalidValue (e: exn) =
    e :? KeyNotFoundException || e :? FormatException || e :? OverflowException || e :? ArgumentException

// Applies the value of name in prop. If it is missing or invalid, the default value is
// applied instead: otherwise the value of the previous file would be kept (Reload,
// switching properties).
let private setOrDefault (name: string) (apply: Properties.Properties -> unit) =
    try
        apply prop
    with
        | e when isInvalidValue e ->
            Debug.WriteLine(sprintf "Invalid value: %s (%s): use default" name e.Message)
            apply defaultProp

let private setStringOfProperty name setFunc =
    setOrDefault name (fun p -> setFunc(p.GetString(name)))

let private setTriggerOfProperty (): unit =
    setStringOfProperty DataID.firstTrigger setTrigger

let private setAccelOfProperty (): unit =
    setStringOfProperty DataID.accelMultiplier setAccelMultiplier

let private setCustomAccelOfProperty (): unit =
    // What the file has (shown in the settings dialog), checked here
    customTableState <- CustomNotWritten

    try
        let cat = prop.GetIntArray(DataID.customAccelThreshold)
        let cam = prop.GetDoubleArray(DataID.customAccelMultiplier)

        match checkCustomTable cat cam with
        | _ when cat.Length = 0 && cam.Length = 0 ->
            // Written without values (e.g. customAccelThreshold=): shown as not written (the state
            // set above), not as numbers that differ
            ()
        | Some LengthsDiffer ->
            customTableState <- CustomInvalid "Not used: the numbers of thresholds and multipliers differ"
        | Some ThresholdsInvalid ->
            customTableState <- CustomInvalid "Not used: the thresholds must be ascending numbers of 0 or more"
        | Some MultipliersInvalid ->
            customTableState <- CustomInvalid "Not used: the multipliers must be numbers of 0 or more"
        | None ->
            Debug.WriteLine(sprintf "customAccelThreshold: %A" cat)
            Debug.WriteLine(sprintf "customAccelMultiplier: %A" cam)
            customTableState <- CustomLoaded(cat, cam)
    with
        | :? KeyNotFoundException as e ->
            Debug.WriteLine("Not found: " + e.Message)
            // One of the two only
            if prop.GetPropertyOption(DataID.customAccelThreshold).IsSome ||
               prop.GetPropertyOption(DataID.customAccelMultiplier).IsSome then
                customTableState <- CustomInvalid "Not used: customAccelThreshold and customAccelMultiplier are both needed"
        | :? FormatException as e ->
            Debug.WriteLine("Parse error: " + e.Message)
            customTableState <- CustomInvalid "Not used: a value is not a number"
        | :? OverflowException as e ->
            Debug.WriteLine("Overflow: " + e.Message)
            customTableState <- CustomInvalid "Not used: a value is not a number"

    // The table set as one step on the input thread (InputThread): its thresholds and multipliers are
    // read together there (Windows.initAccelTable), never of two tables (of other lengths). Disabled
    // without a valid one in this file: the table of the previous file is not kept.
    InputThread.invoke (fun () ->
        match customTableState with
        | CustomLoaded(cat, cam) ->
            Accel.CustomThreshold <- cat
            Accel.CustomMultiplier <- cam
            Accel.CustomDisabled <- false
        | _ -> Accel.CustomDisabled <- true)

// The custom table set in the settings dialog (valid: checked there), in prop as its lines are read,
// and applied as a load applies them: then stored with the settings (setSettings)
let private setCustomTable (thresholds: int[]) (multipliers: double[]) =
    let ts, ms = formatCustomTable thresholds multipliers
    prop.[DataID.customAccelThreshold] <- ts
    prop.[DataID.customAccelMultiplier] <- ms
    setCustomAccelOfProperty ()

let private setPriorityOfProperty (): unit =
    setStringOfProperty DataID.processPriority setPriority

let private setVKCodeOfProperty (): unit =
    setStringOfProperty DataID.targetVKCode setTargetVKCode

let private setVhAdjusterMethodOfProperty (): unit =
    setStringOfProperty DataID.vhAdjusterMethod setVhAdjusterMethod

let private setNotchSoundTypeOfProperty (): unit =
    setStringOfProperty DataID.notchSoundType setNotchSoundType

let private setUILanguageOfProperty (): unit =
    setStringOfProperty DataID.uiLanguage (fun lang ->
        // Only the languages of the Language menu
        if lang <> DataID.English && lang <> DataID.Japanese then
            raise (ArgumentException("Unknown language: " + lang))

        setUILanguage lang)

let private setBooleanOfProperty (name: string): unit =
    setOrDefault name (fun p -> setBooleanOfName name (p.GetBool name))

// Missing or invalid: as reverseScroll, set before (ReverseKeys)
let private setReverseHorizontalOfProperty (): unit =
    let name = DataID.reverseHorizontalScroll
    let b =
        try prop.GetBool name
        with e when isInvalidValue e -> isReverseVerticalScroll ()
    setBooleanOfName name b

let private setNumberOfProperty (name:string) (low:int) (up:int) =
    setOrDefault name (fun p ->
        let n = p.GetInt name
        Debug.WriteLine(sprintf "setNumberOfProperty: %s: %d" name n)
        if n < low || n > up then
            raise (ArgumentOutOfRangeException(name, "Number out of bounds"))

        setNumberOfName name n)

let private getSelectedPropertiesPath () =
    Properties.getPath (getSelectedProperties())

// What is known of a file of the properties (the settings, or their excluded programs): whether it
// has been read (loaded: its changes are stored), and why it could not be read, or written, the
// last time. Not one of loaded or not: a Reload that fails leaves the properties loaded (still
// stored) with its error, and the excluded programs not read at a Reload keep their store's error.
type private FileState =
    { mutable loaded: bool
      mutable loadError: exn option
      mutable storeError: exn option }

    // Why its changes are not stored: the store's error, else the load's
    member self.UnstoredReason = self.storeError |> Option.orElse self.loadError

// The properties file: not loaded if it could not be read (e.g. locked), then its settings are not
// stored. Its errors are told in the settings dialog, and cleared by a load that succeeds.
let private propertiesFile = { loaded = false; loadError = None; storeError = None }

let private currentSettings () =
    let p = Properties.Properties()
    setSettings p
    p

// Installs the hooks again, to be first in the chain again (the newest hook is called first): after
// a resume or an unlock (SessionEvents), when mouse software can install its hook again (e.g.
// X-Mouse Button Control). It is then called first, blocks the buttons it remaps and injects others,
// and W10Wheel ignores injected input: no mouse trigger works any more. Also when Pause is
// turned off: the way to do it by hand (e.g. after that software was turned off and on). If the
// mouse hook cannot be installed now, the old one stays. None is installed while paused (none to
// replace): it is installed when the pause ends (resumeMouseHook). Not after the hooks have been
// removed for the exit.
let private reinstallMouseHook () =
    // On the input thread, which the hook is called on
    InputThread.invoke (fun () ->
        if WinHook.reinstallMouseHook () = Some true then
            mouseHookLost ())

let private reinstallKeyboardHook () =
    if isKeyboardTrigger() then
        setKeyboardHookOf true
        // Not installed where there was none (at the end of a pause): turned off as at a load,
        // not stored (setKeyboardHookOf), and shown by the settings dialog (nothing loaded: a
        // number being typed kept)
        if not (Volatile.Read(&keyboardHook.contents)) then
            refreshSettingsLater()

let reinstallHooks () =
    Debug.WriteLine("reinstallHooks")
    if not (WinHook.isClosed ()) then
        reinstallMouseHook ()
        reinstallKeyboardHook ()

// How many times the mouse hook is tried at the end of a pause, and the wait in between
let private RESUME_HOOK_TRIES = 3
let private RESUME_HOOK_RETRY_MS = 100

// Before Pause is turned off (Pause.Mode): the mouse hook, removed while paused, installed again
// (up to RESUME_HOOK_TRIES times), as a new one at startup: it sees no button held from before (the
// buttons' records were forgotten when the pause started, see onPauseOn), their ups pass. Not
// paused, the one installed is replaced (reinstallMouseHook: the way to be first in the chain again
// by hand). The error if it could not be installed: the pause goes on (Pause.Mode shows it). Not
// after the hooks have been removed for the exit (nothing installed then, None).
resumeMouseHook <- (fun () ->
    InputThread.invoke (fun () ->
        if WinHook.isMouseHooked () then
            reinstallMouseHook ()
            None
        else
            let rec install n =
                match WinHook.setMouseHook () with
                | Some err when n > 1 ->
                    Debug.WriteLine("resumeMouseHook: " + err)
                    Thread.Sleep(RESUME_HOOK_RETRY_MS)
                    install (n - 1)
                | res -> res
            install RESUME_HOOK_TRIES))

// Turned on: the mouse hook removed after the state has been reset (Pause.SetModeCore), with the
// keyboard hook. Turned off: the mouse hook has been installed again before (resumeMouseHook), the
// keyboard hook is.
onPauseSet <- (fun b ->
    if b then
        InputThread.invoke WinHook.unhookMouse
        setKeyboardHookOf false
    else
        reinstallKeyboardHook ())

// The default values are kept (defaultProp) once, before the first load: not after a load that
// failed (not loaded again), the settings are not the default values then
let mutable private defaultSaved = false

// Read again after a restart as administrator (Program.checkDoubleLaunch): cleared first, or the
// keys removed from the file since the first read would stay
let loadPropertiesFileOnly (): unit =
    prop.Clear()
    try
        prop.Load(getSelectedPropertiesPath(), true)
    with
        | _ -> ()

let private languageWithProp () =
    prop.GetPropertyOption(DataID.uiLanguage) |> Option.defaultValue (getUILanguage())

let convLangWithProp (msg: string) =
    let lang = languageWithProp ()
    Debug.WriteLine((sprintf "convLangWithProp: lang:[%s], msg:[%s]" lang msg))
    Locale.convLang lang msg

let openReadmeWithProp () =
    Dialog.shellOpen (Locale.readmeUrl (languageWithProp ()))

// Before loadProperties (from loadPropertiesFileOnly): whether to ask at startup to restart as
// administrator. True if missing or invalid (the default).
let isAdminCheckWithProp () =
    match prop.GetPropertyOption(DataID.adminCheck) with
    | Some s ->
        match Boolean.TryParse(s) with
        | true, b -> b
        | _ -> true
    | None -> true

// Do not ask again (at startup, before loadProperties): adminCheck false written in the file of the
// selected properties at once, its other lines kept as storeProperties keeps them (which would
// write the default values of the other settings, not loaded yet). A new file of Default has all the
// settings, as at a first store (no file to load: their default values, those running). That of other
// properties, deleted during the question, is not written again (see storeProperties). Read by the
// load after. If it could not be written (e.g. a read-only file), it is asked again at the next startup.
let storeNoAdminCheck () =
    try
        let path = getSelectedPropertiesPath()
        if File.Exists(path) then
            let file = Properties.Properties()
            file.SetBool(DataID.adminCheck, false)
            file.Update(path, [DataID.adminCheck])
        elif getSelectedProperties() = Properties.DEFAULT_DEF then
            let file = currentSettings ()
            file.SetBool(DataID.adminCheck, false)
            file.Store(path)
    with
        | e -> Debug.WriteLine("storeNoAdminCheck: " + e.Message)

// Applies the settings in prop (a load, or a reset to the default values). The error of the keyboard
// hook if it could not be installed, not shown here (tryKeyboardHookOf): nothing else is handled on
// this thread until all is applied, no message box is shown in between.
let private applyProperties (): string option =
    setTriggerOfProperty()
    setAccelOfProperty()
    setCustomAccelOfProperty()
    setPriorityOfProperty()
    setVKCodeOfProperty()
    setVhAdjusterMethodOfProperty()
    setUILanguageOfProperty()
    setNotchSoundTypeOfProperty()

    BooleanNames |> Array.filter (fun n -> n <> DataID.reverseHorizontalScroll) |> Array.iter setBooleanOfProperty
    setReverseHorizontalOfProperty()
    let hookError = tryKeyboardHookOf (Volatile.Read(&keyboardHook.contents))

    Debug.WriteLine("setNumberOfProperties")
    let setNum = setNumberOfProperty
    setNum DataID.pollTimeout 50 500
    setNum DataID.scrollLocktime 150 500
    setNum DataID.verticalThreshold 0 500
    setNum DataID.horizontalThreshold 0 500
    setNum DataID.verticalScrollSpeed ProgramSettings.SPEED_LOW ProgramSettings.SPEED_UP
    setNum DataID.horizontalScrollSpeed ProgramSettings.SPEED_LOW ProgramSettings.SPEED_UP

    setNum DataID.wheelDelta 10 500
    setNum DataID.vWheelMove 10 500
    setNum DataID.hWheelMove 10 500

    setNum DataID.firstMinThreshold 1 10
    setNum DataID.switchingThreshold 10 500

    setNum DataID.notchSoundVolume 1 100
    setNum DataID.inertialScrollStrength 1 10
    setNum DataID.dragThreshold 0 500

    // The scroll settings are read when scroll mode starts (Windows.initScroll): a scroll in
    // progress (Reload, switching properties) ends once they are set, so that the new ones
    // apply from the next (also one started meanwhile, on the input thread). Not if the file could
    // not be read: the settings have not changed. The mouse triggers' has ended already if the
    // trigger changed (changeTrigger), and the keyboard trigger's if its key changed or its hook was
    // turned off or lost (tryKeyboardHookOf). Their trigger's up (and the trigger key's repeats) are
    // still suppressed.
    exitScrollMode()
    hookError

let private saveDefaults () =
    if not defaultSaved then
        setSettings defaultProp
        defaultSaved <- true

// Set by EventWaiter (setOfferEW): a double trigger's wait for a down at a point excluded now
// ends, its down resent (EventWaiter.endIfExcluded)
let mutable private endWaitIfExcluded: unit -> unit = ignore
let setEndWaitIfExcluded f = endWaitIfExcluded <- f

// EventWaiter: the double trigger's wait in progress ended, its down resent
let mutable private endWait: unit -> unit = ignore
let setEndWait f = endWait <- f

// The settings of the devices (DeviceSettings), common to all the properties: at startup only, not by a
// load of the properties
let loadDevices (): unit =
    DeviceSettings.load ()
    InputThread.invoke Remap.devicesChanged

// The devices connected read again, after a resume or an unlock (SessionEvents)
let refreshDevices (): unit = InputThread.invoke Devices.refresh

// Whether the device of an ID is used for scrolling, set by the settings dialog (stored by
// storeProperties). Scroll mode and the double trigger's wait end: they were started with the devices
// as they were.
let private setDeviceScroll (id: string) (b: bool): unit =
    InputThread.invoke (fun () ->
        endWait ()
        exitScrollMode ()
        DeviceSettings.setScroll id b
        // The trigger takes its button or not any more: its mapping may stop or work again (the remap
        // dialog is told too: Devices.setChanged)
        Remap.devicesChanged ())

// A list of programs of the properties (ProgramList, or ProgramSettingsList), in a file of its own
// (Properties.getListPath with ext), as it was read from it, or last stored: written when they
// differ (storeList). Its file not found: the defaults. If the file could not be read (not loaded,
// e.g. locked by another program): none (kept at a Reload, see loadList), and its changes are not
// stored (they would replace the file), which the settings dialog tells (notRead, notSaved).
type private ProgramListFile =
    { // The lines of the file for the list as it runs, and the list set from lines
      get: unit -> string[]
      set: string[] -> unit
      ext: string
      defaults: string[]
      // Run on the input thread with the list set by a load (or by Reset to defaults), in the same step
      onLoad: unit -> unit
      notRead: string
      notSaved: string
      file: FileState
      mutable stored: string[]
      // Set by Reset to defaults: the file is written (deleted) even if the list is as it was read,
      // as the properties file is: it may have been edited or made outside W10Wheel since. Reset
      // when it has been, or when other properties are loaded.
      mutable rewrite: bool
      // The properties whose list runs (loadList), None before the first load
      mutable name: string option }

    member self.Path (name: string) = Properties.getListPath self.ext name

    // Its changes are not stored yet (or could not be)
    member self.Unstored = self.rewrite || self.get () <> self.stored

    // Set by a load, or by Reset to defaults
    member self.Load (lines: string[]) =
        InputThread.invoke (fun () ->
            self.set lines
            self.onLoad ())

let private newListFile get set ext defaults onLoad notRead notSaved =
    { get = get; set = set; ext = ext; defaults = defaults; onLoad = onLoad; notRead = notRead; notSaved = notSaved
      file = { loaded = false; loadError = None; storeError = None }
      stored = [||]; rewrite = false; name = None }

// The excluded programs: none by default. Set by a load with the double trigger's wait ended where
// excluded now and scroll mode left, as one step on the input thread. applyProperties has left
// scroll mode, but a trigger pressed since (the input thread runs between the steps of a load) was
// handled with the list running then: its scroll would go on, and its wait start one, in a program
// excluded now.
let private exclusionsFile =
    newListFile getExcludedPrograms setExcludedPrograms Properties.EXCLUSIONS_EXT [||]
                (fun () -> endWaitIfExcluded (); exitScrollMode ())
                "The exclusions file could not be read: changes are not saved"
                "The changes could not be saved to the exclusions file"

// The programs sent the horizontal scroll as WM_HSCROLL: Explorer by default (its file not found).
// An empty list is written (an empty file), not deleted: Explorer removed stays removed. Set as it
// is: the window scrolled is found when scroll mode starts (Windows.initHScroll).
let private hScrollFile =
    newListFile getHScrollPrograms setHScrollPrograms Properties.HSCROLL_EXT
                [| Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe") |]
                ignore
                "The H-Scroll Compatibility file could not be read: changes are not saved"
                "The changes could not be saved to the H-Scroll Compatibility file"

// The settings of the programs: none by default. Set by a load with scroll mode left, as the excluded
// programs are: a scroll started since applyProperties has left it would keep the settings of the
// list running then until it ends.
let private programSettingsFile =
    newListFile (fun () -> ProgramSettings.toLines programSettings.Programs)
                (fun lines -> programSettings.SetPrograms (ProgramSettings.parse lines))
                Properties.PROGRAMS_EXT [||]
                (fun () -> exitScrollMode ())
                "The program settings file could not be read: changes are not saved"
                "The changes could not be saved to the program settings file"

// The lists of the properties, in this order (e.g. the lists written by addProperties)
let private programListFiles = [ exclusionsFile; hScrollFile; programSettingsFile ]

// With the properties of name (applyLoaded: they are loaded). If the file cannot be read (e.g.
// being written by an editor, or scanned), at a Reload (the same properties): the list running is
// kept, as Reload keeps the settings when the properties file cannot be read (they were in the
// list until then), and its changes are not stored until the file is read again (as stored: the
// same). Else none (startup, a switch: those running are of other properties).
// written: the list just written in the file (addProperties), taken as it is, not read again.
let private loadList (f: ProgramListFile) (name: string) (written: string[] option) =
    // Read first, here (the UI thread): the input thread goes on meanwhile, with the list running
    let read =
        try
            Ok(match written with
               | Some ps -> ps
               | None -> Properties.readList (f.Path name) f.defaults)
        with e ->
            Error e
    match read with
    | Ok paths ->
        f.file.storeError <- None
        f.rewrite <- false
        f.Load paths
        f.file.loaded <- true
        f.file.loadError <- None
        // As they run (e.g. the duplicates dropped): not written again until changed
        f.stored <- f.get ()
    | Error e ->
        Debug.WriteLine(sprintf "loadList (%s): %s" f.ext e.Message)
        f.file.loaded <- false
        f.file.loadError <- Some e
        if f.name <> Some name then
            f.file.storeError <- None
            f.rewrite <- false
            f.Load [||]
            f.stored <- [||]
    f.name <- Some name

// With the settings (storeProperties), for the properties of name: only if they have been loaded and
// have changed. The whole file written, or deleted if the list is the defaults.
let private storeList (f: ProgramListFile) (name: string) =
    let current = f.get ()
    if f.file.loaded && f.Unstored then
        try
            Properties.writeList (f.Path name) f.defaults current
            f.stored <- current
            f.rewrite <- false
            f.file.storeError <- None
        with
            | e ->
                f.file.storeError <- Some e
                Debug.WriteLine(sprintf "storeList (%s): %s" f.ext (e.ToString()))
    elif f.file.loaded then
        // As stored (e.g. a change that could not be stored, undone): nothing is left not stored
        f.file.storeError <- None

// The changes of a list are not stored yet (or could not be)
let private listsUnstored () =
    programListFiles |> List.exists (fun f -> f.Unstored)

let private loadLists (name: string) (writtenLists: string[] list option) =
    programListFiles |> List.iteri (fun i f ->
        loadList f name (writtenLists |> Option.map (fun ls -> List.item i ls)))

// The settings of prop applied, and loaded: stored from now on (those changed since, see
// storeProperties), the errors cleared. The lists of programs of the properties read too
// (writtenLists: those just written, in the order of programListFiles). The error of the keyboard
// hook, to be shown (applyProperties).
let private applyLoaded (writtenLists: string[] list option): string option =
    propertiesFile.loaded <- true
    propertiesFile.loadError <- None
    propertiesFile.storeError <- None
    Debug.WriteLine("Start load")
    let hookError = applyProperties ()
    storedSettings <- currentSettings ()
    loadLists (getSelectedProperties()) writtenLists
    hookError

// The switches of the properties under way, and the errors of a load being shown (or to be: the
// keyboard hook, the file not read at startup): the properties are not switched from outside the
// settings dialog meanwhile (isSwitchBlocked). Counted: they may overlap (e.g. the errors of two
// loads). On the UI thread.
let mutable private switchHolds = 0

// Held from now until what is returned is called (once: again does nothing)
let private holdSwitch (): unit -> unit =
    switchHolds <- switchHolds + 1
    let held = ref true
    fun () ->
        if held.Value then
            held.Value <- false
            switchHolds <- switchHolds - 1

// The error of a load shown (showError) by show (later, e.g. once the settings dialog is refreshed):
// the switches held from now until it is closed. Not shown once the exit is asked (e.g. by the
// Restart Manager): the exit would wait for its answer.
let private showLoadErrorWith (show: (unit -> unit) -> unit) (showError: unit -> unit) =
    let release = holdSwitch ()
    try
        show (fun () ->
            try
                if not (isExitRequested ()) then showError ()
            finally
                release ())
    with
        | _ ->
            release ()
            reraise ()

// The error of the keyboard hook of the load at startup, shown by showStartupLoadError
let mutable private startupHookError: string option = None

// The properties of name read: Error if they cannot be (e.g. locked by another program). Default may
// have no file yet: empty (all the settings have their default values, see setOrDefault). The others
// must exist (e.g. deleted outside W10Wheel, still in the list of the settings dialog, also while
// they are read): they would be loaded with the default values, and written again with them.
let private readProperties (name: string): Result<Properties.Properties, exn> =
    let p = Properties.Properties()
    let path = Properties.getPath name
    try
        p.Load(path, true)
        Ok p
    with
        | :? FileNotFoundException when name = Properties.DEFAULT_DEF -> Ok p
        | :? FileNotFoundException ->
            Error(FileNotFoundException(sprintf "%s: %s" (convLang "Properties does not exist") name, path))
        | e -> Error e

// At startup: the file of the selected properties read in prop (again after loadPropertiesFileOnly:
// it may have been edited while the question of the administrator was shown) and applied. Not loaded
// if it could not be read (e.g. locked, or deleted then, see readProperties): the settings (the default values) are not stored until a
// load succeeds, or they would overwrite the file; their changes are not stored (see
// switchProperties). The lists of programs are loaded all the same, and stored: they have files of
// their own (the programs excluded stay so). Reload and a switch load only what they could read
// (tryLoadProperties).
let loadProperties (): unit =
    saveDefaults ()
    propertiesFile.loaded <- false
    startupHookError <- None
    prop.Clear()
    match readProperties (getSelectedProperties()) with
    | Ok p ->
        prop.CopyFrom(p)
        try
            startupHookError <- applyLoaded None
        with
            | e -> Debug.WriteLine("load: " + (e.ToString()))
    | Error e ->
        propertiesFile.loadError <- Some e
        // The settings running: those changed from now on are not stored
        storedSettings <- currentSettings ()
        loadLists (getSelectedProperties()) None
        Debug.WriteLine("load: " + (e.ToString()))

// The properties of name selected and loaded from what has been read of them (p): in prop (the
// keys of the previous file not kept, they would be stored in this file), applied. The error of the
// keyboard hook is shown at the end, once the settings dialog is refreshed: shown before, a number
// being typed in it would be set (its box loses the focus) and stored in the properties loaded.
let private loadReadWith (name: string) (p: Properties.Properties) (writtenLists: string[] list option) =
    Debug.WriteLine("loadRead: " + name)
    saveDefaults ()
    setSelectedProperties name
    prop.CopyFrom(p)
    let hookError =
        try
            applyLoaded writtenLists
        with
            | e ->
                Debug.WriteLine("load: " + (e.ToString()))
                None
    // The tip of the tray icon has the name of the properties
    notifyIcon.Text <- getTrayText Pause.Mode
    match hookError with
    | Some err -> showLoadErrorWith refreshSettingsDialogThen (fun () -> showKeyboardHookError err)
    | None -> refreshSettingsDialog()

let private loadRead (name: string) (p: Properties.Properties) =
    loadReadWith name p None

// The properties of name selected and loaded if they can be read. Else nothing changes (the
// selected properties, their settings, their changes not stored) and why is returned.
let private tryLoadProperties (name: string): exn option =
    match readProperties name with
    | Ok p -> loadRead name p; None
    | Error e -> Some e

// The settings changed since they were loaded or stored (current: as running). Some together, also
// if only one has changed: the thresholds and the multipliers of the custom table, one written alone
// could be of another length than the other in the file (e.g. a row added there, and the multipliers
// changed in W10Wheel); the two reverse scrolls, the vertical one written alone would change the
// horizontal one too in a file without it.
let private changedSettings (current: Properties.Properties) =
    let changed = current.Keys |> List.filter (fun k -> current.GetPropertyOption k <> storedSettings.GetPropertyOption k)
    let others =
        [ CustomTableKeys; ReverseKeys ]
        |> List.filter (List.exists (fun k -> List.contains k changed))
        |> List.concat
        |> List.filter (fun k -> not (List.contains k changed) && (current.GetPropertyOption k).IsSome)
    changed @ others

// Only the settings changed since they were loaded (or stored) are written, in the file as it is
// now: what was edited in it meanwhile (other settings too), its other keys (e.g.
// customAccelThreshold), its comments and the order of its lines are kept. A setting changed in
// both is written. The file of Default not found is written with all the settings once one has
// changed (the first store), not before (e.g. switched to other properties, nothing changed).
// Other properties exist when they are loaded (see tryLoadProperties): their file not
// found has been renamed or deleted outside W10Wheel since. It is not written again (it would
// come back under the old name, without the comments and the custom table): if settings have
// changed, they are not stored, which is told (switching and restarting as administrator ask). Not
// stored if the properties could not be loaded (the settings would be those of other properties, or
// defaults). The lists of programs are stored too, in their files (storeList), whether the
// settings could be loaded and written or not; not for other properties whose file is not found
// (their lists would remain without them). The settings of the devices too, common to all.
let storeProperties () =
    DeviceSettings.store ()
    try
        let name = getSelectedProperties()
        let path = Properties.getPath name
        let exists = File.Exists(path)
        if exists || name = Properties.DEFAULT_DEF then
            for f in programListFiles do storeList f name
        if not propertiesFile.loaded then
            Debug.WriteLine("Not loaded properties")
        else
            let current = currentSettings ()
            let changed = changedSettings current
            if not exists && name <> Properties.DEFAULT_DEF then
                let notFound () = FileNotFoundException(sprintf "%s: %s" (convLang "Properties does not exist") name, path)
                // The lists changed are not stored either (not for these properties): told as their
                // error, also if only they have changed (none if they are as stored)
                for f in programListFiles do
                    f.file.storeError <- if f.Unstored then Some(notFound ()) else None
                if not changed.IsEmpty then
                    raise (notFound ())
            if changed.IsEmpty then
                Debug.WriteLine("Not changed properties")
            elif exists then
                current.Update(path, changed)
            else
                Debug.WriteLine("First write properties")
                current.Store(path)
            storedSettings <- current
            propertiesFile.storeError <- None
    with
        | e ->
            propertiesFile.storeError <- Some e
            Debug.WriteLine("store: " + (e.ToString()))

// Reload, --sendReloadProp: the file of the selected properties read again. If it cannot be (e.g.
// locked), nothing changes: the settings stay as they are (still stored, if they were loaded), with
// a number being typed and a change waiting to be stored, and why is returned. The settings dialog
// tells it at its bottom; only Reload shows it (--sendReloadProp: nothing has changed).
let private tryReloadProperties (): exn option =
    let error = tryLoadProperties (getSelectedProperties())
    if error.IsSome then
        propertiesFile.loadError <- error
        refreshSettingsLater ()
    error

let reloadProperties () =
    tryReloadProperties () |> ignore

let private openPropertiesDir () =
    Dialog.shellOpen Properties.USER_DIR

let private DEFAULT_DEF = Properties.DEFAULT_DEF

// Why a name cannot be a part of a file name (see Properties.getPath), None if it can: one reason,
// on one line under the box of askText. Not Default whatever its case (a name only differing in
// case would be confused with it), nor a command (--). An empty name too (askText does not show it).
let private whyNotFileName (name: string): string option =
    if String.IsNullOrWhiteSpace(name) || name.Trim() <> name then
        Some "Spaces at either end cannot be used"
    elif name.StartsWith("--") then
        Some "Cannot start with --"
    elif String.Equals(name, DEFAULT_DEF, StringComparison.OrdinalIgnoreCase) then
        Some "Default cannot be used"
    elif name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 then
        Some "Contains characters not allowed in file names"
    else
        None

let private isValidPropertiesName (name: string) =
    (whyNotFileName name).IsNone

// Why a name cannot be used for new properties, checked as it is typed (and again after OK)
let private whyInvalidPropertiesName (name: string) =
    match whyNotFileName name with
    | Some why -> Some why
    | None when Properties.exists name -> Some "Properties of this name already exist"
    | None -> None

// A message of an action of the settings dialog, modal to and centered on it (owner: null if it is
// not shown, see Host.showTaskDialog)
let private showMessage (icon: TaskDialogIcon) (owner: IWin32Window) (heading: string) (text: string) =
    let page = TaskDialogPage(Caption = AppDef.PROGRAM_NAME_NET, Icon = icon, Heading = heading, Text = text)
    page.Buttons.Add(TaskDialogButton.OK)
    Host.showTaskDialog owner page |> ignore

let private showError (owner: IWin32Window) (heading: string) (e: exn) =
    showMessage TaskDialogIcon.Error owner heading e.Message

// The new properties are a copy of the selected ones (see below), and selected. ask: their name, None
// if canceled.
let private addPropertiesWith (ask: unit -> string option) =
    let res = ask ()

    try
        res |> Option.iter (fun name ->
            if isValidPropertiesName name then
                storeProperties()
                // A copy of the file (its comments, its other keys) with the settings running, those
                // shown: also those not stored (e.g. a read-only file, properties not loaded), or
                // edited in the file and not reloaded (the file's would be copied); all the settings
                // if the selected properties have no file (e.g. Default not stored yet). Complete
                // before the new file is made, which is held until the Add is done (see
                // Properties.NewFile): made by another program since the name was checked, it is not
                // replaced, and the Add fails as for a name that exists. Then loaded as by a switch:
                // the same settings, and the other keys of the file (e.g. the custom table) applied.
                let path = Properties.getPath name
                let current = currentSettings ()
                let lines =
                    let src =
                        try Some(File.ReadAllLines(getSelectedPropertiesPath()))
                        with :? FileNotFoundException | :? DirectoryNotFoundException -> None
                    match src with
                    | Some l -> current.UpdatedLines(l, current.Keys)
                    | None -> current.StoreLines()
                let newFile =
                    try
                        Properties.NewFile.Create(path, lines)
                    with
                        | Properties.FileExists _ ->
                            raise (IOException(sprintf "%s: %s" (convLang "Properties of this name already exist") name))
                let lists = programListFiles |> List.map (fun f -> f.get ())
                try
                    // The lists of programs running too (the defaults: the file of earlier
                    // properties of this name, deleted outside W10Wheel, is deleted)
                    List.iter2 (fun (f: ProgramListFile) l -> Properties.writeList (f.Path name) f.defaults l)
                               programListFiles lists
                with
                    | _ ->
                        // Not left half made (e.g. a list could not be written): the properties
                        // file made by this Add is deleted (that file, held since: nothing else can
                        // be at its path), they can be added again. A list written is left: it is
                        // replaced if properties of this name are added again.
                        newFile.Discard()
                        reraise ()
                newFile.Dispose()
                // Loaded from what was written, not read again from the files (released now: another
                // program could have them open meanwhile, e.g. scanning the exclusions file)
                let p = Properties.Properties()
                p.LoadLines(lines)
                loadReadWith name p (Some lists)
            else
                Dialog.errorMessage (sprintf "%s: %s" (convLang "Invalid Name") name) (convLang "Name Error")
        )
    with
        | e -> Dialog.errorMessageE e

let private addProperties (owner: IWin32Window) =
    addPropertiesWith (fun () ->
        SettingsForm.askText owner convLang (convLang "Add Properties") (convLang "Properties Name")
                             whyInvalidPropertiesName)

// The confirmation of an action that cannot be undone, modal to and centered on owner (the settings
// dialog, null if it is not shown): its button says what it does, and Cancel is the default (Enter
// does not do it by mistake)
let private confirmWith (icon: TaskDialogIcon) (owner: IWin32Window) (heading: string) (text: string) (actionText: string) =
    let page = TaskDialogPage(Caption = AppDef.PROGRAM_NAME_NET, Icon = icon,
                              Heading = heading, Text = text, AllowCancel = true)
    let action = TaskDialogButton(actionText)
    let cancel = TaskDialogButton(convLang "Cancel")
    page.Buttons.Add(action)
    page.Buttons.Add(cancel)
    page.DefaultButton <- cancel
    Host.showTaskDialog owner page = action

let private confirm = confirmWith TaskDialogIcon.Warning

// The name of properties as shown: only Default is translated
let private shownPropertiesName name =
    if name = DEFAULT_DEF then convLang name else name

// The names of the properties to choose from (the settings dialog, the tray menu), Default first.
// Only it and the selected ones if the folder cannot be read. Not the selected ones if their file
// has been deleted outside W10Wheel.
let private propertiesNames (): string list =
    DEFAULT_DEF ::
        (try
            Properties.getPropFiles () |> Array.map Properties.getUserDefName |> List.ofArray
         with
            | e ->
                Debug.WriteLine("propertiesNames: " + e.Message)
                [ getSelectedProperties() ] |> List.filter (fun name -> name <> DEFAULT_DEF))

// At startup, once the hooks are installed (Program.main): the error of the properties that could not
// be read (loadProperties), shown from the message loop. W10Wheel runs with the default settings
// then, and does not store them: nothing else would tell it until the settings dialog is opened. Not
// if Exit has been asked meanwhile (e.g. by the Restart Manager): the exit would wait for its answer.
// The error of the keyboard hook too, if they could be read.
let showStartupLoadError () =
    let show = showLoadErrorWith InputThread.postUI
    startupHookError |> Option.iter (fun err -> show (fun () -> showKeyboardHookError err))
    startupHookError <- None
    propertiesFile.loadError |> Option.iter (fun e ->
        show (fun () ->
            showErrorInFront (sprintf "%s: %s\n\n%s" (convLang "The properties file could not be read")
                                      (shownPropertiesName (getSelectedProperties())) e.Message)))

// The files of the lists of programs, whose errors are told: those whose changes are left first
// (not one only not read, unchanged), each in its order
let private listFilesUnstoredFirst () =
    programListFiles |> List.sortBy (fun f -> not f.Unstored)

// Why the changes left are not stored: of the settings first if some are left (settingsUnstored),
// else of the lists of programs (an error of the properties file may be older, e.g. a Reload that
// failed). The store's error of a file, else its load's.
let private unstoredReason (settingsUnstored: bool): exn option =
    let ofSettings = propertiesFile.UnstoredReason
    let ofLists = listFilesUnstoredFirst () |> List.tryPick (fun f -> f.file.UnstoredReason)
    if settingsUnstored then ofSettings |> Option.orElse ofLists else ofLists |> Option.orElse ofSettings

// The warning of a list of programs: its file could not be read, or written
let private listStatus (f: ProgramListFile): string option =
    if not f.file.loaded then Some f.notRead
    elif f.file.storeError.IsSome then Some f.notSaved
    else None

// What the settings dialog tells (a warning, in English) instead of the hint that the changes are
// stored: the properties could not be read (Reload again), or written (e.g. a read-only file: tried
// again at the next change). None if all is stored.
let private storeStatus (): string option =
    let ofLists = listFilesUnstoredFirst () |> List.tryPick listStatus
    if not propertiesFile.loaded then
        Some "The properties file could not be read: changes are not saved"
    // Before a Reload that failed: the changes made after it are not stored
    elif propertiesFile.storeError.IsSome then
        Some "The changes could not be saved to the properties file"
    // The files of the lists of programs: also seen from the other pages (e.g. Reset to defaults).
    // Before a Reload that failed too: their changes are not stored.
    elif ofLists.IsSome then
        ofLists
    elif (DeviceSettings.getStoreError ()).IsSome then
        Some "The changes could not be saved to the devices file"
    elif propertiesFile.loadError.IsSome then
        // Reload: the settings are those before, still stored
        Some "The properties file could not be read"
    else
        None

// After storeProperties, before leaving the selected properties: true if no setting changed in them
// is left not stored, else whether to go on and lose them (e.g. a read-only file, or properties not
// loaded), asked with why they could not be stored. withDevices: also the settings of the devices (not
// those of the properties: kept by a switch of them). lossText: what is lost, actionText: the button
// of the action; modal to owner (the settings dialog).
let private confirmUnstoredLoss (owner: IWin32Window) (withDevices: bool) (lossText: string) (actionText: string) =
    let settingsUnstored = not (changedSettings (currentSettings ())).IsEmpty
    let ofProperties = settingsUnstored || listsUnstored ()
    if not ofProperties && not (withDevices && DeviceSettings.isUnstored ()) then
        true
    else
        let reason = if ofProperties then unstoredReason settingsUnstored else DeviceSettings.getStoreError ()
        let why = reason |> Option.map (fun e -> e.Message + "\n")
        confirm owner (convLang "The changes could not be saved")
                ((Option.defaultValue "" why) + convLang lossText) (convLang actionText)

// From the settings dialog (owner): W10Wheel started as administrator, then this one exits as by
// Exit (the hooks removed, the lock released: the new one waits for it; the properties are stored
// before, see below). UAC is waited for on another thread: the UI thread goes on meanwhile (the tray
// menu, the dialogs painted), the hooks run on the input thread anyway.
// Set while UAC is answered (on the UI thread): pressed again meanwhile, the button would start a
// second instance as administrator, which would wait for the lock and then fail (double launch)
let mutable private restarting = false

let private restartAsAdminWith (owner: IWin32Window) (openArg: string option) =
    if not restarting then
        restarting <- true
        // The button grayed until the answer (nothing is loaded: a number being typed is kept)
        refreshSettingsLater()
        refreshRemapAdmin()
        // Stored first: the new instance reads them (again when this one has exited, which does not
        // store them). If some could not be (e.g. a read-only file), the new one would load the file
        // without them: asked as when switching.
        storeProperties()
        if not (confirmUnstoredLoss owner true "Restarting loses the changes that could not be saved."
                                    "Restart as administrator") then
            restarting <- false
            refreshSettingsLater()
            refreshRemapAdmin()
        else
            let ui = SynchronizationContext.Current
            Tasks.Task.Run(fun () ->
                let res = startAsAdmin openArg
                ui.Post((fun _ ->
                    match res with
                    | AdminStarted -> exitAction ()
                    | AdminCanceled
                    | AdminFailed _ ->
                        restarting <- false
                        refreshSettingsLater()
                        refreshRemapAdmin()
                        match res with
                        | AdminFailed e -> Dialog.errorMessageE e
                        | _ -> ()), null)) |> ignore

let private restartAsAdmin (owner: IWin32Window) =
    restartAsAdminWith owner (Some OPEN_SETTINGS_ARG)

// The auto start (AutoStart) as shown in the General page: read when the settings dialog is shown
// or activated and after a change, not at each refresh (Task Scheduler is asked, some
// milliseconds). Not read when W10Wheel is not running as administrator: nothing can be changed
// then, and the task may not be readable (access denied).
let mutable private autoStartStatus: Result<AutoStart.Status, exn> option = None

let private readAutoStartStatus () =
    autoStartStatus <-
        if isAdmin() then Some(try Ok(AutoStart.getStatus Environment.ProcessPath) with e -> Error e) else None

// The state compared: an error as any error (its exception is new each time)
let private autoStartKey (status: Result<AutoStart.Status, exn> option) =
    status |> Option.map (Result.mapError ignore)

// The state as the dialog last showed it (autoStartNote, at each refresh). Compared to what is read,
// not to what was read last: that may not have been shown (e.g. read before Show, which does not
// refresh a dialog already shown, as when it is opened again from the tray).
let mutable private autoStartShown: Result<AutoStart.Status, unit> option = None

// Read again, and the dialog refreshed (refresh) only if it does not show it
let private syncAutoStartStatus (refresh: unit -> unit) =
    readAutoStartStatus ()
    if autoStartKey autoStartStatus <> autoStartShown then refresh ()

// Registered for this program and started at sign-in (else turning it on repairs or updates it)
let private isAutoStartHere () =
    match autoStartStatus with
    | Some(Ok AutoStart.Registered) -> true
    | _ -> false

// The note under the switch, only when needed: the state is told by the switch (on while registered
// here). Why the switch is grayed first (not administrator: the state is not read), else a warning.
let private autoStartNote () =
    // Called at each refresh: what the dialog shows now (syncAutoStartStatus)
    autoStartShown <- autoStartKey autoStartStatus
    let note =
        match autoStartStatus with
        | _ when not (isAdmin()) -> Some(DialogParts.NoteKind.Info, "Available when W10Wheel is running as administrator")
        | Some(Ok(AutoStart.OtherW10Wheel _)) ->
            Some(DialogParts.NoteKind.Warning, "Registered for another W10Wheel.exe (turned on, it is replaced)")
        | Some(Ok AutoStart.Disabled) -> Some(DialogParts.NoteKind.Warning, "Disabled in Task Scheduler (turned on, it is enabled)")
        | Some(Ok AutoStart.Changed) -> Some(DialogParts.NoteKind.Warning, "Changed in Task Scheduler (turned on, it is repaired)")
        | Some(Error _) -> Some(DialogParts.NoteKind.Warning, "The task could not be read")
        | _ -> None
    note |> Option.map (fun (kind, text) -> kind, convLang text)

// Reading all the tasks takes a second or so (AutoStart.findOthers)
let private withWaitCursor (f: unit -> 'a) =
    let old = Cursor.Current
    Cursor.Current <- Cursors.WaitCursor
    try f () finally Cursor.Current <- old

// The other auto starts of W10Wheel found, before the confirmation of the registration (a dialog of
// its own: a warning, apart from what is registered), deleted as soon as Delete is pressed (the
// user has confirmed it). True if they are all deleted. Not registered without deleting them:
// W10Wheel would be started twice at sign-in (the second one only fails, as a double launch). If
// some cannot be deleted, it is told and nothing is registered (turned on again, those left are
// listed).
let private deleteExisting (owner: IWin32Window) (others: AutoStart.Found list) =
    let kind (found: AutoStart.Found) =
        match found with
        | AutoStart.ScheduledTask _ when AutoStart.isForAllUsers found -> "Task Scheduler (all users)"
        | AutoStart.ScheduledTask _ -> "Task Scheduler"
        | AutoStart.Shortcut _ when AutoStart.isForAllUsers found -> "Startup folder (all users)"
        | AutoStart.Shortcut _ -> "Startup folder"
        | AutoStart.RunValue _ when AutoStart.isForAllUsers found -> "Registry (Run, all users)"
        | AutoStart.RunValue _ -> "Registry (Run)"
    let lines =
        others |> List.map (fun f ->
            sprintf "%s: %s\n    %s" (convLang (kind f)) (AutoStart.location f) (AutoStart.command f))
    if confirmWith TaskDialogIcon.Warning owner (convLang "Existing auto starts were found")
           (convLang "W10Wheel cannot run twice: the existing ones are deleted."
            + "\n\n" + String.Join("\n", lines))
           (convLang "Delete") then
        let failed =
            others |> List.choose (fun f ->
                try
                    AutoStart.delete f
                    None
                with e -> Some(sprintf "%s: %s" (AutoStart.location f) e.Message))
        if not failed.IsEmpty then
            showError owner (convLang "Some auto starts could not be deleted") (exn (String.Join("\n", failed)))
        failed.IsEmpty
    else false

// The confirmation of registerAutoStart, once the other auto starts are found (others). The state
// read again by turnAutoStart after it.
let private confirmRegister (owner: IWin32Window) (others: AutoStart.Found list) =
    let exe = Environment.ProcessPath
    // Registered for another W10Wheel.exe (e.g. the Java version, or a copy in another folder):
    // the task is the same (taskName), replaced by the registration. Said as a replacement, with
    // what it runs now before this program (not among the existing ones to be deleted: nothing is
    // left to start W10Wheel twice). A task changed to run another program is Changed: repaired,
    // as a registration.
    let replaced =
        match autoStartStatus with
        | Some(Ok(AutoStart.OtherW10Wheel program)) -> Some program
        | _ -> None
    let intro, current =
        match replaced with
        | Some program ->
            convLang "The auto start registered for another W10Wheel.exe is replaced with this program." + "\n",
            sprintf "%s: %s\n" (convLang "Registered now") program
        | None -> "", ""
    // Not needed if the program is in Program Files already (only the administrators can change it)
    let folderNote =
        if AutoStart.isInProgramFiles exe then ""
        else "\n\n" + convLang "It starts without the confirmation of User Account Control: a folder that only administrators can change, such as Program Files, is recommended."
    let text =
        sprintf "%s%s\n\n%s%s: %s\n%s: %s%s"
            intro
            (convLang "W10Wheel starts as administrator when this user signs in (a task of Task Scheduler).")
            current (convLang "Program") exe (convLang "User") (AutoStart.shortUserName ()) folderNote
    let heading, action =
        if replaced.IsSome then "Replace the auto start?", "Replace"
        else "Register the auto start?", "Register"
    if (others.IsEmpty || deleteExisting owner others)
       && confirmWith TaskDialogIcon.Shield owner (convLang heading) text (convLang action) then
        try AutoStart.register exe
        with e -> showError owner (convLang "The auto start could not be registered") e

// Registered for this program (a task of Task Scheduler) after a confirmation. The state is read
// again first: the confirmation says what it does as it is now (e.g. a replacement, after a read
// that failed). If it cannot be read, neither what registering would do nor the other auto starts
// can be told: the error is shown before anything is deleted or confirmed (the switch can be turned
// on again, to try again). If it is registered here now (e.g. by another W10Wheel meanwhile), there
// is nothing to do.
// Else the other auto starts of W10Wheel are searched (a second or so): if any, they are deleted
// before (deleteExisting).
let private registerAutoStart (owner: IWin32Window) =
    let others =
        withWaitCursor (fun () ->
            readAutoStartStatus ()
            match autoStartStatus with
            | Some(Ok AutoStart.Registered) | Some(Error _) | None -> []
            | Some(Ok _) -> AutoStart.findOthers ())
    refreshSettingsLater ()
    match autoStartStatus with
    | Some(Error e) -> showError owner (convLang "The auto start could not be registered") e
    | Some(Ok AutoStart.Registered) | None -> ()
    | Some(Ok _) -> confirmRegister owner others

// The task of W10Wheel deleted after a confirmation (the other auto starts are left as they are).
// The state read again by turnAutoStart after it.
let private unregisterAutoStart (owner: IWin32Window) =
    if confirm owner (convLang "Unregister the auto start?")
               (convLang "The task of W10Wheel is deleted from Task Scheduler: W10Wheel is no longer started at sign-in.")
               (convLang "Unregister") then
        try AutoStart.unregister ()
        with e -> showError owner (convLang "The auto start could not be unregistered") e

// What the switch of the auto start was turned to, shown until the action is done (its questions,
// the search): it does not go back meanwhile (e.g. the dialog refreshed when it is activated again
// after a question)
let mutable private autoStartTurning: bool option = None

// The switch of the auto start turned on (registerAutoStart) or off (unregisterAutoStart). The state
// read again after it, also if it is canceled: the switch shows it.
let private turnAutoStart (owner: IWin32Window) (on: bool) =
    autoStartTurning <- Some on
    try
        if on then registerAutoStart owner else unregisterAutoStart owner
    finally
        autoStartTurning <- None
        readAutoStartStatus ()
        refreshSettingsLater ()

// The selected properties (not Default), then Default is selected
let private deleteProperties (owner: IWin32Window) =
    let name = getSelectedProperties()
    try
        if confirm owner (convLang "Delete these properties?")
                   (sprintf "%s: %s" (convLang "Properties") name) (convLang "Delete") then
            // Default read first: if it cannot be (e.g. locked), these properties are not deleted
            // (their settings would run as Default, and be written again as these properties)
            match readProperties DEFAULT_DEF with
            | Error e -> showError owner (convLang "The properties file could not be read") e
            | Ok p ->
                Properties.delete name
                // Not an error if one cannot be: a list left without its properties is replaced if
                // properties of this name are added again (addProperties)
                for f in programListFiles do
                    try File.Delete(f.Path name) with e -> Debug.WriteLine(sprintf "delete %s: %s" f.ext e.Message)
                loadRead DEFAULT_DEF p
    with
        | e -> Dialog.errorMessageE e

// The settings of the selected properties back to their default values (defaultProp), except the
// language: written into prop (the keys that are not settings stay, e.g. the custom accel table),
// applied as a load does, and stored. The lists of programs back to their defaults too.
let private resetToDefaults () =
    // prop has the values of the last load (storeProperties writes a copy of the file): the
    // current settings first, or the language changed since would be set back
    setSettings prop
    let keys =
        [DataID.firstTrigger; DataID.accelMultiplier; DataID.processPriority;
         DataID.targetVKCode; DataID.vhAdjusterMethod; DataID.notchSoundType]
        @ List.ofArray BooleanNames @ List.ofArray NumberNames
    keys |> List.iter (fun key -> prop.[key] <- defaultProp.GetProperty key)

    try
        // No error of the keyboard hook: it is off by default, only removed
        applyProperties () |> ignore
    with
        | e -> Debug.WriteLine("reset: " + (e.ToString()))
    // The lists of programs back to their defaults (no program excluded): their files deleted,
    // also if a list was as its defaults (the file may have been made since it was read)
    for f in programListFiles do
        f.Load f.defaults
        f.rewrite <- true
    // All the settings written (not only those changed in W10Wheel: one edited in the file and
    // not reloaded would stay), the other lines of the file kept. Not the custom table, which is
    // kept (not a setting reset): written only if it has been set since it was stored, else the
    // lines of the file stay (e.g. edited there and not reloaded).
    let stored = Properties.Properties()
    for k in CustomTableKeys do
        storedSettings.GetPropertyOption k |> Option.iter (fun v -> stored.[k] <- v)
    storedSettings <- stored
    storeProperties()
    refreshSettingsDialog()

let private resetSettings (owner: IWin32Window) =
    let text = sprintf "%s\n%s: %s" (convLang "The language and the custom table are kept.") (convLang "Properties")
                                    (shownPropertiesName (getSelectedProperties()))
    if confirm owner (convLang "Reset all the settings to their defaults?") text (convLang "Reset to defaults") then
        resetToDefaults ()

// The files chosen that are programs (.exe), and the others
let private splitPrograms (files: string[]): string[] * string[] =
    files |> Array.partition (fun f -> Path.GetExtension(f).Equals(".exe", StringComparison.OrdinalIgnoreCase))

// The programs to add to a list chosen in a file dialog titled title, modal to owner (the settings
// dialog): their paths, none if canceled. A shortcut is taken for its target (DereferenceLinks). A
// file chosen that is not a program all the same (its name typed, or a shortcut to a document: the
// dialog shows the shortcuts whatever the filter) is told and not added: it would never match.
let private askPrograms (title: string) (owner: IWin32Window) (): string[] =
    use d = new OpenFileDialog(Title = convLang title,
                               Filter = sprintf "%s (*.exe)|*.exe" (convLang "Programs"),
                               Multiselect = true, DereferenceLinks = true, CheckFileExists = true)
    let programs, others = splitPrograms (if d.ShowDialog(owner) = DialogResult.OK then d.FileNames else [||])
    if others.Length > 0 then
        // The first ones only: the dialog would be taller than the screen
        let shown = 10
        let more = others.Length - shown
        let lines = Array.append (Array.truncate shown others)
                                 (if more > 0 then [| String.Format(convLang "... and {0} more", more) |] else [||])
        showMessage TaskDialogIcon.Warning owner (convLang "These files are not programs (.exe): they were not added")
                    (String.Join("\n", lines))
    programs

// The programs to add to a list chosen among the open windows (Apps.openWindows), in a dialog
// titled title, modal to owner (the settings dialog): their entries, an app (UWP, or a packaged
// program) by its AUMID, none if canceled
let private askWindows (title: string) (owner: IWin32Window) (): string[] =
    SettingsForm.askWindows owner convLang (convLang title) Apps.openWindows

// Modal to owner (the settings dialog, null if it is not shown). The settings of the selected
// properties are stored first, with a number being typed in the dialog and the changes waiting in it
// (after the switch they would go to the other properties): if some could not be (e.g. a read-only
// file, or properties not loaded: then none), switching loses them, which is asked. The properties
// switched to are loaded only if they can be read (also if they become locked while it is asked):
// else nothing changes (the selected properties, their settings, their changes not stored), and why
// is shown. Not switched if the exit is asked during the question.
let private switchProperties (owner: IWin32Window) name =
    let release = holdSwitch ()
    try
        commitSettingsDialog ()
        storeProperties()
        if not (confirmUnstoredLoss owner false "Switching loses the changes that could not be saved." "Switch")
           || isExitRequested () then
            // The current properties selected again in the list
            refreshSettingsDialog()
        else
            match tryLoadProperties name with
            | Some e ->
                refreshSettingsDialog()
                showError owner (convLang "The properties file could not be read") e
            | None -> ()
    finally
        release ()

// Whether the properties cannot be switched from outside the settings dialog now (the tray menu,
// --sendLoadProp): something is being done with the selected ones, which would go on with the others
// (e.g. the question of Reset to defaults, the drag of a slider). While they are switched, while the
// error of a load is shown (switchHolds), and while UAC is answered: the new instance is started
// with their name.
let isSwitchBlocked () =
    switchHolds > 0 || restarting || isSettingsDialogBusy ()

// The properties switched from outside the settings dialog, to a name of the list (findListed). Not
// the selected ones: their file is not read again (Reload does).
let switchPropertiesTo (name: string) =
    if not (isExitRequested ()) && not (isSwitchBlocked ()) && name <> getSelectedProperties() then
        switchProperties (settingsDialogIfShown ()) name

// Not None: it is Mouse unchecked in the settings dialog
let private triggerItems =
    [DataID.LR, DataID.LR + " (Left <<-->> Right)";
     DataID.Left, DataID.Left + " (Left -->> Right)";
     DataID.Right, DataID.Right + " (Right -->> Left)";
     DataID.Middle, DataID.Middle; DataID.X1, DataID.X1; DataID.X2, DataID.X2;
     DataID.LeftDrag, DataID.LeftDrag; DataID.RightDrag, DataID.RightDrag;
     DataID.MiddleDrag, DataID.MiddleDrag; DataID.X1Drag, DataID.X1Drag; DataID.X2Drag, DataID.X2Drag;
     DataID.LX1, DataID.LX1 + " (Left <<-->> X1)"; DataID.LX2, DataID.LX2 + " (Left <<-->> X2)";
     DataID.RX1, DataID.RX1 + " (Right <<-->> X1)"; DataID.RX2, DataID.RX2 + " (Right <<-->> X2)"]

// The mouse trigger shown in the settings dialog: the last one while it is None
let private getShownMouseTrigger () =
    let t = getFirstTrigger()
    if t.IsNone then lastMouseTrigger else t

// Not None: Keyboard unchecked turns the keyboard trigger off. (None, no trigger key, is still
// read from the properties: the dialog then shows no key, and the keyboard hook is not installed.)
let private keyboardItems =
    [DataID.VK_TAB, " (Tab)"; DataID.VK_PAUSE, " (Pause)"; DataID.VK_CAPITAL, " (Caps Lock)";
     DataID.VK_CONVERT, " (Henkan)"; DataID.VK_NONCONVERT, " (Muhenkan)";
     DataID.VK_PRIOR, " (Page Up)"; DataID.VK_NEXT, " (Page Down)"; DataID.VK_END, " (End)";
     DataID.VK_HOME, " (Home)"; DataID.VK_SNAPSHOT, " (Print Screen)"; DataID.VK_INSERT, " (Insert)";
     DataID.VK_DELETE, " (Delete)"; DataID.VK_LWIN, " (Left Windows)"; DataID.VK_RWIN, " (Right Windows)";
     DataID.VK_APPS, " (Application)"; DataID.VK_NUMLOCK, " (Number Lock)"; DataID.VK_SCROLL, " (Scroll Lock)";
     DataID.VK_LSHIFT, " (Left Shift)"; DataID.VK_RSHIFT, " (Right Shift)";
     DataID.VK_LCONTROL, " (Left Ctrl)"; DataID.VK_RCONTROL, " (Right Ctrl)";
     DataID.VK_LMENU, " (Left Alt)"; DataID.VK_RMENU, " (Right Alt)"]
    |> List.map (fun (id, name) -> id, id + name)

let private accelItems =
    [DataID.M5, DataID.M5 + " (1.0 ... 4.8)"; DataID.M6, DataID.M6 + " (1.2 ... 5.8)";
     DataID.M7, DataID.M7 + " (1.4 ... 6.7)"; DataID.M8, DataID.M8 + " (1.6 ... 7.7)";
     DataID.M9, DataID.M9 + " (1.8 ... 8.7)"]

// The ID of the custom table among the choices of the table (not a value of accelMultiplier)
let private CustomTableItem = "Custom"

// The custom table edited in a dialog over the settings dialog: started from the table of the
// properties (its numbers as they are in the file if it is not valid, to be fixed), else from the
// table chosen. Set by OK, chosen (it is made to be used), and stored as the other settings.
let private editCustomTable (dialog: SettingsForm.SettingsDialog) =
    let inv = Globalization.CultureInfo.InvariantCulture
    let texts (t: int[]) (m: double[]) =
        t |> Array.map (fun n -> n.ToString(inv)), m |> Array.map SettingsForm.multiplierText
    let initial =
        match customTableState with
        | CustomLoaded(t, m) -> texts t m
        | CustomInvalid _ ->
            let raw key = try prop.GetArray(key) with :? KeyNotFoundException -> [||]
            raw DataID.customAccelThreshold, raw DataID.customAccelMultiplier
        | CustomNotWritten -> texts DefaultAccelThreshold Accel.Multiplier.DArray
    let tables = accelItems |> List.map (fun (id, text) -> text, DefaultAccelThreshold, (getAccelMultiplierOfName id).DArray)
    // As the file is checked (setCustomAccelOfProperty): the rows have both numbers
    let validate t m =
        match checkCustomTable t m with
        | Some ThresholdsInvalid -> Some "The thresholds must be ascending numbers of 0 or more"
        | Some MultipliersInvalid -> Some "The multipliers must be numbers of 0 or more"
        | Some LengthsDiffer -> Some "Not used: the numbers of thresholds and multipliers differ"
        | None -> None
    match SettingsForm.askCustomTable dialog.Owner convLang (convLang "Custom Table") initial tables validate with
    | Some(t, m) ->
        setCustomTable t m
        setBooleanOfName DataID.customAccelTable true
        storeProperties()
        dialog.RefreshValues()
    | None -> ()

// The check for updates in the About page: a button, the page of the latest release opened beside it
// (always shown: the search shows or hides a card as a whole), and the result in the same card until
// the dialog is closed. fetch, post: as UpdateCheck.Checker; openPage: opens the page of the release.
let addUpdateCheck (dialog: SettingsForm.SettingsDialog) (page: SettingsForm.SettingsPage) (conv: string -> string)
                   (current: Version) (fetch: CancellationToken -> Tasks.Task<Version option>)
                   (post: (unit -> unit) -> unit) (openPage: unit -> unit) =
    let checker = UpdateCheck.Checker(current, fetch, post, dialog.RefreshLater)
    // Not grayed while checking: the focus would move to the next control
    page.AddButton("Check for updates", checker.Start, tip = "Asks GitHub for the latest version",
                   links = [ "Release page", openPage ],
                   result = (fun () ->
                       let info = Some Drawing.StockIconId.Info
                       match checker.State with
                       | UpdateCheck.NotChecked -> None
                       | UpdateCheck.Checking -> Some(None, conv "Checking for updates...")
                       | UpdateCheck.NoNewer -> Some(info, conv "W10Wheel is up to date")
                       | UpdateCheck.Newer v -> Some(info, String.Format(conv "Version {0} is available", v))
                       | UpdateCheck.Failed -> Some(Some Drawing.StockIconId.Warning, conv "Could not check for updates")))
    dialog.OnClosed <- checker.Clear

// The page of the devices (Devices), those not connected but set too: a switch for each. The last one used
// is told while the page is shown: a device moved is found in the list.
let private addDevicePage (dialog: SettingsForm.SettingsDialog) =
    let page = dialog.AddPage "Target Devices"
    // The names of the products, by ID: looked up on another thread, the ID shown until then. Kept
    // until the dialog is disposed (also of a device removed meanwhile).
    let names = Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    let asked = HashSet<string>(StringComparer.OrdinalIgnoreCase)
    // What shows the list again a little later (AddSwitches)
    let refreshLater = ref (ignore: unit -> unit)
    let lookUp (id: string) (path: string) =
        if asked.Add id then
            Host.runApart (fun () ->
                Host.productName path |> Option.iter (fun name ->
                    InputThread.postUI (fun () ->
                        names.[id] <- name
                        refreshLater.Value ())))
    let rows (): SettingsForm.SwitchRow[] =
        Devices.list () |> Array.map (fun d ->
            d.path |> Option.iter (lookUp d.id)
            let name, detail =
                match names.TryGetValue d.id with
                | true, name -> name, d.id
                | _ -> d.id, ""
            let state =
                if d.path.IsNone then convLang "Not connected"
                elif d.isLastUsed then convLang "In use"
                else ""
            { id = d.id; name = name; detail = detail; state = state; isOn = not (DeviceSettings.isExcluded d.id) })
    page.AddHeading("Devices Used for Scrolling",
                    tip = "Mice, trackballs and other pointing devices\nThe buttons of a device turned off are not triggers")
    refreshLater.Value <-
        page.AddSwitches(rows, setDeviceScroll, DeviceSettings.isLoaded, (fun shown ->
            Devices.setShown Devices.Viewer.Settings shown
            if shown then
                // A name that could not be read is asked again
                asked.IntersectWith names.Keys
                refreshDevices ()
                refreshLater.Value ()))
    Devices.setChanged Devices.Viewer.Settings (fun () -> InputThread.postUI refreshLater.Value)
    page.AddNote "Shared by all the properties"
    page.AddNote "Devices of the same model are shown as one"
    page.AddStatus((fun () ->
        if DeviceSettings.isLoaded () then None
        else Some(DialogParts.NoteKind.Warning, convLang "The devices file could not be read: the devices cannot be changed")),
        ofPage = true)

// The settings dialog. A change is applied and stored at once. Not for Pause (in the tray
// menu): it is not stored, and storing would overwrite the file edited outside W10Wheel and not
// reloaded yet.
let private AboutPage = "About"

let private createSettingsDialog () =
    let dialog = SettingsForm.SettingsDialog(convLang)
    // After the dialog has shown the settings depending on the change (e.g. Dragged Lock is shown for a
    // drag trigger only, the keyboard hook is off again if it could not be installed)
    dialog.Changed <- storeProperties

    // tip: the explanation of the setting (from the Readme), converted as the other texts; the name
    // of the setting in the properties file (id) is shown after it
    let addBool (page: SettingsForm.SettingsPage) engText id tip =
        page.AddCheck(engText, (fun () -> getBooleanOfName id), setBooleanOfName id, tip = tip, key = id)
    // A setting without a use (see Windows.initScroll): not shown if it depends on a setting of its
    // page (shownIf), which shows it when it is turned on or chosen; grayed if it depends on something
    // else (enabled: a setting of another page, not administrator), which a text of the page tells.
    // The options of a switch grayed (e.g. the accel table with Real Wheel Mode) are not shown either.
    let addBoolIf (page: SettingsForm.SettingsPage) engText id shownIf tip =
        page.AddCheck(engText, (fun () -> getBooleanOfName id), setBooleanOfName id, shownIf = shownIf,
                      tip = tip, key = id)
    // The labels of the numbers (their names in the properties file are in the tooltips)
    let numberLabel id =
        match id with
        | DataID.pollTimeout -> "Simultaneous press time"
        | DataID.scrollLocktime -> "Scroll mode lock time"
        | DataID.verticalThreshold -> "Vertical scroll threshold"
        | DataID.horizontalThreshold -> "Horizontal scroll threshold"
        | DataID.verticalScrollSpeed -> "Vertical scroll speed"
        | DataID.horizontalScrollSpeed -> "Horizontal scroll speed"
        | DataID.wheelDelta -> "Wheel delta"
        | DataID.vWheelMove -> "Vertical move per notch"
        | DataID.hWheelMove -> "Horizontal move per notch"
        | DataID.firstMinThreshold -> "First direction threshold"
        | DataID.switchingThreshold -> "Switching threshold"
        | DataID.notchSoundVolume -> "Notch sound volume"
        | DataID.dragThreshold -> "Drag threshold"
        | _ -> id
    let always () = true
    // The ranges of loadProperties
    let addNumberIf (page: SettingsForm.SettingsPage) id low up shownIf enabled tip =
        page.AddNumber(numberLabel id, low, up, (fun () -> getNumberOfName id), setNumberOfName id,
                       enabled = enabled, shownIf = shownIf, tip = tip, key = id)
    let addTime (page: SettingsForm.SettingsPage) id low up shownIf tip =
        page.AddNumber(numberLabel id, low, up, (fun () -> getNumberOfName id), setNumberOfName id,
                       shownIf = shownIf, unit = "ms", tip = tip, key = id)

    dialog.AddPropertiesLabel "Properties"
    dialog.AddPropertiesComboBox(
        (fun () -> propertiesNames () |> List.map (fun name -> name, shownPropertiesName name)),
        (fun name -> name = getSelectedProperties()),
        switchProperties dialog.Owner)
    dialog.AddPropertiesButton("Add", (fun () -> addProperties dialog.Owner))
    dialog.AddPropertiesButton("Delete", (fun () -> deleteProperties dialog.Owner), enabled = (fun () -> getSelectedProperties() <> DEFAULT_DEF))
    dialog.AddPropertiesButton("Open Dir", openPropertiesDir)
    // The change waiting to be stored is dropped, and waits again if nothing could be loaded: not
    // stored at once (the file may still be locked), and nothing stored if no change was waiting
    // (e.g. the file deleted outside W10Wheel is not written again)
    dialog.AddPropertiesButton("Reload",
                               (fun () ->
                                   tryReloadProperties () |> Option.iter (fun e ->
                                       dialog.RestorePending ()
                                       showError dialog.Owner (convLang "The properties file could not be read") e)),
                               dropPending = true)
    dialog.AddBottomButton("Reset to defaults", (fun () -> resetSettings dialog.Owner))
    // Instead of the hint that the changes are stored (storeStatus)
    dialog.Status <- (fun () ->
        storeStatus () |> Option.map (fun text -> DialogParts.NoteKind.Warning, convLang text))
    // The task of the auto start read again (some milliseconds): it may have been changed in Task
    // Scheduler while the dialog was open (e.g. disabled). Refreshed only if it does not show it.
    dialog.OnActivated <- (fun () -> syncAutoStartStatus dialog.RefreshValues)

    let general = dialog.AddPage "General"
    // Each language by its own name in both (no translation in LocaleData): found by who reads it only
    general.AddComboBox("Language", [DataID.English, "English"; DataID.Japanese, "日本語"],
                        (fun id -> id = getUILanguage()), setUILanguage,
                        tip = "The language of the menu and the dialogs", key = "uiLanguage")
    general.AddComboBox("Priority", [DataID.High, "High"; DataID.AboveNormal, "Above Normal"; DataID.Normal, "Normal"],
                        (fun id -> ProcessPriority.getPriority id = getProcessPriority()), setPriority,
                        tip = "The priority of the process of W10Wheel", key = "processPriority")
    general.AddGap()
    // Not as administrator: said by the card of the restart, offered as at startup
    if not (isAdmin()) then
        general.AddButton("Restart as administrator", (fun () -> restartAsAdmin dialog.Owner),
                          icon = Drawing.StockIconId.Shield, enabled = (fun () -> not restarting),
                          tip = "Windows asks for permission (User Account Control)",
                          warning = "W10Wheel is not running as administrator")
    addBool general "Ask to restart as administrator at startup" DataID.adminCheck
        "Asked when W10Wheel is not running as administrator"
    // SessionEvents.scheduleReinstall
    addBool general "Install the hooks again after a resume or an unlock" DataID.reinstallHooks
        "Helps prevent the triggers from stopping working after them"
    // The auto start: registered and unregistered as administrator only (the task runs with the
    // highest privileges)
    general.AddGap()
    // A switch: on while registered for this program; turned on, registered (a task disabled, changed
    // or of another W10Wheel.exe repaired or replaced), turned off, unregistered
    general.AddSwitch("Auto start", (fun () -> autoStartTurning |> Option.defaultWith isAutoStartHere),
                      turnAutoStart dialog.Owner,
                      enabled = (fun () -> isAdmin() && not restarting && autoStartStatus.IsSome),
                      tip = "W10Wheel starts as administrator when you sign in, without the confirmation of User Account Control\nRegistered as a task of Task Scheduler")
    general.AddStatus(autoStartNote)

    let trigger = dialog.AddPage "Trigger"
    // Mouse unchecked is the trigger None, as Keyboard unchecked is the keyboard hook off
    trigger.AddCheckComboBox("Mouse", (fun () -> not (isNoneTrigger())),
                             (fun b -> setTrigger (if b then lastMouseTrigger.Name else DataID.None)),
                             "Mouse trigger", triggerItems, (fun id -> Mouse.getTriggerOfStr id = getShownMouseTrigger()), setTrigger,
                             tip = "The mouse buttons that start scroll mode\nOff: no mouse trigger (the keyboard trigger only)", key = "firstTrigger")
    trigger.AddCheck("Send MiddleClick", (fun () -> getBooleanOfName DataID.sendMiddleClick),
                     setBooleanOfName DataID.sendMiddleClick, shownIf = isSingleTrigger, indent = true,
                     tip = "The trigger pressed with Shift, Ctrl or Alt sends a middle click (Middle, X1, X2 only)", key = "sendMiddleClick")
    trigger.AddCheck("Dragged Lock", (fun () -> getBooleanOfName DataID.draggedLock),
                     setBooleanOfName DataID.draggedLock, shownIf = isDragTrigger, indent = true,
                     tip = "After a drag with a Drag trigger, scroll mode stays locked", key = "draggedLock")
    // The drag triggers only (EventHandler.passModifierKeys)
    let modifierCheck text id = text, (fun () -> getBooleanOfName id), setBooleanOfName id
    trigger.AddChecks("Not with",
                      [ modifierCheck "Shift" DataID.ignoreDragWithShift; modifierCheck "Ctrl" DataID.ignoreDragWithCtrl
                        modifierCheck "Alt" DataID.ignoreDragWithAlt; modifierCheck "Win" DataID.ignoreDragWithWin ],
                      shownIf = isDragTrigger, indent = true,
                      tip = "A Drag trigger pressed with a key checked is not a trigger: the button works as it is (e.g. Alt + right drag of another tool)",
                      key = "ignoreDragWithShift, ignoreDragWithCtrl, ignoreDragWithAlt, ignoreDragWithWin")
    trigger.AddCheckComboBox("Keyboard", isKeyboardTrigger, (fun b ->
                                 // Without a key (None, from the properties of 2.8.x and before:
                                 // not in the list), the default key: Keyboard checked would do nothing
                                 if b && isNoneTriggerKey() then setTargetVKCode DataID.VK_NONCONVERT
                                 setBooleanOfName DataID.keyboardHook b
                                 setKeyboardHookOf b),
                             "Trigger key", keyboardItems, (fun id -> Keyboard.getVKCode id = getTargetVKCode()), setTargetVKCode,
                             tip = "The key that starts scroll mode\nThe keys sent by other software (autofill, macros, key remapping tools) are not triggers", key = "keyboardHook, targetVKCode")
    trigger.AddGap()
    // The wait for the second button: the double triggers only (EventWaiter)
    addTime trigger DataID.pollTimeout 50 500 isDoubleTrigger
        "How long the two-button triggers wait for the other button"
    // The lock by a quick release: not for the drag triggers (EventHandler.dragUp), but for the
    // keyboard trigger (KEventHandler.checkExitScrollUp)
    addTime trigger DataID.scrollLocktime 150 500
        (fun () -> isSingleTrigger() || isDoubleTrigger() || isKeyboardTrigger())
        "A trigger released within this time locks scroll mode"
    // The drag triggers only (EventHandler.dragStart)
    addNumberIf trigger DataID.dragThreshold 0 500 isDragTrigger always
        "A move of a Drag trigger up to this is not a drag: it does not scroll, and its release sends a click"
    // Neither trigger: nothing starts scroll mode; or mouse trigger conflicts with active remap
    trigger.AddStatus((fun () ->
        let message =
            if isNoneTrigger() && not (isKeyboardTrigger()) then Some "Scrolling is disabled"
            elif isAdmin () then Remap.getPausedMessage ()
            else None
        message |> Option.map (fun msg -> DialogParts.NoteKind.Warning, convLang msg)), ofPage = true)

    addDevicePage dialog

    // Whether a setting has a use (Windows.initScroll): in the scroll of all the programs, or in that of
    // one with settings of its own (e.g. the numbers of Real Wheel Mode, turned on for a program only).
    // f: whether a scroll with these settings uses it. Several conditions in one f: in the same scroll.
    let scrolls () =
        let common = commonScrollSettings ()
        (ProgramSettings.noOverrides, common)
        :: [ for _, own in programSettings.Programs -> own, ProgramSettings.withOverrides common own ]
    let usedIn (f: ProgramSettings.ScrollSettings -> bool) () =
        scrolls () |> List.exists (fun (_, settings) -> f settings)
    // As usedIn, for a setting that a program can have of its own (own): then that of all is not used
    // in its scroll
    let commonUsedIn (own: ProgramSettings.Overrides -> 'a option) (f: ProgramSettings.ScrollSettings -> bool) () =
        scrolls () |> List.exists (fun (overrides, settings) -> (own overrides).IsNone && f settings)

    let scroll = dialog.AddPage "Scroll"
    addBool scroll "Cursor Change" DataID.cursorChange "Changes the cursor in scroll mode"
    addBool scroll "Horizontal Scroll" DataID.horizontalScroll "Scrolls horizontally too\nDisable it if you do not use it"
    addBool scroll "Reverse Vertical Scroll" DataID.reverseScroll "Reverses the direction of the vertical scroll"
    addBoolIf scroll "Reverse Horizontal Scroll" DataID.reverseHorizontalScroll (usedIn (fun s -> s.horizontal))
        "Reverses the direction of the horizontal scroll"
    addBool scroll "Swap Scroll (V.H)" DataID.swapScroll "Swaps the vertical and the horizontal scroll"
    scroll.AddGap()
    // Not with Real Wheel Mode (Windows.initScroll): a setting of another page, told by the note
    let addSpeed id shownIf enabled tip =
        scroll.AddSlider(numberLabel id, ProgramSettings.SPEED_LOW, ProgramSettings.SPEED_UP,
                         (fun () -> getNumberOfName id), setNumberOfName id,
                         step = 10, unit = "%", enabled = enabled, shownIf = shownIf, tip = tip, key = id)
    addSpeed DataID.verticalScrollSpeed always (commonUsedIn (fun o -> o.verticalScrollSpeed) (fun s -> not s.realWheel))
        "Changes the speed of the vertical scroll"
    let hSpeedUsedIn = commonUsedIn (fun o -> o.horizontalScrollSpeed)
    addSpeed DataID.horizontalScrollSpeed (hSpeedUsedIn (fun s -> s.horizontal))
        (hSpeedUsedIn (fun s -> s.horizontal && not s.realWheel))
        "Changes the speed of the horizontal scroll"
    scroll.AddCheckSlider("Inertial Scroll", (fun () -> getBooleanOfName DataID.inertialScroll),
                          setBooleanOfName DataID.inertialScroll,
                          "Strength", 1, 10, (fun () -> getNumberOfName DataID.inertialScrollStrength),
                          setNumberOfName DataID.inertialScrollStrength,
                          // The strength also for a program with the inertia of its own
                          choiceShown = usedIn (fun s -> s.inertial),
                          choiceEnabled = usedIn (fun s -> s.inertial && not s.realWheel),
                          enabled = commonUsedIn (fun o -> o.inertialScroll) (fun s -> not s.realWheel),
                          tip = "Keeps scrolling after a flick of the ball",
                          key = "inertialScroll, inertialScrollStrength")
    // Of the speeds and the inertial scroll: the search shows it with them only
    scroll.AddStatus((fun () ->
        Some(DialogParts.NoteKind.Info,
             convLang "The scroll speed and Inertial Scroll are not used while Real Wheel Mode is enabled")),
        settings = 3)
    scroll.AddGap()
    // The thresholds of the standard scroll: not with VH Adjuster (Windows.initStdMode)
    addNumberIf scroll DataID.verticalThreshold 0 500 always (usedIn (fun s -> not (usesVhAdjuster s)))
        "A vertical move up to this does not scroll"
    addNumberIf scroll DataID.horizontalThreshold 0 500 (usedIn (fun s -> s.horizontal))
        (usedIn (fun s -> s.horizontal && not (usesVhAdjuster s)))
        "A horizontal move up to this does not scroll\nToo small, the vertical scroll becomes hard to use"
    // Of the thresholds: as the note above
    scroll.AddStatus((fun () ->
        Some(DialogParts.NoteKind.Info, convLang "The thresholds are not used while VH Adjuster is enabled")),
        settings = 2)

    // Not with Real Wheel Mode: its wheel events are not accelerated (Windows.sendRealVWheel)
    let accel = dialog.AddPage "Accel Table"
    let accelUsed = usedIn (fun s -> not s.realWheel)
    let customUsed () = not Accel.CustomDisabled && Accel.CustomTable
    let accelOn () = accelUsed() && Accel.Table
    accel.AddCheck("Enabled", (fun () -> getBooleanOfName DataID.accelTable), setBooleanOfName DataID.accelTable,
                   enabled = accelUsed,
                   tip = "Accelerates the scroll by the speed of the move, with the multipliers of the table",
                   key = DataID.accelTable)
    // The custom table is one of the choices of the table: chosen, it is used instead of the
    // multipliers (getAccelMultiplier), which are kept (customAccelTable and accelMultiplier stay
    // two settings, as in the files). Only a valid one can be chosen: if it is not (e.g. edited in
    // the file), the multipliers used are shown chosen.
    let isCurrentTable id =
        if id = CustomTableItem then customUsed() else not (customUsed()) && id = Accel.Multiplier.Name
    let setTable id =
        if id = CustomTableItem then
            setBooleanOfName DataID.customAccelTable true
        else
            setAccelMultiplier id
            setBooleanOfName DataID.customAccelTable false
    accel.AddRadioButtons(accelItems @ [CustomTableItem, "Custom Table"], isCurrentTable, setTable,
                          shownIf = accelOn,
                          tip = "The multipliers of the table", key = "accelMultiplier",
                          itemEnabled = (fun id -> id <> CustomTableItem || not Accel.CustomDisabled),
                          itemTip = (fun id ->
                              if id = CustomTableItem then
                                  Some("The table made with Edit... (only when it is valid)", "customAccelTable")
                              else None))
    // The custom table as read from the properties or set: why it cannot be chosen (a warning if it
    // is not valid, else a plain text: the info icon is for the note of the page), or its range (the
    // multipliers as the tables show them: 1.0)
    accel.AddStatus((fun () ->
        match customTableState with
        | CustomNotWritten -> Some(DialogParts.NoteKind.Plain, convLang "Not made yet")
        | CustomInvalid why -> Some(DialogParts.NoteKind.Warning, convLang why)
        | CustomLoaded(t, m) ->
            let num = SettingsForm.multiplierText
            Some(DialogParts.NoteKind.Plain,
                 String.Format(convLang "Loaded: {0} steps (thresholds {1} ... {2}, multipliers {3} ... {4})",
                               t.Length, t.[0], t.[t.Length - 1], num m.[0], num m.[m.Length - 1]))), indent = true)
    accel.AddButton("Edit...", (fun () -> editCustomTable dialog), shownIf = accelOn,
                    tip = "Makes the custom table: the multiplier of each threshold of the move", indent = true,
                    key = "customAccelThreshold, customAccelMultiplier")
    accel.AddNote "Not used while Real Wheel Mode is enabled"

    let realWheel = dialog.AddPage "Real Wheel Mode"
    addBool realWheel "Enabled" DataID.realWheelMode
        "Scrolls as a real wheel does, a notch at a time\nThe accel table, the scroll speed and Inertial Scroll are not used"
    let realWheelUsed = usedIn (fun s -> s.realWheel)
    realWheel.AddGap()
    addNumberIf realWheel DataID.wheelDelta 10 500 realWheelUsed always
        "The wheel value of a notch (a usual mouse sends 120)"
    addNumberIf realWheel DataID.vWheelMove 10 500 realWheelUsed always
        "The vertical move made into a notch"
    // With Horizontal Scroll only (Windows.sendRealHWheel)
    addNumberIf realWheel DataID.hWheelMove 10 500 realWheelUsed (usedIn (fun s -> s.realWheel && s.horizontal))
        "The horizontal move made into a notch\nUsed when Horizontal Scroll is enabled"
    realWheel.AddGap()
    addBoolIf realWheel "Quick first response" DataID.quickFirst realWheelUsed
        "Sends the first notch whatever the move (else after half of the move)"
    addBoolIf realWheel "Quick turn response" DataID.quickTurn realWheelUsed
        "Sends a notch at once when the move turns back, whatever the move"
    realWheel.AddGap()
    // The vertical wheel only (Windows.sendRealVWheel). Checking it, choosing a sound or changing the
    // volume plays a click (NotchSound.preview), a drag of the volume at its end only.
    realWheel.AddCheckComboBox("Notch Sound", (fun () -> getBooleanOfName DataID.notchSound),
                               (fun b ->
                                   setBooleanOfName DataID.notchSound b
                                   if b then NotchSound.preview ()),
                               "Sound", [DataID.Ratchet, "Ratchet"; DataID.Click, "Click"; DataID.Plastic, "Plastic"],
                               (fun id -> NotchSound.getKindOfName id = NotchSound.getKind()),
                               (fun id ->
                                   setNotchSoundType id
                                   NotchSound.preview ()),
                               shownIf = realWheelUsed,
                               tip = "Plays a click for each notch of the vertical wheel", key = "notchSound, notchSoundType")
    realWheel.AddSlider(numberLabel DataID.notchSoundVolume, 1, 100, (fun () -> getNumberOfName DataID.notchSoundVolume),
                        setNumberOfName DataID.notchSoundVolume, chosen = NotchSound.preview,
                        shownIf = (fun () -> realWheelUsed() && NotchSound.isEnabled()),
                        tip = "The volume of the notch sound (the volume mixer of Windows also sets it)",
                        key = DataID.notchSoundVolume)

    // Used with Horizontal Scroll only (usesVhAdjuster)
    let vhAdjusterUsed = usedIn usesVhAdjuster
    let vhAdjuster = dialog.AddPage "VH Adjuster"
    vhAdjuster.AddCheck("Enabled", (fun () -> getBooleanOfName DataID.vhAdjusterMode),
                        setBooleanOfName DataID.vhAdjusterMode, enabled = usedIn (fun s -> s.horizontal),
                        tip = "Scrolls in one direction at a time, vertical or horizontal", key = "vhAdjusterMode")
    vhAdjuster.AddRadioButtons([DataID.Fixed, "Fixed"; DataID.Switching, "Switching"],
                               (fun id -> getVhAdjusterMethodOfName id = getVhAdjusterMethod()), setVhAdjusterMethod,
                               shownIf = vhAdjusterUsed,
                               tip = "Fixed: the direction of the larger first move\nSwitching: also switched by a move above the switching threshold", key = "vhAdjusterMethod")
    vhAdjuster.AddGap()
    addBoolIf vhAdjuster "Prefer vertical first" DataID.firstPreferVertical vhAdjusterUsed
        "The first direction prefers vertical"
    addNumberIf vhAdjuster DataID.firstMinThreshold 1 10 vhAdjusterUsed always
        "The first direction is decided by a move above this (smaller moves are ignored)"
    // For Switching only (Windows.switchVHD)
    addNumberIf vhAdjuster DataID.switchingThreshold 10 500
        (fun () -> vhAdjusterUsed() && isVhAdjusterSwitching()) always
        "A move above this switches the direction (Switching)"
    vhAdjuster.AddNote "Used when Horizontal Scroll is enabled"

    // A page of a list of programs, the same for each list with its texts: a heading (what the list
    // is for, to tell the pages apart at a glance), the list with Add from Window and Browse (their
    // dialogs titled windowsTitle and programsTitle) and Remove, tip under the heading; under the
    // list, what the warning icon means while some programs are not found
    let addListPage (title: string) (heading: string) (get: unit -> string[]) (set: string[] -> unit)
                    (details: SettingsForm.ListDetails option) (windowsTitle: string)
                    (programsTitle: string) (tip: string) =
        let page = dialog.AddPage title
        page.AddHeading(heading, tip = tip)
        page.AddList(get, set,
                     [ "Add from Window...", askWindows windowsTitle dialog.Owner
                       "Browse...", askPrograms programsTitle dialog.Owner ],
                     "Remove", Apps.describeEntry,
                     missingNote = "A warning icon: not found (e.g. uninstalled, or updated to another folder)",
                     ?details = details)
    let addProgramListPage title heading (list: ProgramList) =
        addListPage title heading (fun () -> list.Programs) list.SetPrograms None

    // The settings of the program selected in the list (ProgramSettings): each as for all the programs
    // (its value told, e.g. On) or its own. Grayed and shown as on the page Scroll, by the settings that
    // the program has with those of all.
    let addProgramSettings (page: SettingsForm.SettingsPage) (selected: unit -> string option) =
        let own () =
            selected () |> Option.map (fun entry -> ProgramSettings.find entry programSettings.Programs)
            |> Option.defaultValue ProgramSettings.noOverrides
        let used () = ProgramSettings.withOverrides (commonScrollSettings ()) (own ())
        let change (f: ProgramSettings.Overrides -> ProgramSettings.Overrides) =
            selected () |> Option.iter (fun entry ->
                programSettings.SetPrograms (ProgramSettings.update entry f programSettings.Programs))
        let COMMON, OWN = "common", "own"
        let commonText (value: string) = String.Format(convLang "Global setting ({0})", value)
        let onOff (b: bool) = convLang (if b then "On" else "Off")
        let addSwitch engText id (common: ProgramSettings.ScrollSettings -> bool) (get: ProgramSettings.Overrides -> bool option)
                      (set: bool option -> ProgramSettings.Overrides -> ProgramSettings.Overrides) (enabled: unit -> bool) =
            let idOf = function None -> COMMON | Some b -> string b
            page.AddChoice(engText,
                           [ COMMON, (fun () -> commonText (onOff (common (commonScrollSettings ()))))
                             idOf (Some true), (fun () -> onOff true)
                             idOf (Some false), (fun () -> onOff false) ],
                           (fun () -> [ commonText (onOff true); commonText (onOff false) ]),
                           (fun id -> id = idOf (get (own ()))),
                           (fun id -> change (set ([ None; Some true; Some false ] |> List.find (fun v -> idOf v = id)))),
                           enabled = enabled, key = id)
        let addSpeed id (common: ProgramSettings.ScrollSettings -> int) (get: ProgramSettings.Overrides -> int option)
                     (set: int option -> ProgramSettings.Overrides -> ProgramSettings.Overrides) (shownIf: unit -> bool) =
            let text (n: int) = commonText (sprintf "%d%%" n)
            let commonSpeed () = common (commonScrollSettings ())
            page.AddChoiceSlider(numberLabel id,
                                 [ COMMON, (fun () -> text (commonSpeed ())); OWN, (fun () -> convLang "Custom") ],
                                 (fun () -> [ text ProgramSettings.SPEED_UP ]),
                                 (fun id -> id = (if (get (own ())).IsSome then OWN else COMMON)),
                                 // Its own from that of all
                                 (fun id -> change (set (if id = OWN then Some(commonSpeed ()) else None))),
                                 "Speed", ProgramSettings.SPEED_LOW, ProgramSettings.SPEED_UP, 10, "%",
                                 (fun () -> get (own ()) |> Option.defaultValue (commonSpeed ())),
                                 (fun n -> change (set (Some n))),
                                 (fun () -> (get (own ())).IsSome),
                                 enabled = (fun () -> not (used ()).realWheel), shownIf = shownIf, key = id)
        addSwitch "Horizontal Scroll" DataID.horizontalScroll (fun s -> s.horizontal) (fun o -> o.horizontalScroll)
                  (fun v o -> { o with horizontalScroll = v }) always
        addSpeed DataID.verticalScrollSpeed (fun s -> s.verticalSpeed) (fun o -> o.verticalScrollSpeed)
                 (fun v o -> { o with verticalScrollSpeed = v }) always
        addSpeed DataID.horizontalScrollSpeed (fun s -> s.horizontalSpeed) (fun o -> o.horizontalScrollSpeed)
                 (fun v o -> { o with horizontalScrollSpeed = v }) (fun () -> (used ()).horizontal)
        addSwitch "Inertial Scroll" DataID.inertialScroll (fun s -> s.inertial) (fun o -> o.inertialScroll)
                  (fun v o -> { o with inertialScroll = v }) (fun () -> not (used ()).realWheel)
        page.AddStatus((fun () ->
            Some(DialogParts.NoteKind.Info,
                 convLang "The scroll speed and Inertial Scroll are not used while Real Wheel Mode is enabled")),
            settings = 3)
        addSwitch "Real Wheel Mode" DataID.realWheelMode (fun s -> s.realWheel) (fun o -> o.realWheelMode)
                  (fun v o -> { o with realWheelMode = v }) always

    addListPage "Program Settings" "Settings by Program"
        (fun () -> programSettings.Programs |> Array.map fst)
        (fun entries -> programSettings.SetPrograms (ProgramSettings.withEntries entries programSettings.Programs))
        (Some { title = (fun entry described -> String.Format(convLang "Settings of {0}", Apps.shortName entry described))
                hint = "Select one program to change its settings"
                add = addProgramSettings })
        "Select windows to add" "Select programs to add"
        "The programs that scroll with settings of their own\nJudged by the window under the cursor when the scroll starts"

    addProgramListPage "Excluded Programs" "Scrolling Disabled" exclusions
        "Select windows to exclude" "Select programs to exclude"
        "The programs whose windows have scrolling disabled\nJudged by the window under the cursor when a trigger is pressed"

    addProgramListPage "H-Scroll Compatibility" "Horizontal Scroll by Scroll Bar" hScrollPrograms
        "Select windows for H-Scroll Compatibility" "Select programs for H-Scroll Compatibility"
        "The programs that do not scroll horizontally with the horizontal wheel (e.g. Explorer)\nThe horizontal scroll is sent to their scroll bars (WM_HSCROLL)"

    // About, the last page (not a dialog of its own): the version, as administrator or not, the
    // .NET runtime, the license and the links, the check for updates, then the libraries
    // with their licenses (the .NET runtime is in the self-contained zip and the installer)
    let about = dialog.AddPage AboutPage
    let arch = Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
    about.AddInfo(AppDef.PROGRAM_NAME_NET,
                  [ "Version", (fun () -> AppDef.PROGRAM_VERSION)
                    "Running as administrator", (fun () -> convLang (if isAdmin() then "Yes" else "No"))
                    ".NET", (fun () -> sprintf "%s (%s)" (string Environment.Version) arch)
                    "License", (fun () -> "MIT") ],
                  links = [ "GitHub", (fun () -> Dialog.shellOpen AppDef.PROJECT_URL)
                            "README", (fun () -> Dialog.shellOpen (Locale.readmeUrl (getUILanguage()))) ])
    // The address opened is always this one, not one from the answer
    addUpdateCheck dialog about convLang (Version.Parse AppDef.PROGRAM_VERSION) UpdateCheck.fetchLatest
                   InputThread.postUI (fun () -> Dialog.shellOpen AppDef.LATEST_RELEASE_URL)
    about.AddInfo("Libraries", [ "F# (FSharp.Core)", (fun () -> "MIT"); ".NET (Windows Forms)", (fun () -> "MIT") ])
    dialog

let private createRemapDialog () =
    new RemapForm.RemapDialog(convLang, (fun msg -> Locale.convRemapTarget (getUILanguage()) msg), isAdmin,
        (fun owner -> restartAsAdminWith owner (Some OPEN_REMAP_ARG)),
        (fun () -> restarting),
        onApplied = refreshSettingsLater)

// Where the dialogs disposed by followColorMode were left: those made in their place are shown there
let mutable private settingsLeft: (DialogParts.Place option * string) option = None
let mutable private remapLeft: DialogParts.Place option = None

let private getSettingsDialog () =
    match settingsDialog with
    | Some dialog -> dialog
    | None ->
        let dialog = createSettingsDialog ()
        settingsLeft |> Option.iter dialog.StartAt
        settingsDialog <- Some dialog
        dialog

let private getRemapDialog () =
    match remapDialog with
    | Some dialog -> dialog
    | None ->
        let dialog = createRemapDialog ()
        dialog.StartAt remapLeft
        remapDialog <- Some dialog
        dialog

// The mode of Windows (that of the tests: ForTests)
let mutable private windowsColorMode: unit -> SystemColorMode = DialogParts.windowsColorMode

// A change of the mode of Windows, dark or light, followed: before a dialog or the menu is opened. The
// controls already made keep some of the colors of the mode before (a mix of both, hard to read): the
// dialogs, hidden, are disposed and made again when they are opened. Not while one is shown (all in
// the same mode): followed once they are all closed. Nor while the properties are switched or UAC is
// answered (isSwitchBlocked): what ends it may be posted to a dialog (refreshSettingsDialogThen), and
// would be lost with it.
let private followColorMode () =
    let mode = windowsColorMode ()
    if mode <> Application.ColorMode && not (isSwitchBlocked ())
       && not (Application.OpenForms |> Seq.cast<Form> |> Seq.exists (fun f -> f.Visible)) then
        settingsDialog |> Option.iter (fun dialog ->
            settingsLeft <- Some dialog.Left
            settingsDialog <- None
            dialog.Dispose())
        remapDialog |> Option.iter (fun dialog ->
            remapLeft <- dialog.Left
            remapDialog <- None
            (dialog :> IDisposable).Dispose())
        Application.SetColorMode(mode)

// Also at startup after a restart from the dialog (Program: OPEN_SETTINGS_ARG)
let showSettingsDialog () =
    // Maybe changed outside W10Wheel since it was shown (e.g. in Task Scheduler): read before Show,
    // which refreshes a hidden dialog; a dialog already shown is not (only activated, maybe not
    // raising Activated if it was active), refreshed here if it does not show the state
    followColorMode ()
    let dialog = getSettingsDialog ()
    readAutoStartStatus ()
    dialog.Show()
    if autoStartKey autoStartStatus <> autoStartShown then dialog.RefreshValues()

// From the tray menu: the settings dialog on its last page, About
let private showAbout () =
    followColorMode ()
    getSettingsDialog().SelectPage AboutPage
    showSettingsDialog ()

let private createInfoMenuItem () =
    let item = createMenuItem_NonID "About"
    addClick item (fun _ -> showAbout())

// Also at startup after a restart from the dialog (Program: OPEN_REMAP_ARG)
let showRemapDialog () =
    followColorMode ()
    getRemapDialog().Show()

// In bold: the main item of the menu (the double click on the icon switches Pause)
let private createSettingsMenuItem () =
    let item = createMenuItem_NonID "Settings..."
    item.Font <- new Drawing.Font(item.Font, Drawing.FontStyle.Bold)
    addClick item (fun _ -> showSettingsDialog ())

let private createRemapMenuItem () =
    let item = createMenuItem_NonID "Remap Settings..."
    addClick item (fun _ -> showRemapDialog ())

// The submenu of the properties, those selected checked
let private createPropertiesMenuItem () =
    let item = createMenuItem_NonID "Properties"
    MenuStyle.applyToSubmenu item
    item

// Its items made again, each time the menu opens: the files may have been added or deleted. Not shown
// while there is only Default to choose. The names are the user's: not translated with the language
// (no Tag, see resetMenuText; Default is, being made again), and their & shown as it is (it would
// underline the next character).
let private updatePropertiesMenuItem (item: ToolStripMenuItem) =
    let names = propertiesNames ()
    let selected = getSelectedProperties()
    let old = item.DropDownItems |> Seq.cast<ToolStripItem> |> Array.ofSeq
    item.DropDownItems.Clear()
    for i in old do i.Dispose()
    for name in names do
        let i = new ToolStripMenuItem((shownPropertiesName name).Replace("&", "&&"), Checked = (name = selected))
        // Once the menu has closed, not in the click: a question may be shown until it is answered,
        // and the menu opened again meanwhile disposes the item
        i.Click.Add(fun _ -> InputThread.postUI (fun () -> switchPropertiesTo name))
        item.DropDownItems.Add(i) |> ignore
    item.Visible <- names <> [ DEFAULT_DEF ] || selected <> DEFAULT_DEF
    item.Enabled <- not (isSwitchBlocked ())

let private createContextMenuStrip (): ContextMenuStrip =
    let menu = new ContextMenuStrip()
    let settings = createSettingsMenuItem()
    let properties = createPropertiesMenuItem()
    let info = createInfoMenuItem()
    // Before MenuStyle.apply: it spaces the items shown when the menu opens
    menu.Opening.Add(fun _ ->
        followColorMode ()
        updatePropertiesMenuItem properties
        // Not opened during a switch or the error of a load: their questions and errors have no owner
        // if the settings dialog is not shown, a setting could be changed meanwhile
        settings.Enabled <- (switchHolds = 0)
        info.Enabled <- (switchHolds = 0))
    MenuStyle.apply menu
    let add = fun (item: ToolStripMenuItem) -> menu.Items.Add(item) |> ignore
    // The settings are in the dialog. Pause is also switched by a double click on the icon.
    add settings
    add (createRemapMenuItem())
    add properties
    add (createPauseMenuItem())
    addSeparator menu.Items

    add info
    add (createExitMenuItem())

    menu

// TaskbarCreated, sent by Explorer when it starts (again): NotifyIcon adds its icon again then. A
// precaution, as the Java and Rust versions: Windows may block a message from Explorer to a program
// run as administrator (UIPI), but the icon has not been seen lost without this (2.20.3, Windows 11).
// For all the windows of the process: that of NotifyIcon is its own.
let private allowTaskbarCreated () =
    let msg = WinAPI.RegisterWindowMessage("TaskbarCreated")
    if msg = 0u || not (WinAPI.ChangeWindowMessageFilter(msg, 1u)) then
        Debug.WriteLine("allowTaskbarCreated: " + Runtime.InteropServices.Marshal.GetLastPInvokeErrorMessage())

let setSystemTray (): unit =
    allowTaskbarCreated ()
    let ni = notifyIcon
    ni.Icon <- getTrayIcon false
    ni.Text <- getTrayText false
    ni.Visible <- true
    ni.ContextMenuStrip <- createContextMenuStrip()
    // A double click of the left button only: DoubleClick is also raised for the other buttons
    // (e.g. two right clicks to open the menu)
    ni.MouseDoubleClick.Add (fun e -> if e.Button = MouseButtons.Left then Pause.toggleMode())
    
let mutable private initStateMEH: unit -> unit = (fun () -> ())
let mutable private initStateKEH: unit -> unit = (fun () -> ())
let mutable private offerEW: MouseEvent -> bool = (fun me -> false)

let setInitStateMEH f = initStateMEH <- f
let setInitStateKEH f = initStateKEH <- f
let setOfferEW f = offerEW <- f

let mutable private forgetPresses: unit -> unit = (fun () -> ())
let setForgetPresses f = forgetPresses <- f

let mutable private resetRemapState: unit -> unit = (fun () -> ())
let setResetRemapState f = resetRemapState <- f

// What a reset ends of the triggers' state (resetState): each event ends what it may have left
// behind, the table below (RESET_...)
// The scroll it ends: none, a mouse trigger's, the keyboard trigger's, or any
[<RequireQualifiedAccess>]
type private ScrollReset = Keep | Mouse | Keyboard | Any

// What it does with the buttons' records: keeps them; resets those of the mouse handlers (the
// double trigger's wait canceled, LastFlags' buttons); also releases the buttons held as remapped
// (Windows.resetRemapState, as Apply releases them); or forgets the presses of the hook (Windows.
// forgetPresses, which releases them too: their ups may have been missed)
[<RequireQualifiedAccess>]
type private ButtonsReset = Keep | Reset | Release | Forget

// What it does with the keys' records: keeps them; resets the keyboard handler's, the keys
// suppressed having their up suppressed alone (LastFlags.SuppressedKeysToLoneUp); or forgets them
// all (their ups may have been missed, or will not be seen)
[<RequireQualifiedAccess>]
type private KeysReset = Keep | LoneUp | Clear

type private Reset = { scroll: ScrollReset; buttons: ButtonsReset; keys: KeysReset }

// initState (Esc, --sendInitState): the scroll ended, the triggers' state reset, and the buttons held
// as remapped released: the up of the button pressed may have been missed (e.g. released over a
// window of a higher integrity level), and the button sent for it would stay pressed. Still held,
// its physical up is dropped (an up whose down did not reach the application).
let private RESET_INIT_STATE =
    { scroll = ScrollReset.Any; buttons = ButtonsReset.Release; keys = KeysReset.LoneUp }
// Pause turned on: as initState, its scroll ended by Scroll.SetPause (under its lock). The
// buttons' records forgotten (Windows.forgetPresses, as the remapped buttons released): the mouse hook
// is removed while paused, it sees none of their ups.
let private RESET_PAUSE_ON =
    { RESET_INIT_STATE with scroll = ScrollReset.Keep; buttons = ButtonsReset.Forget }
// The mouse hook lost (see mouseHookLost): the mouse triggers' only
let private RESET_MOUSE_HOOK_LOST =
    { scroll = ScrollReset.Mouse; buttons = ButtonsReset.Forget; keys = KeysReset.Keep }
// The keyboard hook lost or removed (see keyboardHookGone): the keyboard trigger's only
let private RESET_KEYBOARD_HOOK_GONE =
    { scroll = ScrollReset.Keyboard; buttons = ButtonsReset.Keep; keys = KeysReset.Clear }
// The input lost (see inputLost): all
let private RESET_INPUT_LOST =
    { scroll = ScrollReset.Any; buttons = ButtonsReset.Forget; keys = KeysReset.Clear }

// On the input thread (InputThread): from the hooks (Esc), and from the UI thread (the commands, Pause,
// the session events, the hooks lost), with no event handled in the middle of it
let private resetState (r: Reset) =
    InputThread.invoke (fun () ->
        if r.buttons <> ButtonsReset.Keep then
            // The physical ups now pass W10Wheel: the wheel events queued are not sent. A down resent
            // before and sent after its physical up is dropped by the hook (Windows.dropResent). As
            // Pause does (again for it: as it is).
            newPauseGeneration ()
            // Cancel the double trigger's wait before the buttons are reset: its timeout would set
            // their state again after it (its down resent, with no up resent for it)
            offerEW(Cancel) |> ignore
            initStateMEH()

        if r.keys <> KeysReset.Keep then
            initStateKEH()

        if r.buttons <> ButtonsReset.Keep then
            LastFlags.InitButtons()

        match r.keys with
        | KeysReset.LoneUp -> LastFlags.SuppressedKeysToLoneUp()
        | KeysReset.Clear -> LastFlags.ResetKeys()
        | KeysReset.Keep -> ()

        match r.buttons with
        | ButtonsReset.Release -> resetRemapState ()
        | ButtonsReset.Forget -> forgetPresses ()
        | ButtonsReset.Keep | ButtonsReset.Reset -> ()

        match r.scroll with
        | ScrollReset.Any -> exitScrollMode()
        | ScrollReset.Mouse ->
            if (Scroll.IsMode && not Scroll.ByKeyboard) then exitScrollMode()
        | ScrollReset.Keyboard ->
            if Scroll.IsMode && Scroll.ByKeyboard then exitScrollMode()
        | ScrollReset.Keep -> ())

let initState () =
    resetState RESET_INIT_STATE

// The keyboard hook has been removed, or replaced after Windows had removed the old one
// (KEventHandler.changeTrigger, hookLost): the scroll mode of the trigger key (which would not end)
// is ended, and the keys' records are forgotten
let keyboardHookGone () =
    resetState RESET_KEYBOARD_HOOK_GONE

// The mouse hook has been replaced (reinstallHooks), and Windows had removed the old one (e.g. for
// a timeout): buttons may have been released, and pressed again, with no hook to see it, and a
// scroll mode they started would not end (the moves suppressed). The mouse triggers' records are
// reset (also those of the hook: Windows.forgetPresses) and that scroll mode is ended. A keyboard
// scroll goes on, and the keys' records are kept (the keyboard hook was not lost). A hook replaced
// while the old one was still installed missed nothing: this is not called then.
mouseHookLost <- (fun () ->
    Debug.WriteLine("mouseHookLost")
    // As initState: the double trigger's wait is canceled (its down not resent)
    resetState RESET_MOUSE_HOOK_LOST)

// The session was locked or unlocked, or the system suspended or resumed (SessionEvents): the hooks
// saw none of the input meanwhile (it went to the secure desktop, or was lost), so a trigger
// released then would keep its scroll mode (the moves suppressed), and a key or a button released
// then would keep its records. As initState, and the records of all keys and buttons are forgotten
// (Windows.forgetPresses): none is still held from before (e.g. a key passed over an excluded
// program and released while locked would pass its next press). Done at the event, not when the
// hooks are installed again later (a scroll started after it goes on). Not after the hooks have
// been removed for the exit.
let inputLost () =
    Debug.WriteLine("inputLost")
    if not (WinHook.isClosed ()) then
        resetState RESET_INPUT_LOST

// The mouse hook is removed while paused (Pause.Mode), so nothing the handlers wait for completes:
// e.g. the double trigger's wait would resend a down after the timeout although the up has already
// passed. Cancel the wait and reset their state (scroll mode is left by Scroll.SetPause), as at
// the exit.
onPauseOn <- (fun () ->
    // A down resent by W10Wheel (double trigger) that has passed the hook as the button itself is
    // released by the physical up, which passes while paused too. One sent as another button is
    // released now (Windows.forgetPresses), and one not sent yet is not sent (Windows.sendBatch).
    resetState RESET_PAUSE_ON)

// For the tests (W10Wheel.Tests): the settings the handlers read, set as a load sets them, and the
// events of the hooks as the program calls them (without the files, the dialogs and the hooks
// themselves)
module internal ForTests =
    let setTrigger (name: string) = setTrigger name
    let setTargetVKCode (name: string) = setTargetVKCode name
    let setNumber (name: string) (n: int) = setNumberOfName name n
    let setBoolean (name: string) (b: bool) = setBooleanOfName name b
    let setSendMiddleClick (b: bool) = Volatile.Write(sendMiddleClick, b)
    let setDraggedLock (b: bool) = Scroll.DraggedLock <- b
    let needsKeyboardHook (b: bool) = needsKeyboardHook b
    // The keyboard hook removed (setKeyboardHookOf), replaced after Windows removed the old one, or
    // installed where there was none
    let keyboardHookRemoved () = changeKeyboardTrigger (getTargetVKCode()) false
    let keyboardHookLost () = keyboardHookLost ()
    let keyboardHookInstalled () = keyboardHookInstalled ()
    let mouseHookLost () = mouseHookLost ()
    // The handlers' state reset as Pause is turned on (its scroll ended by Scroll.SetPause)
    let pauseOn () = onPauseOn ()
    // The triggers' state reset as initState resets it, the buttons held as remapped kept (not
    // released: Windows.resetRemapState)
    let resetTriggers () = resetState { RESET_INIT_STATE with buttons = ButtonsReset.Reset }
    // Toggles Pause without touching tray menu items or reinstalling Windows hooks
    let setPaused (b: bool) = Pause.SetModeCore b
    // The properties files (in Properties.USER_DIR)
    let reloadProperties () = (tryReloadProperties ()).IsNone
    let setDeviceScroll (id: string) (b: bool) = setDeviceScroll id b
    // The settings of the programs set as by a load, or by Reset to defaults
    let loadProgramSettings (lines: string[]) = programSettingsFile.Load lines
    // Add with a name, and Delete of the selected properties (its confirmation: Host.showTaskDialog)
    let addProperties (name: string) = addPropertiesWith (fun () -> Some name)
    let deleteProperties () = deleteProperties null
    // Reset to defaults, without its confirmation
    let resetToDefaults () = resetToDefaults ()
    // While UAC is answered (restartAsAdminWith)
    let setRestarting (b: bool) = restarting <- b
    // The menu of the tray icon (not shown), its texts translated with the language
    let newTrayMenu () =
        notifyIcon.ContextMenuStrip <- createContextMenuStrip ()
        notifyIcon.ContextMenuStrip
    let removeTrayMenu () = notifyIcon.ContextMenuStrip <- null
    let setUILanguage (lang: string) = setUILanguage lang
    // A new settings dialog, that of the menu from then on (the one before is left to the test, to dispose)
    let newSettingsDialog () =
        let dialog = createSettingsDialog ()
        settingsDialog <- Some dialog
        dialog
    // The dialogs of the menu (made on first use, as when they are opened), and whether they are made
    let dialogsMade () = settingsDialog.IsSome, remapDialog.IsSome
    // The next ones made anew, as at the start (those made are left to the test, to dispose)
    let forgetDialogs () =
        settingsDialog <- None
        settingsLeft <- None
        remapDialog <- None
        remapLeft <- None
    let settingsDialog () = getSettingsDialog ()
    let remapDialog () = getRemapDialog ()
    // The mode of Windows, not that of the computer of the tests
    let setWindowsColorMode (mode: SystemColorMode) = windowsColorMode <- (fun () -> mode)
    let storeStatus () = storeStatus ()
    let splitPrograms (files: string[]) = splitPrograms files
    let unstoredReason (settingsUnstored: bool) = unstoredReason settingsUnstored
    // The default values kept as at startup, before any setting is changed (the first load would keep
    // the settings as they are then)
    let saveDefaults () = saveDefaults ()
    let defaultSetting (key: string) = defaultProp.GetPropertyOption key
    // The custom table set as by the settings dialog
    let setCustomTable (thresholds: int[]) (multipliers: double[]) = setCustomTable thresholds multipliers
    // The mouse triggers of the settings dialog (value, text shown), in their order
    let triggerItems () = triggerItems
