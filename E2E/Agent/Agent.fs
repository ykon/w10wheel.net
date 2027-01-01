module Agent

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The test agent of the E2E tests (E2E/Run-E2E.ps1). Run in Windows Sandbox only: it moves the
// cursor and clicks. For each scenario it starts W10Wheel (an E2E build, which takes the inputs sent
// with MARKER as physical) with the settings of the scenario, sends its inputs, and checks what its
// own window gets. Its hook, installed before W10Wheel starts, is called after W10Wheel's (the newest
// hook is called first): it sees what W10Wheel passes on.

open System
open System.Collections.Concurrent
open System.Diagnostics
open System.IO
open System.Runtime.InteropServices
open System.Security.Principal
open System.Threading
open System.Windows.Forms

// As Windows.isE2EInput of W10Wheel
let MARKER = 0x80E2E000un

[<Struct; StructLayout(LayoutKind.Sequential)>]
type MSLLHOOKSTRUCT =
    val x: int
    val y: int
    val mouseData: uint32
    val flags: uint32
    val time: uint32
    val dwExtraInfo: unativeint

[<Struct; StructLayout(LayoutKind.Sequential)>]
type MOUSEINPUT =
    val dx: int
    val dy: int
    val mouseData: uint32
    val dwFlags: uint32
    val time: uint32
    val dwExtraInfo: unativeint
    new(dx, dy, data, flags) = { dx = dx; dy = dy; mouseData = data; dwFlags = flags; time = 0u; dwExtraInfo = MARKER }

[<Struct; StructLayout(LayoutKind.Sequential)>]
type INPUT =
    val inputType: uint32
    val mi: MOUSEINPUT
    new(mi) = { inputType = 0u; mi = mi }

[<Struct; StructLayout(LayoutKind.Sequential)>]
type KBDLLHOOKSTRUCT =
    val vkCode: uint32
    val scanCode: uint32
    val flags: uint32
    val time: uint32
    val dwExtraInfo: unativeint

[<Struct; StructLayout(LayoutKind.Sequential)>]
type KEYBDINPUT =
    val wVk: uint16
    val wScan: uint16
    val dwFlags: uint32
    val time: uint32
    val dwExtraInfo: unativeint
    new(vk, flags) = { wVk = vk; wScan = 0us; dwFlags = flags; time = 0u; dwExtraInfo = MARKER }

// INPUT with a KEYBDINPUT, of the size of the one with a MOUSEINPUT (the union is as the larger)
[<Struct; StructLayout(LayoutKind.Sequential)>]
type KEYINPUT =
    val inputType: uint32
    val ki: KEYBDINPUT
    val padding: uint64
    new(ki) = { inputType = 1u; ki = ki; padding = 0UL }

type HookProc = delegate of int * nativeint * nativeint -> nativeint

[<DllImport("user32.dll", SetLastError = true)>]
extern nativeint SetWindowsHookEx(int idHook, HookProc lpfn, nativeint hMod, uint32 dwThreadId)
[<DllImport("user32.dll")>]
extern nativeint CallNextHookEx(nativeint hhk, int nCode, nativeint wParam, nativeint lParam)
[<DllImport("user32.dll", SetLastError = true)>]
extern uint32 SendInput(uint32 nInputs, INPUT[] pInputs, int cbSize)
[<DllImport("user32.dll", EntryPoint = "SendInput", SetLastError = true)>]
extern uint32 SendKeyInput(uint32 nInputs, KEYINPUT[] pInputs, int cbSize)
[<DllImport("user32.dll")>]
extern bool SetCursorPos(int x, int y)
[<DllImport("user32.dll")>]
extern bool SetProcessDPIAware()
[<DllImport("user32.dll", CharSet = CharSet.Unicode)>]
extern nativeint FindWindowEx(nativeint parent, nativeint after, string cls, string name)
[<DllImport("user32.dll", CharSet = CharSet.Unicode)>]
extern uint32 RegisterWindowMessage(string name)
[<DllImport("user32.dll")>]
extern nativeint SendMessageTimeout(nativeint hWnd, uint32 msg, nativeint wParam, nativeint lParam, uint32 flags, uint32 timeout, nativeint& result)
[<DllImport("kernel32.dll", CharSet = CharSet.Unicode)>]
extern nativeint GetModuleHandle(string name)

[<DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)>]
extern bool QueryFullProcessImageName(nativeint hProcess, uint32 flags, Text.StringBuilder exeName, uint32& size)

type EnumWindowsProc = delegate of nativeint * nativeint -> bool

[<DllImport("user32.dll")>]
extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nativeint lParam)
[<DllImport("user32.dll")>]
extern uint32 GetWindowThreadProcessId(nativeint hWnd, uint32& processId)
[<DllImport("user32.dll", CharSet = CharSet.Unicode)>]
extern int GetWindowText(nativeint hWnd, Text.StringBuilder text, int maxCount)
[<DllImport("user32.dll", CharSet = CharSet.Unicode)>]
extern int GetClassName(nativeint hWnd, Text.StringBuilder name, int maxCount)
[<DllImport("user32.dll")>]
extern bool IsWindowVisible(nativeint hWnd)

