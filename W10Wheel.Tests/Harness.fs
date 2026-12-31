module Harness

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The handlers called as the hooks call them (Dispatcher.mouseProc, keyboardProc), with the calls
// to Windows replaced (Host): no input is sent, no cursor changed. The state of the handlers is
// in modules, one of each: the tests run one at a time (DisableTestParallelization), each from a
// reset (Harness.reset).

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.IO
open System.Runtime.InteropServices
open System.Text.Json.Nodes
open System.Threading
open Xunit

open WinAPI.Message

[<assembly: CollectionBehavior(DisableTestParallelization = true)>]
do ()

type Decision =
    | Pass
    | Suppress

// What the fake Host returns for a passed event (CallNextHookEx): the handlers suppress with 1
let private PASSED = nativeint 0x5A5A
let private decisionOf (res: nativeint) =
    if res = PASSED then Pass
    elif res = nativeint 1 then Suppress
    else failwithf "unexpected hook result: %d" res

// The fake state of the desktop
let private keysDown = HashSet<int>()
let mutable private cursor = WinAPI.POINT(500, 400)
// The system cursors set (Host.setSystemCursor: three for a change of the cursor of scroll mode)
let mutable cursorChanges = 0
let private excludedPoints = HashSet<int * int>()
let mutable rawInputFails = false
// The cursor position cannot be read (GetCursorPos), until the next reset
let mutable cursorFails = false
let private sent = ConcurrentQueue<WinAPI.MINPUT>()
let mutable private failSendInput: (WinAPI.MINPUT -> bool) = (fun _ -> false)

// The keyboard hook installed (a handle of no hook), and whether installing it fails, until the
// next reset
let mutable keyboardHooked = false
let mutable keyboardHookFails = false
let private KEYBOARD_HOOK = nativeint 0x5A5B
// The errors shown (Host.showErrorBox), and what is done while one is (e.g. to look at the state
// then), until the next reset
let private errorsShown = List<string>()
// The owner of the last one (null if none)
let mutable errorOwner: System.Windows.Forms.IWin32Window = null
let mutable whileErrorShown: unit -> unit = ignore
// The questions and the messages (Host.showTaskDialog): what is done while one is shown, and whether
// its first button is pressed (else the last one: Cancel, or OK if it is alone), until the next reset
let mutable answerDialog: System.Windows.Forms.TaskDialogPage -> bool = (fun _ -> false)
let private dialogsShown = List<string>()

// The sender held (holdSender): SendInput waits, as when it is slow or busy
let private senderGate = new ManualResetEventSlim(true)

// What the application gets, in its order: the physical events passed (their message and
// mouseData) and the inputs sent (they pass the hook after, injected)
let private appLog = ConcurrentQueue<Choice<int * uint32, WinAPI.MINPUT>>()

let EXCLUDED_PROGRAM = @"C:\Games\game.exe"
let private OTHER_PROGRAM = @"C:\Apps\app.exe"
let private EXCLUDED_WINDOW = nativeint 2
let private OTHER_WINDOW = nativeint 1

// The times a window open over another one was brought to the front (Host.showPopupOf)
let mutable popupsShown = 0

// The apps (Apps): a UWP app, its frame (of ApplicationFrameHost.exe, the top-level window) with
// its CoreWindow in it (of the app's process), and a packaged program (its path in WindowsApps,
// changed at its updates). A window's process is its handle.
let UWP_APP = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"
let PACKAGED_APP = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"
let private FRAME_HOST = @"C:\Windows\System32\ApplicationFrameHost.exe"
let private APP_FRAME = nativeint 3
let private PACKAGED_WINDOW = nativeint 4
let private APP_CORE = nativeint 5
let private pointWindows = Dictionary<int * int, nativeint>()
// The window at a point replaced by another once it has been looked up (replaceAfterLookup)
let private replacedAfterLookup = Dictionary<int * int, nativeint>()

