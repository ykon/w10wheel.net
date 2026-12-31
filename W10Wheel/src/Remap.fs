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

type LoadError =
    | ReadError of exn
    | InvalidFile of string

// The mapping that a device uses: that common to all, its own, or none (its buttons as they are)
[<RequireQualifiedAccess>]
type Choice = Common | Own | Off

// Why the mapping of a device does not work: the trigger takes one of its buttons (it works again with
// another trigger), or what is in the file is not valid (until it is applied again)
[<RequireQualifiedAccess>]
type Stopped =
    | ByTrigger of button: int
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

// What could not be applied: refused (validateChanges), nothing done as the file of the devices could
// not be written, or only the changes of the devices done, if any (hasAppliedDevices)
[<RequireQualifiedAccess>]
type ApplyError =
    | Refused of string
    | DevicesNotStored of exn
    | CommonNotStored of error: exn * hasAppliedDevices: bool

[<Literal>]
let internal KEY_ENABLED = "enabled"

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

// Without the spaces at its ends in the files (Properties, DeviceSettings): not valid with some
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

let pausedMessage (button: int): string =
    sprintf "Remapping is paused: %s" (conflictMessage button)

// The same for the mapping of a device
let devicePausedMessage (button: int): string =
    sprintf "The mapping of a device is paused: %s" (conflictMessage button)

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

let getFilePath (): string =
    Path.Combine(Properties.USER_DIR, sprintf "%s.remap" Properties.PROP_NAME)

// The settings of a device (DeviceSettings) that are its mapping
let private KEY_REMAP = "remap"
let private deviceKeys = KEY_REMAP :: List.ofArray buttonKeys

// The mapping of a device by its values in a file: its choice, its targets, and whether a value is not
// valid. The common one if it is not set, or not valid.
let private readDevice (valueOf: string -> string option): struct (Choice * Target[] * bool) =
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

let private linesOfDevice (c: DeviceChange): string list =
    valuesOfDevice c |> List.map (fun (k, v) -> sprintf "%s=%s" k v)

// The mappings in use, and whether each works: replaced whole
type private Maps =
    { common: Config
      isCommonActive: bool
      // The button the trigger takes while it suspends the common mapping (None: not suspended), kept
      // so that the paused message names the button that suspended it
      suspendedBy: int option
      devices: DeviceMap[]
      byId: Dictionary<string, DeviceMap>
      isAnyActive: bool }

let private noMaps (): Maps =
    { common = defaultConfig (); isCommonActive = false; suspendedBy = None
      devices = [||]; byId = Dictionary<string, DeviceMap>(); isAnyActive = false }

// The mappings are changed on the input thread (applyInternal, setScrollTrigger, devicesChanged; the
// load at startup, before the mouse hook), and read there by the hooks and on the UI thread by the
// dialogs: with no lock (InputThread).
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

// The button the trigger takes on a device: none on one not used for scrolling
let private consumedOf (id: string): int option =
    if DeviceSettings.isExcluded id then None else currentConsumed ()

let validate (targets: Target[]): string option =
    validateWithConsumed (currentConsumed ()) targets

let validateConfig (config: Config): string option =
    if not config.enabled then None else validate config.targets

let mutable private loadError: LoadError option = None

// Releases the targets held by remapping and ends their presses (Windows.resetRemapState, set at
// startup): called when a mapping is applied, or is turned on or off by a trigger change. The
// presses in progress are not continued with the new mapping.
let mutable private resetHeld: unit -> unit = ignore
let setResetHeld (f: unit -> unit) = resetHeld <- f

// Told after a change of the mappings (Devices: whether the devices are to be told apart)
let mutable private mapsChanged: unit -> unit = ignore
let setMapsChanged (f: unit -> unit) = mapsChanged <- f

let private hasMapping (targets: Target[]) = Array.exists ((<>) Target.NoChange) targets

// Left and Right are looked for only while remapping is on, as in the file of the common mapping
let private isInvalidMapping (enabled: bool) (targets: Target[]) (hasInvalidValue: bool): bool =
    hasInvalidValue || (enabled && (validateWithConsumed None targets).IsSome)

let private deviceMapOf (enabled: bool) (e: DeviceSettings.Entry): DeviceMap option =
    let struct (choice, targets, hasInvalidValue) = readDevice (fun k -> DeviceSettings.valueOf k e)
    if choice = Choice.Common then
        None
    else
        let isInvalid = isInvalidMapping enabled targets hasInvalidValue
        let consumed = consumedOf e.id
        let stopped =
            if isInvalid then Some Stopped.InvalidFile
            elif enabled && (validateWithConsumed consumed targets).IsSome then Some(Stopped.ByTrigger consumed.Value)
            else None
        Some { id = e.id; choice = choice; targets = targets; hasInvalidValue = hasInvalidValue; stopped = stopped
               isActive = enabled && stopped.IsNone && hasMapping targets }

