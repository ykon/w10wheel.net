module Remap

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Text.Json.Nodes

[<Literal>]
let BUTTON_COUNT = 5

[<RequireQualifiedAccess>]
type Target =
    | NoChange
    | Button of int
    | Disabled

type Config =
    { enabled: bool
      targets: Target[] }

// The mapping that a device uses: that common to all, its own, or none (its buttons as they are)
[<RequireQualifiedAccess>]
type Choice = Common | Own | Off

// Why the mapping of a device does not work: the trigger takes one of its buttons (it works again with
// another trigger), it leaves no left or right button (applied while it was not checked, or changed in the
// file: the message of validate), or a value of it in the file is not valid (both until it is applied again)
[<RequireQualifiedAccess>]
type Stopped =
    | ByTrigger of button: int
    | NoButton of string
    | InvalidFile

// A device that does not use the common mapping (DeviceSettings), by its hardware ID
type DeviceMap =
    { id: string
      choice: Choice
      // Its own mapping (NoChange if it has none), a value not valid as NoChange
      targets: Target[]
      hasInvalidValue: bool
      stopped: Stopped option
      isActive: bool }

// A change of the mapping of a device, to be applied (targets: only for its own)
type DeviceChange = { id: string; choice: Choice; targets: Target[] }

// Why nothing was applied: refused (validateChanges), or the settings file could not be written
[<RequireQualifiedAccess>]
type ApplyError =
    | Refused of string
    | NotStored of exn

let private buttonKeys = Settings.BUTTONS
let private buttonNames = [| "Left"; "Right"; "Middle"; "X1"; "X2" |]
let private buttonLabels = [| "Left Button"; "Right Button"; "Middle Button"; "X1 Button"; "X2 Button" |]
let private targetLabels = [| "Left"; "Right"; "Middle"; "X1 (Back)"; "X2 (Forward)" |]

let buttonKey (button: int): string =
    if button < 0 || button >= BUTTON_COUNT then
        raise (ArgumentOutOfRangeException("button"))
    buttonKeys.[button]

let buttonLabel (button: int): string =
    if button < 0 || button >= BUTTON_COUNT then
        raise (ArgumentOutOfRangeException("button"))
    buttonLabels.[button]

let targetValue (target: Target): string =
    match target with
    | Target.NoChange -> "NoChange"
    | Target.Button b ->
        if b < 0 || b >= BUTTON_COUNT then
            raise (ArgumentOutOfRangeException("target"))
        buttonNames.[b]
    | Target.Disabled -> "Disabled"

let targetLabel (target: Target): string =
    match target with
    | Target.NoChange -> ""
    | Target.Button b ->
        if b < 0 || b >= BUTTON_COUNT then
            raise (ArgumentOutOfRangeException("target"))
        targetLabels.[b]
    | Target.Disabled -> "Disable"

// Not valid with spaces at its ends (the files of an older version are read without them: OldSettings)
let private tryParseTarget (s: string): Target option =
    if String.Equals(s, "NoChange", StringComparison.OrdinalIgnoreCase) then
        Some Target.NoChange
    elif String.Equals(s, "Disabled", StringComparison.OrdinalIgnoreCase) then
        Some Target.Disabled
    else
        buttonNames
        |> Array.tryFindIndex (fun n -> String.Equals(s, n, StringComparison.OrdinalIgnoreCase))
        |> Option.map Target.Button

let normalizeTarget (physButton: int) (target: Target): Target =
    match target with
    | Target.Button b when b = physButton -> Target.NoChange
    | _ -> target

let normalizeTargets (targets: Target[]): Target[] =
    if isNull targets || targets.Length <> BUTTON_COUNT then
        raise (ArgumentException("targets must have 5 entries"))
    Array.init BUTTON_COUNT (fun i -> normalizeTarget i targets.[i])

let defaultConfig (): Config =
    { enabled = false
      targets = Array.create BUTTON_COUNT Target.NoChange }

let consumedButtonOfTrigger (trigger: Mouse.Trigger): int option =
    match trigger with
    | Mouse.MiddleTrigger -> Some 2
    | Mouse.X1Trigger -> Some 3
    | Mouse.X2Trigger -> Some 4
    | _ -> None

// The buttons a scroll trigger can take (consumedButtonOfTrigger)
let triggerButtons = [| 2; 3; 4 |]