// The windows of H-Scroll Compatibility, of HSCROLL_PROGRAM: a file list (as that of Explorer) with
// a horizontal ScrollBar control in a window in it (LIST_SINK), and a vertical one; a tree view with
// its own horizontal scroll bar (WS_HSCROLL); a window with neither
let HSCROLL_PROGRAM = @"C:\Windows\explorer.exe"
let LIST_VIEW = nativeint 6
let LIST_SINK = nativeint 7
let LIST_HBAR = nativeint 8
let private LIST_VSINK = nativeint 9
let private LIST_VBAR = nativeint 10
let TREE_VIEW = nativeint 11
let private NO_BAR_VIEW = nativeint 12
// A window (PANES) with a content area (CONTENT) and its horizontal ScrollBar beside it
// (CONTENT_HBAR), not in it
let PANES = nativeint 13
let CONTENT = nativeint 14
let CONTENT_HBAR = nativeint 15
// A window (SPLIT) with two horizontal ScrollBars (LEFT_HBAR, RIGHT_HBAR: of panes it draws itself)
let SPLIT = nativeint 16
let LEFT_HBAR = nativeint 17
let RIGHT_HBAR = nativeint 18
// A window (SINKS) with two horizontal ScrollBars in its children (UPPER_SINK_HBAR in UPPER_SINK,
// LOWER_SINK_HBAR in LOWER_SINK)
let SINKS = nativeint 19
let UPPER_SINK = nativeint 20
let LOWER_SINK = nativeint 21
let UPPER_SINK_HBAR = nativeint 22
let LOWER_SINK_HBAR = nativeint 23
// A window (DEEP) with a horizontal ScrollBar in the child (DEEP_INNER) of its child (DEEP_OUTER):
// deeper than its children's children
let DEEP = nativeint 24
let DEEP_OUTER = nativeint 25
let DEEP_INNER = nativeint 26
let DEEP_HBAR = nativeint 27
// A window (GRIP_VIEW) with a size grip (GRIP: a ScrollBar of SBS_SIZEGRIP), no horizontal scroll bar
let GRIP_VIEW = nativeint 33
let GRIP = nativeint 34
// A ScrollBar with no parent (ORPHAN_BAR: e.g. a top-level one, or one just destroyed)
let ORPHAN_BAR = nativeint 35
// A window (ZEROS_VIEW) with two ScrollBars: one of no height (ZERO_BAR, found first), and LIVE_BAR
let ZEROS_VIEW = nativeint 39
let ZERO_BAR = nativeint 40
let LIVE_BAR = nativeint 41
// A window of another program (not HSCROLL_PROGRAM) with its own horizontal scroll bar
let OTHER_TREE = nativeint 45
// A window (OUT_VIEW) with a horizontal ScrollBar (OUT_HBAR) in a child (OUT_SINK) out of it (hidden
// by it, shown still to IsWindowVisible)
let OUT_VIEW = nativeint 46
let OUT_SINK = nativeint 47
let OUT_HBAR = nativeint 48
// A window (SPAN_VIEW: 2200 to 2300) with a child (SPAN_SINK: 2400 to 2500) out of it, whose
// horizontal ScrollBar (SPAN_HBAR: 2290 to 2410) overlaps both, not where they overlap (none):
// hidden
let SPAN_VIEW = nativeint 49
let SPAN_SINK = nativeint 50
let SPAN_HBAR = nativeint 51
// A window (TITLE_VIEW) with two horizontal ScrollBars: one in its title bar (TITLE_HBAR: out of its
// client area, hidden), one shown (SHOWN_HBAR)
let TITLE_VIEW = nativeint 52
let TITLE_HBAR = nativeint 53
let SHOWN_HBAR = nativeint 54
// A window (CLIP_VIEW) out of the client area of its parent (CLIP_TOP) in part, with two horizontal
// ScrollBars in it: one in that part (CLIP_HIDDEN_HBAR: hidden by CLIP_TOP), one shown
// (CLIP_SHOWN_HBAR)
let CLIP_TOP = nativeint 55
let CLIP_VIEW = nativeint 56
let CLIP_SHOWN_HBAR = nativeint 57
let CLIP_HIDDEN_HBAR = nativeint 58
let private hScrollWindows =
    set [ LIST_VIEW; LIST_SINK; LIST_HBAR; LIST_VSINK; LIST_VBAR; TREE_VIEW; NO_BAR_VIEW; PANES; CONTENT; CONTENT_HBAR
          SPLIT; LEFT_HBAR; RIGHT_HBAR; SINKS; UPPER_SINK; LOWER_SINK; UPPER_SINK_HBAR; LOWER_SINK_HBAR
          DEEP; DEEP_OUTER; DEEP_INNER; DEEP_HBAR; GRIP_VIEW; GRIP; ORPHAN_BAR; ZEROS_VIEW; ZERO_BAR; LIVE_BAR
          OUT_VIEW; OUT_SINK; OUT_HBAR; SPAN_VIEW; SPAN_SINK; SPAN_HBAR; TITLE_VIEW; TITLE_HBAR; SHOWN_HBAR
          CLIP_TOP; CLIP_VIEW; CLIP_SHOWN_HBAR; CLIP_HIDDEN_HBAR ]
let private scrollBars =
    set [ LIST_HBAR; LIST_VBAR; CONTENT_HBAR; LEFT_HBAR; RIGHT_HBAR; UPPER_SINK_HBAR; LOWER_SINK_HBAR; DEEP_HBAR; GRIP
          ORPHAN_BAR; ZERO_BAR; LIVE_BAR; OUT_HBAR; SPAN_HBAR; TITLE_HBAR; SHOWN_HBAR; CLIP_SHOWN_HBAR; CLIP_HIDDEN_HBAR ]
let private windowStyles =
    dict [ LIST_VBAR, WinAPI.SBS_VERT; TREE_VIEW, WinAPI.WS_HSCROLL; GRIP, WinAPI.SBS_SIZEGRIP; OTHER_TREE, WinAPI.WS_HSCROLL ]
// In the order of the children of a window (FindWindowEx)
let private windowParents =
    dict [ LIST_SINK, LIST_VIEW; LIST_HBAR, LIST_SINK; LIST_VSINK, LIST_VIEW; LIST_VBAR, LIST_VSINK
           CONTENT, PANES; CONTENT_HBAR, PANES
           LEFT_HBAR, SPLIT; RIGHT_HBAR, SPLIT
           UPPER_SINK, SINKS; LOWER_SINK, SINKS; UPPER_SINK_HBAR, UPPER_SINK; LOWER_SINK_HBAR, LOWER_SINK
           DEEP_OUTER, DEEP; DEEP_INNER, DEEP_OUTER; DEEP_HBAR, DEEP_INNER
           GRIP, GRIP_VIEW
           ZERO_BAR, ZEROS_VIEW; LIVE_BAR, ZEROS_VIEW
           OUT_SINK, OUT_VIEW; OUT_HBAR, OUT_SINK
           SPAN_SINK, SPAN_VIEW; SPAN_HBAR, SPAN_SINK
           TITLE_HBAR, TITLE_VIEW; SHOWN_HBAR, TITLE_VIEW
           CLIP_VIEW, CLIP_TOP; CLIP_SHOWN_HBAR, CLIP_VIEW; CLIP_HIDDEN_HBAR, CLIP_VIEW ]
// The rectangles of the windows (a scroll bar of no height: ZERO_BAR; one out of its parent:
// OUT_HBAR)
let private windowRects =
    dict [ LIST_VIEW, (0, 0, 300, 200); LIST_SINK, (0, 180, 300, 200); LIST_HBAR, (0, 180, 300, 200)
           CONTENT_HBAR, (0, 300, 300, 320)
           SPLIT, (0, 100, 300, 320); LEFT_HBAR, (0, 300, 150, 320); RIGHT_HBAR, (150, 300, 300, 320)
           SINKS, (0, 1500, 300, 1740); UPPER_SINK, (0, 1600, 300, 1620); LOWER_SINK, (0, 1720, 300, 1740)
           UPPER_SINK_HBAR, (0, 1600, 300, 1620); LOWER_SINK_HBAR, (0, 1720, 300, 1740)
           DEEP_HBAR, (0, 180, 300, 200)
           ORPHAN_BAR, (0, 90, 300, 110)
           ZEROS_VIEW, (0, 0, 300, 200); ZERO_BAR, (0, 200, 300, 200); LIVE_BAR, (0, 180, 300, 200)
           OUT_VIEW, (0, 1900, 300, 2100); OUT_SINK, (0, 1900, 300, 2000); OUT_HBAR, (0, 2050, 300, 2070)
           SPAN_VIEW, (0, 2200, 300, 2300); SPAN_SINK, (0, 2400, 300, 2500); SPAN_HBAR, (0, 2290, 300, 2410)
           TITLE_VIEW, (0, 2600, 300, 2800); TITLE_HBAR, (0, 2605, 300, 2620); SHOWN_HBAR, (0, 2780, 300, 2800)
           CLIP_TOP, (0, 3000, 300, 3300); CLIP_VIEW, (0, 3000, 300, 3200)
           CLIP_SHOWN_HBAR, (0, 3080, 300, 3095); CLIP_HIDDEN_HBAR, (0, 3150, 300, 3170) ]