// Which mappings work: the common one, and those of the devices
let private activeOf (maps: Maps) =
    maps.isCommonActive, maps.devices |> Array.filter (fun d -> d.isActive) |> Array.map (fun d -> d.id.ToUpperInvariant()) |> Set.ofArray

// The mappings made again from the common one and the entries of the devices: whether another set of
// them works
let private setCommon (common: Config): bool =
    let hasCommon = common.enabled && hasMapping common.targets
    let conflict = hasCommon && (validateWithConsumed (currentConsumed ()) common.targets).IsSome
    let devices = DeviceSettings.getEntries () |> Array.choose (deviceMapOf common.enabled)
    let byId = Dictionary<string, DeviceMap>(StringComparer.OrdinalIgnoreCase)
    for d in devices do byId.[d.id] <- d
    let maps =
        { common = common
          isCommonActive = hasCommon && not conflict
          suspendedBy = (if conflict then currentConsumed () else None)
          devices = devices
          byId = byId
          isAnyActive = (hasCommon && not conflict) || (devices |> Array.exists (fun d -> d.isActive)) }
    let changed = activeOf maps <> activeOf State.Maps
    State.Maps <- maps
    changed

let private normalizeConfig (cfg: Config): Config =
    { enabled = cfg.enabled; targets = normalizeTargets cfg.targets }

let private setConfigInternal (cfg: Config) =
    setCommon (normalizeConfig cfg) |> ignore

// The mappings applied (Apply in the dialog; entries: those of the devices, if changed): the state of
// remapping is reset, whatever changed. On the input thread, as the hook: no button event is handled in
// between (InputThread).
let private applyInternal (cfg: Config) (entries: DeviceSettings.Entry[] option) =
    InputThread.invoke (fun () ->
        entries |> Option.iter DeviceSettings.apply
        setConfigInternal cfg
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

// The settings of the devices loaded, or a device used for scrolling or not any more (on the input thread)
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
        | Some(Stopped.ByTrigger b) -> Some(devicePausedMessage b)
        | _ -> None)

// Fast path for the hook thread: no allocation when inactive or non-admin. Any of the mappings.
let isActive (): bool =
    State.Maps.isAnyActive && Host.isAdmin ()

// Whether the devices are to be told apart for the mappings: some do not use the common one
let needsDevices (): bool =
    State.Maps.devices.Length > 0 && isActive ()

// The target of a button of a device (its ID, None if not known: the common mapping)
let getTargetOf (id: string option) (button: int): Target =
    if button < 0 || button >= BUTTON_COUNT || not (isActive ()) then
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

let getLoadError (): LoadError option =
    loadError

// The common mapping by its values in a file (enabled: an error has its text), or why one is not valid
let private readConfig (enabled: Result<bool, string>) (valueOf: string -> string option): Result<Config, string> =
    let targets =
        let arr = Array.create BUTTON_COUNT Target.NoChange
        let rec parse i =
            if i >= BUTTON_COUNT then
                Ok arr
            else
                let k = buttonKey i
                match valueOf k with
                | None -> parse (i + 1)
                | Some s ->
                    match tryParseTarget s with
                    | Some t ->
                        arr.[i] <- normalizeTarget i t
                        parse (i + 1)
                    | None -> Error(sprintf "Invalid %s value: %s" k s)
        parse 0
    match enabled, targets with
    | Error s, _ -> Error(sprintf "Invalid %s value: %s" KEY_ENABLED s)
    | _, Error msg -> Error msg
    | Ok en, Ok targets ->
        match (if en then validateWithConsumed None targets else None) with
        | Some err -> Error err
        | None -> Ok { enabled = en; targets = targets }

let internal parseProperties (p: Properties.Properties): Result<Config, string> =
    let enabled =
        match p.GetPropertyOption KEY_ENABLED with
        | None -> Ok false
        | Some s ->
            match Boolean.TryParse(s) with
            | true, b -> Ok b
            | false, _ -> Error s
    readConfig enabled p.GetPropertyOption

let load (): unit =
    let path = getFilePath ()
    try
        let p = Properties.Properties()
        p.Load(path, true)
        match parseProperties p with
        | Error msg ->
            Debug.WriteLine("Remap.load invalid: " + msg)
            setConfigInternal (defaultConfig ())
            loadError <- Some(InvalidFile msg)
        | Ok config ->
            setConfigInternal config
            loadError <- None
    with
        | :? FileNotFoundException | :? DirectoryNotFoundException ->
            setConfigInternal (defaultConfig ())
            loadError <- None
        | e ->
            Debug.WriteLine("Remap.load error: " + e.ToString())
            setConfigInternal (defaultConfig ())
            loadError <- Some(ReadError e)

