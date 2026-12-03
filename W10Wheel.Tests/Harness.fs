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
let private excludedPoints = HashSet<int * int>()
let mutable rawInputFails = false
let private sent = ConcurrentQueue<WinAPI.MINPUT>()
let mutable private failSendInput: (WinAPI.MINPUT -> bool) = (fun _ -> false)

// The sender held (holdSender): SendInput waits, as when it is slow or busy
let private senderGate = new ManualResetEventSlim(true)

// What the application gets, in its order: the physical events passed (their message and
// mouseData) and the inputs sent (they pass the hook after, injected)
let private appLog = ConcurrentQueue<Choice<int * uint32, WinAPI.MINPUT>>()

let EXCLUDED_PROGRAM = @"C:\Games\game.exe"
let private OTHER_PROGRAM = @"C:\Apps\app.exe"
let private EXCLUDED_WINDOW = nativeint 2
let private OTHER_WINDOW = nativeint 1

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
// A window (PANES) with a content area (CONTENT, over x 0 to 300) and its horizontal ScrollBar under
// it (CONTENT_HBAR: 0, 300 to 300, 320) side by side
let PANES = nativeint 13
let CONTENT = nativeint 14
let CONTENT_HBAR = nativeint 15
// Two panes one above the other in a window (STACK), each with its horizontal ScrollBar under it:
// UPPER (y 400 to 500) and UPPER_HBAR, LOWER (520 to 620) and LOWER_HBAR (found first). And in
// another (STACK_NO_UPPER_BAR), the upper pane (TOP: 700 to 800) has none, the lower one
// (BOTTOM: 800 to 900) has BOTTOM_HBAR.
let STACK = nativeint 16
let UPPER = nativeint 17
let UPPER_HBAR = nativeint 18
let LOWER = nativeint 19
let LOWER_HBAR = nativeint 20
let STACK_NO_UPPER_BAR = nativeint 21
let TOP = nativeint 22
let BOTTOM = nativeint 23
let BOTTOM_HBAR = nativeint 24
// And one (STACK_THIN) like that, the lower pane lower than its scroll bar: TOP_OF_THIN (1000 to
// 1100, no bar), THIN (1100 to 1114), THIN_HBAR (1114 to 1131)
let STACK_THIN = nativeint 25
let TOP_OF_THIN = nativeint 26
let THIN = nativeint 27
let THIN_HBAR = nativeint 28
// And one (DIVIDED) with a line of 1 pixel between a pane and its scroll bar: DIVIDED_PANE (1200
// to 1300), DIVIDER (1300 to 1301), DIVIDED_HBAR (1301 to 1318)
let DIVIDED = nativeint 29
let DIVIDED_PANE = nativeint 30
let DIVIDER = nativeint 31
let DIVIDED_HBAR = nativeint 32
// A window (GRIP_VIEW) with a size grip (GRIP: a ScrollBar of SBS_SIZEGRIP), no horizontal scroll bar
let GRIP_VIEW = nativeint 33
let GRIP = nativeint 34
// A ScrollBar with no parent (ORPHAN_BAR: e.g. a top-level one, or one just destroyed)
let ORPHAN_BAR = nativeint 35
// A pane (FOLDED_PANE: 1400 to 1500) and a ScrollBar folded to no height under it (FOLDED_HBAR) in a window (FOLDED)
let FOLDED = nativeint 36
let FOLDED_PANE = nativeint 37
let FOLDED_HBAR = nativeint 38
// A window (ZEROS_VIEW) with two ScrollBars: one of no height (ZERO_BAR, found first), and LIVE_BAR
let ZEROS_VIEW = nativeint 39
let ZERO_BAR = nativeint 40
let LIVE_BAR = nativeint 41
// A window (SPLIT) that draws left and right panes itself (x 0 to 150, 150 to 300), each with its
// horizontal ScrollBar under it in the window (LEFT_HBAR, found first, and RIGHT_HBAR)
let SPLIT = nativeint 42
let LEFT_HBAR = nativeint 43
let RIGHT_HBAR = nativeint 44
// A window of another program (not HSCROLL_PROGRAM) with its own horizontal scroll bar
let OTHER_TREE = nativeint 45
// A window (SINKS) whose upper and lower panes (y 1500 to 1600, 1620 to 1720) have each their
// horizontal ScrollBar under them in a child window of their own: UPPER_SINK_HBAR (1600 to 1620) in
// UPPER_SINK, LOWER_SINK_HBAR (1720 to 1740) in LOWER_SINK (found first)
let SINKS = nativeint 46
let UPPER_SINK = nativeint 47
let LOWER_SINK = nativeint 48
let UPPER_SINK_HBAR = nativeint 49
let LOWER_SINK_HBAR = nativeint 50
// A window (TOP_BAR_VIEW) with one horizontal ScrollBar at its top (TOP_HBAR: 1800 to 1820)
let TOP_BAR_VIEW = nativeint 51
let TOP_HBAR = nativeint 52
// A window (MIXED) whose upper pane (1900 to 2000) has its ScrollBar in it (MIXED_UPPER_HBAR: 2000
// to 2020), and its lower pane (2020 to 2120) in a child window (MIXED_SINK: MIXED_LOWER_HBAR, 2120
// to 2140)
let MIXED = nativeint 53
let MIXED_UPPER_HBAR = nativeint 54
let MIXED_SINK = nativeint 55
let MIXED_LOWER_HBAR = nativeint 56
// A window (ROWS) that draws three rows itself, the two upper ones with their ScrollBars under them
// (ROW1_HBAR: 2300 to 2320, ROW2_HBAR: 2420 to 2440), the lowest one (2440 to 2540) none
let ROWS = nativeint 57
let ROW1_HBAR = nativeint 58
let ROW2_HBAR = nativeint 59
// A window (UPPER_ONLY: its client area from 2600) that draws an upper pane (2600 to 2700) with its
// ScrollBar under it (UPPER_ONLY_HBAR: 2700 to 2720) and a lower pane (2720 to 2820) with none
let UPPER_ONLY = nativeint 60
let UPPER_ONLY_HBAR = nativeint 61
// The same, with the ScrollBar of the upper pane (WRAPPED_HBAR: 3000 to 3020) in a thin child window
// around it (BAR_WRAPPER: its client area from 3000) of the window (WRAPPED_PANES: its client area
// from 2900)
let WRAPPED_PANES = nativeint 62
let BAR_WRAPPER = nativeint 63
let WRAPPED_HBAR = nativeint 64
// A window (BAR_CUT_OFF: its client area from 3200) with its ScrollBar above its client area
// (CUT_OFF_HBAR: 3100 to 3120, e.g. scrolled out of it), not under the cursor
let BAR_CUT_OFF = nativeint 65
let CUT_OFF_HBAR = nativeint 66
// A window (CLIPPING: its client area 3500 to 3700) with a ScrollBar at its top (SHOWN_TOP_HBAR: 3500
// to 3520), and a child window (CLIPPER: its client area 3550 to 3600) whose ScrollBar
// (CLIPPED_HBAR: 3650 to 3670) is out of its client area (hidden by it, shown still to
// IsWindowVisible)
let CLIPPING = nativeint 67
let SHOWN_TOP_HBAR = nativeint 68
let CLIPPER = nativeint 69
let CLIPPED_HBAR = nativeint 70
// A window (NEAR_FAR: its client area 3800 to 4000) with a ScrollBar in a child window (NEAR_HBAR:
// 3854 to 3874, in NEAR_SINK) and one in it (FAR_HBAR: 3959 to 3979)
let NEAR_FAR = nativeint 71
let NEAR_SINK = nativeint 72
let NEAR_HBAR = nativeint 73
let FAR_HBAR = nativeint 74
let private hScrollWindows =
    set [ LIST_VIEW; LIST_SINK; LIST_HBAR; LIST_VSINK; LIST_VBAR; TREE_VIEW; NO_BAR_VIEW; PANES; CONTENT; CONTENT_HBAR
          STACK; UPPER; UPPER_HBAR; LOWER; LOWER_HBAR; STACK_NO_UPPER_BAR; TOP; BOTTOM; BOTTOM_HBAR
          STACK_THIN; TOP_OF_THIN; THIN; THIN_HBAR; DIVIDED; DIVIDED_PANE; DIVIDER; DIVIDED_HBAR
          GRIP_VIEW; GRIP; ORPHAN_BAR; FOLDED; FOLDED_PANE; FOLDED_HBAR
          ZEROS_VIEW; ZERO_BAR; LIVE_BAR; SPLIT; LEFT_HBAR; RIGHT_HBAR
          SINKS; UPPER_SINK; LOWER_SINK; UPPER_SINK_HBAR; LOWER_SINK_HBAR; TOP_BAR_VIEW; TOP_HBAR
          MIXED; MIXED_UPPER_HBAR; MIXED_SINK; MIXED_LOWER_HBAR; ROWS; ROW1_HBAR; ROW2_HBAR
          UPPER_ONLY; UPPER_ONLY_HBAR; WRAPPED_PANES; BAR_WRAPPER; WRAPPED_HBAR; BAR_CUT_OFF; CUT_OFF_HBAR
          CLIPPING; SHOWN_TOP_HBAR; CLIPPER; CLIPPED_HBAR; NEAR_FAR; NEAR_SINK; NEAR_HBAR; FAR_HBAR ]