// The client areas of the windows (TITLE_VIEW: under its title bar; CLIP_TOP: smaller than
// CLIP_VIEW), as their rectangles if not given
let private clientRects = dict [ TITLE_VIEW, (0, 2630, 300, 2800); CLIP_TOP, (0, 3000, 300, 3100) ]

// The messages posted (WM_HSCROLL): the window, the request and the scroll bar
let private posted = ConcurrentQueue<nativeint * nativeint * nativeint>()
// The messages that can still be posted (then posting fails, e.g. a queue full): all by default
let mutable postsLeft = Int32.MaxValue
let mutable wheelScrollChars = 3u
// The notches played (Host.playNotches): the count of each call
let private notchesPlayed = ConcurrentQueue<int>()

// The windows destroyed (destroyWindow): no parent from then on (GetAncestor of no window)
let private destroyedWindows = HashSet<nativeint>()

// The AUMIDs looked up (of a process or a frame), and the paths of the processes, since the last
// reset
let mutable appIdLookups = 0
let mutable pathLookups = 0

// The timer of the LR trigger's wait running (what its tick calls): ticked by waitTimesOut
let mutable private waitTimer: (unit -> unit) option = None

// The clock of the inertial scroll (advanceTime), and its timer running (glideTicks)
let mutable private now = 0.0
let mutable private glideTimer: (unit -> unit) option = None
// The step of the time of the messages (setTickStep)
let mutable private tickStep = 1.0
// How fast it goes, to the clock of the inertial scroll (setTickRate)
let mutable private tickRate = 1.0
let private tickTime () = int64 (floor (now * tickRate / tickStep) * tickStep)

// The mice connected (their hDevice): their path and hardware ID (None: it cannot be read). The inputs
// of RawInput in the queue (their time), taken by the hook of a button (Devices) or by the message loop
// (deliverRaw), known by their number (hRawInput).
let private mice = Dictionary<nativeint, string * string option>()
let private rawQueue = Queue<int>()
let private rawInputs = Dictionary<int, Host.RawMouse * uint32>()
// How many times the queue has been looked in, and the flags of the last registration
let mutable rawTaken = 0
let mutable rawRegistered = 0u
let mutable buttonsSwapped = false
// What is run on another thread (Host.runApart): at once, or kept until runKept (keepApart)
let mutable keepApart = false
let private kept = Queue<unit -> unit>()
let runKept () = while kept.Count > 0 do kept.Dequeue() ()
let private productNames = Dictionary<string, string>()

