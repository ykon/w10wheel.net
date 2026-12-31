module Devices

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// Which device (a mouse, a trackball...) an input is of. The mouse hook does not tell it, RawInput
// does, but cannot suppress the input: the two are put together. The WM_INPUT of a button is in the
// queue before its hook is called (as measured, not documented), with the same time: the hook takes
// the inputs in the queue until that of its button (deviceOfButton). If it has not come, the device is
// taken to be the last one used.
//
// Only while a device is not used for scrolling (DeviceSettings), or does not use the common mapping
// (Remap), or the devices are shown, is RawInput received always: else in scroll mode only, as without
// these settings, and nothing here is done.
//
// All on the input thread (InputThread). A device is known by its hDevice (0: other software, or some
// touchpads), its settings are found by its hardware ID when they are used.

open System
open System.Collections.Generic
open System.Diagnostics

// The registration of RawInput

let mutable private scrolling = false
let mutable private shown = false
let mutable private paused = false
let mutable private closed = false

// The device of each button is looked for: some devices have settings of their own, or are given them
// now (shown): also for a button pressed before they are
let isMatching (): bool =
    RawInput.isAlways () && not paused

// One of them is not used for scrolling: the moves are told apart too
let isFiltering (): bool =
    RawInput.isAlways () && not paused && DeviceSettings.hasExcluded ()

// The devices connected: their path (of their interface) and their hardware ID, None until it is known,
// or if it could not be read (not looked up any more)
type private Device = { path: string; mutable id: string option; mutable isLookedUp: bool }
let private devices = Dictionary<nativeint, Device>()
// The IDs found, by path: a device connected again is known at once
let private knownIds = Dictionary<string, string>()

// The last device used (a move, a button or the wheel), and the last moved: 0 if none
let mutable private lastUsed = IntPtr.Zero
let mutable private lastMoved = IntPtr.Zero

// The downs and the ups received, in their order, until their hook takes them (deviceOfButton)
[<Struct>]
type private Record = { button: int; isDown: bool; device: nativeint; time: uint32 }
let private records = List<Record>()
let private MAX_RECORDS = 64
// How far the time of a record can be from that of the hook, in ms: provisional, the same time was
// measured. Not to take a record whose hook was not called for a later click.
let private MATCH_MS = 50L
// The most inputs a hook takes from the queue
let private MAX_TAKEN = 256

// The devices, or the last one used, have changed (for the dialog, while it shows them), and a device has
// been removed (DeviceFilter: what it held is released), before it is forgotten here
let mutable private changed: (unit -> unit) option = None
let tellChanged () = changed |> Option.iter (fun f -> f ())
let mutable private deviceRemoved: nativeint -> unit = ignore
let setChanged (f: (unit -> unit) option) = changed <- f
let setDeviceRemoved f = deviceRemoved <- f

let private idOf (device: nativeint): string option =
    match devices.TryGetValue device with
    | true, d -> d.id
    | _ -> None

let isExcluded (device: nativeint): bool =
    match idOf device with
    | Some id -> DeviceSettings.isExcluded id
    | None -> false

// What a button of a device is remapped to
let getTarget (device: nativeint) (button: int): Remap.Target =
    Remap.getTargetOf (idOf device) button

let private removed (device: nativeint) =
    InputThread.assertInputThread "Devices.removed"
    deviceRemoved device
    devices.Remove device |> ignore
    // Its hDevice can be given to another device later
    if lastUsed = device then lastUsed <- IntPtr.Zero
    if lastMoved = device then lastMoved <- IntPtr.Zero
    records.RemoveAll(fun r -> r.device = device) |> ignore
    tellChanged ()

// Its ID, read on another thread (a slow one would hold the hooks)
let private lookUp (device: nativeint) (d: Device) =
    d.isLookedUp <- true
    Host.runApart (fun () ->
        let id =
            try Host.hardwareId d.path
            with e ->
                Debug.WriteLine("Devices.lookUp: " + e.Message)
                None
        InputThread.post (fun () ->
            d.isLookedUp <- false
            id |> Option.iter (fun id ->
                knownIds.[d.path] <- id
                // Not if it has been removed meanwhile
                match devices.TryGetValue device with
                | true, now when Object.ReferenceEquals(now, d) ->
                    d.id <- Some id
                    tellChanged ()
                | _ -> ())))