let private scrollBars =
    set [ LIST_HBAR; LIST_VBAR; CONTENT_HBAR; UPPER_HBAR; LOWER_HBAR; BOTTOM_HBAR; THIN_HBAR; DIVIDED_HBAR; GRIP; ORPHAN_BAR
          FOLDED_HBAR; ZERO_BAR; LIVE_BAR; LEFT_HBAR; RIGHT_HBAR; UPPER_SINK_HBAR; LOWER_SINK_HBAR; TOP_HBAR
          MIXED_UPPER_HBAR; MIXED_LOWER_HBAR; ROW1_HBAR; ROW2_HBAR; UPPER_ONLY_HBAR; WRAPPED_HBAR; CUT_OFF_HBAR
          SHOWN_TOP_HBAR; CLIPPED_HBAR; NEAR_HBAR; FAR_HBAR ]
// The client areas of the windows whose scroll bars are looked for in them (TOP_BAR_VIEW: its bar at
// its top)
let private clientRects =
    dict [ LIST_VIEW, (0, 0, 300, 200); LIST_SINK, (0, 180, 300, 200); ZEROS_VIEW, (0, 0, 300, 200)
           SPLIT, (0, 100, 300, 320)
           SINKS, (0, 1500, 300, 1740); UPPER_SINK, (0, 1600, 300, 1620); LOWER_SINK, (0, 1720, 300, 1740)
           TOP_BAR_VIEW, (0, 1800, 300, 2000)
           MIXED, (0, 1900, 300, 2140); MIXED_SINK, (0, 2120, 300, 2140)
           ROWS, (0, 2200, 300, 2540)
           UPPER_ONLY, (0, 2600, 300, 2820)
           WRAPPED_PANES, (0, 2900, 300, 3120); BAR_WRAPPER, (0, 3000, 300, 3020)
           BAR_CUT_OFF, (0, 3200, 300, 3400)
           CLIPPING, (0, 3500, 300, 3700); CLIPPER, (0, 3550, 300, 3600)
           NEAR_FAR, (0, 3800, 300, 4000); NEAR_SINK, (0, 3854, 300, 3874) ]