let private installHost () =
    Host.milliseconds <- (fun () -> now)
    Host.tickCount <- (fun () -> uint32 (tickTime ()))
    Host.startGlideTimer <- (fun tick -> glideTimer <- Some tick)
    Host.stopGlideTimer <- (fun () -> glideTimer <- None)
    Host.startWaitTimer <- (fun _ tick -> waitTimer <- Some tick)
    Host.stopWaitTimer <- (fun () -> waitTimer <- None)
    Host.sendInput <- (fun input ->
        senderGate.Wait()
        if failSendInput input then
            false
        else
            sent.Enqueue input
            appLog.Enqueue(Choice2Of2 input)
            true)
    Host.playNotches <- (fun n -> notchesPlayed.Enqueue n)
    Host.installKeyboardHook <- (fun _ ->
        if keyboardHookFails then
            IntPtr.Zero
        else
            keyboardHooked <- true
            KEYBOARD_HOOK)
    Host.removeHook <- (fun _ ->
        keyboardHooked <- false
        true)
    Host.showErrorBox <- (fun owner text _ ->
        errorOwner <- owner
        errorsShown.Add text
        whileErrorShown ())
    Host.showTaskDialog <- (fun _ page ->
        dialogsShown.Add page.Heading
        let first = answerDialog page
        page.Buttons.[if first then 0 else page.Buttons.Count - 1])
    Host.showPopupOf <- (fun _ -> popupsShown <- popupsShown + 1)
    Host.getAsyncKeyState <- (fun vk -> lock keysDown (fun () -> if keysDown.Contains vk then 0x8000s else 0s))
    Host.setSystemCursor <- (fun _ _ -> Interlocked.Increment(&cursorChanges) |> ignore)
    Host.restoreSystemCursors <- (fun () -> true)
    Host.registerRawInputDevices <- (fun rid ->
        // RIDEV_REMOVE (unregister) always succeeds
        let ok = not rawInputFails || rid.[0].dwFlags = WinAPI.RawInput.RIDEV_REMOVE
        if ok then rawRegistered <- rid.[0].dwFlags
        ok)
    Host.takeRawInput <- (fun hWnd ->
        rawTaken <- rawTaken + 1
        if rawQueue.Count = 0 then
            ValueNone
        else
            let n = rawQueue.Dequeue()
            let mutable msg = WinAPI.MSG()
            msg.hwnd <- hWnd
            msg.message <- uint32 WinAPI.RawInput.WM_INPUT
            msg.lParam <- nativeint n
            msg.time <- snd rawInputs.[n]
            ValueSome msg)
    Host.readRawInput <- (fun h -> ValueSome(fst rawInputs.[int h]))
    Host.releaseRawInput <- (fun msg -> rawInputs.Remove(int msg.lParam) |> ignore)
    Host.areButtonsSwapped <- (fun () -> buttonsSwapped)
    Host.rawMice <- (fun () -> Some(Array.ofSeq mice.Keys))
    Host.devicePath <- (fun h -> match mice.TryGetValue h with | true, (path, _) -> Some path | _ -> None)
    Host.hardwareId <- (fun path -> mice.Values |> Seq.tryPick (fun (p, id) -> if p = path then id else None))
    Host.productName <- (fun path -> match productNames.TryGetValue path with | true, name -> Some name | _ -> None)
    Host.runApart <- (fun f -> if keepApart then kept.Enqueue f else f ())
    Host.callNextMouseHook <- (fun _ _ wParam info ->
        if info.flags &&& 1u = 0u then appLog.Enqueue(Choice1Of2(int wParam, info.mouseData))
        PASSED)
    Host.callNextKeyboardHook <- (fun _ _ _ _ -> PASSED)
    Host.getCursorPos <- (fun () -> if cursorFails then None else Some(cursor))
    Host.windowFromPoint <- (fun pt ->
        let found =
            match pointWindows.TryGetValue((pt.x, pt.y)) with
            | true, hWnd -> hWnd
            | _ -> if excludedPoints.Contains((pt.x, pt.y)) then EXCLUDED_WINDOW else OTHER_WINDOW
        // Another window there from now on (replaceAfterLookup)
        match replacedAfterLookup.TryGetValue((pt.x, pt.y)) with
        | true, hWnd ->
            replacedAfterLookup.Remove((pt.x, pt.y)) |> ignore
            pointWindows.[(pt.x, pt.y)] <- hWnd
        | _ -> ()
        found)
    Host.rootWindow <- (fun hWnd ->
        let rec root w = match windowParents.TryGetValue w with | true, p -> root p | _ -> w
        if hWnd = APP_CORE then APP_FRAME else root hWnd)
    Host.processIdOfWindow <- (fun hWnd -> uint32 hWnd)
    Host.fullPathOfProcess <- (fun pid ->
        pathLookups <- pathLookups + 1
        let hWnd = nativeint pid
        Some(if hWnd = EXCLUDED_WINDOW then EXCLUDED_PROGRAM
             elif hWnd = APP_FRAME then FRAME_HOST
             elif hWnd = PACKAGED_WINDOW then @"C:\Program Files\WindowsApps\Microsoft.WindowsNotepad_11.2609.11.0_x64__8wekyb3d8bbwe\Notepad\Notepad.exe"
             elif hWnd = APP_CORE then @"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_11.2607.0.0_x64__8wekyb3d8bbwe\CalculatorApp.exe"
             elif hScrollWindows.Contains hWnd then HSCROLL_PROGRAM
             else OTHER_PROGRAM))
    Host.appIdOfProcess <- (fun pid ->
        appIdLookups <- appIdLookups + 1
        let hWnd = nativeint pid
        if hWnd = APP_CORE then Some(UWP_APP) elif hWnd = PACKAGED_WINDOW then Some(PACKAGED_APP) else None)
    Host.appIdOfFrame <- (fun hWnd ->
        appIdLookups <- appIdLookups + 1
        if hWnd = APP_FRAME then Some(UWP_APP) else None)
    Host.isAdmin <- (fun () -> true)
    Host.windowStyle <- (fun hWnd -> match windowStyles.TryGetValue hWnd with | true, s -> s | _ -> 0L)
    Host.isWindowVisible <- (fun _ -> true)
    Host.className <- (fun hWnd -> if scrollBars.Contains hWnd then "ScrollBar" else "")
    Host.windowRect <- (fun hWnd -> match windowRects.TryGetValue hWnd with | true, r -> Some r | _ -> None)
    Host.clientRect <- (fun hWnd ->
        match clientRects.TryGetValue hWnd with
        | true, r -> Some r
        | _ -> Host.windowRect hWnd)
    Host.parentWindow <- (fun hWnd ->
        match windowParents.TryGetValue hWnd with
        | true, p when not (destroyedWindows.Contains hWnd) -> p
        | _ -> IntPtr.Zero)
    Host.childWindows <- (fun hWnd ->
        windowParents |> Seq.filter (fun kv -> kv.Value = hWnd) |> Seq.map (fun kv -> kv.Key) |> List.ofSeq)
    Host.postMessage <- (fun hWnd msg wParam lParam ->
        if postsLeft <= 0 || msg <> WinAPI.WM_HSCROLL then
            false
        else
            postsLeft <- postsLeft - 1
            posted.Enqueue((hWnd, wParam, lParam))
            true)
    Host.wheelScrollChars <- (fun () -> wheelScrollChars)

let private deleteFolder (dir: string) =
    try
        if Directory.Exists(dir) then
            for f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories) do
                try
                    File.SetAttributes(f, FileAttributes.Normal)
                    File.Delete(f)
                with _ -> ()
            Directory.Delete(dir, true)
    with _ -> ()

// The folder of the settings files: one of this run of the tests (in the temp folder), not
// the user's profile, nor another run's (the tests empty it, StoreTests). Deleted at the end.
let private userDir = lazy (
    let dir = Directory.CreateTempSubdirectory("W10Wheel.Tests-").FullName
    AppDomain.CurrentDomain.ProcessExit.Add(fun _ -> deleteFolder dir)
    dir)

let private initialized = lazy (
    Properties.USER_DIR <- userDir.Value
    // Light, as the tests start (Application.SetColorMode is not called), whatever Windows is
    Ctx.ForTests.setWindowsColorMode Windows.Forms.SystemColorMode.Classic
    installHost ()
    Program.initSetFunctions ())

// A mouse connected (hDevice, its hardware ID and the name of its product), or removed, as RawInput
// tells it (WM_INPUT_DEVICE_CHANGE) if it is registered for it
let private toldOfDevices () = rawRegistered &&& WinAPI.RawInput.RIDEV_DEVNOTIFY <> 0u
let connectNamed (device: nativeint) (id: string option) (name: string) =
    let path = sprintf @"\\?\HID#%d" device
    mice.[device] <- (path, id)
    if name <> "" then productNames.[path] <- name
    if toldOfDevices () then Devices.ForTests.arrive device