// What the hook (passed on by W10Wheel, or sent by it) or the window got
type Source =
    | Hook
    | Window

type Record = { Source: Source; Msg: int; Data: int64; Marked: bool; Injected: bool }

let private records = ConcurrentQueue<Record>()

// What the window shows, for a person who looks at the sandbox: the steps and the results as they
// come, and the records. Written by a timer (showNew), not by the hook: it would be late.
type Shown =
    | Text of string
    | Got of Record

let private shown = ConcurrentQueue<Shown>()

let private show (s: string) = shown.Enqueue(Text s)

let private record (r: Record) =
    records.Enqueue(r)
    shown.Enqueue(Got r)

// The records since the last call added to acc
let private drainTo (acc: ResizeArray<Record>) =
    let mutable r = Unchecked.defaultof<Record>
    while records.TryDequeue(&r) do
        acc.Add(r)

let private hookProc = HookProc(fun nCode wParam lParam ->
    if nCode >= 0 then
        let info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam)
        let marked = info.dwExtraInfo = MARKER
        // Not the moves of the system (the cursor set)
        if int wParam <> 0x200 || marked then
            record { Source = Hook; Msg = int wParam; Data = int64 info.mouseData; Marked = marked
                     Injected = (info.flags &&& 3u) <> 0u }
    CallNextHookEx(0n, nCode, wParam, lParam))

// Data: the virtual-key code
let private keyHookProc = HookProc(fun nCode wParam lParam ->
    if nCode >= 0 then
        let info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam)
        record { Source = Hook; Msg = int wParam; Data = int64 info.vkCode; Marked = (info.dwExtraInfo = MARKER)
                 Injected = (info.flags &&& 0x12u) <> 0u }
    CallNextHookEx(0n, nCode, wParam, lParam))

// The buttons, the wheels and the context menu (asked by a right button up that passed)
let private isWindowRecorded (msg: int) =
    (msg >= 0x201 && msg <= 0x20E) || msg = 0x7B

// The inputs go to its left part (the target), the right part shows what comes (a text box: the
// inputs over it would not reach the form)
type TargetForm() as self =
    inherit Form()
    let shownBox =
        new TextBox(Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                    MaxLength = 0, TabStop = false, Dock = DockStyle.Right,
                    BackColor = Drawing.Color.White, Font = new Drawing.Font("Consolas", 9.0f))
    do
        // Of 96 DPI, larger on a scaled screen (the sandbox has the scale of the host), as the text is.
        // Not DeviceDpi: 96 here, also on a scaled screen.
        use screen = Drawing.Graphics.FromHwnd(0n)
        let scale = float screen.DpiX / 96.0
        let px (n: int) = int (float n * scale)
        let area = Screen.PrimaryScreen.WorkingArea
        self.Text <- "W10Wheel E2E"
        self.TopMost <- true
        self.StartPosition <- FormStartPosition.Manual
        self.Location <- Drawing.Point(px 40, px 40)
        self.Size <- Drawing.Size(min (px 960) (area.Width - px 40), min (px 600) (area.Height - px 40))
        shownBox.Width <- self.ClientSize.Width * 3 / 5
        self.Controls.Add(shownBox)
    member _.ShownBox = shownBox
    // The center of the target, on the screen
    member _.TargetPoint =
        self.PointToScreen(Drawing.Point((self.ClientSize.Width - shownBox.Width) / 2, self.ClientSize.Height / 2))
    override _.OnPaint(e: PaintEventArgs) =
        base.OnPaint(e)
        e.Graphics.DrawString("The inputs are sent here", self.Font, Drawing.Brushes.Gray, 8.0f, 8.0f)
    override _.WndProc(m: Message byref) =
        if isWindowRecorded m.Msg then
            record { Source = Window; Msg = m.Msg; Data = int64 m.WParam; Marked = false; Injected = false }
        base.WndProc(&m)

// What the window and the hooks got, as events. The moves and the keys: the hooks' only (the window
// gets the keys of the focus)
type Event =
    | MouseMove
    | Down of string
    | Up of string
    | Wheel of int
    | HWheel of int
    | ContextMenu
    | KeyDown of string
    | KeyUp of string

let private VK_NONCONVERT = 0x1Dus
let private VK_LCONTROL = 0xA2us

let private keyName (data: int64) =
    if data = int64 VK_NONCONVERT then "NonConvert"
    elif data = int64 VK_LCONTROL then "Ctrl"
    else sprintf "VK_0x%X" data

let private highWord (data: int64) = int (int16 (data >>> 16))
let private xName (data: int64) = if highWord data = 1 then "X1" else "X2"

// The double clicks (the window class has CS_DBLCLKS) are downs
let private eventOf (r: Record): Event option =
    let d = r.Data
    match r.Msg with
    | 0x200 -> Some MouseMove
    | 0x201 | 0x203 -> Some(Down "L")
    | 0x202 -> Some(Up "L")
    | 0x204 | 0x206 -> Some(Down "R")
    | 0x205 -> Some(Up "R")
    | 0x207 | 0x209 -> Some(Down "M")
    | 0x208 -> Some(Up "M")
    | 0x20B | 0x20D -> Some(Down(xName d))
    | 0x20C -> Some(Up(xName d))
    | 0x20A -> Some(Wheel(highWord d))
    | 0x20E -> Some(HWheel(highWord d))
    | 0x7B -> Some ContextMenu
    // Those with Alt too (WM_SYSKEYDOWN, WM_SYSKEYUP)
    | 0x100 | 0x104 -> Some(KeyDown(keyName d))
    | 0x101 | 0x105 -> Some(KeyUp(keyName d))
    | _ -> None