let private windowStyles =
    dict [ LIST_VBAR, WinAPI.SBS_VERT; TREE_VIEW, WinAPI.WS_HSCROLL; GRIP, WinAPI.SBS_SIZEGRIP; OTHER_TREE, WinAPI.WS_HSCROLL ]
let private windowParents =
    dict [ LIST_SINK, LIST_VIEW; LIST_HBAR, LIST_SINK; LIST_VSINK, LIST_VIEW; LIST_VBAR, LIST_VSINK
           CONTENT, PANES; CONTENT_HBAR, PANES
           LOWER_HBAR, STACK; UPPER, STACK; UPPER_HBAR, STACK; LOWER, STACK
           BOTTOM_HBAR, STACK_NO_UPPER_BAR; TOP, STACK_NO_UPPER_BAR; BOTTOM, STACK_NO_UPPER_BAR
           THIN_HBAR, STACK_THIN; TOP_OF_THIN, STACK_THIN; THIN, STACK_THIN
           DIVIDED_HBAR, DIVIDED; DIVIDER, DIVIDED; DIVIDED_PANE, DIVIDED
           GRIP, GRIP_VIEW; FOLDED_PANE, FOLDED; FOLDED_HBAR, FOLDED
           ZERO_BAR, ZEROS_VIEW; LIVE_BAR, ZEROS_VIEW
           LEFT_HBAR, SPLIT; RIGHT_HBAR, SPLIT
           LOWER_SINK, SINKS; UPPER_SINK, SINKS; UPPER_SINK_HBAR, UPPER_SINK; LOWER_SINK_HBAR, LOWER_SINK
           TOP_HBAR, TOP_BAR_VIEW
           MIXED_UPPER_HBAR, MIXED; MIXED_SINK, MIXED; MIXED_LOWER_HBAR, MIXED_SINK
           ROW1_HBAR, ROWS; ROW2_HBAR, ROWS
           UPPER_ONLY_HBAR, UPPER_ONLY
           BAR_WRAPPER, WRAPPED_PANES; WRAPPED_HBAR, BAR_WRAPPER
           CUT_OFF_HBAR, BAR_CUT_OFF
           SHOWN_TOP_HBAR, CLIPPING; CLIPPER, CLIPPING; CLIPPED_HBAR, CLIPPER
           FAR_HBAR, NEAR_FAR; NEAR_SINK, NEAR_FAR; NEAR_HBAR, NEAR_SINK ]
