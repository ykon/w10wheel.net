module RawInput

open System
open System.Diagnostics
open System.Runtime.InteropServices
open System.Windows.Forms

open WinAPI.RawInput

// The time of the move (as the time of the hook events), then the move
let mutable private sendWheelRaw: uint32 -> int -> int -> unit = (fun _ _ _ -> ())

let setSendWheelRaw f =
    sendWheelRaw <- f

// Told of each mouse input (its time) before its move is used: whether it is (DeviceFilter: not that of
// a device not used for scrolling)
let mutable private received: uint32 -> Host.RawMouse -> bool = (fun _ _ -> true)

let setReceived f =
    received <- f

// A device connected or removed (hDevice), told while registered for them (Always)
let mutable private deviceArrived: nativeint -> unit = ignore
let mutable private deviceRemoved: nativeint -> unit = ignore

let setDeviceChanged arrived removed =
    deviceArrived <- arrived
    deviceRemoved <- removed

let private procRawInput (hRawInput: nativeint) (time: uint32): unit =
    match Host.readRawInput hRawInput with
    | ValueSome m -> if received time m && not m.absolute then sendWheelRaw time m.x m.y
    | ValueNone -> ()

type MessageWindow() =
    inherit NativeWindow()
    do
        let cp = CreateParams()
        cp.Parent <- HWND_MESSAGE
        base.CreateHandle(cp)

    override self.WndProc(m:Message byref): unit =
        if m.Msg = WM_INPUT then
            procRawInput m.LParam (uint32 (WinAPI.GetMessageTime()))
        elif m.Msg = WM_INPUT_DEVICE_CHANGE then
            if m.WParam = GIDC_ARRIVAL then deviceArrived m.LParam
            elif m.WParam = GIDC_REMOVAL then deviceRemoved m.LParam

        base.WndProc(&m)

// Made on the input thread (createWindow), which gets its WM_INPUT: the moves are handled there, with
// the scroll mode they drive (InputThread). Made where first used if not (the tests).
let private messageWindow = lazy (new MessageWindow())

// At the start of the input thread (Program.main)
let createWindow () =
    messageWindow.Force() |> ignore

// The next input in the queue handled now, as it would be from the message loop (its time is that of
// its message), false if there is none. For the hook of a button: the input of the button, which tells
// its device, is mostly already there (Devices).
let handleNext (): bool =
    match Host.takeRawInput messageWindow.Value.Handle with
    | ValueSome msg ->
        try
            procRawInput msg.lParam msg.time
        finally
            Host.releaseRawInput msg
        true
    | ValueNone -> false

// When the input is received: never, in scroll mode only, or always, with the devices connected and
// removed (a device has settings of its own, or the devices are shown: Devices)
[<RequireQualifiedAccess>]
type Registration = Off | Scroll | Always

let mutable private registration = Registration.Off

let private registerMouseRawInputDevice (dwFlags:uint32) (hwnd:nativeint) =
    let rid = [| WinAPI.RAWINPUTDEVICE(HID_USAGE_PAGE_GENERIC, HID_USAGE_GENERIC_MOUSE, dwFlags, hwnd) |]
    Host.registerRawInputDevices rid

// Changes the registration (nothing if it is the same): the one there is now, as before if it failed.
// Called by the triggers starting scroll mode, in the hook: no dialog, the hook would not return (no
// mouse input, the dialog could not be closed). Only Devices calls it: it knows what needs the input.
let register (wanted: Registration): Registration =
    if wanted <> registration then
        let ok =
            match wanted with
            | Registration.Off -> registerMouseRawInputDevice RIDEV_REMOVE IntPtr.Zero
            | Registration.Scroll -> registerMouseRawInputDevice RIDEV_INPUTSINK messageWindow.Value.Handle
            | Registration.Always ->
                registerMouseRawInputDevice (RIDEV_INPUTSINK ||| RIDEV_DEVNOTIFY) messageWindow.Value.Handle
        if ok then
            registration <- wanted
        else
            Debug.WriteLine(sprintf "Failed RawInput registration (%A): %s" wanted (Marshal.GetLastPInvokeErrorMessage()))
    registration

let isAlways (): bool = registration = Registration.Always
