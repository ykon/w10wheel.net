module EventHandler

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.Diagnostics
open System.Threading
open System.Runtime.InteropServices
open Microsoft.FSharp.NativeInterop

open Mouse

let mutable private __callNextHook: (unit -> nativeint) = fun _ -> IntPtr(0)
let setCallNextHook (f: unit -> nativeint): unit = __callNextHook <- f
let getCallNextHook (): unit -> nativeint = __callNextHook

let private callNextHook () = Some(__callNextHook())
let private suppress () = Some(IntPtr(1))

let mutable private lastEvent: MouseEvent = NonEvent
let mutable private secondTriggerUp = false
let mutable private dragged = false

// The press of the drag trigger that has not been a drag yet (dragPending): its moves are added up
// (dragMoveX, dragMoveY: see addDragMove). Reset when it is a drag, or its scroll has ended.
let mutable private dragPending = false
let mutable private dragMoveX = 0
let mutable private dragMoveY = 0

let private resetDrag () =
    dragPending <- false
    dragMoveX <- 0
    dragMoveY <- 0

// The down of the single or drag trigger that started scroll mode (and was suppressed). Reset
// by its up, or by the next down of its button (the up was missed, see checkSameLastEvent). An
// up of another button (e.g. the trigger was changed by Reload while pressed), or without it,
// has its down passed W10Wheel (e.g. pressed while paused), so the up passes.
let mutable private triggerStarted: MouseEvent = NonEvent

// The earlier down of the button of the down handled was suppressed, and no up of the button
// has come since (the flag before procDown resets it for this down): the up was missed, the
// buttons do not repeat (see checkSameLastEvent)
let mutable private earlierDownSuppressed = false

// The downs that started scroll mode of a trigger before it was changed (changeTrigger), by
// button (Mouse.buttonOf): changed again while pressed, there can be several. Their up is
// suppressed before the handlers of the current trigger, which would handle it as their own
// (e.g. the double trigger's wait would resend it). Reset by the up or the next down of the button.
let private canceledDowns = Array.create Remap.BUTTON_COUNT false

// The downs resent alone (the double trigger's pair: the wait timed out or was ended by a
// move) whose up had not come when the trigger was changed (changeTrigger), by button:
// their up is handled as theirs (endResentDown) before the handlers of the current trigger, which
// do not know it (e.g. the middle trigger's would pass it: if the resent down has not reached the
// hook yet, the up is dropped as alone, then the down as late, a lost click).
// Reset by the up or the next down of the button.
let private resentDowns = Array.create Remap.BUTTON_COUNT false

let private initState () =
    lastEvent <- NonEvent
    secondTriggerUp <- false
    dragged <- false
    resetDrag ()
    triggerStarted <- NonEvent
    Array.fill canceledDowns 0 canceledDowns.Length false
    Array.fill resentDowns 0 resentDowns.Length false

let setInitStateMEH () =
    Ctx.setInitStateMEH initState

let private debug (msg: string) (me: MouseEvent) =
    Debug.WriteLine(msg + ": " + me.Name)

// The injected events pass: W10Wheel's own resends (checked by the hook before, see
// Windows.dropResent) and those of other software. A resent up cannot come before its down:
// the down is queued first and the sender sends in order, so they are not reordered here.
// The same for all the handlers: the debug output only tells which kind passed.
let private skipInjectedEvent (me: MouseEvent): nativeint option =
    if not (Windows.isInjectedEvent me) then
        None
    elif Windows.isResendClickEvent me then
        debug "pass resendClick event" me
        callNextHook()
    elif Windows.isResendEvent me then
        debug "pass resend event" me
        callNextHook()
    else
        debug "pass other software event" me
        callNextHook()

let private checkEscape (me: MouseEvent): nativeint option =
    if Windows.checkEscState() then
        debug "init state and exit scroll" me
        Ctx.initState ()
        callNextHook()
    else
        None

let private skipFirstUp (me: MouseEvent): nativeint option =
    if lastEvent.IsNone then
        debug "skip first Up" me
        callNextHook()
    else
        None

// The earlier press of the button of a down held scroll mode, and its up was missed: the press
// of the single or drag trigger (triggerStarted), or one of the pair of the double trigger
// (both downs suppressed, see EventWaiter.fromDown; earlierDownSuppressed). Not
// e.g. the middle trigger's for an X1 down, nor a down passed in the double trigger's scroll mode
// after the first up (the other button still holds it). By button, whatever the other buttons
// have done since (lastEvent).
let private isHeldByEarlierPress (down: MouseEvent): bool =
    triggerStarted.SameEvent down || (Ctx.isPairButton down && earlierDownSuppressed)