let private windowRects =
    dict [ CONTENT, (0, 100, 300, 300); CONTENT_HBAR, (0, 300, 300, 320)
           UPPER, (0, 400, 300, 500); UPPER_HBAR, (0, 500, 300, 520)
           LOWER, (0, 520, 300, 620); LOWER_HBAR, (0, 620, 300, 640)
           TOP, (0, 700, 300, 800); BOTTOM, (0, 800, 300, 900); BOTTOM_HBAR, (0, 900, 300, 920)
           TOP_OF_THIN, (0, 1000, 300, 1100); THIN, (0, 1100, 300, 1114); THIN_HBAR, (0, 1114, 300, 1131)
           DIVIDED_PANE, (0, 1200, 300, 1300); DIVIDER, (0, 1300, 300, 1301); DIVIDED_HBAR, (0, 1301, 300, 1318)
           FOLDED_PANE, (0, 1400, 300, 1500); FOLDED_HBAR, (0, 1500, 300, 1500)
           LIST_HBAR, (0, 180, 300, 200); ORPHAN_BAR, (0, 90, 300, 110)
           ZERO_BAR, (0, 200, 300, 200); LIVE_BAR, (0, 180, 300, 200)
           LEFT_HBAR, (0, 300, 150, 320); RIGHT_HBAR, (150, 300, 300, 320)
           UPPER_SINK_HBAR, (0, 1600, 300, 1620); LOWER_SINK_HBAR, (0, 1720, 300, 1740)
           TOP_HBAR, (0, 1800, 300, 1820)
           MIXED_UPPER_HBAR, (0, 2000, 300, 2020); MIXED_LOWER_HBAR, (0, 2120, 300, 2140)
           ROW1_HBAR, (0, 2300, 300, 2320); ROW2_HBAR, (0, 2420, 300, 2440)
           UPPER_ONLY_HBAR, (0, 2700, 300, 2720)
           BAR_WRAPPER, (0, 3000, 300, 3020); WRAPPED_HBAR, (0, 3000, 300, 3020)
           CUT_OFF_HBAR, (0, 3100, 300, 3120)
           SHOWN_TOP_HBAR, (0, 3500, 300, 3520); CLIPPER, (0, 3550, 300, 3600); CLIPPED_HBAR, (0, 3650, 300, 3670)
           NEAR_HBAR, (0, 3854, 300, 3874); FAR_HBAR, (0, 3959, 300, 3979) ]

// The messages posted (WM_HSCROLL): the window, the request and the scroll bar
let private posted = ConcurrentQueue<nativeint * nativeint * nativeint>()
// The messages that can still be posted (then posting fails, e.g. a queue full): all by default
let mutable postsLeft = Int32.MaxValue
let mutable wheelScrollChars = 3u

// The AUMIDs looked up (of a process or a frame), and the paths of the processes, since the last
// reset
let mutable appIdLookups = 0
let mutable pathLookups = 0

// The timer of the LR trigger's wait running (what its tick calls): ticked by waitTimesOut
let mutable private waitTimer: (unit -> unit) option = None