let private showEvent = function
    | MouseMove -> "move"
    | Down b -> b + " down"
    | Up b -> b + " up"
    | Wheel d -> sprintf "wheel %d" d
    | HWheel d -> sprintf "hwheel %d" d
    | ContextMenu -> "context menu"
    | KeyDown k -> k + " down"
    | KeyUp k -> k + " up"

let private showEvents (evs: Event list) =
    if evs.IsEmpty then "nothing" else evs |> List.map showEvent |> String.concat ", "

let private showRecord (r: Record) =
    let src = match r.Source with Hook -> "hook  " | Window -> "window"
    let ev = (match eventOf r with Some e -> showEvent e | None -> sprintf "msg 0x%X" r.Msg)
    sprintf "%s %-14s data=0x%X%s%s" src ev r.Data (if r.Marked then " marked" else "") (if r.Injected then " injected" else "")

// Those come since the last call, at the end of the text (scrolled to it)
let private showNew (box: TextBox) =
    let text = Text.StringBuilder()
    let mutable s = Unchecked.defaultof<Shown>
    while shown.TryDequeue(&s) do
        // Not the moves (one for each step of a move)
        match s with
        | Text t -> text.AppendLine(t) |> ignore
        | Got r when r.Msg <> 0x200 -> text.AppendLine("    " + showRecord r) |> ignore
        | Got _ -> ()
    if text.Length > 0 then box.AppendText(text.ToString())

// The commands of W10Wheel (W10Message, the same protocol in the three versions)
let private HWND_MESSAGE = -3n
let private COMMAND_CLASS = "W10Wheel.Command"
let private W10_MESSAGE_EXIT = 0x0FC8C5BCn
let private W10_MESSAGE_RESUME = 0x0FC8C5BDn
let private W10_MESSAGE_PAUSE = 0x1FC8C5BDn
let private W10_MESSAGE_RELOAD_PROP = 0x0FC8C5BEn

let private commandWindow () = FindWindowEx(HWND_MESSAGE, 0n, COMMAND_CLASS, null)

// Whether W10Wheel has taken it
let private sendCommand (command: nativeint) =
    let hwnd = commandWindow ()
    let mutable result = 0n
    // SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT
    hwnd <> 0n
    && SendMessageTimeout(hwnd, RegisterWindowMessage(COMMAND_CLASS), command, 0n, 0x22u, 5000u, &result) <> 0n
    && result = 1n

// W10Wheel runs a command after it has answered, and nothing tells when it is done
let private COMMAND_MS = 500
// A reload right after the start waits for what the start still does (about a second in the Java version)
let private RELOAD_MS = 1500

let private runCommand (command: nativeint) (waitMs: int) =
    if not (sendCommand command) then failwithf "W10Wheel did not take the command 0x%X" (int64 command)
    Thread.Sleep(waitMs)

// The settings of W10Wheel: the same file for the three versions, with all of them. Written whole, so
// that a step which changes one part keeps the others.
type SettingsFile =
    { // Of the profile Default, with adminCheck=false
      Values: (string * string) list
      // The buttons remapped: remapping is off if empty
      Buttons: (string * string) list
      // The excluded programs
      Programs: string list }

let private settingsPath =
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".W10Wheel.json")

let private jsonText (s: string) = "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""
// An on/off, a number or a text
let private jsonValue (s: string) =
    if s = "true" || s = "false" || fst (Int32.TryParse s) then s else jsonText s
let private jsonObject (items: (string * string) list) =
    items |> List.map (fun (k, json) -> jsonText k + ": " + json) |> String.concat ", " |> sprintf "{ %s }"
let private jsonArray (items: string list) = items |> String.concat ", " |> sprintf "[ %s ]"

let private toJson (file: SettingsFile) =
    let remap = if file.Buttons.IsEmpty then [] else ("enabled", "true") :: file.Buttons
    jsonObject [
        "version", "1"
        "remap", jsonObject [ for k, v in remap -> k, jsonValue v ]
        "profiles", jsonObject [
            "Default", jsonObject [
                "settings", jsonObject [ for k, v in ("adminCheck", "false") :: file.Values -> k, jsonValue v ]
                "exclusions", jsonArray (List.map jsonText file.Programs) ] ] ]

let mutable private written = { Values = []; Buttons = []; Programs = [] }

let private writeSettings (file: SettingsFile) =
    File.WriteAllText(settingsPath, toJson file)
    written <- file

