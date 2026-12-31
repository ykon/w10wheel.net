module W10Message

open System
open System.Diagnostics
open System.Runtime.InteropServices
open System.Threading

// The commands (--sendExit, --sendPause, --sendReloadProp, --sendInitState, --sendLoadProp) are sent
// by another instance of W10Wheel, started with the command, to the one running, as window messages
// (no hook is needed to receive them: the mouse hook is removed while paused). The protocol is shared
// by W10Wheel.NET, W10Wheel (Java) and W10Wheel.rs, so that the command of any of them reaches any of
// them running: keep it the same in all three.
//
// Protocol (version 1):
// - The window: a message-only window (its parent HWND_MESSAGE) of the class "W10Wheel.Command",
//   the same in all three. Made by the running instance once it is ready (its hooks and tray icon
//   made, before its message loop), not if it is exiting already, and destroyed at its exit.
//   From the exit asked (Exit, a command, the Restart Manager...) until it is destroyed, the
//   commands are refused (they would not run), but EXIT (taken: it is exiting).
// - The sender finds every such window with FindWindowEx(HWND_MESSAGE, after, "W10Wheel.Command",
//   NULL), after = the window found before (NULL first): FindWindow does not find message-only
//   windows. Only those of its own session (desktop). It finds them all first, then sends the
//   command to each (e.g. two implementations running at once): a window destroyed by the command
//   (EXIT) would end the search from it.
// - The message: RegisterWindowMessage("W10Wheel.Command"), the same number in all the processes
//   of the session. Not a WM_APP number (those are each program's own), and a window of another
//   program with the same class name does not take it for a command (it returns 0).
// - wParam: the command, as the values of the commands of before (sent as a wheel event to the
//   mouse hook, W10Wheel 2.12 and before):
//     EXIT        0x0FC8C5BC
//     PAUSE       0x0FC8C5BD (off), 0x1FC8C5BD (on: 0x10000000 set; any of the top 4 bits read)
//   The others are read as they are: no bit of the top 4 set.
//     RELOAD_PROP 0x0FC8C5BE
//     INIT_STATE  0x0FC8C5BF
//     PAUSE_TOGGLE 0x0FC8C5C1 (off if W10Wheel is paused when it runs the command, else on). A version
//                 without it refuses it. Not a bit of PAUSE: that version would read it as on.
//   lParam: 0 (reserved: a message with another lParam, or another wParam, is refused).
// - LOAD_PROP (switch to the properties of a name) is sent as WM_COPYDATA instead, to the same
//   windows: its text does not fit in the message above (refused with this number).
//     dwData: 0x0FC8C5C0, all its 64 bits compared
//     lpData: the name in UTF-16LE, without a NUL at its end
//     cbData: the bytes of the name, 2 to 510, even
//   wParam: 0 (not read). A version without it does not handle WM_COPYDATA: it returns 0.
//   The receiver looks the name up in the profiles it has read only (no path is made of it, see
//   Ctx.findProperties): refused if there are none of that name, or if W10Wheel cannot switch now
//   (Ctx.isSwitchBlocked). Checked again when it is run: nothing is done then.
// - RELOAD_PROP is refused, and checked again, as LOAD_PROP: if W10Wheel cannot read its settings again
//   now (Ctx.isReloadBlocked).
// - Sent with SendMessageTimeout (SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, 5000 ms). The receiver
//   returns 1 if it has taken the command, else 0. It does not run it while answering: it runs it
//   later on its own thread, the commands in the order they are received. The sender exits with 0
//   if a window has taken it, else 1 (also if none is running: nothing is shown).
// - EXIT: the sender waits for the processes that have taken it to end (5000 ms at most each,
//   opened with SYNCHRONIZE before it is sent), so that W10Wheel can be started again right after
//   (its lock released). 1000 ms if one could not be opened. The exit code stays 0 (taken) if one
//   has not ended in time: it may still hold its lock then.
// - The receiver allows the message from the processes of a lower integrity
//   (ChangeWindowMessageFilterEx, MSGFLT_ALLOW), WM_COPYDATA too: a command started as a user reaches
//   W10Wheel running as administrator (UIPI would drop it).

let private W10_MESSAGE_BASE = 264816059 &&& 0x0FFFFFFF
let W10_MESSAGE_EXIT = W10_MESSAGE_BASE + 1
let W10_MESSAGE_PAUSE = W10_MESSAGE_BASE + 2
let W10_MESSAGE_RELOAD_PROP = W10_MESSAGE_BASE + 3
let W10_MESSAGE_INIT_STATE = W10_MESSAGE_BASE + 4
let W10_MESSAGE_LOAD_PROP = W10_MESSAGE_BASE + 5
let W10_MESSAGE_PAUSE_TOGGLE = W10_MESSAGE_BASE + 6
let private MAX_NAME_BYTES = 510u