let private installHost () =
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
    Host.getAsyncKeyState <- (fun vk -> lock keysDown (fun () -> if keysDown.Contains vk then 0x8000s else 0s))
    Host.setSystemCursor <- (fun _ _ -> ())
    Host.restoreSystemCursors <- (fun () -> true)
    Host.registerRawInputDevices <- (fun rid ->
        // RIDEV_REMOVE (unregister) always succeeds
        not rawInputFails || rid.[0].dwFlags = WinAPI.RawInput.RIDEV_REMOVE)
    Host.callNextMouseHook <- (fun _ _ wParam info ->
        if info.flags &&& 1u = 0u then appLog.Enqueue(Choice1Of2(int wParam, info.mouseData))
        PASSED)
    Host.callNextKeyboardHook <- (fun _ _ _ _ -> PASSED)
    Host.getCursorPos <- (fun () -> Some(cursor))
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
    Host.clientRect <- (fun hWnd -> match clientRects.TryGetValue hWnd with | true, r -> Some r | _ -> None)
    Host.parentWindow <- (fun hWnd -> match windowParents.TryGetValue hWnd with | true, p -> p | _ -> IntPtr.Zero)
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

// The folder of the properties files: one of this run of the tests (in the temp folder), not
// the user's profile, nor another run's (the tests empty it, StoreTests). Deleted at the end.
let private userDir = lazy (
    let dir = Directory.CreateTempSubdirectory("W10Wheel.Tests-").FullName
    AppDomain.CurrentDomain.ProcessExit.Add(fun _ -> deleteFolder dir)
    dir)

let private initialized = lazy (
    Properties.USER_DIR <- userDir.Value
    // Before any test changes a setting: the defaults (Reset to defaults) are those of a start
    Ctx.ForTests.saveDefaults ()
    installHost ()
    Program.initSetFunctions ())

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
    Remap.ForTests.reset ()
    Ctx.inputLost ()
    takeSent Int32.MaxValue 50 |> ignore
    appLog.Clear()
    lock keysDown (fun () -> keysDown.Clear())
    excludedPoints.Clear()
    pointWindows.Clear()
    replacedAfterLookup.Clear()
    appIdLookups <- 0
    pathLookups <- 0
    cursor <- WinAPI.POINT(500, 400)
    rawInputFails <- false
    Ctx.setExcludedPrograms [||]
    Ctx.setHScrollPrograms [||]
    posted.Clear()
    postsLeft <- Int32.MaxValue
    wheelScrollChars <- 3u
    Ctx.ForTests.setSendMiddleClick false
    Ctx.ForTests.setDraggedLock false
    Ctx.ForTests.setNumber DataID.scrollLocktime 200
    Ctx.ForTests.setNumber DataID.pollTimeout 200
    Ctx.ForTests.setNumber DataID.horizontalThreshold 75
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
// A move of other software (injected)
let moveInjected (x: int) (y: int) (time: int) = mouse WM_MOUSEMOVE (mouseInfo x y 0u 1u (uint32 time) 0UL)

// What a sent input is (its button and whether a down), and the input as the hook gets it back
// (injected, with its dwExtraInfo)
let private inputEvents = [
    (WinAPI.Event.MOUSEEVENTF_LEFTDOWN, (Left, true)); (WinAPI.Event.MOUSEEVENTF_LEFTUP, (Left, false))
    (WinAPI.Event.MOUSEEVENTF_RIGHTDOWN, (Right, true)); (WinAPI.Event.MOUSEEVENTF_RIGHTUP, (Right, false))
    (WinAPI.Event.MOUSEEVENTF_MIDDLEDOWN, (Middle, true)); (WinAPI.Event.MOUSEEVENTF_MIDDLEUP, (Middle, false)) ]

let buttonOfInput (input: WinAPI.MINPUT): (Button * bool) option =
    let flags = int input.mi.dwFlags
    let x () = if int input.mi.mouseData = WinAPI.XBUTTON1 then X1 else X2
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
        let x = if Mouse.isXButton1 mouseData then X1 else X2
        if msg = WM_LBUTTONDOWN then Some(Left, true) elif msg = WM_LBUTTONUP then Some(Left, false)
        elif msg = WM_RBUTTONDOWN then Some(Right, true) elif msg = WM_RBUTTONUP then Some(Right, false)
        elif msg = WM_MBUTTONDOWN then Some(Middle, true) elif msg = WM_MBUTTONUP then Some(Middle, false)
        elif msg = WM_XBUTTONDOWN then Some(x, true) elif msg = WM_XBUTTONUP then Some(x, false)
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

let VK_PAUSE = 0x13
let VK_LMENU = 0xA4
let VK_A = 0x41
