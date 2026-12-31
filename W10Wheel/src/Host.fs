module Host

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The calls to Windows of the triggers' handlers that act on the desktop (the input sent, the
// cursor changed, RawInput registered, the next hook called) or read its state (the keys down, the
// window under a point and its program). The program uses them as they are; the tests
// (W10Wheel.Tests) replace them, so that they neither send input nor change the cursor, and tell
// what the handlers did.

#nowarn "9" // NativePtr (readRawInput)

open System
open System.Runtime.InteropServices
open Microsoft.FSharp.NativeInterop

let private MINPUT_SIZE = Marshal.SizeOf(typeof<WinAPI.MINPUT>)

// One input sent (SendInput): whether it was
let mutable sendInput: WinAPI.MINPUT -> bool =
    fun input -> WinAPI.SendInput(1u, [| input |], MINPUT_SIZE) = 1u

// The clicks of the notches sent in Real Wheel Mode, when the notch sound is enabled (NotchSound)
let mutable playNotches: int -> unit =
    fun n -> NotchSound.play n

// The state of a key now (GetAsyncKeyState)
let mutable getAsyncKeyState: int -> int16 =
    fun vk -> WinAPI.GetAsyncKeyState(vk)

// A system cursor (id) set to a copy of hCur (SetSystemCursor destroys the copy only if it
// succeeds: destroyed here otherwise)
let mutable setSystemCursor: nativeint -> uint32 -> unit =
    fun hCur id ->
        let h = WinAPI.CopyIcon(hCur)
        if h <> IntPtr.Zero && not (WinAPI.SetSystemCursor(h, id)) then
            WinAPI.DestroyCursor(h) |> ignore

// The system cursors reloaded (SPI_SETCURSORS): whether it succeeded
let mutable restoreSystemCursors: unit -> bool =
    fun () -> WinAPI.SystemParametersInfo(uint32 WinAPI.SPI_SETCURSORS, 0u, IntPtr.Zero, 0u)

// RegisterRawInputDevices
let mutable registerRawInputDevices: WinAPI.RAWINPUTDEVICE[] -> bool =
    fun rid -> WinAPI.RegisterRawInputDevices(rid, uint32 rid.Length, uint32 (Marshal.SizeOf(typeof<WinAPI.RAWINPUTDEVICE>)))

// A mouse input of WM_INPUT: its device (0: of other software, or a touchpad), whether its move is a
// position (absolute), its buttons (RI_MOUSE_BUTTON_1_DOWN...), and its move
[<Struct>]
type RawMouse =
    { device: nativeint
      absolute: bool
      buttons: uint16
      x: int
      y: int }

// The buffer of readRawInput (the input thread only), kept: made larger if an input needs it
let mutable private rawBuffer = IntPtr.Zero
let mutable private rawBufferSize = 0u

// The mouse input of a WM_INPUT (its lParam): none if it cannot be read, or is not of a mouse
let mutable readRawInput: nativeint -> RawMouse voption =
    fun hRawInput ->
        let headerSize = uint32 (Marshal.SizeOf<WinAPI.RAWINPUTHEADER>())
        let leastSize = uint32 (Marshal.SizeOf<WinAPI.RAWINPUT>())
        let grow (size: uint32) =
            let larger = Marshal.AllocHGlobal(int size)
            if rawBuffer <> IntPtr.Zero then Marshal.FreeHGlobal(rawBuffer)
            rawBuffer <- larger
            rawBufferSize <- size
        if rawBufferSize = 0u then grow 256u
        let read () =
            let mutable size = rawBufferSize
            let n = WinAPI.GetRawInputData(hRawInput, WinAPI.RawInput.RID_INPUT, rawBuffer, &size, headerSize)
            struct (n, size)
        // 0xFFFFFFFF if it failed, size the one needed if the buffer is too small
        let struct (n, size) = read ()
        let n =
            if n = UInt32.MaxValue && size > rawBufferSize then
                grow size
                let struct (n, _) = read ()
                n
            else
                n
        if n = UInt32.MaxValue || n < leastSize then
            ValueNone
        else
            let ri = NativePtr.read (NativePtr.ofNativeInt<WinAPI.RAWINPUT> rawBuffer)
            if ri.header.dwType <> WinAPI.RawInput.RIM_TYPEMOUSE then
                ValueNone
            else
                // usFlags can have other bits with a relative move (e.g. MOUSE_MOVE_NOCOALESCE)
                ValueSome { device = ri.header.hDevice
                            absolute = ri.mouse.usFlags &&& WinAPI.RawInput.MOUSE_MOVE_ABSOLUTE <> 0us
                            buttons = ri.mouse.usButtonFlags
                            x = ri.mouse.lLastX
                            y = ri.mouse.lLastY }

