module Inertia

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// Inertial scroll (an option): in scroll mode, not in Real Wheel Mode, the scroll goes on after a
// flick of the ball, slower and slower. It only fills the time after the ball has stopped: the
// wheel events of the moves are sent as without it. It ends with the scroll mode (reset), at a
// button (stop) or at a move of the ball back.
//
// What the ball does is told by all its moves (moved), before the thresholds and the accel table
// decide what they scroll: a move too small to scroll is the ball moving too. The speed it goes on
// at is that of what was sent (record).
//
// The speeds and the stops of the ball are told by the times the moves were made, not when they are
// handled, which may be later and together (madeAt).
//
// All on the input thread (InputThread): the moves (record), the timer (Host.startGlideTimer) and
// the stops, but the settings, written by it too (Ctx).

open System
open System.Collections.Generic
open System.Diagnostics
open System.Threading

// The time in which the speed falls to 1/e (seconds): the scroll that goes on is the speed times it.
// Of the strength (1 to 10): 0.15 for 5, twice as long each 3 more, so each step is the same
// proportion (about 1.26 times).
let private decayTime (strength: int): float =
    0.15 * 2.0 ** (float (strength - 5) / 3.0)

type Axis =
    | Vertical
    | Horizontal

// The speed of the ball (counts of RawInput a second) of a flick: a slower scroll ends with the
// ball, as without inertia
let private FLICK_SPEED = 1000.0
// The time over which a speed is measured (ms), and the moves in it for a flick: not one move alone
let private WINDOW_MS = 60.0
let private FLICK_MOVES = 3
// No move for this long (ms): the ball has stopped
let private GAP_MS = 40.0
// The ball stops within this (ms) after a flick: after a longer slow move it was slowed down to
// stop where wanted
let private FAST_AGE_MS = 100.0
// The speed of the flick is the highest of this long (ms) before the ball stopped
let private PEAK_MS = 200.0
// The wheel delta a second at which it ends
let private MIN_SPEED = 60.0
// The tick count and the message times go up by this at most at a time (ms)
let private TICK_STEP_MS = 16.0
// How long the place of the steps is kept (ms): their clock and that of the speeds go slowly apart
let private STEP_AGE_MS = 10000.0
// Moves handled within this (ms) of each other came together: they had waited
let private TOGETHER_MS = 2.0
// A tick longer after the last one (ms, e.g. the thread was busy) ends it: no jump
let private MAX_TICK_MS = 100.0

// Written by the input thread, read by the UI thread too (InputThread)
let private enabled = ref false
let private strength = ref 5

let isEnabled () = Volatile.Read(&enabled.contents)
let setEnabled (b: bool) = Volatile.Write(&enabled.contents, b)
let getStrength () = Volatile.Read(&strength.contents)
let setStrength (s: int) = Volatile.Write(&strength.contents, s)

// Sends a wheel delta (as the wheel events of scroll mode): set by Windows
let mutable private send: Axis -> int -> unit = (fun _ _ -> ())
let setSend f = send <- f

// The recent moves of an axis, all of one direction, and what they tell
type private Track() =
    // (time, counts) of the moves of the last WINDOW_MS
    let moves = Queue<struct (float * int)>()
    // (time, wheel delta) of what was sent in the last WINDOW_MS
    let sent = Queue<struct (float * int)>()
    // (time, wheel delta a second) of the last PEAK_MS
    let speeds = Queue<struct (float * float)>()
    let mutable counts = 0
    let mutable deltas = 0
    let mutable direction = 0
    let mutable fast = false
    let mutable fastAt = Double.NegativeInfinity

    member _.Clear () =
        moves.Clear()
        sent.Clear()
        speeds.Clear()
        counts <- 0
        deltas <- 0
        direction <- 0
        fast <- false
        fastAt <- Double.NegativeInfinity

    // The sign of the counts of the moves (0: no move yet)
    member _.Direction = direction
    // Whether the move at last was as fast as a flick
    member _.Fast = fast

    // A move of the ball (count of RawInput)
    member self.Move (now: float, count: int) =
        if direction <> sign count then
            self.Clear()
            direction <- sign count

        moves.Enqueue(struct (now, abs count))
        counts <- counts + abs count
        while (let struct (t, _) = moves.Peek() in now - t > WINDOW_MS) do
            let struct (_, c) = moves.Dequeue()
            counts <- counts - c

        let speed = float counts * 1000.0 / WINDOW_MS
        fast <- speed >= FLICK_SPEED && moves.Count >= FLICK_MOVES
        if fast then fastAt <- now

    // The wheel delta sent for the move
    member _.Sent (now: float, delta: int) =
        sent.Enqueue(struct (now, delta))
        deltas <- deltas + delta
        while (let struct (t, _) = sent.Peek() in now - t > WINDOW_MS) do
            let struct (_, d) = sent.Dequeue()
            deltas <- deltas - d

        speeds.Enqueue(struct (now, float deltas * 1000.0 / WINDOW_MS))
        while (let struct (t, _) = speeds.Peek() in now - t > PEAK_MS) do
            speeds.Dequeue() |> ignore

    // Whether the ball was flicked, if it has stopped after the move at last
    member _.Flicked (last: float) = last - fastAt <= FAST_AGE_MS

    // The highest wheel delta a second of PEAK_MS before the move at last, each less what it would
    // have lost by now (0: nothing was sent then): of the same speeds the latest, not an older one.
    // Those before are still kept: they are dropped at the next one sent.
    member _.Peak (last: float, now: float) =
        let mutable best = 0.0
        for struct (t, v) in speeds do
            if last - t <= PEAK_MS then
                let left = v * exp (-(now - t) / 1000.0 / decayTime (getStrength ()))
                if abs left > abs best then best <- left
        best