let private checkSameLastEvent (me: MouseEvent): nativeint option =
    let held = me.IsDown && isHeldByEarlierPress me
    if me.IsDown && (me.SameEvent lastEvent || held) then
        // A down again with no up of the button between (the buttons do not repeat): the up of
        // the earlier press was missed (e.g. released on the secure desktop or over a window of
        // a higher integrity level). A new press: passed, its up would be handled by the state of
        // the earlier one (e.g. suppressed as the trigger's), leaving the button pressed. The
        // scroll mode that press held could not end by its up any more: it is taken for locked,
        // so that this down ends it (checkExitScrollDown, its up suppressed too). Only the scroll
        // mode of this button (isHeldByEarlierPress), also if other buttons were pressed since.
        debug "down again (the up was missed)" me
        if held && Ctx.isPressedMouseScrollMode() then
            Ctx.setReleasedScrollMode()

        if triggerStarted.SameEvent me then
            triggerStarted <- NonEvent

        lastEvent <- me
        None
    elif me.SameEvent lastEvent then
        debug "same last event" me
        callNextHook()
        //suppress()
    else
        lastEvent <- me
        None

let private checkExitScrollDown (me: MouseEvent): nativeint option =
    if Ctx.isReleasedScrollMode() then
        debug "exit scroll mode (Released)" me
        Ctx.exitScrollMode()
        Ctx.LastFlags.SetSuppressed me
        suppress()
    else
        None

// The scroll mode of the keyboard trigger is held: pressing a mouse trigger ends it. Its down is
// suppressed, and so is its up (checkSuppressedDown). For the double triggers, see
// passPressedScrollMode.
let private checkExitOtherScroll (down: MouseEvent): nativeint option =
    if Ctx.isPressedKeyboardScrollMode() then
        debug "exit scroll mode (other trigger)" down
        Ctx.exitScrollMode()
        Ctx.LastFlags.SetSuppressed down
        suppress()
    else
        None

// While the keyboard trigger's scroll mode is held, the buttons that start the double trigger's
// wait are handled as when not scrolling: if the trigger is pressed (the second down, offered to
// the wait before, whichever button it is), it ends that scroll mode instead of starting one
// (EventWaiter.fromDown), as another trigger does; otherwise the down is resent (or the
// click) as usual
let private passPressedScrollMode (down: MouseEvent): nativeint option =
    let isTriggerButton = Ctx.isWaitStartEvent down
    if Ctx.isPressedScrollMode() && not (Ctx.isPressedKeyboardScrollMode() && isTriggerButton) then
        debug "pass scroll mode (Pressed)" down
        Ctx.LastFlags.SetPassed(down)
        callNextHook()
    else
        None

// The trigger pressed on the window of an excluded program (under the cursor, see
// Windows.isExcludedWindowAt): its down passes, and its up (checkPassedDown), as when it is not
// the trigger. Only where a wait would start: a scroll mode (and a wait) in progress gets the down
// as before (e.g. the locked scroll mode ends). Not looked up for the other button of the Left and
// Right triggers, which passes anyway (endNotTrigger). Nor while the keyboard trigger holds scroll
// mode: its wait ends it (passPressedScrollMode), as the other triggers end it on an excluded
// window (checkExitOtherScroll before passExcludedWindow).
let private passExcludedWindowDouble (down: MouseEvent): nativeint option =
    if Ctx.isWaitStartEvent down && not (Ctx.isPressedKeyboardScrollMode())
       && Windows.isExcludedWindowAt down.Info.pt then
        debug "pass (excluded program)" down
        Ctx.LastFlags.SetPassed(down)
        callNextHook()
    else
        None

// As passExcludedWindowDouble for the single and drag triggers, where scroll mode would start: their up
// passes as the up of a down that did not start it (passNotStartedTrigger)
let private passExcludedWindow (down: MouseEvent): nativeint option =
    if Windows.isExcludedWindowAt down.Info.pt then
        debug "pass (excluded program)" down
        callNextHook()
    else
        None

