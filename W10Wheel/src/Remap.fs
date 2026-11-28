module Remap

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.Diagnostics
open System.IO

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

[<Literal>]
let private KEY_ENABLED = "enabled"

let private buttonKeys = [| "left"; "right"; "middle"; "x1"; "x2" |]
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

let private tryParseTarget (raw: string): Target option =
    let s = raw.Trim()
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

let private stateLock = new Object()

type private State() =
    [<VolatileField>] static let mutable currentConfig = defaultConfig ()
    [<VolatileField>] static let mutable hasActiveMapping = false
    [<VolatileField>] static let mutable consumedButton = -1
    // The button the trigger takes while it suspends the mapping (-1: not suspended), kept with
    // the state so that the paused message names the button that suspended it
    [<VolatileField>] static let mutable suspendedByButton = -1

    static member CurrentConfig
        with get() = currentConfig
        and set v = currentConfig <- v

    static member HasActiveMapping
        with get() = hasActiveMapping
        and set b = hasActiveMapping <- b

    static member ConsumedButton
        with get() = consumedButton
        and set b = consumedButton <- b

    static member SuspendedByButton
        with get() = suspendedByButton
        and set b = suspendedByButton <- b

let private currentConsumed (): int option =
    let b = State.ConsumedButton
    if b >= 0 then Some b else None

let validate (targets: Target[]): string option =
    validateWithConsumed (currentConsumed ()) targets

let validateConfig (config: Config): string option =
    if not config.enabled then None else validate config.targets

let mutable private loadError: LoadError option = None
let mutable private storeError: exn option = None

// Releases the targets held by remapping and ends their presses (Windows.resetRemapState, set at
// startup): called when the mapping is applied, or is turned on or off by a trigger change. The
// presses in progress are not continued with the new mapping.
let mutable private resetHeld: unit -> unit = ignore
let setResetHeld (f: unit -> unit) = resetHeld <- f

// Whether the mapping is active (HasActiveMapping) changed
let private recomputeActive (): bool =
    let cfg = State.CurrentConfig
    let hasMapping = cfg.enabled && Array.exists ((<>) Target.NoChange) cfg.targets
    let conflict = hasMapping && (validateWithConsumed (currentConsumed ()) cfg.targets).IsSome
    State.SuspendedByButton <- (if conflict then State.ConsumedButton else -1)
    let active = hasMapping && not conflict
    let changed = active <> State.HasActiveMapping
    State.HasActiveMapping <- active
    changed

let private setConfigInternal (cfg: Config) =
    let normalized =
        { enabled = cfg.enabled
          targets = normalizeTargets cfg.targets }
    State.CurrentConfig <- normalized
    recomputeActive () |> ignore

// The mapping applied (Apply in the dialog): the state of remapping is reset, whatever changed. On
// the thread of the message loop, as the hook: no button event is handled in between.
let private applyInternal (cfg: Config) =
    setConfigInternal cfg
    resetHeld ()

// A trigger that conflicts with the mapping turns it off (or a change back on): reset as for Apply
let setScrollTrigger (trigger: Mouse.Trigger): unit =
    lock stateLock (fun () ->
        State.ConsumedButton <- consumedButtonOfTrigger trigger |> Option.defaultValue -1
        if recomputeActive () then resetHeld ())

let isSuspendedByTriggerConflict (): bool =
    State.SuspendedByButton >= 0

// The status text while the trigger suspends the mapping
let getPausedMessage (): string option =
    let b = State.SuspendedByButton
    if b >= 0 then Some(pausedMessage b) else None

// Fast path for the hook thread: no allocation or lock when inactive or non-admin.
let isActive (): bool =
    State.HasActiveMapping && Host.isAdmin ()

let getTarget (button: int): Target =
    if not (isActive ()) then
        Target.NoChange
    else
        let cfg = State.CurrentConfig
        if cfg.enabled && button >= 0 && button < cfg.targets.Length then
            cfg.targets.[button]
        else
            Target.NoChange

