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
        Some "Left/Right button is assigned only to the scroll trigger"
    | false, false -> Some "Left and Right buttons are not assigned"
    | false, true -> Some "Left button is not assigned"
    | true, false -> Some "Right button is not assigned"

let validateForTrigger (trigger: Mouse.Trigger) (targets: Target[]): string option =
    validateWithConsumed (consumedButtonOfTrigger trigger) targets

let getFilePath (): string =
    Path.Combine(Properties.USER_DIR, sprintf "%s.remap" Properties.PROP_NAME)

let private stateLock = new Object()

type private State() =
    [<VolatileField>] static let mutable currentConfig = defaultConfig ()
    [<VolatileField>] static let mutable hasActiveMapping = false
    [<VolatileField>] static let mutable consumedButton = -1
    [<VolatileField>] static let mutable suspendedByTriggerConflict = false
    // A mapping has been active since the start (see isUnused): never reset, a button pressed then
    // may still be held as remapped
    [<VolatileField>] static let mutable everActive = false

    static member EverActive
        with get() = everActive
        and set b = everActive <- b

    static member CurrentConfig
        with get() = currentConfig
        and set v = currentConfig <- v

    static member HasActiveMapping
        with get() = hasActiveMapping
        and set b = hasActiveMapping <- b

    static member ConsumedButton
        with get() = consumedButton
        and set b = consumedButton <- b

    static member SuspendedByTriggerConflict
        with get() = suspendedByTriggerConflict
        and set b = suspendedByTriggerConflict <- b

let private currentConsumed (): int option =
    let b = State.ConsumedButton
    if b >= 0 then Some b else None

let validate (targets: Target[]): string option =
    validateWithConsumed (currentConsumed ()) targets

let validateConfig (config: Config): string option =
    if not config.enabled then None else validate config.targets

let mutable private loadError: LoadError option = None
let mutable private storeError: exn option = None

let private recomputeActive () =
    let cfg = State.CurrentConfig
    let hasMapping = cfg.enabled && Array.exists ((<>) Target.NoChange) cfg.targets
    let conflict = hasMapping && (validateWithConsumed (currentConsumed ()) cfg.targets).IsSome
    State.SuspendedByTriggerConflict <- conflict
    let active = hasMapping && not conflict
    // Before the mapping is seen active (the hook reads isUnused first)
    if active then State.EverActive <- true
    State.HasActiveMapping <- active

let private setConfigInternal (cfg: Config) =
    let normalized =
        { enabled = cfg.enabled
          targets = normalizeTargets cfg.targets }
    State.CurrentConfig <- normalized
    recomputeActive ()

let setScrollTrigger (trigger: Mouse.Trigger): unit =
    lock stateLock (fun () ->
        State.ConsumedButton <- consumedButtonOfTrigger trigger |> Option.defaultValue -1
        recomputeActive ())

let isSuspendedByTriggerConflict (): bool =
    State.SuspendedByTriggerConflict

// No mapping has been active since the start (e.g. remapping never enabled): no button can be held
// as remapped, so the hook passes the events as before remapping existed (Dispatcher.procMouse)
let isUnused (): bool =
    not State.EverActive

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
            try
                p.Store(getFilePath ())
                setConfigInternal normalized
                loadError <- None
                storeError <- None
                Ok ()
            with e ->
                Debug.WriteLine("Remap.applyAndSave error: " + e.ToString())
                storeError <- Some e
                Error e)

module internal ForTests =
    let reset () =
        lock stateLock (fun () ->
            State.ConsumedButton <- -1
            setConfigInternal (defaultConfig ())
            // As at a start (Harness.reset then releases what an earlier test held: Ctx.inputLost)
            State.EverActive <- false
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
                setConfigInternal normalized
                loadError <- None
                storeError <- None)