// The drag trigger pressed with one of the modifier keys chosen (ignoreDragWithShift...): as on an
// excluded window, its down passes, and its up as the up of a down that did not start scroll mode
// (passNotStartedTrigger), so that the press works as it does without W10Wheel (e.g. Alt + right
// drag of a window tool). Only the keys down at the down: a key pressed or released after it does
// not change the press. A state that cannot be read is a key up (the trigger as before).
let private passModifierKeys (down: MouseEvent): nativeint option =
    let pressed =
        (Ctx.isIgnoreDragWithShift() && Windows.checkShiftState())
        || (Ctx.isIgnoreDragWithCtrl() && Windows.checkCtrlState())
        || (Ctx.isIgnoreDragWithAlt() && Windows.checkAltState())
        || (Ctx.isIgnoreDragWithWin() && Windows.checkWinState())
    if pressed then
        debug "pass (modifier key)" down
        callNextHook()
    else
        None

let private checkExitScrollUp (me: MouseEvent): nativeint option =
    if Ctx.isPressedMouseScrollMode() then
        if Ctx.checkExitScroll me.Info.time then
            debug "exit scroll mode (Pressed)" me
            Ctx.exitScrollMode()
        else
            debug "continue scroll mode (Released)" me
            Ctx.setReleasedScrollMode()

        suppress()
    else
        None

let private checkExitScrollUpDouble (up: MouseEvent): nativeint option =
    if Ctx.isPressedMouseScrollMode() then
        if not secondTriggerUp then
            debug "ignore first up" up
        elif Ctx.checkExitScroll up.Info.time then
            debug "exit scroll mode (Pressed)" up
            Ctx.exitScrollMode()
        else
            debug "continue scroll mode (Released)" up
            Ctx.setReleasedScrollMode()

        // Its down was suppressed (EventWaiter.fromDown): handled
        Ctx.LastFlags.GetAndReset_SuppressedDown up |> ignore
        secondTriggerUp <- not secondTriggerUp
        suppress()
    else
        None

let private offerEventWaiter (me: MouseEvent): nativeint option =
    // The up of the other button than the waiting down, whose own down did not reach the
    // application (e.g. suppressed by a wait canceled when Pause was turned on): an up without
    // a down, dropped (Windows.dropLoneUpOf, as the hook would drop it passed). Suppressed here,
    // before the next case, which would end the wait: the wait goes on.
    if me.IsUp && EventWaiter.isWaitingOtherThan me && Windows.dropLoneUpOf me then
        debug "suppress (up without its down, other button)" me
        suppress()
    // The up of the other button than the waiting down, whose down passed with no record of it
    // (the other button of the Left or Right trigger, not the trigger's; or pressed while paused):
    // the wait ends, the waiting down resent at once, and the up passes as it is (as
    // checkPassedDown, endNotTrigger). Not resent after that down: pressed again at once (passed,
    // not the trigger's), the button would have its down before that up (down, down, up).
    elif me.IsUp && EventWaiter.isWaitingOtherThan me then
        if EventWaiter.endByResend me then
            debug "the wait ended (its down resent)" me
        None
    // A down of the button whose down is waiting (the up was missed, or of another mouse): not
    // the second down of the trigger (the same button would start scroll mode). A new press, as
    // for checkSameLastEvent: the wait is canceled (its down is not resent: the hook would drop
    // it, its press is not the current one, see Windows.dropResent), this down is handled after.
    elif me.IsDown && EventWaiter.isWaitingFor me then
        debug "cancel the wait (down of the waiting button)" me
        EventWaiter.cancel () |> ignore
        None
    elif EventWaiter.offer me then
        debug "success to offer" me
        // The second down starts the double trigger's scroll mode: no up of the pair counted yet
        // (the count of an earlier one may remain, e.g. when the keyboard trigger took over its
        // scroll)
        if me.IsDown then secondTriggerUp <- false
        suppress()
    else
        None

let private checkSuppressedDown (up: MouseEvent): nativeint option =
    if Ctx.LastFlags.GetAndReset_SuppressedDown up then
        debug "suppress (checkSuppressedDown)" up
        suppress()
    else
        None

// The physical up of a down resent alone: it passes if that down has passed the hook as the button
// itself (Windows.takeResentDownPassed). If not (still queued, or sent as another button), the up of
// the button sent is resent after it, and this one suppressed. The last event is this up, as
// checkSameLastEvent would set it.
let private endResentDown (up: MouseEvent): nativeint option =
    lastEvent <- up
    if Windows.takeResentDownPassed up then
        debug "pass (the resent down has passed)" up
        callNextHook()
    else
        debug "resendUp and suppress (endResentDown)" up
        Windows.resendUp up
        suppress()