// The next WM_INPUT of a window taken from the queue, none if there is none. Only this message: no
// timer nor other message is handled. PeekMessage can give WM_QUIT whatever the message asked: posted
// again (it ends the input thread: InputThread.stop).
let mutable takeRawInput: nativeint -> WinAPI.MSG voption =
    fun hWnd ->
        let WM_INPUT = uint32 WinAPI.RawInput.WM_INPUT
        let mutable msg = WinAPI.MSG()
        if not (WinAPI.PeekMessage(&msg, hWnd, WM_INPUT, WM_INPUT, WinAPI.RawInput.PM_REMOVE_RAWINPUT)) then
            ValueNone
        elif msg.message = WM_INPUT then
            ValueSome msg
        else
            if msg.message = 0x0012u then WinAPI.PostQuitMessage(int msg.wParam)
            ValueNone

// Once a WM_INPUT taken has been read: Windows frees it (DefWindowProc)
let mutable releaseRawInput: WinAPI.MSG -> unit =
    fun msg -> WinAPI.DefWindowProc(msg.hwnd, msg.message, msg.wParam, msg.lParam) |> ignore

// Whether the left and the right button are exchanged in Windows
let mutable areButtonsSwapped: unit -> bool =
    fun () -> WinAPI.GetSystemMetrics(WinAPI.SM_SWAPBUTTON) <> 0

// The mice connected (their hDevice): none if the list cannot be read
let mutable rawMice: unit -> nativeint[] option =
    fun () ->
        let itemSize = uint32 (Marshal.SizeOf<WinAPI.RAWINPUTDEVICELIST>())
        // Again if one has been connected between the two calls
        let rec read tries =
            let mutable count = 0u
            if WinAPI.GetRawInputDeviceList(null, &count, itemSize) = UInt32.MaxValue then
                None
            else
                let list = Array.zeroCreate<WinAPI.RAWINPUTDEVICELIST> (int count)
                let n = if count = 0u then 0u else WinAPI.GetRawInputDeviceList(list, &count, itemSize)
                if n <> UInt32.MaxValue then
                    Some(list |> Array.truncate (int n)
                         |> Array.filter (fun d -> d.dwType = WinAPI.RawInput.RIM_TYPEMOUSE)
                         |> Array.map (fun d -> d.hDevice))
                elif tries > 1 then read (tries - 1)
                else None
        read 3

// The path of a device (its interface), None if it cannot be read (e.g. removed)
let mutable devicePath: nativeint -> string option =
    fun hDevice ->
        let buffer = System.Text.StringBuilder(1024)
        let mutable size = uint32 buffer.Capacity
        let n = WinAPI.GetRawInputDeviceInfo(hDevice, WinAPI.RawInput.RIDI_DEVICENAME, buffer, &size)
        if n = UInt32.MaxValue || n = 0u || buffer.Length = 0 then None else Some(buffer.ToString())