// The path of the agent, the program of the window, as W10Wheel asks it of Windows
let private agentPath =
    let path = Text.StringBuilder(1024)
    let mutable size = uint32 path.Capacity
    use self = Process.GetCurrentProcess()
    if not (QueryFullProcessImageName(self.Handle, 0u, path, &size)) then
        failwithf "QueryFullProcessImageName failed: %d" (Marshal.GetLastWin32Error())
    path.ToString()

// The steps of a scenario: the inputs, and the commands to W10Wheel
type Button =
    | L
    | R
    | M
    | X1
    | X2

type Key =
    | NonConvert
    | Ctrl

type Step =
    | Press of Button
    | Release of Button
    | PressKey of Key
    | ReleaseKey of Key
    | Move of int * int
    // A longer pause after the step before
    | Pause of int
    // W10Wheel paused (true) or resumed
    | SetPaused of bool
    // The settings written with these, then loaded again (the rest of the file as it is)
    | Reload of (string * string) list
    // The excluded programs written, then loaded again (the rest of the file as it is)
    | Exclude of string list

let private send (flags: uint32) (dx: int) (dy: int) (data: uint32) =
    let inputs = [| INPUT(MOUSEINPUT(dx, dy, data, flags)) |]
    if SendInput(1u, inputs, Marshal.SizeOf<INPUT>()) <> 1u then
        failwithf "SendInput failed: %d" (Marshal.GetLastWin32Error())

let private sendKey (key: Key) (flags: uint32) =
    let vk = match key with NonConvert -> VK_NONCONVERT | Ctrl -> VK_LCONTROL
    let inputs = [| KEYINPUT(KEYBDINPUT(vk, flags)) |]
    if SendKeyInput(1u, inputs, Marshal.SizeOf<KEYINPUT>()) <> 1u then
        failwithf "SendInput (key) failed: %d" (Marshal.GetLastWin32Error())

let private downFlag = function L -> 0x2u | R -> 0x8u | M -> 0x20u | X1 | X2 -> 0x80u
let private upFlag = function L -> 0x4u | R -> 0x10u | M -> 0x40u | X1 | X2 -> 0x100u
let private buttonData = function L | R | M -> 0u | X1 -> 1u | X2 -> 2u

// Each step 30 ms after the one before: a hand is not faster
let private STEP_MS = 30

let private runStep = function
    | Press b -> send (downFlag b) 0 0 (buttonData b)
    | Release b -> send (upFlag b) 0 0 (buttonData b)
    | PressKey k -> sendKey k 0u
    | ReleaseKey k -> sendKey k 0x2u
    | Move(dx, dy) -> send 0x1u dx dy 0u
    | Pause ms -> Thread.Sleep(ms)
    | SetPaused paused -> runCommand (if paused then W10_MESSAGE_PAUSE else W10_MESSAGE_RESUME) COMMAND_MS
    | Reload settings ->
        writeSettings { written with Values = settings }
        runCommand W10_MESSAGE_RELOAD_PROP RELOAD_MS
    | Exclude programs ->
        writeSettings { written with Programs = programs }
        runCommand W10_MESSAGE_RELOAD_PROP RELOAD_MS

let private waitUntil (timeoutMs: int) (f: unit -> bool) =
    let sw = Stopwatch.StartNew()
    let mutable ok = f ()
    while not ok && sw.ElapsedMilliseconds < int64 timeoutMs do
        Thread.Sleep(10)
        ok <- f ()
    ok

// Until nothing new has come for quietMs (W10Wheel sends from its own thread, and a double trigger
// waits for its pair): the records then
let private waitQuiet (acc: ResizeArray<Record>) (quietMs: int) (timeoutMs: int) =
    let sw = Stopwatch.StartNew()
    let mutable last = -1
    let mutable lastChange = Stopwatch.StartNew()
    while lastChange.ElapsedMilliseconds < int64 quietMs && sw.ElapsedMilliseconds < int64 timeoutMs do
        Thread.Sleep(10)
        drainTo acc
        if acc.Count <> last then
            last <- acc.Count
            lastChange <- Stopwatch.StartNew()

// Who sent an input that passed W10Wheel (seen by the hook of the agent, called after W10Wheel's): the
// agent (marked: passed on as it came), W10Wheel (a resend, a wheel: injected, not marked), or no
// program (not injected: a device, e.g. a click into the window of the sandbox)
type Sender =
    | Agent
    | W10Wheel
    | Physical

// What a scenario got: the events of the window, and those that passed W10Wheel with their sender
type Seen = { Window: Event list; Hook: (Event * Sender) list }

let private showHook (evs: (Event * Sender) list) =
    if evs.IsEmpty then "nothing"
    else evs |> List.map (fun (e, by) -> sprintf "%s (%s)" (showEvent e) (match by with Agent -> "agent" | W10Wheel -> "W10Wheel" | Physical -> "physical"))
         |> String.concat ", "

let private seenOf (acc: Record seq) =
    let window = acc |> Seq.filter (fun r -> r.Source = Window) |> Seq.choose eventOf |> List.ofSeq
    let hook =
        acc |> Seq.filter (fun r -> r.Source = Hook)
        |> Seq.choose (fun r ->
            let by = if r.Marked then Agent elif r.Injected then W10Wheel else Physical
            eventOf r |> Option.map (fun e -> e, by))
        |> List.ofSeq
    { Window = window; Hook = hook }