let private CLASS_NAME = "W10Wheel.Command"
let private MESSAGE_NAME = "W10Wheel.Command"

let private HWND_MESSAGE = nativeint -3
let private MSGFLT_ALLOW = 1u
let private SMTO_ABORTIFHUNG = 0x0002u
let private SMTO_ERRORONEXIT = 0x0020u
let private SEND_TIMEOUT_MS = 5000u
let private SYNCHRONIZE = 0x00100000u
let private EXIT_WAIT_MS = 5000u
let private EXIT_WAIT_UNOPENED_MS = 1000

// The number of the message (RegisterWindowMessage), registered once: 0 if it could not be. Its
// error read at once, with it (the last error of a later call would be another's).
let private registered =
    lazy (
        let id = WinAPI.RegisterWindowMessage(MESSAGE_NAME)
        id, (if id = 0u then "RegisterWindowMessage: " + Marshal.GetLastPInvokeErrorMessage() else ""))
let private messageId () = fst registered.Value

let private setBoolBit msg b =
    msg ||| if b then 0x10000000 else 0x00000000

let private getBoolBit msg =
    (msg &&& 0xF0000000) <> 0

let private getFlag msg =
    msg &&& 0x0FFFFFFF

// The process of a window, to wait for it (EXIT): 0 if it could not be opened
let private openProcessOf (hwnd: nativeint): nativeint =
    let mutable pid = 0u
    if WinAPI.GetWindowThreadProcessId(hwnd, &pid) = 0u then
        IntPtr.Zero
    else
        WinAPI.OpenProcess(SYNCHRONIZE, false, pid)

// A message to each W10Wheel running (see the protocol above): true if one has taken it. waitExit
// (EXIT): then waits for the processes that have taken it to end.
let private sendToAll (message: uint32) (wParam: nativeint) (lParam: nativeint) (waitExit: bool): bool =
    // All found before any is sent to: a window destroyed by the command (--sendExit) would end
    // the search from it (FindWindowEx finds nothing after a window that does not exist)
    let rec find (after: nativeint) (found: nativeint list) =
        match WinAPI.FindWindowEx(HWND_MESSAGE, after, CLASS_NAME, null) with
        | hwnd when hwnd = IntPtr.Zero -> List.rev found
        | hwnd -> find hwnd (hwnd :: found)
    // Whether it has taken it, and its process (opened before: not another one given its ID
    // after it has ended)
    let send (hwnd: nativeint) =
        let proc = if waitExit then openProcessOf hwnd else IntPtr.Zero
        let mutable result = IntPtr.Zero
        let sent =
            WinAPI.SendMessageTimeout(hwnd, message, wParam, lParam,
                                      SMTO_ABORTIFHUNG ||| SMTO_ERRORONEXIT, SEND_TIMEOUT_MS, &result) <> IntPtr.Zero
        Debug.WriteLine(sprintf "SendMessageTimeout: %b, %d" sent result)
        (sent && result = nativeint 1), proc
    // Sent to each, also after one has taken it
    let results = find IntPtr.Zero [] |> List.map send
    for taken, proc in results do
        if proc <> IntPtr.Zero then
            if taken && WinAPI.WaitForSingleObject(proc, EXIT_WAIT_MS) <> 0u then
                Debug.WriteLine("W10Message: not ended in time")
            WinAPI.CloseHandle(proc) |> ignore
    if waitExit && results |> List.exists (fun (taken, proc) -> taken && proc = IntPtr.Zero) then
        Thread.Sleep(EXIT_WAIT_UNOPENED_MS)
    results |> List.exists fst

let private sendMessage (msg: int) (waitExit: bool): bool =
    let id = messageId ()
    if id = 0u then
        Debug.WriteLine(snd registered.Value)
        false
    else
        sendToAll id (nativeint msg) IntPtr.Zero waitExit

let sendExit () =
    Debug.WriteLine("send W10_MESSAGE_EXIT")
    sendMessage W10_MESSAGE_EXIT true

let private recvExit () =
    Debug.WriteLine("recv W10_MESSAGE_EXIT")
    Ctx.exitAction()

let sendPause b =
    Debug.WriteLine("send W10_MESSAGE_PAUSE")
    let msg = setBoolBit W10_MESSAGE_PAUSE b
    sendMessage msg false

let private recvPause (b: bool) =
    Debug.WriteLine("recv W10_MESSAGE_PAUSE")
    Ctx.setPaused b