let getConfig (): Config =
    let cfg = State.CurrentConfig
    { enabled = cfg.enabled
      targets = Array.copy cfg.targets }

let getLoadError (): LoadError option =
    lock stateLock (fun () -> loadError)

let getStoreError (): exn option =
    lock stateLock (fun () -> storeError)

let load (): unit =
    lock stateLock (fun () ->
        let path = getFilePath ()
        try
            let p = Properties.Properties()
            p.Load(path, true)

            let enabled =
                match p.GetPropertyOption KEY_ENABLED with
                | None -> Ok false
                | Some s ->
                    match Boolean.TryParse(s) with
                    | true, b -> Ok b
                    | false, _ -> Error(sprintf "Invalid %s value: %s" KEY_ENABLED s)

            let targetsRes =
                let arr = Array.create BUTTON_COUNT Target.NoChange
                let rec parse i =
                    if i >= BUTTON_COUNT then
                        Ok arr
                    else
                        let k = buttonKey i
                        match p.GetPropertyOption k with
                        | None -> parse (i + 1)
                        | Some s ->
                            match tryParseTarget s with
                            | Some t ->
                                arr.[i] <- normalizeTarget i t
                                parse (i + 1)
                            | None -> Error(sprintf "Invalid %s value: %s" k s)
                parse 0

            match enabled, targetsRes with
            | Error msg, _ | _, Error msg ->
                Debug.WriteLine("Remap.load invalid: " + msg)
                setConfigInternal (defaultConfig ())
                loadError <- Some(InvalidFile msg)
                storeError <- None
            | Ok en, Ok targets ->
                match (if en then validateWithConsumed None targets else None) with
                | Some err ->
                    Debug.WriteLine("Remap.load invalid mapping: " + err)
                    setConfigInternal (defaultConfig ())
                    loadError <- Some(InvalidFile err)
                    storeError <- None
                | None ->
                    setConfigInternal { enabled = en; targets = targets }
                    loadError <- None
                    storeError <- None
        with
            | :? FileNotFoundException | :? DirectoryNotFoundException ->
                setConfigInternal (defaultConfig ())
                loadError <- None
                storeError <- None
            | e ->
                Debug.WriteLine("Remap.load error: " + e.ToString())
                setConfigInternal (defaultConfig ())
                loadError <- Some(ReadError e)
                storeError <- None)

let applyAndSave (config: Config): Result<unit, exn> =
    lock stateLock (fun () ->
        let normalized =
            { enabled = config.enabled
              targets = normalizeTargets config.targets }
        match validateConfig normalized with
        | Some err -> Error(ArgumentException(err) :> exn)
        | None ->
            let p = Properties.Properties()
            p.SetBool(KEY_ENABLED, normalized.enabled)
            for i in 0 .. BUTTON_COUNT - 1 do
                p.[buttonKey i] <- targetValue normalized.targets.[i]
            let stored =
                try
                    p.Store(getFilePath ())
                    Ok ()
                with e ->
                    Debug.WriteLine("Remap.applyAndSave error: " + e.ToString())
                    storeError <- Some e
                    Error e
            match stored with
            | Ok () ->
                applyInternal normalized
                loadError <- None
                storeError <- None
                Ok ()
            | Error e -> Error e)

module internal ForTests =
    let reset () =
        lock stateLock (fun () ->
            State.ConsumedButton <- -1
            // As at a start (Harness.reset then releases what an earlier test held: Ctx.inputLost)
            setConfigInternal (defaultConfig ())
            loadError <- None
            storeError <- None)

    let setConfig (config: Config) =
        lock stateLock (fun () ->
            let normalized =
                { enabled = config.enabled
                  targets = normalizeTargets config.targets }
            match validateConfig normalized with
            | Some err -> raise (ArgumentException(err))
            | None ->
                // As Apply in the dialog (applyAndSave)
                applyInternal normalized
                loadError <- None
                storeError <- None)
