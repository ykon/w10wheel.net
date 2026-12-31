module Dispatcher

open System
open System.Diagnostics
open System.Threading
open System.Windows.Forms
open WinAPI.Message

type HookInfo = WinAPI.MSLLHOOKSTRUCT
type KHookInfo = WinAPI.KBDLLHOOKSTRUCT

// The button (0: left, 1: right, 2: middle, 3: X1, 4: X2) and whether it is a down, for the
// checks of Windows (dropResent, dropLoneUp). None for the others (also an X button not known).
let private buttonOf (msg: int) (info: HookInfo): (int * bool) option =
    let x () = if Mouse.isXButton1 info.mouseData then 3 else 4
    if msg = WM_LBUTTONDOWN then Some(0, true)
    elif msg = WM_LBUTTONUP then Some(0, false)
    elif msg = WM_RBUTTONDOWN then Some(1, true)
    elif msg = WM_RBUTTONUP then Some(1, false)
    elif msg = WM_MBUTTONDOWN then Some(2, true)
    elif msg = WM_MBUTTONUP then Some(2, false)
    elif not (Mouse.isXButton info.mouseData) then None
    elif msg = WM_XBUTTONDOWN then Some(x (), true)
    elif msg = WM_XBUTTONUP then Some(x (), false)
    else None

let private procMouseEvent (wParam: nativeint) (info: HookInfo) (callNextHook: unit -> nativeint): nativeint =
    // The mouse hook is removed while paused (Ctx.Pause): an event comes here only while it is being
    // turned on (between Pause set and the hook removed, two calls of the UI thread to the input
    // thread), and passes
    if Ctx.isPaused() then
        callNextHook()
    else
        match wParam.ToInt32() with
        | WM_MOUSEMOVE -> DeviceFilter.move info
        | WM_LBUTTONDOWN -> EventHandler.leftDown info
        | WM_LBUTTONUP -> EventHandler.leftUp info
        | WM_RBUTTONDOWN -> EventHandler.rightDown info
        | WM_RBUTTONUP -> EventHandler.rightUp info
        | WM_MBUTTONDOWN -> EventHandler.middleDown info
        | WM_MBUTTONUP -> EventHandler.middleUp info
        | WM_XBUTTONDOWN when Mouse.isXButton info.mouseData -> EventHandler.xDown info
        | WM_XBUTTONUP when Mouse.isXButton info.mouseData -> EventHandler.xUp info
        | _ -> callNextHook()

let private procMouse nCode (wParam: nativeint) (info: HookInfo): nativeint =
    //Debug.WriteLine("mouseProc")
    let buttonEvent = if nCode < 0 then None else buttonOf (wParam.ToInt32()) info
    let passed = ref false

    // Passes the event on, unless it is an up without its down (Windows.dropLoneUp), or remapped.
    // While no mapping is active, as before remapping existed: nothing is held as remapped then (the
    // state is reset when the mapping is turned off, see Windows.resetRemapState).
    let callNextHook = (fun () ->
        match buttonEvent with
        | Some(button, isDown) when not (Remap.isActive ()) ->
            if not isDown && Windows.dropLoneUp button info then
                IntPtr(1)
            else
                passed.Value <- true
                WinHook.callNextMouseHook nCode wParam info
        | Some(button, isDown) ->
            Windows.applyDirectRemap button isDown info (fun () ->
                passed.Value <- true
                WinHook.callNextMouseHook nCode wParam info)
        | None ->
            passed.Value <- true
            WinHook.callNextMouseHook nCode wParam info)

    if nCode < 0 then
        callNextHook()
    else
        // The handlers use the function of the event being handled. Restored after: if .NET waited
        // in the handlers, the thread could handle a hook call within this one (an STA thread can
        // handle sent messages while it waits), which sets it for its own event. They take no lock
        // (nothing else changes their state meanwhile: InputThread), so this only keeps such a call
        // harmless.
        let outer = EventHandler.getCallNextHook()
        EventHandler.setCallNextHook callNextHook
        try
            // Whose button it is, first: the moves before it are handled
            let device =
                match buttonEvent with
                | Some(button, isDown) -> DeviceFilter.deviceOfButton button isDown info
                | None -> IntPtr.Zero

            // A button later than the double trigger's timeout (its timer may not have ticked yet):
            // the timeout is handled first, before this event resets the flags of its press
            // (EventHandler.procDown) and the handlers look at the wait (not the pair, see
            // EventWaiter.expireIfDue). Not a move: it would pass before the down resent for the
            // timeout (the sender sends it later), and a drag would start from the point moved to.
            // It ends the wait as a move does instead (EventHandler.move: the down resent, the
            // move suppressed), even later than the timeout.
            if buttonEvent.IsSome then
                EventWaiter.expireIfDue info

            // Before Pause and the triggers: the resent downs and ups are checked whatever
            // handles them, in the order the application gets them
            match buttonEvent with
            | Some(button, isDown) when Windows.dropResent button isDown info -> IntPtr(1)
            | Some(button, isDown) ->
                match DeviceFilter.actionOfButton button isDown info device with
                // Not recorded as a press (Windows.handlingButton): the button may be pressed on a
                // device used for scrolling
                | DeviceFilter.Action.Drop -> IntPtr(1)
                | action ->
                    Windows.handlingButton button isDown info device
                    let res =
                        if action = DeviceFilter.Action.Pass then
                            callNextHook()
                        else
                            let res = procMouseEvent wParam info callNextHook
                            DeviceFilter.handledButton device
                            res
                    Windows.handledButton button isDown info passed.Value
                    res
            | None -> procMouseEvent wParam info callNextHook
        finally
            EventHandler.setCallNextHook outer