// Also before skipFirstUp (doubleUp): the flag is of this press (reset at its down), e.g. the last
// event was reset by a trigger change after the down was resent
let private checkResentDown (up: MouseEvent): nativeint option =
    if Ctx.LastFlags.GetAndReset_ResentDown up then endResentDown up else None

// The other button of the pair waiting (a down passed, e.g. over an excluded window, then the other
// pressed out of it): its wait ends, the waiting down resent at once, as the Rust version does (it
// would wait for the timeout, and the button pressed again within it make the pair). The up passes
// as it is, not resent after that down (pressed again, passed over the excluded window, the button
// would have its down before that up).
let private checkPassedDown (up: MouseEvent): nativeint option =
    if Ctx.LastFlags.GetAndReset_PassedDown up then
        if EventWaiter.isWaitingOtherThan up && EventWaiter.endByResend up then
            debug "the wait ended (its down resent)" up
        debug "pass (checkPassedDown)" up
        callNextHook()
    else
        None

let private checkTriggerWaitStart (me: MouseEvent): nativeint option =
    if Ctx.isWaitStartEvent me then
        debug "start wait trigger" me
        EventWaiter.start me
        suppress()
    else
        None

let private checkKeySendMiddle (me: MouseEvent): nativeint option =
    if Ctx.isSendMiddleClick() && (Windows.checkShiftState() || Windows.checkCtrlState() || Windows.checkAltState()) then
        debug "send middle click" me
        Windows.sendMiddleClick me.Info
        Ctx.LastFlags.SetSuppressed me
        suppress()
    else
        None

// Scroll mode could not start (RawInput could not be registered, see Ctx.Scroll.Start, or W10Wheel
// is exiting): the down of the trigger passes, as if its button were not a trigger, and so does its
// up (not the started trigger: passNotStartedTrigger). Suppressed, the click would be lost (no
// scroll, and no click resent at the up). As the Java version (9e2de36).
let private passNotStartedScroll (me: MouseEvent): nativeint option =
    if not (Ctx.isScrollMode()) then
        debug "pass (scroll mode not started)" me
        callNextHook()
    else
        None

let private checkTriggerScrollStart (me: MouseEvent): nativeint option =
    if Ctx.isTriggerEvent me then
        debug "start scroll mode" me
        Ctx.startScrollMode me.Info
        passNotStartedScroll me |> Option.orElseWith (fun () ->
            triggerStarted <- me
            suppress())
    else
        None

// The press of the drag trigger is a drag (its click is not resent at the up) if the cursor
// would have moved from the start point (scroll mode suppresses the moves), or if it has
// scrolled (Ctx.isScrolled: the scroll uses RawInput, a slight move with enhanced pointer
// precision can scroll without moving the cursor, and so can a move toward the edge of the
// screen from it). Not for a move of other software (injected), nor for one that neither moved
// the cursor nor scrolled: the click is resent then, the scroll and the click never both.
// With dragThreshold (more than 0), the moves of the cursor are added up by axis (the distances of
// each from the start point: the cursor stays there), and it is a drag once one of them is more
// than it (e.g. the slight drift of a pointing stick is not). Until then the scroll is held
// (Ctx.isScrollHeld: nothing scrolled, the moves within it are dropped), so it has not scrolled.
// A move toward an edge the cursor is at is not seen by the hook (its point stops there): not
// added up, it is a click (a press at an edge is meant to click, e.g. the taskbar).
let private isDragged () =
    dragged || Ctx.isScrolled()

// The distances of a move from the start point, by axis: 0 for a move of other software
let private dragDistance (info: HookInfo): struct (int * int) =
    if Windows.isInjectedEvent (Move(info)) then
        struct (0, 0)
    else
        let sx, sy = Ctx.getScrollStartPoint()
        struct (abs (info.pt.x - sx), abs (info.pt.y - sy))

