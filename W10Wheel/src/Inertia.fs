module Inertia

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// Inertial scroll (an option): in scroll mode, not in Real Wheel Mode, the scroll goes on after a
// flick of the ball, slower and slower. It only fills the time after the ball has stopped: the
// wheel events of the moves are sent as without it. It ends with the scroll mode (reset), at a
// button or wheel (stop), at a move of the ball back, or when a modifier key or Escape is pressed.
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
    // (time, counts, wheel delta) of the moves of the last WINDOW_MS
    let moves = Queue<struct (float * int * int)>()
    // (time, wheel delta a second) of the last PEAK_MS
    let speeds = Queue<struct (float * float)>()
    let mutable counts = 0
    let mutable deltas = 0
    let mutable direction = 0
    let mutable fastAt = Double.NegativeInfinity
    let mutable fastSpeed = 0.0

    member _.Clear () =
        moves.Clear()
        speeds.Clear()
        counts <- 0
        deltas <- 0
        direction <- 0
        fastAt <- Double.NegativeInfinity
        fastSpeed <- 0.0

    // A move of the ball (count of RawInput) sent as a wheel delta: whether it is as fast as a flick
    member self.Add (now: float, count: int, delta: int): bool =
        if direction <> sign delta then
            self.Clear()
            direction <- sign delta

        moves.Enqueue(struct (now, abs count, delta))
        counts <- counts + abs count
        deltas <- deltas + delta
        while (let struct (t, _, _) = moves.Peek() in now - t > WINDOW_MS) do
            let struct (_, c, d) = moves.Dequeue()
            counts <- counts - c
            deltas <- deltas - d

        speeds.Enqueue(struct (now, float deltas * 1000.0 / WINDOW_MS))
        while (let struct (t, _) = speeds.Peek() in now - t > PEAK_MS) do
            speeds.Dequeue() |> ignore

        let speed = float counts * 1000.0 / WINDOW_MS
        let fast = speed >= FLICK_SPEED && moves.Count >= FLICK_MOVES
        if fast then
            fastAt <- now
            fastSpeed <- speed
        fast

    // Whether the ball was flicked, if it has stopped after the move at last
    member _.Flicked (last: float) = last - fastAt <= FAST_AGE_MS
    member _.FlickSpeed = fastSpeed

    // The highest wheel delta a second of the last PEAK_MS, and its time
    member _.Peak () =
        let mutable best = struct (0.0, 0.0)
        for struct (t, v) in speeds do
            let struct (_, bv) = best
            if abs v > abs bv then best <- struct (t, v)
        best

type private Glide =
    { axis: Axis
      // Wheel delta a second
      mutable velocity: float
      // The delta not sent yet (less than 1)
      mutable rest: float
      mutable tickAt: float
      // The modifier keys and Escape down when it started (keyBits)
      keys: int }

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

let private KEYS =
    [| WinAPI.VKey.VK_SHIFT; WinAPI.VKey.VK_CONTROL; WinAPI.VKey.VK_MENU
       WinAPI.VKey.VK_LWIN; WinAPI.VKey.VK_RWIN; WinAPI.VKey.VK_ESCAPE |]

let private keyBits (): int =
    KEYS
    |> Array.mapi (fun i vk -> if Host.getAsyncKeyState vk &&& 0x8000s <> 0s then 1 <<< i else 0)
    |> Array.sum

let private stopTimer () =
    if ticking then
        ticking <- false
        Host.stopGlideTimer ()

let private clear () =
    glide <- None
    vertical.Clear()
    horizontal.Clear()
    stopTimer ()

// The ball has stopped after a flick: the scroll goes on, at the speed it had then (less what it
// would have lost since), of the axis flicked faster
let private startGlide (now: float) =
    let flicked =
        [ Vertical; Horizontal ]
        |> List.filter (fun a -> (trackOf a).Flicked movedAt)
    match flicked with
    | [] -> clear ()
    | _ ->
        let axis = flicked |> List.maxBy (fun a -> (trackOf a).FlickSpeed)
        let struct (t, v) = (trackOf axis).Peak()
        let v = v * exp (-(now - t) / 1000.0 / decayTime strength)
        vertical.Clear()
        horizontal.Clear()
        Debug.WriteLine(sprintf "inertia: %A, %.0f a second" axis v)
        glide <- Some { axis = axis; velocity = v; rest = 0.0; tickAt = now; keys = keyBits () }

let private tickGlide (g: Glide) (now: float) =
    let dt = min MAX_TICK_MS (now - g.tickAt) / 1000.0
    g.tickAt <- now
    if keyBits () &&& ~~~g.keys <> 0 then
        Debug.WriteLine("inertia: stopped by a key")
        clear ()
    else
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

// A button or a wheel: what goes on is stopped, and what has been flicked does not go on. Whether
// the scroll was going on by inertia.
let stop (): bool =
    let gliding = glide.IsSome
    if active then clear ()
    gliding

// A move of the ball (count) sent as a wheel delta (not 0) of an axis
let record (axis: Axis) (count: int) (delta: int) =
    if active then
        let now = Host.milliseconds ()
        let fast =
            match glide with
            | Some g when g.axis = axis && sign delta <> sign g.velocity ->
                Debug.WriteLine("inertia: stopped by a move back")
                glide <- None
                (trackOf axis).Add(now, count, delta) |> ignore
                false
            | _ ->
                let fast = (trackOf axis).Add(now, count, delta)
                // Flicked again: from the moves again. A slower move the same way (e.g. the ball
                // coming to rest) leaves it going on.
                if fast then glide <- None
                fast
        movedAt <- now
        if fast then startTimer ()