// The first hardware ID of a device, from its path. About 1 ms, more for some: not on the input thread.
let mutable hardwareId: string -> string option =
    fun path ->
        let BUFFER_SIZE = 4096
        let buffer = Marshal.AllocHGlobal(BUFFER_SIZE + 2)
        try
            // The first text read (the hardware IDs are a list of them), size its bytes
            let text (size: uint32) =
                Marshal.WriteInt16(buffer, int size, 0s)
                Marshal.PtrToStringUni(buffer)
            let mutable instanceKey = WinAPI.DEVPKEY_Device_InstanceId
            let mutable idsKey = WinAPI.DEVPKEY_Device_HardwareIds
            let mutable kind = 0u
            let mutable node = 0u
            let mutable size = uint32 BUFFER_SIZE
            if WinAPI.CM_Get_Device_Interface_PropertyW(path, &instanceKey, &kind, buffer, &size, 0u) <> 0u then
                None
            else
                let instanceId = text size
                size <- uint32 BUFFER_SIZE
                // An empty ID would be that of the root of all the devices
                if instanceId = "" || WinAPI.CM_Locate_DevNodeW(&node, instanceId, 0u) <> 0u
                   || WinAPI.CM_Get_DevNode_PropertyW(node, &idsKey, &kind, buffer, &size, 0u) <> 0u then
                    None
                else
                    Some(text size) |> Option.filter (fun id -> id <> "")
        finally
            Marshal.FreeHGlobal(buffer)

// The name of the product of a device, as the device tells it (often that of its receiver), from its
// path. None if it has none (e.g. PS/2). Opened with no access: a mouse cannot be opened for reading.
let mutable productName: string -> string option =
    fun path ->
        use handle = WinAPI.CreateFile(path, 0u, WinAPI.FILE_SHARE_READ_WRITE, IntPtr.Zero, WinAPI.OPEN_EXISTING, 0u, IntPtr.Zero)
        let name = System.Text.StringBuilder(128)
        if handle.IsInvalid || not (WinAPI.HidD_GetProductString(handle, name, 254u)) then None
        else Some(name.ToString().Trim()) |> Option.filter (fun s -> s <> "")

// Run on another thread, not waited for
let mutable runApart: (unit -> unit) -> unit =
    fun f ->
        System.Threading.ThreadPool.QueueUserWorkItem(fun _ ->
            try f () with e -> Diagnostics.Debug.WriteLine("runApart: " + e.Message)) |> ignore

// CallNextHookEx of the mouse and keyboard hooks
let mutable callNextMouseHook: nativeint -> int -> nativeint -> WinAPI.MSLLHOOKSTRUCT -> nativeint =
    fun hhk nCode wParam info -> WinAPI.CallNextHookExM(hhk, nCode, wParam, info)

let mutable callNextKeyboardHook: nativeint -> int -> nativeint -> WinAPI.KBDLLHOOKSTRUCT -> nativeint =
    fun hhk nCode wParam info -> WinAPI.CallNextHookExK(hhk, nCode, wParam, info)

// The keyboard hook installed (SetWindowsHookEx): its handle, 0 if it could not be
let mutable installKeyboardHook: WinAPI.LowLevelKeyboardProc -> nativeint =
    fun proc -> WinAPI.SetWindowsHookExK(WinAPI.WH_KEYBOARD_LL, proc, WinAPI.GetModuleHandle(null), 0u)

// A hook removed (UnhookWindowsHookEx): whether it was
let mutable removeHook: nativeint -> bool =
    fun hhk -> WinAPI.UnhookWindowsHookEx(hhk)

// An error shown in a message box (its text, its title), until it is closed: in front of owner (null:
// of the active window of W10Wheel, if there is one)
let mutable showErrorBox: System.Windows.Forms.IWin32Window -> string -> string -> unit =
    fun owner text title ->
        System.Windows.Forms.MessageBox.Show(owner, text, title, System.Windows.Forms.MessageBoxButtons.OK,
                                             System.Windows.Forms.MessageBoxIcon.Error) |> ignore

// A message or a question (TaskDialog) shown until it is answered, its button: modal to and centered
// on owner, or with no owner (null) in the center of the screen (ShowDialog does not take a null one)
let mutable showTaskDialog: System.Windows.Forms.IWin32Window -> System.Windows.Forms.TaskDialogPage -> System.Windows.Forms.TaskDialogButton =
    fun owner page ->
        if isNull owner then
            System.Windows.Forms.TaskDialog.ShowDialog(page, System.Windows.Forms.TaskDialogStartupLocation.CenterScreen)
        else
            System.Windows.Forms.TaskDialog.ShowDialog(owner, page, System.Windows.Forms.TaskDialogStartupLocation.CenterOwner)