// Its path is read here (fast). Used for scrolling until its ID is known, looked up again when the
// devices are read again if it could not be read (refresh).
let private arrived (device: nativeint) =
    InputThread.assertInputThread "Devices.arrived"
    Host.devicePath device |> Option.iter (fun path ->
        let known, d = devices.TryGetValue device
        if not known || d.path <> path then
            if known then removed device
            let d = { path = path; isLookedUp = false
                      id = match knownIds.TryGetValue path with | true, id -> Some id | _ -> None }
            devices.[device] <- d
            if d.id.IsSome then tellChanged () else lookUp device d
        elif d.id.IsNone && not d.isLookedUp then
            lookUp device d)

// The devices connected read again, in case an arrival or a removal was missed (e.g. asleep)
let refresh (): unit =
    InputThread.assertInputThread "Devices.refresh"
    if RawInput.isAlways () then
        Host.rawMice () |> Option.iter (fun mice ->
            for device in Array.ofSeq devices.Keys do
                if not (Array.contains device mice) then removed device
            Array.iter arrived mice)

let private forgetAll () =
    devices.Clear()
    records.Clear()
    lastUsed <- IntPtr.Zero
    lastMoved <- IntPtr.Zero

// The one place where RawInput is registered: from all that needs it. If it cannot be always, still in
// scroll mode, with no device told apart.
let private update (): RawInput.Registration =
    InputThread.assertInputThread "Devices.update"
    let wasAlways = RawInput.isAlways ()
    let always =
        not closed && (shown || (not paused && (DeviceSettings.hasExcluded () || Remap.needsDevices ())))
    let wanted =
        if always then RawInput.Registration.Always
        elif scrolling then RawInput.Registration.Scroll
        else RawInput.Registration.Off
    let now =
        match RawInput.register wanted with
        | now when now = wanted -> now
        | _ -> RawInput.register (if scrolling then RawInput.Registration.Scroll else RawInput.Registration.Off)
    if RawInput.isAlways () && not wasAlways then refresh ()
    elif wasAlways && not (RawInput.isAlways ()) then forgetAll ()
    now

// Scroll mode starts (Ctx.Scroll): false if the input cannot be received, it does not then
let startScroll (): bool =
    scrolling <- true
    if update () = RawInput.Registration.Off then scrolling <- false
    scrolling

let endScroll (): unit =
    scrolling <- false
    update () |> ignore

let setPaused (b: bool): unit =
    paused <- b
    update () |> ignore

// The devices are shown (DeviceForm), or not any more: the last one used is told, also while paused.
// They are read again then, also if RawInput was received always before.
let setShown (b: bool): unit =
    InputThread.invoke (fun () ->
        if b <> shown then
            shown <- b
            let wasAlways = RawInput.isAlways ()
            update () |> ignore
            if b && wasAlways then refresh ())

// The settings of the devices, or the mappings, have been loaded or changed (for the dialog too)
let settingsChanged (): unit =
    update () |> ignore
    tellChanged ()

// At the exit
let close (): unit =
    closed <- true
    update () |> ignore

// The input

let isMove (m: Host.RawMouse): bool =
    // A position is a move, whatever it is
    m.absolute || m.x <> 0 || m.y <> 0

let private addRecord (r: Record) =
    records.RemoveAll(fun old -> int64 (int (r.time - old.time)) > MATCH_MS) |> ignore
    if records.Count >= MAX_RECORDS then records.RemoveAt(0)
    records.Add r

// An input received (WM_INPUT), whoever takes it from the queue
let received (time: uint32) (m: Host.RawMouse): unit =
    let isMove = isMove m
    // Not those of other software (0): W10Wheel's own wheel would change it
    if m.device <> IntPtr.Zero && (isMove || m.buttons <> 0us) then
        if isMove then lastMoved <- m.device
        if lastUsed <> m.device then
            lastUsed <- m.device
            tellChanged ()
    // The downs and the ups, in pairs from the first bit
    if m.buttons &&& 0x3FFus <> 0us then
        // RawInput tells the physical button, the hook the one after the exchange of Windows (read each
        // time: it can be changed), of the left and the right
        let swapped = m.buttons &&& 0xFus <> 0us && Host.areButtonsSwapped ()
        for i in 0 .. Remap.BUTTON_COUNT - 1 do
            let down = WinAPI.RawInput.RI_MOUSE_BUTTON_1_DOWN <<< (2 * i)
            let button = if i < 2 && swapped then 1 - i else i
            if m.buttons &&& down <> 0us then
                addRecord { button = button; isDown = true; device = m.device; time = time }
            if m.buttons &&& (down <<< 1) <> 0us then
                addRecord { button = button; isDown = false; device = m.device; time = time }