// The button the scroll trigger takes is named: each button has its own text in LocaleData
let conflictMessage (button: int): string =
    sprintf "%s conflicts with the trigger" (buttonLabel button)

let private pausedFor (reason: string): string = sprintf "Remapping is paused: %s" reason
let pausedMessage (button: int): string = pausedFor (conflictMessage button)

// The same for the mapping of a device, not that of which
let private devicePausedFor (reason: string): string = sprintf "The mapping of a device is paused: %s" reason

// Why the mapping of the device shown does not work
let stoppedMessage (stopped: Stopped): string =
    match stopped with
    | Stopped.ByTrigger button -> pausedMessage button
    | Stopped.NoButton msg -> pausedFor msg
    | Stopped.InvalidFile -> "The settings file contains invalid settings: this device is not remapped"

let rec private validateWithConsumed (consumed: int option) (targets: Target[]): string option =
    if isNull targets || targets.Length <> BUTTON_COUNT then
        raise (ArgumentException("targets must have 5 entries"))
    let mutable hasLeft = false
    let mutable hasRight = false
    for i in 0 .. BUTTON_COUNT - 1 do
        if consumed <> Some i then
            let effective =
                match normalizeTarget i targets.[i] with
                | Target.NoChange -> Some i
                | Target.Button b -> Some b
                | Target.Disabled -> None
            match effective with
            | Some 0 -> hasLeft <- true
            | Some 1 -> hasRight <- true
            | _ -> ()
    match hasLeft, hasRight with
    | true, true -> None
    | _ when consumed.IsSome && (validateWithConsumed None targets).IsNone ->
        Some(conflictMessage consumed.Value)
    | false, false -> Some "No Left or Right button"
    | false, true -> Some "No Left button"
    | true, false -> Some "No Right button"

let validateForTrigger (trigger: Mouse.Trigger) (targets: Target[]): string option =
    validateWithConsumed (consumedButtonOfTrigger trigger) targets

// The setting of a device (DeviceSettings) that is the choice of its mapping
let private KEY_REMAP = "remap"

// The mapping of a device: its choice, its targets, and whether a value is not valid. The common one if it
// is not set, or not valid.
let private readDevice (d: DeviceSettings.Device): struct (Choice * Target[] * bool) =
    let valueOf (key: string) = d.remap |> List.tryFind (fst >> (=) key) |> Option.map snd
    let isValue (name: string) (v: string) = String.Equals(v, name, StringComparison.OrdinalIgnoreCase)
    let choice =
        match valueOf KEY_REMAP with
        | Some v when isValue "own" v -> Choice.Own
        | Some v when isValue "none" v -> Choice.Off
        | _ -> Choice.Common
    if choice <> Choice.Own then
        struct (choice, Array.create BUTTON_COUNT Target.NoChange, false)
    else
        let read = buttonKeys |> Array.map (fun k -> valueOf k |> Option.map tryParseTarget)
        struct (choice, normalizeTargets (read |> Array.map (Option.flatten >> Option.defaultValue Target.NoChange)),
                Array.contains (Some None) read)

let private valuesOfDevice (c: DeviceChange): (string * string) list =
    match c.choice with
    | Choice.Common -> []
    | Choice.Off -> [ KEY_REMAP, "none" ]
    | Choice.Own ->
        [ yield KEY_REMAP, "own"
          for i, t in Array.indexed (normalizeTargets c.targets) do
              if t <> Target.NoChange then yield buttonKey i, targetValue t ]

// The mappings in use, and whether each works: replaced whole
type private Maps =
    { common: Config
      isCommonActive: bool
      // The button the trigger takes while it suspends the common mapping (None: not suspended), kept
      // so that the paused message names the button that suspended it
      suspendedBy: int option
      devices: DeviceMap[]
      byId: Dictionary<string, DeviceMap>
      // The devices that W10Wheel is not used with (DeviceSettings.isExcluded), in upper case (idsOf): no
      // mapping works on them
      excluded: Set<string>
      isAnyActive: bool }

let private noMaps (): Maps =
    { common = defaultConfig (); isCommonActive = false; suspendedBy = None
      devices = [||]; byId = Dictionary<string, DeviceMap>(); excluded = Set.empty; isAnyActive = false }