// The window open over another one (e.g. a question) brought to the front, if there is one
let mutable showPopupOf: nativeint -> unit =
    fun hWnd ->
        let popup = WinAPI.GetLastActivePopup hWnd
        if popup <> hWnd then WinAPI.SetForegroundWindow popup |> ignore

// The cursor position (GetCursorPos): None if it cannot be read
let mutable getCursorPos: unit -> WinAPI.POINT option =
    fun () ->
        let mutable pt = WinAPI.POINT()
        if WinAPI.GetCursorPos(&pt) then Some(pt) else None

// The window at a point (WindowFromPoint), its top-level window (GetAncestor GA_ROOT), the process
// of a window (GetWindowThreadProcessId: 0 if none) and the full path of a process (None if it
// cannot be read)
let mutable windowFromPoint: WinAPI.POINT -> nativeint =
    fun pt -> WinAPI.WindowFromPoint(pt)

let mutable rootWindow: nativeint -> nativeint =
    fun hWnd -> WinAPI.GetAncestor(hWnd, 2u) // GA_ROOT

let mutable processIdOfWindow: nativeint -> uint32 =
    fun hWnd ->
        let mutable processId = 0u
        WinAPI.GetWindowThreadProcessId(hWnd, &processId) |> ignore
        processId

let mutable fullPathOfProcess: uint32 -> string option =
    fun processId ->
        // PROCESS_QUERY_LIMITED_INFORMATION is enough for QueryFullProcessImageName
        let hProcess = WinAPI.OpenProcess(0x1000u, false, processId)
        if hProcess = IntPtr.Zero then
            None
        else
            let query (size: int) =
                let buffer = System.Text.StringBuilder(size)
                let mutable bufferSize = buffer.Capacity
                if WinAPI.QueryFullProcessImageName(hProcess, 0, buffer, &bufferSize) then Ok(buffer.ToString())
                else Error(Marshal.GetLastWin32Error())
            // ERROR_INSUFFICIENT_BUFFER (122): again for the longest path
            let path =
                match query 1024 with
                | Error 122 -> query 32768
                | res -> res
            WinAPI.CloseHandle(hProcess) |> ignore
            Result.toOption path

// The AUMID of a process (GetApplicationUserModelId): None if it is not of a packaged app (UWP, or a
// packaged program such as the Notepad of Windows 11) or cannot be read
let mutable appIdOfProcess: uint32 -> string option =
    fun processId ->
        let hProcess = WinAPI.OpenProcess(0x1000u, false, processId)
        if hProcess = IntPtr.Zero then
            None
        else
            let buffer = System.Text.StringBuilder(WinAPI.APPLICATION_USER_MODEL_ID_MAX_LENGTH + 1)
            let mutable length = uint32 buffer.Capacity
            let result = WinAPI.GetApplicationUserModelId(hProcess, &length, buffer)
            WinAPI.CloseHandle(hProcess) |> ignore
            if result = 0 && buffer.Length > 0 then Some(buffer.ToString()) else None

// The frame of a UWP app: a top-level window of ApplicationFrameHost.exe, whose process is the same
// for all the UWP apps (e.g. Calculator, Settings), the app in a child window (CoreWindow) of its own
let isAppFrame (hWnd: nativeint): bool =
    let name = System.Text.StringBuilder(64)
    WinAPI.GetClassName(hWnd, name, name.Capacity) > 0 && name.ToString() = "ApplicationFrameWindow"

type private PropertyStoreGetValue = delegate of this: nativeint * key: nativeint * value: nativeint -> int32