let connect (device: nativeint) (id: string) = connectNamed device (Some id) ""
let disconnect (device: nativeint) =
    mice.Remove device |> ignore
    if toldOfDevices () then Devices.ForTests.remove device
// Not told (e.g. asleep)
let disconnectSilently (device: nativeint) = mice.Remove device |> ignore

// An input of RawInput queued, and all those queued handled by the message loop
let mutable private lastRaw = 0
let queueRaw (m: Host.RawMouse) (time: int) =
    // Not received while not registered
    if rawRegistered <> 0u && rawRegistered <> WinAPI.RawInput.RIDEV_REMOVE then
        lastRaw <- lastRaw + 1
        rawInputs.[lastRaw] <- (m, uint32 time)
        rawQueue.Enqueue lastRaw
let deliverRaw () = while RawInput.handleNext () do ()
let rawQueued () = rawQueue.Count

let setKeyDown (vk: int) (down: bool) =
    lock keysDown (fun () -> if down then keysDown.Add vk |> ignore else keysDown.Remove vk |> ignore)

let setCursor (x: int) (y: int) = cursor <- WinAPI.POINT(x, y)

// A point in the window of an excluded program (EXCLUDED_PROGRAM, excluded by exclude)
let addExcludedPoint (x: int) (y: int) = excludedPoints.Add((x, y)) |> ignore
let exclude () = Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]

// A point on the frame of the UWP app (e.g. its title bar), in its CoreWindow, and in the window of
// the packaged program
let addAppFramePoint (x: int) (y: int) = pointWindows.[(x, y)] <- APP_FRAME
let addAppCorePoint (x: int) (y: int) = pointWindows.[(x, y)] <- APP_CORE
let addPackagedPoint (x: int) (y: int) = pointWindows.[(x, y)] <- PACKAGED_WINDOW

// A point in a window of H-Scroll Compatibility (e.g. LIST_VIEW, TREE_VIEW), or in one of its
// program with no scroll bar
let addHScrollPoint (x: int) (y: int) (hWnd: nativeint) = pointWindows.[(x, y)] <- hWnd
let addNoBarPoint (x: int) (y: int) = pointWindows.[(x, y)] <- NO_BAR_VIEW

// The window at a point replaced by hWnd once it has been looked up (e.g. a popup shown there
// meanwhile)
let replaceAfterLookup (x: int) (y: int) (hWnd: nativeint) = replacedAfterLookup.[(x, y)] <- hWnd

// A window destroyed (e.g. a scroll bar made again)
let destroyWindow (hWnd: nativeint) = destroyedWindows.Add hWnd |> ignore

// The counts of the notches played since the last call (or reset)
let takeNotchesPlayed (): int list =
    let res = notchesPlayed.ToArray() |> List.ofArray
    notchesPlayed.Clear()
    res

// The errors shown since the last call (or reset)
let takeErrorsShown (): string list =
    let res = List.ofSeq errorsShown
    errorsShown.Clear()
    res

// The headings of the questions and the messages shown since the last call (or reset)
let takeDialogsShown (): string list =
    let res = List.ofSeq dialogsShown
    dialogsShown.Clear()
    res

// The messages posted since the last call
let takePosted (): (nativeint * nativeint * nativeint) list =
    let res = List<nativeint * nativeint * nativeint>()
    let mutable m = Unchecked.defaultof<nativeint * nativeint * nativeint>
    while posted.TryDequeue(&m) do
        res.Add m
    List.ofSeq res

// The inputs sent since the last call, waiting up to timeoutMs for count of them (the sender
// thread sends them)
let takeSent (count: int) (timeoutMs: int): WinAPI.MINPUT list =
    let deadline = DateTime.UtcNow.AddMilliseconds(float timeoutMs)
    while sent.Count < count && DateTime.UtcNow < deadline do
        Thread.Sleep(5)
    let res = List<WinAPI.MINPUT>()
    let mutable input = Unchecked.defaultof<WinAPI.MINPUT>
    while sent.TryDequeue(&input) do
        res.Add input
    List.ofSeq res

// The sender held, then let go: the inputs queued meanwhile are sent after the events handled
let holdSender () = senderGate.Reset()
let releaseSender () = senderGate.Set()

// None sent within timeoutMs
let noneSent (timeoutMs: int) = (takeSent Int32.MaxValue timeoutMs).IsEmpty

// The timer of the LR trigger's wait ticks, as WM_TIMER does on the thread of the message loop
// (between the hook's calls): whether one was running
let waitTimesOut (): bool =
    match waitTimer with
    | Some tick ->
        waitTimer <- None
        tick ()
        true
    | None -> false

let isScrolling () = Ctx.isScrollMode ()

let advanceTime (ms: float) = now <- now + ms
// The time of the messages now (wrapping around, as theirs)
let clockTime () = int (tickTime ())
let setTickStep (ms: float) = tickStep <- ms
let setTickRate (rate: float) = tickRate <- rate
let glideTimerRunning () = glideTimer.IsSome
let waitTimerRunning () = waitTimer.IsSome
// A tick of the timer of the inertial scroll, if it is running
let glideTicks () = glideTimer |> Option.iter (fun tick -> tick ())

let setAdmin (b: bool) = Host.isAdmin <- (fun () -> b)
let setPaused (b: bool) = Ctx.ForTests.setPaused b
let setFailSendInput (f: WinAPI.MINPUT -> bool) = failSendInput <- f