// The mappings are changed on the input thread (applyInternal, setScrollTrigger, devicesChanged), and
// read there by the hooks and on the UI thread by the dialogs: with no lock (InputThread).
type private State() =
    [<VolatileField>] static let mutable consumedButton = -1
    [<VolatileField>] static let mutable maps = noMaps ()

    static member ConsumedButton
        with get() = consumedButton
        and set b = consumedButton <- b

    static member Maps
        with get() = maps
        and set v = maps <- v

let private currentConsumed (): int option =
    let b = State.ConsumedButton
    if b >= 0 then Some b else None

let validate (targets: Target[]): string option =
    validateWithConsumed (currentConsumed ()) targets

let validateConfig (config: Config): string option =
    if not config.enabled then None else validate config.targets

// Whether the common mapping of the settings file is not valid: it is off then
let mutable private invalidConfig = false

// Releases the targets held by remapping and ends their presses (Windows.resetRemapState, set at
// startup): called when a mapping is applied, or is turned on or off by a trigger change. The
// presses in progress are not continued with the new mapping.
let mutable private resetHeld: unit -> unit = ignore
let setResetHeld (f: unit -> unit) = resetHeld <- f

// Told after a change of the mappings (Devices: whether the devices are to be told apart)
let mutable private mapsChanged: unit -> unit = ignore
let setMapsChanged (f: unit -> unit) = mapsChanged <- f

let private hasMapping (targets: Target[]) = Array.exists ((<>) Target.NoChange) targets

// That of a device that W10Wheel is not used with is kept, but does not work. Left and Right are looked for
// only while remapping is on, and W10Wheel is used with the device.
let internal deviceMapOf (enabled: bool) (d: DeviceSettings.Device): DeviceMap option =
    let struct (choice, targets, hasInvalidValue) = readDevice d
    if choice = Choice.Common then
        None
    else
        let stopped =
            if hasInvalidValue then Some Stopped.InvalidFile
            elif not (enabled && d.isScroll) then None
            else
                match validateWithConsumed None targets, currentConsumed () with
                | Some msg, _ -> Some(Stopped.NoButton msg)
                | None, Some button when (validate targets).IsSome -> Some(Stopped.ByTrigger button)
                | _ -> None
        Some { id = d.id; choice = choice; targets = targets; hasInvalidValue = hasInvalidValue; stopped = stopped
               isActive = enabled && d.isScroll && stopped.IsNone && hasMapping targets }

let private idsOf (ids: string[]): Set<string> = ids |> Array.map (fun id -> id.ToUpperInvariant()) |> Set.ofArray

// Which mappings work: the common one, and on which devices it does not, and those of the devices
let private activeOf (maps: Maps) =
    maps.isCommonActive, (if maps.isCommonActive then maps.excluded else Set.empty),
    idsOf (maps.devices |> Array.filter (fun d -> d.isActive) |> Array.map (fun d -> d.id))

// The mappings made again from the common one and the settings of the devices: whether another set of
// them works
let private setCommon (common: Config): bool =
    let hasCommon = common.enabled && hasMapping common.targets
    let conflict = hasCommon && (validateWithConsumed (currentConsumed ()) common.targets).IsSome
    let devices = DeviceSettings.getDevices () |> Array.choose (deviceMapOf common.enabled)
    let byId = Dictionary<string, DeviceMap>(StringComparer.OrdinalIgnoreCase)
    for d in devices do byId.[d.id] <- d
    let maps =
        { common = common
          isCommonActive = hasCommon && not conflict
          suspendedBy = (if conflict then currentConsumed () else None)
          devices = devices
          byId = byId
          excluded = idsOf (DeviceSettings.getDevices () |> Array.filter (fun d -> not d.isScroll) |> Array.map (fun d -> d.id))
          isAnyActive = (hasCommon && not conflict) || (devices |> Array.exists (fun d -> d.isActive)) }
    let changed = activeOf maps <> activeOf State.Maps
    State.Maps <- maps
    changed

let private normalizeConfig (cfg: Config): Config =
    { enabled = cfg.enabled; targets = normalizeTargets cfg.targets }

// The mappings applied, with the settings of the devices (a load, Apply in the dialog): the state of
// remapping is reset, whatever changed. On the input thread, as the hook: no button event is handled in
// between (InputThread).
let private applyInternal (cfg: Config) (devices: DeviceSettings.Device[]) =
    InputThread.invoke (fun () ->
        DeviceSettings.apply devices
        setCommon (normalizeConfig cfg) |> ignore
        resetHeld ()
        mapsChanged ())