type private Glide =
    { axis: Axis
      // The sign of the counts of the flick
      direction: int
      // Wheel delta a second
      mutable velocity: float
      // The delta not sent yet (less than 1)
      mutable rest: float
      mutable tickAt: float }

// Whether the scroll mode in progress has it (begin')
let mutable private active = false
let private vertical = Track()
let private horizontal = Track()
// The time the move at last was made (Host.milliseconds)
let mutable private movedAt = 0.0
// The start of a step of the tick count: the time (Host.milliseconds), and the count. The nearest to
// it of the times seen in this scroll mode (madeAt).
let mutable private stepAt = struct (0.0, 0u)
// The time the move at last was handled (Host.milliseconds)
let mutable private handledAt = 0.0
let mutable private glide: Glide option = None
let mutable private ticking = false
// The time of the button that stopped it in this scroll mode
let mutable private stoppedAt: uint32 option = None

let private trackOf = function
    | Vertical -> vertical
    | Horizontal -> horizontal

let private stopTimer () =
    if ticking then
        ticking <- false
        Host.stopGlideTimer ()

let private clearMoves () =
    vertical.Clear()
    horizontal.Clear()

let private clear () =
    glide <- None
    clearMoves ()
    stopTimer ()

// The axes flicked, but those nothing was sent of
let private flickedAxes () =
    [ Vertical; Horizontal ]
    |> List.filter (fun a -> (trackOf a).Flicked movedAt && (trackOf a).Peak(movedAt, movedAt) <> 0.0)

// The ball has stopped after a flick: the scroll goes on, at the speed it had then (less what it
// would have lost until it is taken for stopped, GAP_MS after the last move, whenever the timer
// sees it), of the axis flicked that was sent faster: not by the speed of the ball,
// one as fast may have been sent little of (below its threshold). The way since then is still to be
// sent, by the tick that sees the stop (tick) or the one after the move that does.
let private startGlide (now: float) =
    // Seen long after (the timer or the next move handled late): going on would come out of nowhere
    let late = now - movedAt > GAP_MS + MAX_TICK_MS
    match (if late then [] else flickedAxes ()) with
    | [] -> clear ()
    | flicked ->
        let speedOf a = (trackOf a).Peak(movedAt, movedAt + GAP_MS)
        let axis = flicked |> List.maxBy (speedOf >> abs)
        let v = speedOf axis
        let direction = (trackOf axis).Direction
        clearMoves ()
        Debug.WriteLine(sprintf "inertia: %A, %.0f a second" axis v)
        glide <- Some { axis = axis; direction = direction; velocity = v; rest = 0.0; tickAt = movedAt + GAP_MS }

let private tickGlide (g: Glide) (now: float) =
    let late = now - g.tickAt > MAX_TICK_MS
    let dt = (now - g.tickAt) / 1000.0
    g.tickAt <- now
    if not late then
        // The way gone as the speed falls (its integral): the same however the ticks come
        let tau = decayTime (getStrength ())
        let factor = exp (-dt / tau)
        g.rest <- g.rest + g.velocity * tau * (1.0 - factor)
        g.velocity <- g.velocity * factor
        let whole = int g.rest
        g.rest <- g.rest - float whole
        // No more than the 16 bits of a wheel message: a larger one could turn the other way
        let delta = max -32767 (min 32767 whole)
        if delta <> 0 then send g.axis delta
    // The moves since it started are kept, those of the next flick: the timer stops at a later
    // tick if there is none (startGlide)
    if late || abs g.velocity < MIN_SPEED then glide <- None

