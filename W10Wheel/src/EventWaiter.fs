module EventWaiter

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.Diagnostics

open Mouse

// The wait of the double triggers (Trigger.Pair) for the second button: started by
// the mouse hook at the trigger's down (suppressed), ended by the event that decides it (the other
// button's down starts scroll mode, the same button's up resends a click, a move or another button
// resends the down) or by the timeout (the down resent). All on the input thread, which runs the
// hooks (InputThread): an event is decided while the hook handles it, the timeout by a timer
// (Host.startWaitTimer, WM_TIMER) or by the time of a later event (expireIfDue), whichever comes
// first. Nothing else changes the state between the hook's calls (InputThread), so it needs no lock.

type private Wait =
    { id: int
      down: MouseEvent
      // The press of the physical down (Windows.pressOf): for the hook (Windows.dropResent), and the
      // mapping of its device
      press: Windows.PressRef
      // The keyboard trigger's scroll mode was on when the wait started (see fromDown)
      keyboardScroll: bool
      timeout: int }

let mutable private wait: Wait option = None
// The ID of the last wait: a tick of the timer of an earlier one does nothing
let mutable private lastId = 0

let private endWait () =
    wait <- None
    Host.stopWaitTimer ()

let private fromMove (w: Wait) =
    Debug.WriteLine(sprintf "wait Trigger (%s -->> Move): resend %s" w.down.Name w.down.Name)
    // The down first, then its flag: the up of the press comes after it (passed, or resent if the
    // down is still queued: EventHandler.checkResentDown)
    Windows.resendDown w.press w.down
    Ctx.LastFlags.SetResent w.down

// The same button's up (the other's is not offered: EventHandler.offerEventWaiter): resent with the
// down, the click is done
let private fromUp (w: Wait) (up: MouseEvent) =
    let down = w.down
    // SameButton is also true for an up and a down (in either order): both checked
    if not (down.IsDown && up.IsUp && down.SameButton up) then
        raise (InvalidOperationException())

    if Mouse.samePoint down up then
        let mc = Mouse.clickOf down
        Debug.WriteLine(sprintf "wait Trigger (%s -->> %s): resend %s" down.Name up.Name mc.Name)
        Windows.resendClick w.press mc
    else
        Debug.WriteLine(sprintf "wait Trigger (%s -->> %s): resend %s, %s" down.Name up.Name down.Name up.Name)
        Windows.resendDownUp w.press down up

// Scroll mode could not start (RawInput could not be registered, see Ctx.Scroll.Start, or W10Wheel
// is exiting): both downs are resent in their order, as a timeout resends the first (fromTimeout),
// and their ups come at their physical ups (EventHandler.checkResentDown), as the other triggers pass
// their down and up then (EventHandler.passNotStartedScroll). Suppressed, both clicks would be lost.
let private resendNotStarted (w: Wait) (d2: MouseEvent) =
    Debug.WriteLine(sprintf "wait Trigger (%s -->> %s): scroll mode not started, resend both" w.down.Name d2.Name)
    Windows.resendDown w.press w.down
    Ctx.LastFlags.SetResent w.down
    Windows.resendDown (Windows.pressOf d2) d2
    Ctx.LastFlags.SetResent d2

// The other button's down: both downs are suppressed (their ups too, EventHandler.
// checkExitScrollUpDouble, checkSuppressedDown), and scroll mode starts. Started in the hook, as the
// other triggers start it.
let private fromDown (w: Wait) (d2: MouseEvent) =
    Ctx.LastFlags.SetSuppressed w.down
    Ctx.LastFlags.SetSuppressed d2

    // The keyboard trigger's scroll mode is on (see EventHandler.passPressedScrollMode): the double
    // trigger ends it instead of starting one, as another trigger does. Neither started if it was
    // on when the wait started and has ended since (the keyboard trigger released in between): the
    // trigger was pressed to end it.
    if w.keyboardScroll || Ctx.isKeyboardScrollMode() then
        Debug.WriteLine(sprintf "wait Trigger (%s -->> %s): exit scroll mode (keyboard)" w.down.Name d2.Name)
        if Ctx.isKeyboardScrollMode() then
            Ctx.exitScrollMode()
    else
        Debug.WriteLine(sprintf "wait Trigger (%s -->> %s): start scroll mode" w.down.Name d2.Name)
        Ctx.startScrollMode d2.Info
        if not (Ctx.isScrollMode()) then
            resendNotStarted w d2

let private dispatchEvent (w: Wait) (me: MouseEvent) =
    match me with
    | Move(_) -> fromMove w
    | Cancel -> Debug.WriteLine("dispatchEvent: cancel")
    | _ when me.IsUp -> fromUp w me
    | _ when me.IsDown -> fromDown w me
    | _ -> raise (InvalidOperationException())

