module NotchSound

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The notch sound: a click played for each notch of the vertical wheel sent in Real Wheel Mode (an
// option, with its sound and its volume). Synthesized, no sound file: the same samples in each
// version of W10Wheel (the noise made by xorshift32, not by Random). Played as a WAV in memory by
// PlaySound (winmm) on a thread of its own: the hook thread only counts the notches (play), it never
// waits for the sound. PlaySound plays one sound at a time, a new one stops the one playing: the
// notches of a move are one sound, a click each, CLICK_INTERVAL_MS apart (no more than MAX_CLICKS).
// Sounds started faster than it can play them are queued by Windows instead, and go on after the
// scroll (for seconds): the player starts them SOUND_INTERVAL_MS apart at least.
// So a fast scroll plays fewer clicks than its notches (those over MAX_CLICKS, and those of a sound
// stopped by the next): not heard as wrong, the clicks need not match the notches exactly.

open System
open System.Diagnostics
open System.IO
open System.Runtime.InteropServices
open System.Threading

type Kind =
    | Ratchet  // two ticks: the detent left, then entered
    | Click    // one click
    | Plastic  // a click with the resonances of a plastic body

    member self.Name =
        match self with
        | Ratchet -> DataID.Ratchet
        | Click -> DataID.Click
        | Plastic -> DataID.Plastic

let getKindOfName (name: string) =
    match name with
    | DataID.Ratchet -> Ratchet
    | DataID.Click -> Click
    | DataID.Plastic -> Plastic
    | _ -> raise (ArgumentException("Unknown notch sound: " + name))

let SAMPLE_RATE = 48000
let MAX_CLICKS = 4
let CLICK_INTERVAL_MS = 15.0
// Measured: sounds started every 20 ms are not queued, every 8 ms they are
let SOUND_INTERVAL_MS = 30

let private samples (ms: float) = int (float SAMPLE_RATE * ms / 1000.0)

// White noise (-1 to 1) of xorshift32 from seed (not 0)
let private noise (seed: uint32) (n: int): float[] =
    let res = Array.zeroCreate n
    let mutable s = seed
    for i in 0 .. n - 1 do
        s <- s ^^^ (s <<< 13)
        s <- s ^^^ (s >>> 17)
        s <- s ^^^ (s <<< 5)
        res.[i] <- float s / float UInt32.MaxValue * 2.0 - 1.0
    res

// A band-pass filter (biquad, 0 dB at its center f0)
let private bandPass (f0: float) (q: float) (x: float[]): float[] =
    let w0 = 2.0 * Math.PI * f0 / float SAMPLE_RATE
    let alpha = sin w0 / (2.0 * q)
    let a0 = 1.0 + alpha
    let b0 = alpha / a0
    let b2 = -alpha / a0
    let a1 = -2.0 * cos w0 / a0
    let a2 = (1.0 - alpha) / a0
    let y = Array.zeroCreate x.Length
    let mutable x1 = 0.0
    let mutable x2 = 0.0
    let mutable y1 = 0.0
    let mutable y2 = 0.0
    for i in 0 .. x.Length - 1 do
        let v = b0 * x.[i] + b2 * x2 - a1 * y1 - a2 * y2
        x2 <- x1
        x1 <- x.[i]
        y2 <- y1
        y1 <- v
        y.[i] <- v
    y

// An attack of 0.15 ms, then an exponential decay of the time constant tau (ms)
let private decay (tau: float) (x: float[]): float[] =
    x |> Array.mapi (fun i v ->
        let t = float i * 1000.0 / float SAMPLE_RATE
        v * min 1.0 (t / 0.15) * exp (-t / tau))

let private scale (k: float) (x: float[]) = x |> Array.map ((*) k)

let private delay (n: int) (x: float[]) = Array.append (Array.zeroCreate n) x

let private add (a: float[]) (b: float[]): float[] =
    Array.init (max a.Length b.Length) (fun i ->
        (if i < a.Length then a.[i] else 0.0) + (if i < b.Length then b.[i] else 0.0))

// One click of the kind: its peak 1, its end faded out over 1 ms
let synthesize (kind: Kind): float[] =
    let raw =
        match kind with
        | Ratchet ->
            add (noise 4u (samples 4.0) |> bandPass 3200.0 2.0 |> decay 0.5)
                (noise 5u (samples 6.0) |> bandPass 3200.0 2.0 |> decay 0.7 |> scale 0.6 |> delay (samples 2.5))
        | Click ->
            noise 2u (samples 12.0) |> bandPass 2500.0 1.0 |> decay 1.5
        | Plastic ->
            let n = noise 6u (samples 15.0) |> decay 2.0
            add (bandPass 2200.0 8.0 n) (bandPass 5500.0 6.0 n |> scale 0.7)
    let peak = raw |> Array.map abs |> Array.max
    let fade = samples 1.0
    raw |> Array.mapi (fun i v ->
        let f = if i >= raw.Length - fade then float (raw.Length - i) / float fade else 1.0
        v / peak * f)

// n clicks, CLICK_INTERVAL_MS apart
let clicks (click: float[]) (n: int): float[] =
    let interval = samples CLICK_INTERVAL_MS
    let res = Array.zeroCreate ((n - 1) * interval + click.Length)
    for k in 0 .. n - 1 do
        click |> Array.iteri (fun i v -> res.[k * interval + i] <- res.[k * interval + i] + v)
    res

// The peak of a volume (1 to 100): its square, as the loudness heard follows it better than the
// volume itself (50: a quarter of the full scale)
let amplitudeOfVolume (volume: int) =
    let v = float (Math.Clamp(volume, 1, 100)) / 100.0
    v * v

// A WAV file image (PCM, 16 bits, mono) of x at the amplitude
let wavImage (x: float[]) (amplitude: float): byte[] =
    use ms = new MemoryStream()
    use w = new BinaryWriter(ms)
    let data = x.Length * 2
    w.Write("RIFF"B)
    w.Write(36 + data)
    w.Write("WAVE"B)
    w.Write("fmt "B)
    w.Write(16)
    w.Write(1s)
    w.Write(1s)
    w.Write(SAMPLE_RATE)
    w.Write(SAMPLE_RATE * 2)
    w.Write(2s)
    w.Write(16s)
    w.Write("data"B)
    w.Write(data)
    for v in x do
        w.Write(int16 (Math.Round(Math.Clamp(v * amplitude, -1.0, 1.0) * 32767.0)))
    w.Flush()
    ms.ToArray()

// The settings (of the properties, set by Ctx), read by the player when it plays
let private enabled = ref false
let private kind = ref Ratchet
let private volume = ref 50

let isEnabled () = Volatile.Read(&enabled.contents)
let setEnabled (b: bool) = Volatile.Write(&enabled.contents, b)
let getKind () = Volatile.Read(&kind.contents)
let setKind (k: Kind) = Volatile.Write(&kind.contents, k)
let getVolume () = Volatile.Read(&volume.contents)
let setVolume (v: int) = Volatile.Write(&volume.contents, v)

// The notches not played yet: added by play, taken by the player
let private pending = ref 0
let private wake = new AutoResetEvent(false)

// The sounds of 1 to MAX_CLICKS clicks of a kind at a volume, as WAV images in unmanaged memory
// (PlaySound reads them while it plays: never moved)
type private Sounds = { kind: Kind; volume: int; images: nativeint[] }

// Made as they are kept (Some: nothing to make when they are switched to). If anything cannot be
// made (e.g. out of memory), the memory of the images made is freed.
let private makeSounds (k: Kind) (v: int): Sounds option =
    let images: nativeint[] = Array.zeroCreate MAX_CLICKS
    try
        let click = synthesize k
        let amplitude = amplitudeOfVolume v
        for i in 0 .. MAX_CLICKS - 1 do
            let image = wavImage (clicks click (i + 1)) amplitude
            images.[i] <- Marshal.AllocHGlobal(image.Length)
            Marshal.Copy(image, 0, images.[i], image.Length)
        Some { kind = k; volume = v; images = images }
    with
        | _ ->
            images |> Array.iter (fun p -> if p <> IntPtr.Zero then Marshal.FreeHGlobal p)
            reraise ()

let private freeSounds (s: Sounds) =
    s.images |> Array.iter Marshal.FreeHGlobal

let private playerLoop () =
    let mutable current: Sounds option = None
    // The sounds before current: freed when the next are made (stopped before current was made,
    // their memory no longer read)
    let mutable previous: Sounds option = None
    while true do
        wake.WaitOne() |> ignore
        try
            let n = Interlocked.Exchange(&pending.contents, 0)
            if n > 0 then
                let k = getKind()
                let v = getVolume()
                let sounds =
                    match current with
                    | Some s when s.kind = k && s.volume = v -> s
                    | _ ->
                        // The sound playing stopped (its memory may be freed at the next change),
                        // before the new sounds are made: nothing can fail between their making
                        // and their switch (they would not be freed)
                        WinAPI.PlaySound(IntPtr.Zero, IntPtr.Zero, 0u) |> ignore
                        // Made ready to be kept: if they cannot be, nothing has changed (but the
                        // sound stopped)
                        let next = makeSounds k v
                        // Switched with nothing made (current and previous never the same sounds,
                        // freed twice), then the oldest freed
                        let oldest = previous
                        previous <- current
                        current <- next
                        oldest |> Option.iter freeSounds
                        next.Value
                let flags = WinAPI.SND_MEMORY ||| WinAPI.SND_ASYNC ||| WinAPI.SND_NODEFAULT
                WinAPI.PlaySound(sounds.images.[min n MAX_CLICKS - 1], IntPtr.Zero, flags) |> ignore
                // The notches meanwhile are played as one sound, next
                Thread.Sleep(SOUND_INTERVAL_MS)
        with
            // Not to end the thread (which would end W10Wheel): the next notches are played
            | e -> Debug.WriteLine("NotchSound: " + e.ToString())

// Started at the first sound. Of the normal priority, as the threads of the hooks and of the sender:
// never above them.
let private player =
    lazy (
        let t = Thread(playerLoop, IsBackground = true, Name = "NotchSound")
        t.Start()
        t)

// The clicks of n notches (on the hook thread: only counted, played on the player's thread). Those
// not played yet are played with them, as one sound.
let play (n: int) =
    if n > 0 then
        Interlocked.Add(&pending.contents, n) |> ignore
        player.Force() |> ignore
        wake.Set() |> ignore

// One click of the sound and the volume set, also when the notch sound is disabled (a change of them
// in the settings dialog). Not added to the clicks not played yet: changes faster than the player
// (e.g. the volume's button held) play one click, not several (those not played yet are played
// with the sound and the volume set when they are)
let preview () =
    Interlocked.CompareExchange(&pending.contents, 1, 0) |> ignore
    player.Force() |> ignore
    wake.Set() |> ignore