// The buttons that passed W10Wheel
let private hookButtons (seen: Seen) =
    seen.Hook |> List.filter (fun (e, _) -> match e with Down _ | Up _ -> true | _ -> false)

// The keys that passed W10Wheel
let private hookKeys (seen: Seen) =
    seen.Hook |> List.filter (fun (e, _) -> match e with KeyDown _ | KeyUp _ -> true | _ -> false)

type Scenario =
    { Name: string
      // The settings of W10Wheel (of the profile Default), with adminCheck=false
      Settings: (string * string) list
      // The buttons remapped (left, right, middle, x1, x2)
      Remap: (string * string) list
      // The excluded programs
      Excluded: string list
      Steps: Step list
      // None if what the window and the hook got is right, else why not
      Check: Seen -> string option }

// What a scenario does not give
let private plain =
    { Name = ""; Settings = []; Remap = []; Excluded = []; Steps = []
      Check = fun _ -> Some "the scenario has no check" }

let private moveDown = List.replicate 10 (Move(0, 10))
let private moveRight = List.replicate 10 (Move(10, 0))

// Only wheels of the direction, at least one. No button and no key passed W10Wheel.
let private scrolls (direction: string) (ofDirection: Event -> bool) (seen: Seen) =
    let evs = seen.Window
    if evs.IsEmpty then Some "no wheel"
    elif not (List.forall ofDirection evs) then Some(sprintf "not only wheels %s: %s" direction (showEvents evs))
    elif not (hookButtons seen).IsEmpty then Some("buttons passed W10Wheel: " + showHook (hookButtons seen))
    elif not (hookKeys seen).IsEmpty then Some("keys passed W10Wheel: " + showHook (hookKeys seen))
    else None

// Down is negative (as a wheel turned toward the user), right is positive. By default a move down
// scrolls down, a move right scrolls right (horizontalScroll is on, reverseScroll off).
let private scrollsDown = scrolls "down" (function Wheel d -> d < 0 | _ -> false)
let private scrollsUp = scrolls "up" (function Wheel d -> d > 0 | _ -> false)
let private scrollsRight = scrolls "right" (function HWheel d -> d > 0 | _ -> false)

// The window got the click (and what it makes of it: thenGot), which W10Wheel sent again: the
// buttons of the agent were held (a double trigger waits for its pair, a drag trigger for a move),
// not passed on
let private clickResent (button: string) (thenGot: Event list) (seen: Seen) =
    let click = [ Down button; Up button ] @ thenGot
    if seen.Window <> click then Some(sprintf "the window got %s" (showEvents seen.Window))
    elif hookButtons seen <> [ Down button, W10Wheel; Up button, W10Wheel ] then
        Some("not the click resent by W10Wheel: " + showHook (hookButtons seen))
    else None

// First a right drag (moveDown) passed on as it came (paused, with a modifier key, or over an excluded
// program), all its moves too, then a scroll down. The keys: those sent, passed on too.
let private passesThenScrolls (keys: Event list) (seen: Seen) =
    let click = [ Down "R"; Up "R"; ContextMenu ]
    let dragged =
        seen.Hook
        |> List.skipWhile (fun (e, _) -> e <> Down "R")
        |> List.takeWhile (fun (e, _) -> e <> Up "R")
        |> List.filter (fun sent -> sent = (MouseMove, Agent))
    let first, rest = List.splitAt (min click.Length seen.Window.Length) seen.Window
    if first <> click then Some(sprintf "not a right click first: %s" (showEvents seen.Window))
    elif hookButtons seen <> [ Down "R", Agent; Up "R", Agent ] then
        Some("not only the first click passed on: " + showHook (hookButtons seen))
    elif dragged.Length <> moveDown.Length then
        Some(sprintf "%d moves of %d passed on in the drag" dragged.Length moveDown.Length)
    elif hookKeys seen <> (keys |> List.map (fun e -> e, Agent)) then
        Some(sprintf "the keys that passed: %s, not %s" (showHook (hookKeys seen)) (showEvents keys))
    else scrollsDown { Window = rest; Hook = [] } |> Option.map (fun why -> "then: " + why)

// First a scroll down, then a click of the button, by the sender. No key passed W10Wheel.
let private scrollsThenClick (button: string) (sender: Sender) (seen: Seen) =
    let click = [ Down button; Up button ]
    let first, last = List.splitAt (max 0 (seen.Window.Length - click.Length)) seen.Window
    if last <> click then Some(sprintf "no click of %s last: %s" button (showEvents seen.Window))
    elif hookButtons seen <> (click |> List.map (fun e -> e, sender)) then
        Some("not only the click: " + showHook (hookButtons seen))
    else scrollsDown { Window = first; Hook = hookKeys seen }