// On the input thread: after a change of the trigger or of the devices, which may turn a mapping off (or
// on again), only of a device too: reset as for Apply
let private recompute () =
    if setCommon State.Maps.common then resetHeld ()
    mapsChanged ()

// A trigger that conflicts with a mapping turns it off
let setScrollTrigger (trigger: Mouse.Trigger): unit =
    InputThread.invoke (fun () ->
        State.ConsumedButton <- consumedButtonOfTrigger trigger |> Option.defaultValue -1
        recompute ())

// W10Wheel used with a device or not any more, or its settings removed (on the input thread)
let devicesChanged (): unit =
    InputThread.assertInputThread "Remap.devicesChanged"
    recompute ()

let isSuspendedByTriggerConflict (): bool =
    State.Maps.suspendedBy.IsSome

// The status text while the trigger suspends the common mapping
let getPausedMessage (): string option =
    State.Maps.suspendedBy |> Option.map pausedMessage

// The same for the mappings of the devices, not that of which: None if the trigger suspends none
let getDevicePausedMessage (): string option =
    State.Maps.devices |> Array.tryPick (fun d ->
        match d.stopped with
        | Some(Stopped.ByTrigger b) -> Some(devicePausedFor (conflictMessage b))
        | _ -> None)

// The same for whatever stops one of them, while remapping is on and W10Wheel is used with the device. With
// several stopped, that of the device of an ID first.
let getDeviceStoppedMessage (first: string option): string option =
    let maps = State.Maps
    if not maps.common.enabled then None
    else
        let reasonOf (d: DeviceMap) =
            match d.stopped with
            | None -> None
            | _ when maps.excluded.Contains(d.id.ToUpperInvariant()) -> None
            | Some(Stopped.ByTrigger b) -> Some(devicePausedFor (conflictMessage b))
            | Some(Stopped.NoButton msg) -> Some(devicePausedFor msg)
            | Some Stopped.InvalidFile -> Some(devicePausedFor "The settings file contains invalid settings")
        let isFirst (d: DeviceMap) = first |> Option.exists (DeviceSettings.sameId d.id)
        maps.devices |> Array.tryFind isFirst |> Option.bind reasonOf
        |> Option.orElseWith (fun () -> Array.tryPick reasonOf maps.devices)

// Fast path for the hook thread: no allocation when inactive or non-admin. Any of the mappings.
let isActive (): bool =
    State.Maps.isAnyActive && Host.isAdmin ()

// Whether the devices are to be told apart for the mappings: some do not use the common one
let needsDevices (): bool =
    State.Maps.devices.Length > 0 && isActive ()

// The target of a button of a device (its ID, None if not known: the common mapping): none on one that
// W10Wheel is not used with
let getTargetOf (id: string option) (button: int): Target =
    if button < 0 || button >= BUTTON_COUNT || not (isActive ()) then
        Target.NoChange
    elif id |> Option.exists DeviceSettings.isExcluded then
        Target.NoChange
    else
        let maps = State.Maps
        let map =
            match id with
            | Some id when maps.byId.Count > 0 ->
                match maps.byId.TryGetValue id with
                | true, d -> ValueSome d
                | _ -> ValueNone
            | _ -> ValueNone
        match map with
        | ValueSome d -> if d.isActive then d.targets.[button] else Target.NoChange
        | ValueNone -> if maps.isCommonActive then maps.common.targets.[button] else Target.NoChange

let getConfig (): Config =
    let cfg = State.Maps.common
    { enabled = cfg.enabled
      targets = Array.copy cfg.targets }

// The devices that do not use the common mapping, connected or not
let getDevices (): DeviceMap[] = State.Maps.devices

let isConfigInvalid (): bool = invalidConfig

// The common mapping of the document (Settings), or why a value of it is not valid
let internal readCommonIn (root: JsonObject): Result<Config, string> =
    let targets =
        let arr = Array.create BUTTON_COUNT Target.NoChange
        let rec parse i =
            if i >= BUTTON_COUNT then
                Ok arr
            else
                let k = buttonKey i
                match Settings.getRemapText root k with
                | None -> parse (i + 1)
                | Some s ->
                    match tryParseTarget s with
                    | Some t ->
                        arr.[i] <- normalizeTarget i t
                        parse (i + 1)
                    | None -> Error(sprintf "Invalid %s value: %s" k s)
        parse 0
    match Settings.getRemapEnabled root, targets with
    | Error s, _ -> Error(sprintf "Invalid enabled value: %s" s)
    | _, Error msg -> Error msg
    | Ok en, Ok targets ->
        match (if en then validateWithConsumed None targets else None) with
        | Some err -> Error err
        | None -> Ok { enabled = en; targets = targets }