// The distances of the moves of the drag trigger added up: a drag once one is more than dragThreshold.
// Only for the drag trigger's own scroll, also once released (draggedLock: a drag that only scrolled,
// e.g. toward the edge the cursor is at). Not for the keyboard trigger's (the drag trigger's scroll
// ended otherwise before it).
let private addDragMove (struct (x, y)) =
    if dragPending && not (Ctx.isKeyboardScrollMode()) && (x <> 0 || y <> 0) then
        dragMoveX <- dragMoveX + x
        dragMoveY <- dragMoveY + y
        let threshold = Ctx.getDragThreshold()
        if dragMoveX > threshold || dragMoveY > threshold then
            Ctx.releaseScrollHeld()
            if Ctx.isCursorChange() && not (Windows.isVhAdjusting()) then
                WinCursor.changeVOnce()

            dragPending <- false
            dragged <- true

let private startScrollDrag (me: MouseEvent): nativeint option =
    debug "start scroll mode (Drag)" me
    Ctx.startScrollMode me.Info
    passNotStartedScroll me |> Option.orElseWith (fun () ->
        triggerStarted <- me

        resetDrag ()
        dragPending <- true
        dragged <- false

        suppress())

let private passNotStartedTrigger (up: MouseEvent): nativeint option =
    if triggerStarted.SameButton up then
        triggerStarted <- NonEvent
        None
    else
        debug "pass (the down passed)" up
        callNextHook()

// The drag is not the pressed scroll mode any more: the keyboard trigger has started scroll mode
// since (maybe ended already). Its up neither continues nor ends it (nor resends a click),
// and its down started the drag (suppressed), so the up is suppressed.
let private suppressNotDragScroll (up: MouseEvent): nativeint option =
    if not (Ctx.isPressedMouseScrollMode()) then
        debug "suppress (not drag scroll mode)" up
        suppress()
    else
        None

let private continueScrollDrag (me: MouseEvent): nativeint option =
    if Ctx.isDraggedLock() && isDragged() then
        debug "continueScrollDrag (Released)" me
        Ctx.setReleasedScrollMode()
        suppress()
    else
        None

let private exitAndResendDrag (me: MouseEvent): nativeint option =
    debug "exit scroll mode (Drag)" me
    let dragged = isDragged()
    Ctx.exitScrollMode()
    resetDrag ()

    if not dragged then
        debug "resend click" me
        Windows.resendClick (Windows.pressOf me) (clickOf me)

    suppress()

let private passNotTrigger (me: MouseEvent): nativeint option =
    if not (Ctx.isTriggerEvent me) then
        debug "pass not trigger" me
        callNextHook()
    else
        None

let private passNotDragTrigger (me: MouseEvent): nativeint option =
    if not (Ctx.isDragTriggerEvent me) then
       debug "pass not trigger" me
       callNextHook()
    else
        None 

let private endCallNextHook (me:MouseEvent) (msg:string): nativeint option =
    Debug.WriteLine(msg)
    callNextHook()

let private endNotTrigger (me: MouseEvent): nativeint option =
    endCallNextHook me ("endNotTrigger: " + me.Name)

let private endPass (me: MouseEvent): nativeint option =
    endCallNextHook me ("endPass: " + me.Name)

let private endIllegalState (me: MouseEvent): nativeint option =
    debug "illegal state" me
    suppress()

type Checkers = (MouseEvent -> nativeint option) list

let rec private getResult (cs:Checkers) (me:MouseEvent): nativeint =
    match cs with
    | f :: fs ->
        match f me with
        | Some(res) -> res
        | None -> getResult fs me
    | _ -> raise (ArgumentException())

let private doubleDown (me: MouseEvent): nativeint =
    //Debug.WriteLine("doubleDown")
    let checkers = [
        skipInjectedEvent
        checkSameLastEvent
        // A wait in progress gets the down first, whatever the scroll mode: started during the
        // keyboard trigger's scroll mode, the second down ends it (see EventWaiter.fromDown),
        // also if it is locked now (the keyboard trigger released quickly in between); it would
        // not be offered after checkExitScrollDown, and the wait would resend its down
        offerEventWaiter
        checkExitScrollDown
        passPressedScrollMode
        // Only to start a wait: scroll mode is left, and a wait in progress gets the down,
        // also on the excluded window (or the wait would resend its down after this one)
        passExcludedWindowDouble
        checkTriggerWaitStart
        endNotTrigger
    ]

    getResult checkers me