let scenarios: Scenario list = [
    { plain with
        Name = "RightDrag: a drag scrolls, the right button does not reach the window"
        Settings = [ "firstTrigger", "RightDrag" ]
        Steps = [ Press R ] @ moveDown @ [ Release R ]
        Check = scrollsDown }
    { plain with
        Name = "LR: both buttons and a move scroll, no button reaches the window"
        Settings = [ "firstTrigger", "LR" ]
        Steps = [ Press L; Press R ] @ moveDown @ [ Release L; Release R ]
        Check = scrollsDown }
    { plain with
        Name = "LR: a left click alone is held, then sent again as a click"
        Settings = [ "firstTrigger", "LR" ]
        Steps = [ Press L; Release L ]
        Check = clickResent "L" [] }
    { plain with
        Name = "RightDrag: a right click without a move is held, then sent again as a click"
        Settings = [ "firstTrigger", "RightDrag" ]
        Steps = [ Press R; Release R ]
        Check = clickResent "R" [ ContextMenu ] }
    { plain with
        Name = "Middle: a move with the button down scrolls, the middle button does not reach the window"
        Settings = [ "firstTrigger", "Middle" ]
        Steps = [ Press M ] @ moveDown @ [ Release M ]
        Check = scrollsDown }
    // The threshold is of each move (75 pixels by default): the moves here are of 10
    { plain with
        Name = "RightDrag, horizontalThreshold 0: a drag to the right scrolls right"
        Settings = [ "firstTrigger", "RightDrag"; "horizontalThreshold", "0" ]
        Steps = [ Press R ] @ moveRight @ [ Release R ]
        Check = scrollsRight }
    { plain with
        Name = "RightDrag, reverseScroll: a drag down scrolls up"
        Settings = [ "firstTrigger", "RightDrag"; "reverseScroll", "true" ]
        Steps = [ Press R ] @ moveDown @ [ Release R ]
        Check = scrollsUp }
    { plain with
        Name = "RightDrag, paused then resumed: a drag passes as it came, then scrolls"
        Settings = [ "firstTrigger", "RightDrag" ]
        Steps = [ SetPaused true; Press R ] @ moveDown @ [ Release R; SetPaused false; Press R ] @ moveDown @ [ Release R ]
        Check = passesThenScrolls [] }
    { plain with
        Name = "RightDrag, reloaded with reverseScroll: a drag down scrolls up"
        Settings = [ "firstTrigger", "RightDrag" ]
        Steps = [ Reload [ "firstTrigger", "RightDrag"; "reverseScroll", "true" ]; Press R ] @ moveDown @ [ Release R ]
        Check = scrollsUp }
    { plain with
        Name = "X1: a move with the button down scrolls, the X1 button does not reach the window"
        Settings = [ "firstTrigger", "X1" ]
        Steps = [ Press X1 ] @ moveDown @ [ Release X1 ]
        Check = scrollsDown }
    { plain with
        Name = "X2Drag: an X2 click without a move is held, then sent again as a click"
        Settings = [ "firstTrigger", "X2Drag" ]
        Steps = [ Press X2; Release X2 ]
        Check = clickResent "X2" [] }
    { plain with
        Name = "RightDrag, X1 remapped to Right: an X1 click is a right click"
        Settings = [ "firstTrigger", "RightDrag" ]
        Remap = [ "right", "Middle"; "x1", "Right" ]
        Steps = [ Press X1; Release X1 ]
        Check = clickResent "R" [ ContextMenu ] }
    // The trigger is the physical button, the click of it is the one it is remapped to
    { plain with
        Name = "RightDrag, Right remapped to Middle: a right drag scrolls, a right click is a middle click"
        Settings = [ "firstTrigger", "RightDrag" ]
        Remap = [ "right", "Middle"; "x1", "Right" ]
        Steps = [ Press R ] @ moveDown @ [ Release R; Pause 300; Press R; Release R ]
        Check = scrollsThenClick "M" W10Wheel }
    { plain with
        Name = "Keyboard: a move with the key down scrolls, the key does not pass"
        Settings = [ "firstTrigger", "RightDrag"; "keyboardHook", "true"; "targetVKCode", "VK_NONCONVERT" ]
        Steps = [ PressKey NonConvert ] @ moveDown @ [ ReleaseKey NonConvert ]
        Check = scrollsDown }
    // Released within scrollLocktime (200 ms). In scroll mode, the left button would end it and not pass.
    { plain with
        Name = "Keyboard: a short press scrolls until the next one, a click passes then"
        Settings = [ "firstTrigger", "RightDrag"; "keyboardHook", "true"; "targetVKCode", "VK_NONCONVERT" ]
        Steps = [ PressKey NonConvert; ReleaseKey NonConvert ] @ moveDown
                @ [ PressKey NonConvert; ReleaseKey NonConvert; Press L; Release L ]
        Check = scrollsThenClick "L" Agent }
    { plain with
        Name = "RightDrag, ignoreDragWithCtrl: a drag with Ctrl passes as it came, one without scrolls"
        Settings = [ "firstTrigger", "RightDrag"; "ignoreDragWithCtrl", "true" ]
        Steps = [ PressKey Ctrl; Press R ] @ moveDown @ [ Release R; ReleaseKey Ctrl; Press R ] @ moveDown @ [ Release R ]
        Check = passesThenScrolls [ KeyDown "Ctrl"; KeyUp "Ctrl" ] }
    { plain with
        Name = "RightDrag, the program excluded then not: a drag passes as it came, then scrolls"
        Settings = [ "firstTrigger", "RightDrag" ]
        Excluded = [ agentPath ]
        Steps = [ Press R ] @ moveDown @ [ Release R; Exclude []; Press R ] @ moveDown @ [ Release R ]
        Check = passesThenScrolls [] } ]

