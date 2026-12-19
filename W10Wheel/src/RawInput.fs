module RawInput

open System
open System.Diagnostics
open System.Runtime.InteropServices
open System.Windows.Forms
open System.Threading
open System.ComponentModel

open WinAPI.RawInput
open Dialog

// The time of the move (as the time of the hook events), then the move
let mutable private sendWheelRaw: uint32 -> int -> int -> unit = (fun _ _ _ -> ())

let setSendWheelRaw f =
    sendWheelRaw <- f

let private procRawInput (lParam:nativeint): unit =
    let mutable pcbSize = 0u
    let cbSizeHeader = uint32 <| Marshal.SizeOf(typeof<WinAPI.RAWINPUTHEADER>)

    let getRawInputData data =
        WinAPI.GetRawInputData(lParam, RID_INPUT, data, &pcbSize, cbSizeHeader)

    let isMouseMoveRelative (ri:WinAPI.RAWINPUT) =
        // usFlags can have other bits with a relative move (e.g. MOUSE_MOVE_NOCOALESCE)
        (ri.header.dwType = RIM_TYPEMOUSE) && ((ri.mouse.usFlags &&& MOUSE_MOVE_ABSOLUTE) = 0us)

    // Not smaller than RAWINPUT (a mouse input, the only device registered): it is read whole
    // from the buffer, which would be read past otherwise
    let minSize = uint32 <| Marshal.SizeOf(typeof<WinAPI.RAWINPUT>)

    if (getRawInputData IntPtr.Zero) = 0u && pcbSize >= minSize then
        let buf = Marshal.AllocHGlobal(int pcbSize)
        try
            if (getRawInputData buf) = pcbSize then
                let ri = Marshal.PtrToStructure(buf, typeof<WinAPI.RAWINPUT>) :?> WinAPI.RAWINPUT
                if isMouseMoveRelative ri then
                    let rm = ri.mouse
                    sendWheelRaw (uint32 (WinAPI.GetMessageTime())) rm.lLastX rm.lLastY
        finally
            Marshal.FreeHGlobal(buf)

type MessageWindow() =
    inherit NativeWindow()
    do
        let cp = CreateParams()
        cp.Parent <- HWND_MESSAGE
        base.CreateHandle(cp)

    override self.WndProc(m:Message byref): unit =
        if m.Msg = WM_INPUT then
            procRawInput(m.LParam)
        
        base.WndProc(&m)

// Made on the input thread (createWindow), which gets its WM_INPUT: the moves are handled there, with
// the scroll mode they drive (InputThread). Made where first used if not (the tests).
let private messageWindow = lazy (new MessageWindow())

// At the start of the input thread (Program.main)
let createWindow () =
    messageWindow.Force() |> ignore

let private registerMouseRawInputDevice (dwFlags:uint32) (hwnd:nativeint) =
    let rid = [| WinAPI.RAWINPUTDEVICE(HID_USAGE_PAGE_GENERIC, HID_USAGE_GENERIC_MOUSE, dwFlags, hwnd) |]
    Host.registerRawInputDevices rid

// Called by Ctx.Scroll in the hook (a trigger starting scroll mode): no dialog, the hook would not
// return (no mouse input, the dialog could not be closed). Returns whether it succeeded: scroll
// mode does not start if it failed.
let register (): bool =
    let res = registerMouseRawInputDevice RIDEV_INPUTSINK messageWindow.Value.Handle
    if not res then
        Debug.WriteLine("Failed register RawInput: " + (Marshal.GetLastPInvokeErrorMessage()))
    res
         
let unregister (): bool =
    let res = registerMouseRawInputDevice RIDEV_REMOVE IntPtr.Zero
    if not res then
        Debug.WriteLine("Failed unregister RawInput: " + (Marshal.GetLastPInvokeErrorMessage()))
    res