let private doubleUp (me: MouseEvent): nativeint =
    //Debug.WriteLine("doubleUp")
    let checkers = [
        skipInjectedEvent
        checkEscape
        // The down was resent: if it is not sent yet, its up must be resent after it, even without
        // a last event (skipFirstUp would pass this up, and the hook drop the down)
        checkResentDown
        skipFirstUp
        checkSameLastEvent
        checkPassedDown
        checkExitScrollUpDouble
        offerEventWaiter
        checkSuppressedDown
        endNotTrigger
    ]

    getResult checkers me

let private singleDown (me: MouseEvent): nativeint =
    //Debug.WriteLine("singleDown")
    let checkers = [
        skipInjectedEvent
        checkSameLastEvent
        checkExitScrollDown
        passNotTrigger
        checkExitOtherScroll
        // Also before the middle click it would send (Send MiddleClick): the button as it is
        passExcludedWindow
        checkKeySendMiddle
        checkTriggerScrollStart
        endIllegalState
    ]

    getResult checkers me

let private singleUp (me: MouseEvent): nativeint =
    //Debug.WriteLine("singleUp")
    let checkers = [
        skipInjectedEvent
        checkEscape
        skipFirstUp
        checkSameLastEvent
        checkSuppressedDown
        passNotTrigger
        passNotStartedTrigger
        checkExitScrollUp
        endIllegalState
    ]

    getResult checkers me

let private dragDown (me: MouseEvent): nativeint =
    //Debug.WriteLine("dragDown")
    let checkers = [
        skipInjectedEvent
        checkSameLastEvent
        checkExitScrollDown
        passNotDragTrigger
        checkExitOtherScroll
        // Before passExcludedWindow, which it passes as: no window looked up with a modifier key
        passModifierKeys
        passExcludedWindow
        startScrollDrag
    ]

    getResult checkers me

let private dragUp (me: MouseEvent): nativeint =
    //Debug.WriteLine("dragUp")
    let checkers = [
        skipInjectedEvent
        checkEscape
        skipFirstUp
        checkSameLastEvent
        checkSuppressedDown
        passNotDragTrigger
        passNotStartedTrigger
        suppressNotDragScroll
        continueScrollDrag
        exitAndResendDrag
    ]

    getResult checkers me

// While the double trigger waits (a down of the pair), another button (not of the pair) ends the
// wait, as the Rust version does: the waiting down is resent at once (EventWaiter), not after the
// timeout nor after the other button's whole click, and its up comes at its physical up
// (checkResentDown). The other button's down and up pass as they are (as the hook returns: the
// application gets them just before the resent down). Not resent after the waiting down: the button
// pressed again before the sender has sent its up would have its down before that up (X1 down,
// down, up). Not an up whose down reached no application (Windows.isLoneUp): dropped (Dispatcher),
// and the wait goes on, as for the other button of the pair (offerEventWaiter). Then the event is
// handled as when no wait is in progress: a down before the end of a released scroll (it ends the
// wait too, as in the Rust version, and the scroll, suppressed).
let private endWaitByOtherButton (me: MouseEvent): nativeint option =
    let isOther = not (Ctx.isPairButton me)
    if isOther && EventWaiter.isWaitingOtherThan me && not (me.IsUp && Windows.isLoneUp me)
       && EventWaiter.endByResend me then
        debug "the wait ended (its down resent)" me
    None

// As the other handlers, the injected events (of other software, or resent by W10Wheel) pass
// first: they neither end the locked scroll mode nor initialize the state (Escape)
let private noneDown (me: MouseEvent): nativeint =
    //Debug.WriteLine("noneDown")
    let checkers = [
        skipInjectedEvent
        endWaitByOtherButton
        checkExitScrollDown
        endPass
    ]

    getResult checkers me

let private noneUp (me: MouseEvent): nativeint =
    //Debug.WriteLine("noneUp")
    let checkers = [
        skipInjectedEvent
        checkEscape
        checkSuppressedDown
        endWaitByOtherButton
        endPass
    ]

    getResult checkers me

// The handlers (down, up) of the trigger, by button (Mouse.buttonOf): the double trigger's for the
// buttons of its pair, the single trigger's for the middle and X buttons (a single trigger's
// handlers pass the buttons that are not it), the drag trigger's for all
let private handlersOfTrigger () =
    let handlersOf (button: int) =
        match Ctx.getPair() with
        | Some(a, b) -> if button = a || button = b then (doubleDown, doubleUp) else (noneDown, noneUp)
        | None when Ctx.isSingleTrigger() -> if button >= 2 then (singleDown, singleUp) else (noneDown, noneUp)
        | None when Ctx.isDragTrigger() -> (dragDown, dragUp)
        | None -> (noneDown, noneUp)
    Debug.WriteLine("set the handlers of the trigger")
    Array.init Remap.BUTTON_COUNT handlersOf