// An exception escaping a low-level hook procedure terminates the process on .NET,
// so pass the event on to the next hook instead.
// (Internal: the tests call it as the hook does.)
let internal mouseProc nCode wParam info: nativeint =
    try
        procMouse nCode wParam info
    with e ->
        Debug.WriteLine("mouseProc: " + e.ToString())
        WinHook.callNextMouseHook nCode wParam info

let private getMouseDispatcher () = new WinAPI.LowLevelMouseProc(mouseProc)

let setMouseDispatcher () =
    WinHook.setMouseDispatcher (getMouseDispatcher ())

// LLKHF_INJECTED (0x10), LLKHF_LOWER_IL_INJECTED (0x02, set with LLKHF_INJECTED): the bits are
// tested, as for the mouse (Windows.isInjectedEvent). Not LLKHF_EXTENDED (0x01).
let private isInjectedKey (info: KHookInfo) =
#if E2E
    // The keys of the test agent (see Windows.isE2EInput) taken as physical
    (info.flags &&& 0x12u) <> 0u && not (Windows.isE2EInput info.dwExtraInfo)
#else
    (info.flags &&& 0x12u) <> 0u
#endif

let private procKeyboardEvent nCode (wParam: nativeint) (info:KHookInfo) (callNextHook: unit -> nativeint): nativeint =
    if nCode < 0 then
        callNextHook()
    // The keys of other software (injected, e.g. the auto-type of a password manager sending
    // Tab, or a macro) pass without being handled, as the mouse events of other software do: the
    // trigger key sent would start scroll mode and be suppressed (then the next key, ending it).
    // They do not change the flags of the physical keys either.
    elif isInjectedKey info then
        callNextHook()
    // The keyboard hook is removed while paused (Ctx.setKeyboardHookOf): a key comes here only
    // while it is being turned on (between Pause set and the hook removed, two calls of the UI
    // thread to the input thread: Ctx.Pause), and passes
    elif Ctx.isPaused() then
        callNextHook()
    else
        match wParam.ToInt32() with
        | WM_KEYDOWN | WM_SYSKEYDOWN -> KEventHandler.keyDown info
        | WM_KEYUP | WM_SYSKEYUP -> KEventHandler.keyUp info
        | _ -> callNextHook()

let private procKeyboard nCode wParam (info:KHookInfo): nativeint =
    let callNextHook = (fun () -> WinHook.callNextKeyboardHook nCode wParam info)
    // Restored after, as for the mouse (see procMouse)
    let outer = KEventHandler.getCallNextHook()
    KEventHandler.setCallNextHook callNextHook
    try
        procKeyboardEvent nCode wParam info callNextHook
    finally
        KEventHandler.setCallNextHook outer

// (Internal: the tests call it as the hook does.)
let internal keyboardProc nCode wParam (info:KHookInfo): nativeint =
    try
        procKeyboard nCode wParam info
    with e ->
        Debug.WriteLine("keyboardProc: " + e.ToString())
        WinHook.callNextKeyboardHook nCode wParam info

let private getKeyboardDispatcher () = new WinAPI.LowLevelKeyboardProc(keyboardProc)

let setKeyboardDispatcher () =
    WinHook.setKeyboardDispatcher (getKeyboardDispatcher ())