// The settings and the state as at a start (the given mouse trigger, keyboard trigger and
// locktime), the desktop as the fake one is at first. Waits for the sender to send what an earlier
// test queued.
let reset (trigger: string) (targetVK: string) =
    initialized.Force()
    releaseSender ()
    failSendInput <- (fun _ -> false)
    Ctx.ForTests.setPaused false
    Host.isAdmin <- (fun () -> true)
    Settings.ForTests.reset ()
    Remap.ForTests.reset ()
    Ctx.inputLost ()
    Devices.ForTests.reset ()
    DeviceNames.ForTests.reset ()
    mice.Clear()
    productNames.Clear()
    rawQueue.Clear()
    rawInputs.Clear()
    kept.Clear()
    keepApart <- false
    buttonsSwapped <- false
    rawTaken <- 0
    takeSent Int32.MaxValue 50 |> ignore
    appLog.Clear()
    lock keysDown (fun () -> keysDown.Clear())
    excludedPoints.Clear()
    pointWindows.Clear()
    replacedAfterLookup.Clear()
    destroyedWindows.Clear()
    appIdLookups <- 0
    pathLookups <- 0
    cursor <- WinAPI.POINT(500, 400)
    rawInputFails <- false
    cursorFails <- false
    WinHook.unhookKeyboard ()
    keyboardHookFails <- false
    whileErrorShown <- ignore
    errorsShown.Clear()
    errorOwner <- null
    answerDialog <- (fun _ -> false)
    dialogsShown.Clear()
    Ctx.ForTests.setBoolean DataID.keyboardHook false
    Ctx.setExcludedPrograms [||]
    Ctx.setHScrollPrograms [||]
    Ctx.programSettings.SetPrograms [||]
    posted.Clear()
    notchesPlayed.Clear()
    postsLeft <- Int32.MaxValue
    wheelScrollChars <- 3u
    Ctx.ForTests.setSendMiddleClick false
    Ctx.ForTests.setDraggedLock false
    for id in [ DataID.ignoreDragWithShift; DataID.ignoreDragWithCtrl; DataID.ignoreDragWithAlt;
                DataID.ignoreDragWithWin ] do
        Ctx.ForTests.setBoolean id false
    Ctx.ForTests.setBoolean DataID.reinstallHooks true
    Ctx.ForTests.setNumber DataID.scrollLocktime 200
    Ctx.ForTests.setNumber DataID.pollTimeout 200
    Ctx.ForTests.setNumber DataID.verticalThreshold 0
    Ctx.ForTests.setNumber DataID.horizontalThreshold 75
    Ctx.ForTests.setNumber DataID.verticalScrollSpeed 100
    Ctx.ForTests.setNumber DataID.horizontalScrollSpeed 100
    Ctx.ForTests.setBoolean DataID.horizontalScroll true
    Ctx.ForTests.setBoolean DataID.reverseScroll false
    Ctx.ForTests.setBoolean DataID.reverseHorizontalScroll false
    Ctx.ForTests.setBoolean DataID.swapScroll false
    Ctx.ForTests.setBoolean DataID.accelTable true
    Ctx.ForTests.setBoolean DataID.customAccelTable false
    Ctx.ForTests.setBoolean DataID.vhAdjusterMode false
    Ctx.ForTests.setBoolean DataID.realWheelMode false
    Ctx.ForTests.setNumber DataID.wheelDelta 120
    Ctx.ForTests.setNumber DataID.vWheelMove 60
    Ctx.ForTests.setNumber DataID.hWheelMove 60
    Ctx.ForTests.setBoolean DataID.quickFirst false
    Ctx.ForTests.setBoolean DataID.quickTurn false
    Ctx.ForTests.setBoolean DataID.notchSound false
    NotchSound.setKind NotchSound.Ratchet
    now <- 100.0
    tickStep <- 1.0
    tickRate <- 1.0
    Ctx.ForTests.setBoolean DataID.inertialScroll false
    Ctx.ForTests.setNumber DataID.inertialScrollStrength 5
    Ctx.ForTests.setNumber DataID.notchSoundVolume 50
    Ctx.ForTests.setNumber DataID.dragThreshold 0
    Ctx.ForTests.setTrigger trigger
    Ctx.ForTests.setTargetVKCode targetVK
    // Nothing kept of the trigger before (changeTrigger), nor of the presses
    Ctx.inputLost ()