// The AUMID set on a window (PKEY_AppUserModel_ID of SHGetPropertyStoreForWindow): ApplicationFrameHost
// sets the one of its app on a frame. IPropertyStore called through its table (GetValue: 5th after
// the 3 of IUnknown and GetCount, GetAt), as no COM object of .NET is made then: none left to its
// finalizer (on another thread), it is released at once. Any success (an HRESULT not negative) is
// one: e.g. GetValue gives S_FALSE (1) with the AUMID on a thread without COM.
let private appIdOfWindowProperty (hWnd: nativeint): string option =
    let mutable iid = Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99") // IID_IPropertyStore
    let mutable store = IntPtr.Zero
    if WinAPI.SHGetPropertyStoreForWindow(hWnd, &iid, &store) < 0 || store = IntPtr.Zero then
        None
    else
        // The PROPERTYKEY (20 bytes) at 0, the PROPVARIANT (16 or 24 bytes) at 32
        let buffer = Marshal.AllocHGlobal(64)
        try
            for i in 0 .. 63 do Marshal.WriteByte(buffer, i, 0uy)
            // PKEY_AppUserModel_ID: {9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3}, 5
            Marshal.Copy(Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3").ToByteArray(), 0, buffer, 16)
            Marshal.WriteInt32(buffer, 16, 5)
            let table = Marshal.ReadIntPtr(store)
            let getValue = Marshal.GetDelegateForFunctionPointer<PropertyStoreGetValue>(Marshal.ReadIntPtr(table, 5 * IntPtr.Size))
            let result = getValue.Invoke(store, buffer, buffer + 32n)
            // VT_LPWSTR (31): a string after the type and 3 reserved words (8 bytes)
            if result >= 0 && Marshal.ReadInt16(buffer + 32n) = 31s then
                let s = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer + 32n, 8))
                if String.IsNullOrEmpty(s) then None else Some(s)
            else
                None
        finally
            // Cleared also if reading it failed (zeroed first: VT_EMPTY if GetValue was not reached)
            WinAPI.PropVariantClear(buffer + 32n) |> ignore
            Marshal.FreeHGlobal(buffer)
            Marshal.Release(store) |> ignore

// The AUMID of the app in a frame (isAppFrame): set on the frame, else of the process of its
// CoreWindow. None if it is not a frame, or the app is not found.
let mutable appIdOfFrame: nativeint -> string option =
    fun hWnd ->
        if not (isAppFrame hWnd) then
            None
        else
            match appIdOfWindowProperty hWnd with
            | Some(id) -> Some(id)
            | None ->
                let core = WinAPI.FindWindowEx(hWnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null)
                if core = IntPtr.Zero then None
                else
                    let mutable processId = 0u
                    WinAPI.GetWindowThreadProcessId(core, &processId) |> ignore
                    if processId = 0u then None else appIdOfProcess processId

// The windows of H-Scroll Compatibility (Windows.hScrollTargetOf): the style of a window
// (GWL_STYLE), whether it is visible (its parents too), its class (the real one: ScrollBar for a
// superclass of it, e.g. the HScrollBar of WinForms), its parent (GA_PARENT: the desktop for a
// top-level window), and its children (not theirs). None sends a message to the window (it could
// wait for a program that does not answer).
let mutable windowStyle: nativeint -> int64 =
    fun hWnd -> int64 (WinAPI.GetWindowLongPtr(hWnd, -16))

let mutable isWindowVisible: nativeint -> bool =
    fun hWnd -> WinAPI.IsWindowVisible(hWnd)

let mutable className: nativeint -> string =
    fun hWnd ->
        let name = System.Text.StringBuilder(64)
        if WinAPI.RealGetWindowClass(hWnd, name, uint32 name.Capacity) > 0u then name.ToString() else ""

let mutable parentWindow: nativeint -> nativeint =
    fun hWnd -> WinAPI.GetAncestor(hWnd, 1u) // GA_PARENT

// The children of a window (not theirs): one after another by FindWindowEx (EnumChildWindows goes
// through all the windows in it), each once (the order may change meanwhile)
let mutable childWindows: nativeint -> nativeint list =
    fun hWnd ->
        let seen = Collections.Generic.HashSet<nativeint>()
        let rec loop (after: nativeint) (children: nativeint list) =
            let child = WinAPI.FindWindowEx(hWnd, after, null, null)
            if child = IntPtr.Zero || not (seen.Add(child)) then List.rev children else loop child (child :: children)
        if hWnd = IntPtr.Zero then [] else loop IntPtr.Zero []