// The top-level windows of a process (class, title, whether visible): what a W10Wheel that did not
// get ready shows
let private windowsOf (pid: int) =
    let found = ResizeArray<string>()
    let proc = EnumWindowsProc(fun hwnd _ ->
        let mutable owner = 0u
        GetWindowThreadProcessId(hwnd, &owner) |> ignore
        if int owner = pid then
            let text = Text.StringBuilder(256)
            let cls = Text.StringBuilder(256)
            GetWindowText(hwnd, text, text.Capacity) |> ignore
            GetClassName(hwnd, cls, cls.Capacity) |> ignore
            found.Add(sprintf "%s \"%O\"%s" (cls.ToString()) text (if IsWindowVisible(hwnd) then " visible" else ""))
        true)
    EnumWindows(proc, 0n) |> ignore
    GC.KeepAlive(proc)
    if found.Count = 0 then "none" else String.Join("; ", found)

// The screen of the sandbox (not of a user: the agent runs in the sandbox only), to see a dialog
let mutable private captureDir = ""
let mutable private captures = 0

let private captureScreen () =
    captures <- captures + 1
    let path = Path.Combine(captureDir, sprintf "screen-%d.png" captures)
    let bounds = SystemInformation.VirtualScreen
    use bmp = new Drawing.Bitmap(bounds.Width, bounds.Height)
    use g = Drawing.Graphics.FromImage(bmp)
    g.CopyFromScreen(bounds.Location, Drawing.Point.Empty, bounds.Size)
    bmp.Save(path, Drawing.Imaging.ImageFormat.Png)
    Path.GetFileName(path)

// Started with the settings: ready once its command window
// is made (after its hooks). 30 s: the Java version starts a JVM.
let private startW10Wheel (exe: string) (s: Scenario) =
    writeSettings { Values = s.Settings; Buttons = s.Remap; Programs = s.Excluded }
    let p = Process.Start(exe)
    // Not 30 s if it ends at once
    waitUntil 30000 (fun () -> p.HasExited || commandWindow () <> 0n) |> ignore
    if commandWindow () = 0n then
        // Ended: it would hold its lock, and the next start would end at once
        let state =
            if p.HasExited then sprintf "it exited with %d" p.ExitCode
            else
                let windows = windowsOf p.Id
                let screen = (try captureScreen () with e -> "no capture: " + e.Message)
                p.Kill()
                p.WaitForExit()
                sprintf "it was running, its windows: %s (screen: %s)" windows screen
        p.Dispose()
        failwithf "W10Wheel did not get ready (no command window): %s" state
    p

let private exitW10Wheel (p: Process) =
    sendCommand W10_MESSAGE_EXIT |> ignore
    if not (p.WaitForExit(5000)) then
        p.Kill()
        p.WaitForExit()
    p.Dispose()

// One attempt: None if passed, else why not. The records to the log.
let private runScenario (logOnly: string -> unit) (exe: string) (cursor: Drawing.Point) (s: Scenario) =
    let p = startW10Wheel exe s
    try
        SetCursorPos(cursor.X, cursor.Y) |> ignore
        let acc = ResizeArray<Record>()
        waitQuiet acc 200 2000
        acc.Clear()
        for step in s.Steps do
            show (sprintf "  > %A" step)
            runStep step
            Thread.Sleep(STEP_MS)
        waitQuiet acc 500 5000
        for r in acc do logOnly ("    " + showRecord r)
        s.Check (seenOf acc)
    finally
        exitW10Wheel p

// Right after the logon, the hook misses inputs for a while (seen in the sandbox): until 20 wheels in
// a row reach it, then how many of 100 reach it (W10Wheel not running yet)
let private warmUp (log: string -> unit) (cursor: Drawing.Point) =
    let acc = ResizeArray<Record>()
    let hookWheels () =
        drainTo acc
        acc |> Seq.filter (fun r -> r.Source = Hook && r.Marked && r.Msg = 0x20A) |> Seq.length
    let sw = Stopwatch.StartNew()
    let mutable inRow = 0
    let mutable sent = 0
    while inRow < 20 && sw.ElapsedMilliseconds < 60000L do
        let before = hookWheels ()
        send 0x800u 0 0 (if sent % 2 = 0 then 120u else uint32 -120)
        sent <- sent + 1
        if waitUntil 300 (fun () -> hookWheels () > before) then inRow <- inRow + 1 else inRow <- 0
    log (sprintf "warm-up: %s after %d wheels, %d ms" (if inRow >= 20 then "ready" else "NOT READY") sent sw.ElapsedMilliseconds)
    waitQuiet acc 200 2000
    acc.Clear()
    // Again: when the hook missed the first wheels, the cursor set before them was not over the window
    SetCursorPos(cursor.X, cursor.Y) |> ignore
    for i in 1 .. 100 do
        send 0x800u 0 0 (if i % 2 = 0 then 120u else uint32 -120)
        Thread.Sleep(15)
    waitQuiet acc 300 5000
    let count src = acc |> Seq.filter (fun r -> r.Source = src && r.Msg = 0x20A) |> Seq.length
    log (sprintf "wheels of 100 got: hook %d, window %d" (count Hook) (count Window))
    inRow >= 20