// The hook structures, as Windows gives them (made from their bytes: they have no constructor)
let private structOf<'T> (fill: nativeint -> unit): 'T =
    let size = Marshal.SizeOf(typeof<'T>)
    let p = Marshal.AllocHGlobal(size)
    try
        for i in 0 .. size - 1 do Marshal.WriteByte(p, i, 0uy)
        fill p
        let res = Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof<'T>)
        Marshal.PtrToStructure(p, res)
        res :?> 'T
    finally
        Marshal.FreeHGlobal(p)

// The offset of a field (val name: its field may be named name@)
let private offset<'T> (field: string) =
    let flags = Reflection.BindingFlags.Instance ||| Reflection.BindingFlags.Public ||| Reflection.BindingFlags.NonPublic
    let f = typeof<'T>.GetFields(flags) |> Array.find (fun f -> f.Name = field || f.Name = field + "@")
    int (Marshal.OffsetOf(typeof<'T>, f.Name))

let mouseInfo (x: int) (y: int) (mouseData: uint32) (flags: uint32) (time: uint32) (extra: uint64): WinAPI.MSLLHOOKSTRUCT =
    structOf<WinAPI.MSLLHOOKSTRUCT> (fun p ->
        let o = offset<WinAPI.MSLLHOOKSTRUCT>
        Marshal.WriteInt32(p, o "pt", x)
        Marshal.WriteInt32(p, o "pt" + 4, y)
        Marshal.WriteInt32(p, o "mouseData", int mouseData)
        Marshal.WriteInt32(p, o "flags", int flags)
        Marshal.WriteInt32(p, o "time", int time)
        Marshal.WriteInt64(p, o "dwExtraInfo", int64 extra))

let private keyInfo (vk: int) (time: uint32): WinAPI.KBDLLHOOKSTRUCT =
    structOf<WinAPI.KBDLLHOOKSTRUCT> (fun p ->
        let o = offset<WinAPI.KBDLLHOOKSTRUCT>
        Marshal.WriteInt32(p, o "vkCode", vk)
        Marshal.WriteInt32(p, o "time", int time))

let private mouse (msg: int) (info: WinAPI.MSLLHOOKSTRUCT) =
    decisionOf (Dispatcher.mouseProc 0 (nativeint msg) info)

type Button =
    | Left
    | Right
    | Middle
    | X1
    | X2

let private downMsg = function
    | Left -> WM_LBUTTONDOWN | Right -> WM_RBUTTONDOWN | Middle -> WM_MBUTTONDOWN
    | X1 | X2 -> WM_XBUTTONDOWN
let private upMsg = function
    | Left -> WM_LBUTTONUP | Right -> WM_RBUTTONUP | Middle -> WM_MBUTTONUP
    | X1 | X2 -> WM_XBUTTONUP
let private xData = function
    | X1 -> uint32 WinAPI.XBUTTON1 <<< 16
    | X2 -> uint32 WinAPI.XBUTTON2 <<< 16
    | _ -> 0u

// Physical events (not injected) at a point and a time
let down (b: Button) (x: int) (y: int) (time: int) = mouse (downMsg b) (mouseInfo x y (xData b) 0u (uint32 time) 0UL)
let up (b: Button) (x: int) (y: int) (time: int) = mouse (upMsg b) (mouseInfo x y (xData b) 0u (uint32 time) 0UL)
let move (x: int) (y: int) (time: int) = mouse WM_MOUSEMOVE (mouseInfo x y 0u 0u (uint32 time) 0UL)
// An X button of a number (mouseData), down or up
let xButtonOf (number: int) (isDown: bool) (time: int) =
    mouse (if isDown then WM_XBUTTONDOWN else WM_XBUTTONUP) (mouseInfo 10 10 (uint32 number <<< 16) 0u (uint32 time) 0UL)
// A move of other software (injected)
let moveInjected (x: int) (y: int) (time: int) = mouse WM_MOUSEMOVE (mouseInfo x y 0u 1u (uint32 time) 0UL)

// What a sent input is (its button and whether a down), and the input as the hook gets it back
// (injected, with its dwExtraInfo)
let private inputEvents = [
    (WinAPI.Event.MOUSEEVENTF_LEFTDOWN, (Left, true)); (WinAPI.Event.MOUSEEVENTF_LEFTUP, (Left, false))
    (WinAPI.Event.MOUSEEVENTF_RIGHTDOWN, (Right, true)); (WinAPI.Event.MOUSEEVENTF_RIGHTUP, (Right, false))
    (WinAPI.Event.MOUSEEVENTF_MIDDLEDOWN, (Middle, true)); (WinAPI.Event.MOUSEEVENTF_MIDDLEUP, (Middle, false)) ]

// The X button of an input, from mouseData as it is sent (the value itself): another value is a
// wrong input, not taken for X2
let private xOfInput (mouseData: uint32) =
    if int mouseData = WinAPI.XBUTTON1 then X1
    elif int mouseData = WinAPI.XBUTTON2 then X2
    else failwithf "an X button input with a wrong mouseData: %d" mouseData

let buttonOfInput (input: WinAPI.MINPUT): (Button * bool) option =
    let flags = int input.mi.dwFlags
    let x () = xOfInput input.mi.mouseData
    if flags &&& WinAPI.Event.MOUSEEVENTF_XDOWN <> 0 then Some(x (), true)
    elif flags &&& WinAPI.Event.MOUSEEVENTF_XUP <> 0 then Some(x (), false)
    else inputEvents |> List.tryPick (fun (flag, e) -> if flags &&& flag <> 0 then Some e else None)

// The sent input coming back to the hook: its decision (the hook may drop it)
let receive (input: WinAPI.MINPUT) =
    match buttonOfInput input with
    | Some(b, isDown) ->
        // The X button in the high word of mouseData, as the hook gets it; LLMHF_INJECTED
        let info = mouseInfo input.mi.dx input.mi.dy (xData b) 1u 0u (input.mi.dwExtraInfo.ToUInt64())
        mouse (if isDown then downMsg b else upMsg b) info
    | None -> failwith "not a button input"

// The buttons' downs and ups the application has got since the last call, in its order
let takeAppLog (): (Button * bool) list =
    let ofMsg (msg: int) (mouseData: uint32) =
        // Only for an X button message (the others have no button in mouseData): in its high
        // word, as the hook gets it
        let x () = xOfInput (mouseData >>> 16)
        if msg = WM_LBUTTONDOWN then Some(Left, true) elif msg = WM_LBUTTONUP then Some(Left, false)
        elif msg = WM_RBUTTONDOWN then Some(Right, true) elif msg = WM_RBUTTONUP then Some(Right, false)
        elif msg = WM_MBUTTONDOWN then Some(Middle, true) elif msg = WM_MBUTTONUP then Some(Middle, false)
        elif msg = WM_XBUTTONDOWN then Some(x (), true) elif msg = WM_XBUTTONUP then Some(x (), false)
        else None
    let res = List<Button * bool>()
    let mutable e = Unchecked.defaultof<Choice<int * uint32, WinAPI.MINPUT>>
    while appLog.TryDequeue(&e) do
        match e with
        | Choice1Of2(msg, data) -> ofMsg msg data |> Option.iter res.Add
        | Choice2Of2 input -> buttonOfInput input |> Option.iter res.Add
    List.ofSeq res

let keyDown (vk: int) (time: int) = decisionOf (Dispatcher.keyboardProc 0 (nativeint WM_KEYDOWN) (keyInfo vk (uint32 time)))
let keyUp (vk: int) (time: int) = decisionOf (Dispatcher.keyboardProc 0 (nativeint WM_KEYUP) (keyInfo vk (uint32 time)))

// The events of a device, by its hDevice, as they were measured: the input of a button before its hook
// (in the queue then), that of a move after its hook
let private rawButton (b: Button) (isDown: bool): uint16 =
    let down = match b with Left -> 0x1us | Right -> 0x4us | Middle -> 0x10us | X1 -> 0x40us | X2 -> 0x100us
    if isDown then down else down <<< 1
let rawOf (device: nativeint) (buttons: uint16) (x: int) (y: int): Host.RawMouse =
    { device = device; absolute = false; buttons = buttons; x = x; y = y }
let queueButton (device: nativeint) (b: Button) (isDown: bool) (time: int) =
    queueRaw (rawOf device (rawButton b isDown) 0 0) time
let downBy (device: nativeint) (b: Button) (x: int) (y: int) (time: int) =
    queueButton device b true time
    down b x y time
let upBy (device: nativeint) (b: Button) (x: int) (y: int) (time: int) =
    queueButton device b false time
    up b x y time
// A move of the cursor to a point, with the counts of RawInput
let moveBy (device: nativeint) (x: int, y: int) (dx: int, dy: int) (time: int) =
    let res = move x y time
    queueRaw (rawOf device 0us dx dy) time
    deliverRaw ()
    res

let VK_PAUSE = 0x13
let VK_LMENU = 0xA4
let VK_A = 0x41

// The settings file (Settings), in the folder of the tests: after reset, which sets it

let DEFAULT = Settings.DEFAULT_PROFILE

let settingsPath () = Settings.getPath ()

let deleteFiles () =
    for f in Directory.GetFiles(Properties.USER_DIR) do
        File.SetAttributes(f, FileAttributes.Normal)
        File.Delete f

// As a start with this argument
let loadProfile (name: string) =
    Ctx.readSettings (Some name) |> ignore
    Ctx.applySettings ()

// The folder emptied: the default values
let loadEmpty () =
    deleteFiles ()
    loadProfile DEFAULT

let private readDocument (): JsonObject option =
    if File.Exists(settingsPath ()) then Some(JsonNode.Parse(File.ReadAllText(settingsPath ())).AsObject()) else None

// The file changed outside W10Wheel, made if it is not there
let editSettings (change: JsonObject -> unit) =
    let root = readDocument () |> Option.defaultWith Settings.newDocument
    change root
    File.WriteAllText(settingsPath (), Settings.toText root)

// A profile with only these settings, each "name=value": true, false, a number or an array as in JSON, else
// a text. The other profiles stay.
let writeProfile (name: string) (lines: string list) =
    editSettings (fun root ->
        Settings.removeProfile root name
        Settings.addProfile root name name
        let settings = (Settings.getProfile root name).Value.["settings"]
        for line in lines do
            let key, text = line.Substring(0, line.IndexOf '='), line.Substring(line.IndexOf '=' + 1)
            settings.[key] <- (try JsonNode.Parse text with _ -> JsonValue.Create text))

let private machine: Settings.Machine =
    { language = Locale.getLanguage (); windowsDir = Environment.GetFolderPath Environment.SpecialFolder.Windows }

let writeList (name: string) (list: string) (entries: string[]) =
    editSettings (fun root -> Settings.setEntries machine root name list entries)

let writePrograms (name: string) (programs: (string * ProgramSettings.Overrides)[]) =
    editSettings (fun root ->
        Settings.setEntries machine root name Settings.PROGRAMS (Array.map fst programs)
        for entry, overrides in programs do Settings.setOverrides root name entry overrides)

let private profileIn (name: string) = readDocument () |> Option.bind (fun root -> Settings.getProfile root name)

// The names of the profiles in the file
let storedProfiles (): string list =
    match readDocument () |> Option.map (fun root -> root.["profiles"]) with
    | Some(:? JsonObject as ps) -> ps |> Seq.map (fun p -> p.Key) |> Seq.sort |> List.ofSeq
    | _ -> []

// The settings of a profile in the file, each "name=value" (value: its JSON, a text without quotes)
let storedSettings (name: string): string list =
    match profileIn name |> Option.map (fun p -> p.["settings"]) with
    | Some(:? JsonObject as settings) ->
        [ for s in settings -> sprintf "%s=%s" s.Key (if isNull s.Value then "null" else s.Value.ToJsonString().Trim('"')) ]
    | _ -> []

// Whether a list of a profile is in the file, and its entries
let isListStored (name: string) (list: string) = profileIn name |> Option.exists (fun p -> p.ContainsKey list)
let storedList (name: string) (list: string): string[] = Settings.getEntries machine (profileIn name) list
let storedPrograms (name: string) = Settings.getPrograms machine (profileIn name)

// The file opened by another program that shares nothing: neither read nor written
let lockSettings () = new FileStream(settingsPath (), FileMode.Open, FileAccess.Read, FileShare.None)

let setSettingsReadOnly (b: bool) =
    File.SetAttributes(settingsPath (), if b then FileAttributes.ReadOnly else FileAttributes.Normal)

// The mappings and the devices, as lines: "key=value", those of a device after its ID in brackets

let private setLine (o: JsonObject) (line: string) =
    let key, text = line.Substring(0, line.IndexOf '='), line.Substring(line.IndexOf '=' + 1)
    o.[key] <- (try JsonNode.Parse text with _ -> JsonValue.Create text)

let private lineOf (key: string) (node: JsonNode) = sprintf "%s=%s" key (node.ToJsonString().Trim('"'))

let private setDevicesIn (root: JsonObject) (lines: string list) =
    let devices = JsonArray()
    for line in lines do
        if line.StartsWith '[' then
            let o = JsonObject()
            o.["id"] <- JsonValue.Create(line.Trim('[', ']'))
            devices.Add(o :> JsonNode)
        elif line <> "" then
            setLine (devices.[devices.Count - 1].AsObject()) line
    root.["devices"] <- devices

// In the file
let writeRemap (lines: string list) =
    editSettings (fun root ->
        let remap = JsonObject()
        for line in lines do setLine remap line
        root.["remap"] <- remap)
let writeDevices (lines: string list) = editSettings (fun root -> setDevicesIn root lines)

let private partIn (name: string) =
    readDocument () |> Option.bind (fun root -> Option.ofObj root.[name])
let storedRemap (): string list =
    match partIn "remap" with
    | Some node -> [ for p in node.AsObject() -> lineOf p.Key p.Value ]
    | None -> []
let storedDevices (): string list =
    match partIn "devices" with
    | Some node ->
        [ for device in node.AsArray() do
            for p in device.AsObject() -> if p.Key = "id" then sprintf "[%s]" (p.Value.GetValue<string>()) else lineOf p.Key p.Value ]
    | None -> []

// In use and in the document, not in the file
let setDevices (lines: string list) =
    setDevicesIn (Settings.getDocument ()) lines
    InputThread.invoke (fun () ->
        DeviceSettings.apply (DeviceSettings.read (Settings.getDocument ()))
        Remap.devicesChanged ())
// The devices not used for scrolling
let setExcluded (ids: string list) = setDevices (ids |> List.collect (fun id -> [ sprintf "[%s]" id; "scroll=false" ]))
