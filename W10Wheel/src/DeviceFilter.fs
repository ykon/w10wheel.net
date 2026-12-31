module DeviceFilter

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The input of the devices not used for scrolling (DeviceSettings), told apart by Devices: it does not
// reach the triggers. Their buttons and their moves pass, but in scroll mode and during the double
// trigger's wait, where they are dropped: the cursor would move away from the start of the scroll. The
// wheel always passes. Called by the mouse hook (Dispatcher) and by RawInput, on the input thread.

open System
open System.Diagnostics

type private HookInfo = WinAPI.MSLLHOOKSTRUCT

// What the hook does with a button: as without the devices, passed (remapped, not seen by the
// triggers), or dropped
[<RequireQualifiedAccess>]
type Action = Handle | Pass | Drop

// Which device has each button pressed, on either side: one used for scrolling, or one that is not,
// whose down passed or was dropped. An up is that of its down, whatever has changed since: a dropped
// down with its up passed would release a button not pressed in the application. Kept when the state
// is initialized (Esc), forgotten with the presses of the hook (forgetPresses).
type private Press =
    | NotPressed
    | Pressed of device: nativeint
    | Dropped of device: nativeint

let private ofScrolling = Array.create Remap.BUTTON_COUNT NotPressed
let private ofOthers = Array.create Remap.BUTTON_COUNT NotPressed

// The device that started the wait in progress, and those that started the scroll mode (none by the
// keyboard), with the one they started (EventWaiter.waitId, Ctx.getScrollId): the double trigger may be
// pressed on two, each of which holds it
let mutable private waitStarter = struct (0, IntPtr.Zero)
let mutable private scrollStarters = struct (0, IntPtr.Zero, IntPtr.Zero)

let forgetPresses () =
    Array.fill ofScrolling 0 ofScrolling.Length NotPressed
    Array.fill ofOthers 0 ofOthers.Length NotPressed

let private isInjected (info: HookInfo) = Windows.isInjectedEvent (Mouse.Move(info))

// Before anything else is done for a button: its device (0 if not known, or not told apart). The moves
// held back came before it: they are decided first (e.g. a drag, before the up of its trigger).
let deviceOfButton (button: int) (isDown: bool) (info: HookInfo): nativeint =
    if not (Devices.isMatching ()) then
        IntPtr.Zero
    elif isInjected info then
        Devices.dropSentButton button isDown info.time
        IntPtr.Zero
    else
        let device = Devices.deviceOfButton button isDown info.time
        // Those whose WM_INPUT has not come
        EventHandler.judgeHeldMoves (not (Devices.isExcluded (Devices.getLastMoved ())))
        device

let private down (button: int) (device: nativeint): Action =
    if not (Devices.isExcluded device) then
        ofOthers.[button] <- NotPressed
        ofScrolling.[button] <- Pressed device
        Action.Handle
    elif Ctx.isScrollMode () || EventWaiter.waitId () <> 0 then
        // The locked scroll mode ends by any button: else this device could not be used
        if Ctx.isReleasedScrollMode () then
            Debug.WriteLine("DeviceFilter: exit scroll mode (Released)")
            Ctx.exitScrollMode ()
        ofOthers.[button] <- Dropped device
        Action.Drop
    else
        ofScrolling.[button] <- NotPressed
        ofOthers.[button] <- Pressed device
        Action.Pass

let private up (button: int) (device: nativeint): Action =
    // Of the side of its device, or of the other if the button is not pressed on it (the device was
    // mistaken, or its setting changed)
    let isOther =
        match ofScrolling.[button], ofOthers.[button] with
        | NotPressed, NotPressed -> Devices.isExcluded device
        | _, NotPressed -> false
        | NotPressed, _ -> true
        | _ -> Devices.isExcluded device
    if not isOther then
        ofScrolling.[button] <- NotPressed
        Action.Handle
    else
        let press = ofOthers.[button]
        ofOthers.[button] <- NotPressed
        // As the triggers do for their buttons (EventHandler.checkEscape)
        if Windows.checkEscState () then
            Debug.WriteLine("DeviceFilter: init state and exit scroll")
            Ctx.initState ()
        match press with
        | Dropped _ -> Action.Drop
        | _ -> Action.Pass