// The wait ended by me, the event the hook is handling (Cancel: nothing resent): false if no wait
// is in progress
let offer (me: MouseEvent): bool =
    match wait with
    | None -> false
    | Some w ->
        endWait ()
        dispatchEvent w me
        true

let private fromTimeout (w: Wait) =
    // Pause cancels the wait when it is turned on (Ctx.onPauseOn): not resent in it anyway
    if Ctx.isPaused() then
        Debug.WriteLine(sprintf "wait Trigger (%s -->> Timeout): dropped (Pause)" w.down.Name)
    else
        Debug.WriteLine(sprintf "wait Trigger (%s -->> Timeout): resend %s" w.down.Name w.down.Name)
        Windows.resendDown w.press w.down
        Ctx.LastFlags.SetResent w.down

// The timer of the wait id has ticked (on the input thread)
let private onTimer (id: int) () =
    try
        match wait with
        | Some w when w.id = id ->
            endWait ()
            fromTimeout w
        | _ -> ()
    with e ->
        Debug.WriteLine("EventWaiter.onTimer: " + e.ToString())

// Called by the mouse hook for each button event before it is handled (not for the moves, see
// Dispatcher.procMouse): a physical event later than the timeout after the waiting down is not its
// pair, whether the timer has ticked yet or not (the timer can be late: WM_TIMER comes only when no
// other message is waiting, and not while the thread is busy). The timeout is handled first, as if
// the timer had ticked before the event. Not for the injected events, whose time is not of the
// physical input.
let expireIfDue (info: HookInfo) =
    match wait with
    | Some w when not (Windows.isInjectedEvent (Move(info))) && int (info.time - w.down.Info.time) > w.timeout ->
        endWait ()
        fromTimeout w
    | _ -> ()

// Ends the wait in progress as a move does: its down is resent now, its up comes at its physical up
// (EventHandler.checkResentDown). For an event that passes as it is (me, at whose point): another
// button's down or up, or the up of the other button of the pair whose down passed (EventHandler.
// endWaitByOtherButton, checkPassedDown, offerEventWaiter). False if no wait is in progress.
let endByResend (me: MouseEvent): bool =
    offer (Move(me.Info))

// Cancels the wait (e.g. when the trigger changes): the down that was waiting, if a wait was
// canceled (the down is not resent)
let cancel (): MouseEvent option =
    match wait with
    | Some w ->
        endWait ()
        Some(w.down)
    | None -> None

// Ends the wait in progress as a move does (nothing if there is none)
let endNow (): unit =
    wait |> Option.iter (fun w -> endByResend w.down |> ignore)

// The wait in progress, 0 if none
let waitId (): int =
    match wait with
    | Some w -> w.id
    | None -> 0

// Whether a wait is in progress for a down of another button than up's
let isWaitingOtherThan (up: MouseEvent): bool =
    match wait with
    | Some w -> not (w.down.SameButton up)
    | None -> false

// Whether a wait is in progress for a down of the same button as down's
let isWaitingFor (down: MouseEvent): bool =
    match wait with
    | Some w -> w.down.SameEvent down
    | None -> false

// Whether a wait is in progress for a down at the point of me: a move there has not moved the cursor
let isWaitingAt (me: MouseEvent): bool =
    match wait with
    | Some w -> Mouse.samePoint w.down me
    | None -> false

// The excluded programs changed (a load: Ctx.applyLists): a wait for a down at a point excluded
// now ends as a move ends it (its down resent, its up passes or is resent), as the trigger pressed
// there would have passed (EventHandler.passExcludedWindowDouble). Else the other button pressed
// there would start scroll mode over the program excluded.
let private endIfExcluded () =
    match wait with
    | Some w when Windows.isExcludedWindowAt w.down.Info.pt ->
        Debug.WriteLine(sprintf "wait Trigger (%s): excluded now, resend" w.down.Name)
        endNow ()
    | _ -> ()

let setOfferEW () =
    Ctx.setOfferEW offer
    Ctx.setEndWaitIfExcluded endIfExcluded
    Ctx.setEndWait endNow

// Called by the mouse hook when the physical down is received (suppressed)
let start (down: MouseEvent) =
    InputThread.assertInputThread "EventWaiter.start"
    if not (down.IsDown) then
        raise (ArgumentException())

    lastId <- lastId + 1
    let timeout = Ctx.getPollTimeout()
    wait <- Some { id = lastId; down = down; press = Windows.pressOf down
                   keyboardScroll = Ctx.isKeyboardScrollMode(); timeout = timeout }
    Host.startWaitTimer timeout (onTimer lastId)