let sendPauseToggle () =
    Debug.WriteLine("send W10_MESSAGE_PAUSE_TOGGLE")
    sendMessage W10_MESSAGE_PAUSE_TOGGLE false

let private recvPauseToggle () =
    Debug.WriteLine("recv W10_MESSAGE_PAUSE_TOGGLE")
    Ctx.togglePaused ()

let sendReloadProp () =
    Debug.WriteLine("send W10_MESSAGE_RELOAD_PROP")
    sendMessage W10_MESSAGE_RELOAD_PROP false

let private recvReloadProp () =
    Debug.WriteLine("recv W10_MESSAGE_RELOAD_PROP")
    Ctx.reloadProperties ()

let sendInitState () =
    Debug.WriteLine("send W10_MESSAGE_INIT_STATE")
    sendMessage W10_MESSAGE_INIT_STATE false

let private recvInitState () =
    Debug.WriteLine("recv W10_MESSAGE_INIT_STATE")
    Ctx.initState ()

// The data of LOAD_PROP (see the protocol) given to f, valid until it returns
let private withLoadPropData (name: string) (f: nativeint -> 'T): 'T =
    let text = Marshal.StringToHGlobalUni(name)
    let data = Marshal.AllocHGlobal(Marshal.SizeOf<WinAPI.COPYDATASTRUCT>())
    try
        let mutable cds = WinAPI.COPYDATASTRUCT()
        cds.dwData <- unativeint W10_MESSAGE_LOAD_PROP
        cds.cbData <- uint32 (name.Length * 2)
        cds.lpData <- text
        Marshal.StructureToPtr(cds, data, false)
        f data
    finally
        Marshal.FreeHGlobal(data)
        Marshal.FreeHGlobal(text)

let sendLoadProp (name: string) =
    Debug.WriteLine("send W10_MESSAGE_LOAD_PROP: " + name)
    withLoadPropData name (fun data -> sendToAll (uint32 WinAPI.WM_COPYDATA) IntPtr.Zero data false)

// The name in the data of a WM_COPYDATA (its lParam), None if it is not LOAD_PROP
let private decodeLoadProp (lParam: nativeint): string option =
    if lParam = IntPtr.Zero then
        None
    else
        let cds = Marshal.PtrToStructure<WinAPI.COPYDATASTRUCT>(lParam)
        if cds.dwData = unativeint W10_MESSAGE_LOAD_PROP && cds.lpData <> IntPtr.Zero
           && cds.cbData >= 2u && cds.cbData <= MAX_NAME_BYTES && cds.cbData % 2u = 0u then
            Some(Marshal.PtrToStringUni(cds.lpData, int cds.cbData / 2))
        else
            None

// What a WM_COPYDATA has W10Wheel do later, None if it is refused. The name as in the list of the
// properties (its case may differ). Whether they are those selected is seen when it is run: a switch
// taken before may not be done yet.
let private takeLoadProp (lParam: nativeint): (unit -> unit) option =
    if Ctx.isExitRequested () then
        None
    else
        decodeLoadProp lParam
        |> Option.filter (fun _ -> not (Ctx.isSwitchBlocked ()))
        |> Option.bind Ctx.findProperties
        |> Option.map (fun name -> fun () ->
            Debug.WriteLine("recv W10_MESSAGE_LOAD_PROP: " + name)
            Ctx.switchPropertiesTo name)

type internal Command =
    | Exit
    | Pause of bool
    | PauseToggle
    | ReloadProp
    | InitState

// The command of a message (wParam, lParam, see the protocol), None if it is not one
let private decode (wParam: nativeint) (lParam: nativeint): Command option =
    let w = uint64 (unativeint wParam)
    if lParam <> IntPtr.Zero || w > 0xFFFFFFFFUL then
        None
    else
        let msg = int (uint32 w)
        if msg = W10_MESSAGE_EXIT then Some Exit
        elif getFlag msg = W10_MESSAGE_PAUSE then Some (Pause (getBoolBit msg))
        elif msg = W10_MESSAGE_PAUSE_TOGGLE then Some PauseToggle
        elif msg = W10_MESSAGE_RELOAD_PROP then Some ReloadProp
        elif msg = W10_MESSAGE_INIT_STATE then Some InitState
        else None

let private run (command: Command) =
    match command with
    | Exit -> recvExit ()
    | Pause b -> recvPause b
    | PauseToggle -> recvPauseToggle ()
    | ReloadProp -> recvReloadProp ()
    | InitState -> recvInitState ()

// Run after the message has been answered, on the UI thread (posted to its message loop:
// InputThread.postUI), in the order received: the sender waits for the answer (a load shows an
// error in a message box if it fails, and the exit ends the message loop). Not run if the loop has
// ended (W10Wheel is exiting). An exception is written to the debug output, not shown as unhandled.
let private later (f: unit -> unit) =
    let run () =
        try
            f ()
        with e ->
            Debug.WriteLine("command: " + e.ToString())
    InputThread.postUI run

// On the UI thread (the window is made there). An exception must not leave it (a callback of
// Windows): the message is refused then.
let private wndProc (hwnd: nativeint) (msg: uint32) (wParam: nativeint) (lParam: nativeint): nativeint =
    if msg <> 0u && msg = messageId () then
        try
            match decode wParam lParam with
            // Exiting (see the protocol): the loop ends, a command posted to it would not run. EXIT
            // is taken, with nothing more to do.
            | Some command when Ctx.isExitRequested () ->
                if command = Exit then
                    nativeint 1
                else
                    Debug.WriteLine(sprintf "W10Message: refused (exiting): %d" wParam)
                    IntPtr.Zero
            | Some ReloadProp when Ctx.isReloadBlocked () ->
                Debug.WriteLine("W10Message: refused (cannot reload now)")
                IntPtr.Zero
            | Some command ->
                later (fun () -> run command)
                nativeint 1
            | None ->
                Debug.WriteLine(sprintf "W10Message: refused: %d, %d" wParam lParam)
                IntPtr.Zero
        with e ->
            Debug.WriteLine("W10Message: " + e.ToString())
            IntPtr.Zero
    elif msg = uint32 WinAPI.WM_COPYDATA then
        try
            match takeLoadProp lParam with
            | Some run ->
                later run
                nativeint 1
            | None ->
                Debug.WriteLine("W10Message: refused: WM_COPYDATA")
                IntPtr.Zero
        with e ->
            Debug.WriteLine("W10Message: " + e.ToString())
            IntPtr.Zero
    else
        WinAPI.DefWindowProc(hwnd, msg, wParam, lParam)

// Kept for the life of the process: Windows calls it
let private wndProcDelegate = WinAPI.WndProc(fun h m w l -> wndProc h m w l)

let mutable private window = IntPtr.Zero

// Makes the window of the commands (see the protocol), on the UI thread, once W10Wheel is ready
// (Program.main). None if made, else the error (W10Wheel runs without the commands then).
let createWindow (): string option =
    let hInstance = WinAPI.GetModuleHandle(null)
    let mutable wc = WinAPI.WNDCLASSEX()
    wc.cbSize <- uint32 (Marshal.SizeOf<WinAPI.WNDCLASSEX>())
    wc.lpfnWndProc <- wndProcDelegate
    wc.hInstance <- hInstance
    wc.lpszClassName <- CLASS_NAME
    if messageId () = 0u then
        Some(snd registered.Value)
    elif WinAPI.RegisterClassEx(&wc) = 0us then
        Some("RegisterClassEx: " + Marshal.GetLastPInvokeErrorMessage())
    else
        let hwnd = WinAPI.CreateWindowEx(0u, CLASS_NAME, null, 0u, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, hInstance, IntPtr.Zero)
        if hwnd = IntPtr.Zero then
            Some("CreateWindowEx: " + Marshal.GetLastPInvokeErrorMessage())
        else
            // Not fatal: only the commands from the processes of a lower integrity are dropped
            for msg in [ messageId (); uint32 WinAPI.WM_COPYDATA ] do
                if not (WinAPI.ChangeWindowMessageFilterEx(hwnd, msg, MSGFLT_ALLOW, IntPtr.Zero)) then
                    Debug.WriteLine("ChangeWindowMessageFilterEx: " + Marshal.GetLastPInvokeErrorMessage())
            window <- hwnd
            None

// First at the exit (the message loop has ended): no command is taken while W10Wheel exits
let destroyWindow () =
    if window <> IntPtr.Zero then
        WinAPI.DestroyWindow(window) |> ignore
        window <- IntPtr.Zero

// For the tests (W10Wheel.Tests)
module internal ForTests =
    let decode (wParam: nativeint) (lParam: nativeint): Command option = decode wParam lParam
    let withLoadPropData (name: string) (f: nativeint -> 'T): 'T = withLoadPropData name f
    let decodeLoadProp (lParam: nativeint): string option = decodeLoadProp lParam
    // As Windows calls it with a command
    let receive (command: int): nativeint = wndProc IntPtr.Zero (messageId ()) (nativeint command) IntPtr.Zero
    // As Windows calls it with a WM_COPYDATA
    let receiveCopyData (lParam: nativeint): nativeint =
        wndProc IntPtr.Zero (uint32 WinAPI.WM_COPYDATA) IntPtr.Zero lParam
    let takeLoadProp (lParam: nativeint): (unit -> unit) option = takeLoadProp lParam