// The ball has stopped (no move for GAP_MS), seen by the timer or by the next move, whichever
// comes first: a flick goes on, and the moves before are not of the next one
let private stopped () =
    if glide.IsNone then startGlide (Host.milliseconds ()) else clearMoves ()

let private tick () =
    try
        let now = Host.milliseconds ()
        // The way since the stop sent at once: the pause of the scroll no longer than needed
        if glide.IsNone && now - movedAt >= GAP_MS then startGlide now
        glide |> Option.iter (fun g -> tickGlide g now)
    with e ->
        Debug.WriteLine("inertia: " + e.ToString())
        clear ()

let private startTimer () =
    if not ticking then
        ticking <- true
        Host.startGlideTimer tick

// Scroll mode starts (Windows.initScroll): with inertia if on (enabled, for all the programs or for
// the one scrolled, and not in Real Wheel Mode)
let begin' (on: bool) =
    clear ()
    movedAt <- 0.0
    stepAt <- struct (Host.milliseconds (), Host.tickCount ())
    handledAt <- 0.0
    stoppedAt <- None
    active <- on

// Scroll mode has ended (Ctx.Scroll)
let reset () =
    clear ()
    active <- false

// A button (at time): what goes on is stopped, and what has been flicked does not go on
let stop (time: uint32) =
    if active then
        clear ()
        stoppedAt <- Some time

// VH Adjuster has switched to an axis, one at a time: what goes on is stopped, and what has been
// flicked the other way does not go on. The moves of the axis are kept, the one that switched too.
let switchTo (axis: Axis) =
    glide <- None
    match axis with
    | Vertical -> horizontal.Clear()
    | Horizontal -> vertical.Clear()

let private moveOf (at: float) (axis: Axis) (count: int) =
    if count <> 0 then
        match glide with
        | Some g when g.axis = axis && sign count <> g.direction ->
            Debug.WriteLine("inertia: stopped by a move back")
            glide <- None
        | _ -> ()

        let track = trackOf axis
        track.Move(at, count)
        // Also if this move scrolls nothing (the timer: whether anything was sent, startGlide)
        if track.Fast then startTimer ()

// The time a move handled now was made (Host.milliseconds), by the time of its message. That is the
// tick count, which goes in steps of about 16 ms: a move of the step in progress is made now, so
// that the speeds are those of the fine clock; one of a step before in the middle of it. A step may
// end between a move and its handling on time: not late by more than a step, it is so taken only if it
// came together with the move before.
let private madeAt (time: uint32) =
    let now = Host.milliseconds ()
    let count = Host.tickCount ()
    let since (struct (at, start)) (count: uint32) = now - at - float (int (count - start))
    let struct (at, _) = stepAt
    if now - at > STEP_AGE_MS || since stepAt count < 0.0 then stepAt <- struct (now, count)
    let together = now - handledAt < TOGETHER_MS
    handledAt <- now
    // From the start of the step of the message (1 ms more than a step on time: the counts are whole)
    let late = since stepAt time
    if int (count - time) <= 0 || (late <= TICK_STEP_MS + 1.0 && not together) then now
    else min now (now - late + TICK_STEP_MS / 2.0)

// A move of the ball (counts of RawInput by the axis they scroll) made at time (of its message),
// before it scrolls
let moved (time: uint32) (x: int) (y: int) =
    // Not one made before the button that stopped it, handled after it (the hook comes first)
    if active && stoppedAt |> Option.forall (fun button -> int (time - button) > 0) then
        // Not before the move before it
        let at = max movedAt (madeAt time)
        if at - movedAt >= GAP_MS then stopped ()
        movedAt <- at
        moveOf movedAt Vertical y
        moveOf movedAt Horizontal x

// The wheel delta (not 0) of an axis sent for the move
let record (axis: Axis) (delta: int) =
    if active then
        (trackOf axis).Sent(movedAt, delta)

// The move has scrolled, or not. Flicked again while it goes on (the moves were cleared as it
// started): again from the new moves. A slower move leaves it going on (e.g. the ball coming to
// rest). Here and not at a tick: a move back before the tick would clear the flick.
let afterMove () =
    if glide.IsSome && not (flickedAxes ()).IsEmpty then glide <- None