// The record nearest to a time (the first received of equal ones), -1 if none
let private nearest (isMatch: Record -> bool) (time: uint32): int =
    let mutable found = -1
    let mutable least = Int64.MaxValue
    for i in 0 .. records.Count - 1 do
        let r = records.[i]
        // Signed: the time starts again from 0 after about 50 days
        let distance = abs (int64 (int (time - r.time)))
        if distance <= MATCH_MS && distance < least && isMatch r then
            found <- i
            least <- distance
    found

// A record matching, the inputs in the queue taken one by one until it is there: those after it stay
// for their own hooks. Each is handled as it would be from the message loop.
let rec private take (isMatch: Record -> bool) (time: uint32) (left: int): int =
    match nearest isMatch time with
    | -1 when left > 0 && RawInput.handleNext () -> take isMatch time (left - 1)
    | i -> i

// The device of a physical button in its hook: 0 if not known
let deviceOfButton (button: int) (isDown: bool) (time: uint32): nativeint =
    let isSame (r: Record) = r.button = button && r.isDown = isDown
    // One of a device first: that of a click sent by other software (0) may be there before it
    let found =
        match take (fun r -> isSame r && r.device <> IntPtr.Zero) time MAX_TAKEN with
        | -1 -> nearest isSame time
        | i -> i
    if found < 0 then
        Debug.WriteLine("Devices: no input of the button, the last device used")
        lastUsed
    else
        let device = records.[found].device
        // With those of the same kind received before it: their hooks were not called
        for i in found .. -1 .. 0 do
            if isSame records.[i] then records.RemoveAt(i)
        device

// The hook of a button sent by other software (W10Wheel too): its record taken away, not to be taken
// for a physical one. Whether the exchange of the buttons is applied to it is not known: either of
// the left and the right.
let dropSentButton (button: int) (isDown: bool) (time: uint32): unit =
    let isSame (r: Record) =
        r.device = IntPtr.Zero && r.isDown = isDown && (r.button = button || (r.button < 2 && button < 2))
    match take isSame time MAX_TAKEN with
    | -1 -> ()
    | i -> records.RemoveAt(i)

let getLastMoved (): nativeint = lastMoved

// The devices for the dialog

type Info =
    { id: string
      // The path of one of its devices (its name is read from it), None if none is connected
      path: string option
      isLastUsed: bool }

// The virtual mouse of Remote Desktop: not one of the user. Listed only if it is set (by hand in the
// file), to be changed: e.g. its mapping can keep remapping from being turned on.
let private isHidden (id: string) =
    DeviceSettings.sameId id "ROOT\\RDP_MOU"
    && not (DeviceSettings.getEntries () |> Array.exists (fun e -> DeviceSettings.sameId e.id id))

// The devices connected whose ID is known (those of the same ID as one), then those set and not
// connected, in the order of their IDs
let list (): Info[] =
    InputThread.invoke (fun () ->
        let connected =
            devices |> Seq.choose (fun kv -> kv.Value.id |> Option.map (fun id -> id, kv.Key, kv.Value.path))
            |> Seq.filter (fun (id, _, _) -> not (isHidden id))
            |> Seq.groupBy (fun (id, _, _) -> id.ToUpperInvariant())
            |> Seq.map (fun (_, same) ->
                let id, _, path = Seq.head same
                { id = id; path = Some path; isLastUsed = same |> Seq.exists (fun (_, h, _) -> h = lastUsed) })
            |> Array.ofSeq
        let others =
            DeviceSettings.getEntries () |> Array.map (fun e -> e.id)
            |> Array.filter (fun id -> not (connected |> Array.exists (fun d -> DeviceSettings.sameId d.id id)))
            |> Array.map (fun id -> { id = id; path = None; isLastUsed = false })
        let byId = Array.sortWith (fun a b -> StringComparer.OrdinalIgnoreCase.Compare(a.id, b.id))
        Array.append (byId connected) (byId others))

// Whether a device of an ID is connected, or may be: one whose ID is being read (it has just arrived)
let mayBeConnected (id: string): bool =
    InputThread.assertInputThread "Devices.mayBeConnected"
    devices.Values |> Seq.exists (fun d ->
        match d.id with
        | Some known -> DeviceSettings.sameId known id
        | None -> d.isLookedUp)

let init () =
    RawInput.setDeviceChanged arrived removed
    Remap.setMapsChanged settingsChanged

// For the tests (W10Wheel.Tests)
module internal ForTests =
    // As at the start
    let reset () =
        shown <- false
        paused <- false
        scrolling <- false
        update () |> ignore
        forgetAll ()
        knownIds.Clear()
    let recordCount () = records.Count
    let isChangeTold () = changed.IsSome
    let arrive (device: nativeint) = arrived device
    let remove (device: nativeint) = removed device
