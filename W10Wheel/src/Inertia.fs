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
// All on the input thread (InputThread): the moves (record), the timer (Host.startGlideTimer) and
// the stops, but the settings, written by it too (Ctx).

open System
open System.Collections.Generic
open System.Diagnostics

type Strength =
    | Weak
    | Medium
    | Strong

    member self.Name =
        match self with
        | Weak -> DataID.Weak
        | Medium -> DataID.Medium
        | Strong -> DataID.Strong

let getStrengthOfName (name: string): Strength =
    match name with
    | DataID.Weak -> Weak
    | DataID.Medium -> Medium
    | DataID.Strong -> Strong
    | _ -> raise (ArgumentException("Unknown strength: " + name))

// The time in which the speed falls to 1/e (seconds): the scroll that goes on is the speed times it
let private decayTime (strength: Strength): float =
    match strength with
    | Weak -> 0.075
    | Medium -> 0.15
    | Strong -> 0.3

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
// A tick longer after the last one (e.g. the thread was busy) counts as this (ms): no jump
let private MAX_TICK_MS = 100.0

let mutable private enabled = false
let mutable private strength = Medium

let isEnabled () = enabled
let setEnabled (b: bool) = enabled <- b
let getStrength () = strength
let setStrength (s: Strength) = strength <- s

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

    // The highest wheel delta a second of PEAK_MS before the move at last, and its time (0:
    // nothing was sent then). Older ones are still kept: they are dropped at the next one sent.
    member _.Peak (last: float) =
        let mutable best = struct (0.0, 0.0)
        for struct (t, v) in speeds do
            let struct (_, bv) = best
            if last - t <= PEAK_MS && abs v > abs bv then best <- struct (t, v)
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
let mutable private movedAt = 0.0
let mutable private glide: Glide option = None
let mutable private ticking = false

let private trackOf = function
    | Vertical -> vertical
    | Horizontal -> horizontal

let private stopTimer () =
    if ticking then
        ticking <- false
        Host.stopGlideTimer ()

let private clear () =
    glide <- None
    vertical.Clear()
    horizontal.Clear()
    stopTimer ()

// The axes flicked, but those nothing was sent of
let private flickedAxes () =
    [ Vertical; Horizontal ]
    |> List.filter (fun a ->
        let struct (_, peak) = (trackOf a).Peak(movedAt)
        (trackOf a).Flicked movedAt && peak <> 0.0)

// The ball has stopped after a flick: the scroll goes on, at the speed it had then (less what it
// would have lost since), of the axis flicked that was sent faster: not by the speed of the ball,
// one as fast may have been sent little of (below its threshold)
let private startGlide (now: float) =
    match flickedAxes () with
    | [] -> clear ()
    | flicked ->
        let axis =
            flicked
            |> List.maxBy (fun a ->
                let struct (_, v) = (trackOf a).Peak(movedAt)
                abs v)
        let struct (t, v) = (trackOf axis).Peak(movedAt)
        let v = v * exp (-(now - t) / 1000.0 / decayTime strength)
        let direction = (trackOf axis).Direction
        vertical.Clear()
        horizontal.Clear()
        Debug.WriteLine(sprintf "inertia: %A, %.0f a second" axis v)
        glide <- Some { axis = axis; direction = direction; velocity = v; rest = 0.0; tickAt = now }

let private tickGlide (g: Glide) (now: float) =
    let dt = min MAX_TICK_MS (now - g.tickAt) / 1000.0
    g.tickAt <- now
    g.velocity <- g.velocity * exp (-dt / decayTime strength)
    g.rest <- g.rest + g.velocity * dt
    let delta = int g.rest
    g.rest <- g.rest - float delta
    if delta <> 0 then send g.axis delta
    if abs g.velocity < MIN_SPEED then clear ()

let private tick () =
    try
        let now = Host.milliseconds ()
        match glide with
        | Some g -> tickGlide g now
        | None -> if now - movedAt >= GAP_MS then startGlide now
    with e ->
        Debug.WriteLine("inertia: " + e.ToString())
        clear ()

let private startTimer () =
    if not ticking then
        ticking <- true
        Host.startGlideTimer tick

// Scroll mode starts (Windows.initScroll): with inertia if available (not in Real Wheel Mode)
let begin' (available: bool) =
    clear ()
    active <- available && enabled

// Scroll mode has ended (Ctx.Scroll)
let reset () =
    clear ()
    active <- false

// A button: what goes on is stopped, and what has been flicked does not go on
let stop () =
    if active then clear ()

// VH Adjuster has switched to an axis, one at a time: what goes on is stopped, and what has been
// flicked the other way does not go on. The moves of the axis are kept, the one that switched too.
let switchTo (axis: Axis) =
    glide <- None
    match axis with
    | Vertical -> horizontal.Clear()
    | Horizontal -> vertical.Clear()

let private moveOf (now: float) (axis: Axis) (count: int) =
    if count <> 0 then
        match glide with
        | Some g when g.axis = axis && sign count <> g.direction ->
            Debug.WriteLine("inertia: stopped by a move back")
            glide <- None
        | _ -> ()

        let track = trackOf axis
        track.Move(now, count)
        // Also if this move scrolls nothing (the timer: whether anything was sent, startGlide)
        if track.Fast then startTimer ()

// A move of the ball (counts of RawInput by the axis they scroll), before it scrolls
let moved (x: int) (y: int) =
    if active then
        let now = Host.milliseconds ()
        moveOf now Vertical y
        moveOf now Horizontal x
        movedAt <- now

// The wheel delta (not 0) of an axis sent for the move
let record (axis: Axis) (delta: int) =
    if active then
        (trackOf axis).Sent(Host.milliseconds (), delta)

// The move has scrolled, or not. Flicked again while it goes on (the moves were cleared as it
// started): again from the new moves. A slower move leaves it going on (e.g. the ball coming to
// rest). Here and not at a tick: a move back before the tick would clear the flick.
let afterMove () =
    if glide.IsSome && not (flickedAxes ()).IsEmpty then glide <- None