// Also with no device told apart any more, while a button of one that was not used is pressed
let actionOfButton (button: int) (isDown: bool) (info: HookInfo) (device: nativeint): Action =
    let isPressedByOthers () = ofOthers |> Array.exists (fun p -> p <> NotPressed)
    if isInjected info then
        Action.Handle
    elif Ctx.isPaused () || not (Devices.isMatching () || isPressedByOthers ()) then
        // The press before is over, whichever device it is of: the button would be released with that
        // device removed later, also pressed on another one then
        ofScrolling.[button] <- NotPressed
        Action.Handle
    elif isDown then down button device
    else up button device

// After the triggers have handled a button of a device (0 if not told apart): whether it started a wait
// or scroll mode
let handledButton (device: nativeint) =
    let wait = EventWaiter.waitId ()
    let struct (known, first) = waitStarter
    if wait <> 0 && wait <> known then waitStarter <- struct (wait, device)
    let scroll = Ctx.getScrollId ()
    let struct (known, _, _) = scrollStarters
    if scroll <> 0 && scroll <> known && not (Ctx.isKeyboardScrollMode ()) then
        // The double trigger starts it from the last wait
        scrollStarters <- struct (scroll, (if Ctx.isDoubleTrigger () then first else device), device)

// A move in the hook: held back where it matters whose it is. Those that pass there pass (of other
// software, or at the point of the waiting down), and those of other software in scroll mode are
// handled as without the devices.
let move (info: HookInfo): nativeint =
    if Devices.isFiltering () && not (isInjected info)
       && (Ctx.isScrollMode () || (EventWaiter.waitId () <> 0 && not (EventWaiter.isWaitingAt (Mouse.Move(info))))) then
        EventHandler.holdMove info
        IntPtr(1)
    else
        EventHandler.move info

// An input of RawInput: whether its move scrolls. The moves held back are decided by the device of a
// move, before it scrolls.
let private received (time: uint32) (m: Host.RawMouse): bool =
    if not (RawInput.isAlways ()) then
        true
    else
        Devices.received time m
        if Devices.isFiltering () && Devices.isMove m then
            let scrolls = not (Devices.isExcluded m.device)
            EventHandler.judgeHeldMoves scrolls
            scrolls
        else
            true

// A device removed while its buttons are pressed: their ups do not come. What they hold would stay (the
// moves suppressed, a button sent for them pressed), and the other devices could not end it.
let private deviceRemoved (device: nativeint) =
    EventHandler.discardHeldMoves ()
    let struct (wait, starter) = waitStarter
    if wait <> 0 && wait = EventWaiter.waitId () && starter = device then
        EventWaiter.cancel () |> ignore
    let struct (scroll, first, second) = scrollStarters
    if scroll <> 0 && scroll = Ctx.getScrollId () && (first = device || second = device) then
        Ctx.exitScrollMode ()
    for button in 0 .. Remap.BUTTON_COUNT - 1 do
        if ofScrolling.[button] = Pressed device then
            ofScrolling.[button] <- NotPressed
            EventHandler.forgetButton button
            Windows.releaseButton button
        if ofOthers.[button] = Pressed device then
            Windows.releaseButton button
        if ofOthers.[button] = Pressed device || ofOthers.[button] = Dropped device then
            ofOthers.[button] <- NotPressed

let init () =
    Devices.init ()
    Devices.setDeviceRemoved deviceRemoved
    RawInput.setReceived received
    Ctx.setForgetPresses (fun () ->
        Windows.forgetPresses ()
        forgetPresses ())