// done.txt, whole: written as done.tmp, then renamed (the runner stops the sandbox once it is there)
let private writeDone (outDir: string) (text: string) =
    Directory.CreateDirectory(outDir) |> ignore
    let tmp = Path.Combine(outDir, "done.tmp")
    let path = Path.Combine(outDir, "done.txt")
    File.WriteAllText(tmp, text + "\r\n")
    if File.Exists(path) then File.Delete(path)
    File.Move(tmp, path)

// The scenarios run for each W10Wheel (its name, as net, java or rust, and its exe), one at a time
let private run (targets: (string * string) list) (outDir: string) (cursor: Drawing.Point) =
    // Over the window: the wheels go to the window under the cursor
    SetCursorPos(cursor.X, cursor.Y) |> ignore
    Directory.CreateDirectory(outDir) |> ignore
    captureDir <- outDir
    use logFile = new StreamWriter(Path.Combine(outDir, "log.txt"))
    let logOnly (s: string) =
        logFile.WriteLine(s)
        logFile.Flush()
    let log (s: string) =
        logOnly s
        show s
    let results = ResizeArray<string>()
    let result (s: string) =
        results.Add(s)
        log s
    // The remapping works as administrator only
    let admin = WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)
    log (sprintf "user=%s admin=%b os=%O screen=%O" Environment.UserName admin Environment.OSVersion.Version
             SystemInformation.VirtualScreen)
    log ("agent=" + agentPath)
    let ready = warmUp log cursor
    result (sprintf "warm-up: %s" (if ready then "ready" else "not ready (the scenarios may fail for the sandbox)"))
    let mutable failed = 0
    let mutable flaky = 0
    for (name, exe), s in List.allPairs targets scenarios do
        let title = sprintf "[%s] %s" name s.Name
        log (sprintf "== %s (%s)" title exe)
        // A second attempt for a failure: the hook may miss an input (see warmUp)
        let rec attempt n =
            log (sprintf "  attempt %d" n)
            match (try runScenario logOnly exe cursor s with e -> Some("error: " + e.Message)) with
            | None -> None, n
            | Some why ->
                log ("  failed: " + why)
                if n < 2 then attempt (n + 1) else Some why, n
        match attempt 1 with
        | None, 1 -> result ("PASS  " + title)
        | None, _ ->
            flaky <- flaky + 1
            result ("PASS  " + title + " (on the second attempt)")
        | Some why, _ ->
            failed <- failed + 1
            result (sprintf "FAIL  %s: %s" title why)
    File.WriteAllLines(Path.Combine(outDir, "results.txt"), results)
    // Last: the runner waits for it
    writeDone outDir (sprintf "scenarios=%d failed=%d flaky=%d" (targets.Length * scenarios.Length) failed flaky)
    if failed = 0 then 0 else 1

[<STAThread>]
[<EntryPoint>]
let main argv =
    // The results folder, then name=exe for each W10Wheel (e.g. net=C:\e2e\net\W10Wheel.exe)
    let targets =
        argv |> Array.skip (min 1 argv.Length) |> Array.choose (fun a ->
            match a.Split([| '=' |], 2) with
            | [| name; exe |] -> Some(name, exe)
            | _ -> None) |> List.ofArray
    if targets.IsEmpty || targets.Length <> argv.Length - 1 then
        MessageBox.Show("W10Wheel.E2E.Agent <results folder> <name>=<W10Wheel.exe>...") |> ignore
        2
    // Not on a desktop of a user: it would move their cursor and click
    elif Environment.UserName <> "WDAGUtilityAccount" then
        MessageBox.Show("The E2E agent runs in Windows Sandbox only (E2E/Run-E2E.ps1).") |> ignore
        2
    else
        let outDir = argv.[0]
        // Pixels, not the logical units of a scaled screen: the capture of the whole screen
        SetProcessDPIAware() |> ignore
        let form = new TargetForm()
        form.Show()
        let cursor = form.TargetPoint
        let timer = new Timer(Interval = 100)
        timer.Tick.Add(fun _ -> showNew form.ShownBox)
        timer.Start()
        if SetWindowsHookEx(14, hookProc, GetModuleHandle(null), 0u) = 0n
           || SetWindowsHookEx(13, keyHookProc, GetModuleHandle(null), 0u) = 0n then
            // Told to the runner, which would wait for done.txt until its timeout
            writeDone outDir (sprintf "error: SetWindowsHookEx failed: %d" (Marshal.GetLastWin32Error()))
            2
        else
            let mutable code = 1
            let worker = Thread(fun () ->
                try
                    try
                        code <- run targets outDir cursor
                    with e ->
                        writeDone outDir ("error: " + e.ToString())
                finally
                    form.BeginInvoke(Action(fun () -> form.Close())) |> ignore)
            worker.Start()
            Application.Run(form)
            code