// The mappings in the settings document (Settings): not used yet but by the tests, in place of the files

let internal readCommonIn (root: JsonObject): Result<Config, string> =
    readConfig (Settings.getRemapEnabled root) (Settings.getRemapText root)

// Of a device of the document (Settings.getDevices), and whether it is not remapped as it is not valid.
// enabled: whether the common mapping is on.
let internal readDeviceIn (enabled: bool) (device: JsonObject): struct (Choice * Target[] * bool) =
    let struct (choice, targets, hasInvalidValue) = readDevice (Settings.getDeviceText device)
    struct (choice, targets, isInvalidMapping enabled targets hasInvalidValue)

// All the values of the common mapping, and those of a device: what was not valid is replaced
let internal writeCommonIn (root: JsonObject) (config: Config): unit =
    Settings.setRemapEnabled root config.enabled
    normalizeTargets config.targets |> Array.iteri (fun i t -> Settings.setRemapText root (buttonKey i) (targetValue t))

let internal writeDeviceIn (root: JsonObject) (change: DeviceChange): unit =
    Settings.setDeviceRemap root change.id (valuesOfDevice change)

// Why changes cannot be applied, each with the ID of its device (None: the common mapping). Those not
// changed are not looked at (one may be stopped by the trigger: it stays so), but when remapping is
// turned on: all of them then, except a device whose values in the file are not valid (it stays stopped).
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
        [ if enabling || changes.IsEmpty || normalizeTargets config.targets <> maps.common.targets then
            match validate config.targets with
            | Some msg -> yield None, msg
            | None -> ()
          for id, targets in own do
            match validateWithConsumed (consumedOf id) targets with
            | Some msg -> yield Some id, msg
            | None -> () ]

let private storeCommon (config: Config): Result<unit, exn> =
    let p = Properties.Properties()
    p.SetBool(KEY_ENABLED, config.enabled)
    for i in 0 .. BUTTON_COUNT - 1 do
        p.[buttonKey i] <- targetValue config.targets.[i]
    try
        p.Store(getFilePath ())
        Ok ()
    with e ->
        Debug.WriteLine("Remap.storeCommon error: " + e.ToString())
        Error e

// The changes stored, and in use once they are: what is in use is always what is in the files. The file
// of the devices first: the common one first could turn remapping on with the mappings of the devices as
// they were before. If only it could be written, the changes of the devices are used with the common
// mapping as it was.
let apply (config: Config) (changes: DeviceChange list): Result<unit, ApplyError> =
    let normalized = normalizeConfig config
    match validateChanges normalized changes with
    | (_, msg) :: _ -> Error(ApplyError.Refused msg)
    | [] ->
        let entries =
            if changes.IsEmpty then None
            else
                Some(changes |> List.fold (fun entries c -> DeviceSettings.withSettings deviceKeys c.id (linesOfDevice c) entries)
                                          (DeviceSettings.getEntries ()))
        match entries |> Option.map DeviceSettings.tryStore with
        | Some(Error e) -> Error(ApplyError.DevicesNotStored e)
        | _ ->
            let current = State.Maps.common
            // Not written if only the devices have changed
            if entries.IsSome && normalized = current then
                applyInternal current entries
                Ok ()
            else
                match storeCommon normalized with
                | Ok () ->
                    applyInternal normalized entries
                    loadError <- None
                    Ok ()
                | Error e ->
                    if entries.IsSome then applyInternal current entries
                    Error(ApplyError.CommonNotStored(e, entries.IsSome))

module internal ForTests =
    let reset () =
        State.ConsumedButton <- -1
        // As at a start (Harness.reset then releases what an earlier test held: Ctx.inputLost)
        setConfigInternal (defaultConfig ())
        loadError <- None

    let setConfig (config: Config) =
        let normalized = normalizeConfig config
        match validateConfig normalized with
        | Some err -> raise (ArgumentException(err))
        | None ->
            // As Apply in the dialog
            applyInternal normalized None
            loadError <- None

    // Only the common mapping
    let applyAndSave (config: Config): Result<unit, exn> =
        match apply config [] with
        | Ok () -> Ok ()
        | Error(ApplyError.Refused msg) -> Error(ArgumentException(msg))
        | Error(ApplyError.DevicesNotStored e | ApplyError.CommonNotStored(e, _)) -> Error e