// Those of the default trigger at first: also used if the properties cannot be read at startup
// (nothing is applied then, see Ctx.loadProperties), then set by changeTrigger (the whole table
// at once)
let private handlers = ref (handlersOfTrigger ())

// Before the handlers of the trigger (see canceledDowns)
let private procDown (d: MouseEvent): nativeint =
    let i = buttonOf d
    earlierDownSuppressed <- false
    if not (Windows.isInjectedEvent d) then
        canceledDowns.[i] <- false
        resentDowns.[i] <- false

        // Before the reset (see checkSameLastEvent)
        earlierDownSuppressed <- Ctx.LastFlags.IsSuppressedDown d

        // A new press: the flags of the earlier one (resent, suppressed, passed) are reset
        // whatever the trigger, for all the buttons (e.g. the up of a suppressed middle down
        // that was missed would make the up of the next middle click suppressed)
        Ctx.LastFlags.ResetFor d

        // A button pressed stops the inertial scroll, and acts as always
        Inertia.stop d.Info.time

    let down, _ = Volatile.Read(&handlers.contents).[i]
    down d

let private procUpBody (u: MouseEvent): nativeint =
    let i = buttonOf u
    let physical = not (Windows.isInjectedEvent u)
    if physical && canceledDowns.[i] then
        canceledDowns.[i] <- false

        // As the handlers do for an up: Esc initializes the state (and passes the up), and the
        // up is the last event (or the next down of the button would be taken as the same)
        match checkEscape u with
        | Some(res) -> res
        | None ->
            debug "suppress (the down was canceled by changing the trigger)" u
            lastEvent <- u
            suppress().Value
    elif physical && resentDowns.[i] then
        resentDowns.[i] <- false

        // As checkResentDown does (after Esc, as doubleUp)
        (checkEscape u |> Option.orElseWith (fun () -> endResentDown u)).Value
    else
        let _, up = Volatile.Read(&handlers.contents).[i]
        up u

let private procUp (u: MouseEvent): nativeint =
    let res = procUpBody u

    // The press is over: its flags (resent, suppressed, passed) are not needed any more, reset
    // them whatever handled the up (e.g. after changing the trigger, the handlers of the new one
    // do not use them, and they would be taken for those of a later up whose down was not seen)
    if not (Windows.isInjectedEvent u) then
        Ctx.LastFlags.ResetFor u

    res

let leftDown (info: HookInfo) =
    //Debug.WriteLine("LeftDown")
    let ld = LeftDown(info)
    procDown ld

let leftUp (info: HookInfo) =
    //Debug.WriteLine("LeftUp")
    let lu = LeftUp(info)
    procUp lu
    
let rightDown(info: HookInfo) =
    //Debug.WriteLine("RightDown")
    let rd = RightDown(info)
    procDown rd

let rightUp (info: HookInfo) =
    //Debug.WriteLine("RightUp")
    let ru = RightUp(info)
    procUp ru

let middleDown (info: HookInfo) =
    let md = MiddleDown(info)
    procDown md

let middleUp (info: HookInfo) =
    let mu = MiddleUp(info)
    procUp mu

let xDown (info: HookInfo) =
    let xd = if Mouse.isXButton1(info.mouseData) then X1Down(info) else X2Down(info)
    procDown xd

let xUp (info: HookInfo) =
    let xu = if Mouse.isXButton1(info.mouseData) then X1Up(info) else X2Up(info)
    procUp xu

let move (info: HookInfo) =
    //Debug.WriteLine "Move: test"
    if Ctx.isScrollMode() then
        if dragPending then addDragMove (dragDistance info)
        //Windows.sendWheel info.pt
        suppress().Value
    // The moves of other software (injected) and those at the point of the waiting down (the
    // cursor has not moved) do not end the double trigger's wait (its down would be resent as for a
    // drag): they pass
    elif Windows.isInjectedEvent (Move(info)) || EventWaiter.isWaitingAt (Move(info)) then
        callNextHook().Value
    elif EventWaiter.offer (Move(info)) then
        Debug.WriteLine("success to offer: Move")
        suppress().Value
    else
        callNextHook().Value