// The mappings and the settings of the devices of the document (Settings) read, on the UI thread, then
// applied by what is returned. Remapping is off if the common mapping is not valid.
let load (root: JsonObject): unit -> unit =
    let config =
        match readCommonIn root with
        | Ok config ->
            invalidConfig <- false
            config
        | Error msg ->
            Debug.WriteLine("Remap.load invalid: " + msg)
            invalidConfig <- true
            defaultConfig ()
    let devices = DeviceSettings.read root
    fun () -> applyInternal config devices

// All the values of the common mapping, and those of a device: what was not valid is replaced
let internal writeCommonIn (root: JsonObject) (config: Config): unit =
    Settings.setRemapEnabled root config.enabled
    normalizeTargets config.targets |> Array.iteri (fun i t -> Settings.setRemapText root (buttonKey i) (targetValue t))

let internal writeDeviceIn (root: JsonObject) (change: DeviceChange): unit =
    Settings.setDeviceRemap root change.id (valuesOfDevice change)

// Why changes cannot be applied, each with the ID of its device (None: the common mapping). Those not
// changed are not looked at (one may be stopped by the trigger: it stays so), but when remapping is
// turned on: all of them then, except a device whose values in the file are not valid (it stays stopped).
// Nor is a device that W10Wheel is not used with: its mapping does not work.
let validateChanges (config: Config) (changes: DeviceChange list): (string option * string) list =
    if not config.enabled then
        []
    else
        let maps = State.Maps
        let enabling = not maps.common.enabled
        let isChanged (id: string) = changes |> List.exists (fun c -> DeviceSettings.sameId c.id id)
        let own =
            [ for c in changes do
                if c.choice = Choice.Own then yield c.id, c.targets
              if enabling then
                for d in maps.devices do
                    if d.choice = Choice.Own && not d.hasInvalidValue && not (isChanged d.id) then yield d.id, d.targets ]
            |> List.filter (fun (id, _) -> not (DeviceSettings.isExcluded id))
        [ if enabling || changes.IsEmpty || normalizeTargets config.targets <> maps.common.targets then
            match validate config.targets with
            | Some msg -> yield None, msg
            | None -> ()
          for id, targets in own do
            match validate targets with
            | Some msg -> yield Some id, msg
            | None -> () ]

// The changes stored in the settings file, all at once, and in use once they are: nothing is done if it
// cannot be written. The common mapping is not written if only the devices have changed: what is not
// valid in it stays.
let apply (config: Config) (changes: DeviceChange list): Result<unit, ApplyError> =
    let normalized = normalizeConfig config
    match validateChanges normalized changes with
    | (_, msg) :: _ -> Error(ApplyError.Refused msg)
    | [] ->
        let isCommonChanged = changes.IsEmpty || normalized <> State.Maps.common
        let change (root: JsonObject) =
            if isCommonChanged then writeCommonIn root normalized
            for c in changes do writeDeviceIn root c
        match Settings.tryStore change with
        | Ok () ->
            applyInternal normalized (DeviceSettings.read (Settings.getDocument ()))
            if isCommonChanged then invalidConfig <- false
            Ok ()
        | Error e -> Error(ApplyError.NotStored e)

module internal ForTests =
    // As at a start (Harness.reset then releases what an earlier test held: Ctx.inputLost)
    let reset () =
        State.ConsumedButton <- -1
        InputThread.invoke (fun () -> DeviceSettings.apply [||])
        setCommon (defaultConfig ()) |> ignore
        invalidConfig <- false

    // As Apply in the dialog, but in use only
    let setConfig (config: Config) =
        let normalized = normalizeConfig config
        match validateConfig normalized with
        | Some err -> raise (ArgumentException(err))
        | None ->
            applyInternal normalized (DeviceSettings.getDevices ())
            invalidConfig <- false

    // Only the common mapping
    let applyAndSave (config: Config): Result<unit, exn> =
        match apply config [] with
        | Ok () -> Ok ()
        | Error(ApplyError.Refused msg) -> Error(ArgumentException(msg))
        | Error(ApplyError.NotStored e) -> Error e