// The rectangle of a window on the screen (left, top, right, bottom: right and bottom out of it),
// None if it cannot be read
let mutable windowRect: nativeint -> (int * int * int * int) option =
    fun hWnd ->
        let mutable r = WinAPI.RECT()
        if WinAPI.GetWindowRect(hWnd, &r) then Some(r.left, r.top, r.right, r.bottom) else None

// The same of its client area (not its title bar and frame: its children are shown only in it). By
// GetWindowInfo, not GetClientRect and ClientToScreen: of a right-to-left window (mirrored), that
// gives the right edge as its left.
let mutable clientRect: nativeint -> (int * int * int * int) option =
    fun hWnd ->
        let mutable wi = WinAPI.WINDOWINFO()
        wi.cbSize <- uint32 (Marshal.SizeOf<WinAPI.WINDOWINFO>())
        if WinAPI.GetWindowInfo(hWnd, &wi) then
            Some(wi.rcClient.left, wi.rcClient.top, wi.rcClient.right, wi.rcClient.bottom)
        else
            None

// A message posted to a window (WM_HSCROLL): false if it could not be (e.g. to a program of an
// administrator, W10Wheel not being one)
let mutable postMessage: nativeint -> uint32 -> nativeint -> nativeint -> bool =
    fun hWnd msg wParam lParam -> WinAPI.PostMessage(hWnd, msg, wParam, lParam)

// The characters scrolled by a notch (120) of the horizontal wheel, as set in Windows
// (SPI_GETWHEELSCROLLCHARS; WHEEL_PAGESCROLL: a page): 3, its default, if it cannot be read
let mutable wheelScrollChars: unit -> uint32 =
    fun () ->
        let mutable n = 0u
        if WinAPI.SystemParametersInfoUInt(WinAPI.SPI_GETWHEELSCROLLCHARS, 0u, &n, 0u) then n else 3u

// The timer of the double trigger's wait (EventWaiter): started for a time (ms) with what to call
// when it ticks (once), and stopped. A WinForms timer (SetTimer): it ticks on the thread that
// starts it, the input thread where the hooks run (InputThread), so the wait needs no thread of its
// own. A tick of a timer stopped or started again is not raised (WinForms gives each start a new
// timer ID). The tests tick it themselves.
let mutable private waitTick: unit -> unit = ignore

let private waitTimer = lazy (
    let t = new System.Windows.Forms.Timer()
    t.Tick.Add(fun _ ->
        t.Stop()
        waitTick ())
    t)

let mutable startWaitTimer: int -> (unit -> unit) -> unit =
    fun ms tick ->
        let t = waitTimer.Value
        t.Stop()
        waitTick <- tick
        t.Interval <- max 1 ms
        t.Start()

let mutable stopWaitTimer: unit -> unit =
    fun () -> if waitTimer.IsValueCreated then waitTimer.Value.Stop()

// The time now of the messages (GetMessageTime, the time of a move), in ms
let mutable tickCount: unit -> uint32 =
    fun () -> WinAPI.GetTickCount()

// The clock of the inertial scroll (Inertia), in ms from any point
let mutable milliseconds: unit -> float =
    fun () -> float (Diagnostics.Stopwatch.GetTimestamp()) * 1000.0 / float Diagnostics.Stopwatch.Frequency

// The timer of the inertial scroll: started with what to call at each tick, until stopped. As the
// wait timer, a WinForms timer on the input thread; its ticks come as often as Windows gives them
// (about 16 ms).
let mutable private glideTick: unit -> unit = ignore

let private glideTimer = lazy (
    let t = new System.Windows.Forms.Timer(Interval = 10)
    t.Tick.Add(fun _ -> glideTick ())
    t)

let mutable startGlideTimer: (unit -> unit) -> unit =
    fun tick ->
        glideTick <- tick
        glideTimer.Value.Start()

let mutable stopGlideTimer: unit -> unit =
    fun () -> if glideTimer.IsValueCreated then glideTimer.Value.Stop()

// Cached for the process lifetime (elevation does not change while running); tests can replace it.
let private processIsAdmin =
    lazy (
        use identity = System.Security.Principal.WindowsIdentity.GetCurrent()
        System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))

let mutable isAdmin: unit -> bool = fun () -> processIsAdmin.Value