// While the devices are told apart (Devices.isFiltering), the moves of scroll mode and of the double
// trigger's wait are held back in the hook (holdMove), suppressed: whose they are is known only at the
// WM_INPUT of the next move, which comes after the hook. Decided then, all at once (judgeHeldMoves):
// those of a device used for scrolling do what move does, the others nothing. Not one by one: several
// moves can come as one WM_INPUT. Kept: whether there are some, their distances from the start point
// (addDragMove), and the scroll mode or the wait they were in: they are dropped once it has ended.
let mutable private isMoveHeld = false
let mutable private heldX = 0
let mutable private heldY = 0
let mutable private heldIn = struct (0, 0)

let discardHeldMoves () =
    isMoveHeld <- false
    heldX <- 0
    heldY <- 0

let private currentScrollAndWait () = struct (Ctx.getScrollId(), EventWaiter.waitId())

let holdMove (info: HookInfo) =
    let now = currentScrollAndWait ()
    if heldIn <> now then
        discardHeldMoves ()
        heldIn <- now
    isMoveHeld <- true
    if Ctx.isScrollMode() then
        let struct (x, y) = dragDistance info
        heldX <- heldX + x
        heldY <- heldY + y

// scrolls: they are of a device used for scrolling
let judgeHeldMoves (scrolls: bool) =
    if isMoveHeld then
        let distance = struct (heldX, heldY)
        discardHeldMoves ()
        if scrolls && heldIn = currentScrollAndWait () then
            if Ctx.isScrollMode() then addDragMove distance else EventWaiter.endNow ()

// The device that pressed a button has been removed: its up does not come. What the button did is
// forgotten (its scroll mode has been left, see DeviceFilter). Not the last event: a button of another
// device can still be pressed, whose up would be taken for the first one (skipFirstUp), its scroll mode
// going on. Left a down, it changes nothing for the next down of the button (checkSameLastEvent).
let forgetButton (button: int) =
    let isOf (me: MouseEvent) = not me.IsNone && buttonOf me = button
    if isOf triggerStarted then triggerStarted <- NonEvent
    canceledDowns.[button] <- false
    resentDowns.[button] <- false
    Ctx.LastFlags.ResetButton button
    if not (Ctx.isScrollMode()) then
        resetDrag ()
        dragged <- false
        secondTriggerUp <- false

let private changeTrigger (changed: bool): unit =
    InputThread.assertInputThread "EventHandler.changeTrigger"
    Debug.WriteLine("changeTrigger: EventHandler")

    Volatile.Write(handlers, handlersOfTrigger ())

    // The handlers of the old trigger are not used any more, so its scroll mode would not end
    // (e.g. the up of the drag trigger is not handled as such). End it (not the keyboard
    // trigger's), and suppress the up of its down before the new handlers (see canceledDowns).
    if changed then
        // A pending double trigger's wait would still resend its down: cancel it, the down was
        // suppressed and so is its up
        match EventWaiter.cancel () with
        | Some(down) when down.IsDown -> canceledDowns.[buttonOf down] <- true
        | _ -> ()

        if Ctx.isScrollMode() && not (Ctx.isKeyboardScrollMode()) then
            Debug.WriteLine("changeTrigger: exit scroll mode")
            Ctx.exitScrollMode()

        if triggerStarted.IsDown then
            canceledDowns.[buttonOf triggerStarted] <- true

        // The downs suppressed by the old trigger (e.g. the double trigger's pair) too: the new
        // handlers could take their up first (e.g. a new double trigger's wait)
        Ctx.LastFlags.TakeSuppressedDowns() |> Array.iteri (fun i b ->
            if b then canceledDowns.[i] <- true)

        // The downs resent alone (the wait timed out or was ended by a move): their up is handled
        // as theirs before the new handlers, which do not know it (see resentDowns)
        Ctx.LastFlags.TakeResentDowns() |> Array.iteri (fun i b ->
            if b then resentDowns.[i] <- true)

        triggerStarted <- NonEvent
        resetDrag ()
        dragged <- false
        secondTriggerUp <- false

        // Some handlers do not record the last event (none trigger): the event recorded by the
        // old ones could stay a down after its up, so that the next down was taken as the same
        lastEvent <- NonEvent

let setChangeTrigger () =
    Ctx.setChangeTrigger changeTrigger




