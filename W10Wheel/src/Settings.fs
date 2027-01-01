module Settings

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// All the settings in one file (.W10Wheel.json), shared with the Java and Rust versions: the profiles,
// each with its settings and its three lists of programs, and the button remapping and the settings of
// the devices, common to them. Read whole into a document (JsonObject), in which only what the user
// changes is written: what is not known here (e.g. of a newer version), or not valid, stays as it was
// read. What is not in it has its default value.
//
// The document is used on the UI thread only: the hooks have the values made of it.
//
// How the values are read must be the same in the three versions: they share the samples of the tests
// (W10Wheel.Tests/settings-samples).

open System
open System.Collections.Generic
open System.Diagnostics
open System.Globalization
open System.IO
open System.Text
open System.Text.Encodings.Web
open System.Text.Json
open System.Text.Json.Nodes

let VERSION = 1

// Why the file cannot be read: nothing is stored until it can (it would lose what the file has). path:
// the file, or that of an older version (OldSettings).
type LoadError =
    | NewerVersion
    | NotRead of path: string * error: exn

// JSON values

// None: not there. null is a value (not valid for any setting): it is kept as another one.
let private get (o: JsonObject) (name: string): JsonNode option =
    let mutable node: JsonNode = null
    if o.TryGetPropertyValue(name, &node) then Some node else None

let private kindOf (node: JsonNode): JsonValueKind =
    if isNull node then JsonValueKind.Null else node.GetValueKind()

let private tryBool (node: JsonNode): bool option =
    match kindOf node with
    | JsonValueKind.True -> Some true
    | JsonValueKind.False -> Some false
    | _ -> None

// The numbers from their JSON text: a value read from the file and one made here (JsonValue.Create) are
// not converted to the same types by GetValue
let private tryInt (node: JsonNode): int option =
    if kindOf node <> JsonValueKind.Number then
        None
    else
        // Neither "1.0" nor "1e2"
        match Int32.TryParse(node.ToJsonString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) with
        | true, n -> Some n
        | _ -> None

let private tryDouble (node: JsonNode): double option =
    if kindOf node <> JsonValueKind.Number then
        None
    else
        match Double.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture) with
        | true, d when Double.IsFinite d -> Some d
        | _ -> None

let private tryText (node: JsonNode): string option =
    if kindOf node = JsonValueKind.String then Some(node.GetValue<string>()) else None

// A string as it is, another value as in the file: for the names looked up in a list, in which the
// latter never is
let private anyText (node: JsonNode): string =
    match tryText node with
    | Some s -> s
    | None -> if isNull node then "null" else node.ToJsonString()

let private asObject (node: JsonNode): JsonObject option =
    match node with
    | :? JsonObject as o -> Some o
    | _ -> None

let private asArray (node: JsonNode): JsonArray option =
    match node with
    | :? JsonArray as a -> Some a
    | _ -> None

// The object of a name, made if it is not there
let private objectIn (parent: JsonObject) (name: string): JsonObject =
    match get parent name |> Option.bind asObject with
    | Some o -> o
    | None ->
        let o = JsonObject()
        parent.[name] <- o
        o

// The settings of a profile

[<RequireQualifiedAccess>]
type Value =
    | Bool of bool
    | Int of int
    | Text of string

let private nodeOf (value: Value): JsonNode =
    match value with
    | Value.Bool b -> JsonValue.Create b
    | Value.Int n -> JsonValue.Create n
    | Value.Text s -> JsonValue.Create s

// What some default values depend on (fixed ones in the tests)
type Machine = { language: string; windowsDir: string }

[<NoComparison; NoEquality>]
type Rule =
    | OnOff
    | Range of low: int * up: int
    // The name of a choice as it is stored, None if it is not one: some have another name, which was
    // stored by older versions
    | Choice of (string -> string option)

[<NoComparison; NoEquality>]
type Item = { name: string; rule: Rule; defaultValue: Machine -> Value }

let items: Item[] =
    let onOff name b = { name = name; rule = OnOff; defaultValue = (fun _ -> Value.Bool b) }
    let number name low up n = { name = name; rule = Range(low, up); defaultValue = (fun _ -> Value.Int n) }
    let choice name (nameOf: string -> string) (s: string) =
        let tryNameOf text =
            try Some(nameOf text)
            with :? ArgumentException | :? KeyNotFoundException -> None
        { name = name; rule = Choice tryNameOf; defaultValue = (fun _ -> Value.Text s) }
    let oneOf (names: string list) (s: string) =
        if List.contains s names then s else raise (ArgumentException s)
    [| choice DataID.firstTrigger (fun s -> (Mouse.getTriggerOfStr s).Name) "RightDragTrigger"
       choice DataID.accelMultiplier (oneOf [ DataID.M5; DataID.M6; DataID.M7; DataID.M8; DataID.M9 ]) DataID.M5
       choice DataID.processPriority (fun s -> (ProcessPriority.getPriority s).Name) DataID.AboveNormal
       choice DataID.targetVKCode (fun s -> Keyboard.getName (Keyboard.getVKCode s)) DataID.VK_NONCONVERT
       choice DataID.vhAdjusterMethod (oneOf [ DataID.Fixed; DataID.Switching ]) DataID.Switching
       { choice DataID.uiLanguage (oneOf [ DataID.English; DataID.Japanese ]) "" with
           defaultValue = (fun m -> Value.Text m.language) }
       choice DataID.notchSoundType (fun s -> (NotchSound.getKindOfName s).Name) DataID.Ratchet

       onOff DataID.realWheelMode false
       onOff DataID.cursorChange true
       onOff DataID.horizontalScroll true
       onOff DataID.reverseScroll false
       onOff DataID.reverseHorizontalScroll false
       onOff DataID.quickFirst false
       onOff DataID.quickTurn false
       onOff DataID.accelTable true
       onOff DataID.customAccelTable false
       onOff DataID.draggedLock false
       onOff DataID.swapScroll false
       onOff DataID.sendMiddleClick false
       onOff DataID.keyboardHook false
       onOff DataID.vhAdjusterMode false
       onOff DataID.firstPreferVertical true
       onOff DataID.adminCheck true
       onOff DataID.notchSound false
       onOff DataID.inertialScroll false
       onOff DataID.ignoreDragWithShift false
       onOff DataID.ignoreDragWithCtrl false
       onOff DataID.ignoreDragWithAlt false
       onOff DataID.ignoreDragWithWin false
       onOff DataID.reinstallHooks true

       number DataID.pollTimeout 50 500 200
       number DataID.scrollLocktime 150 500 200
       number DataID.verticalThreshold 0 500 0
       number DataID.horizontalThreshold 0 500 75
       number DataID.verticalScrollSpeed ProgramSettings.SPEED_LOW ProgramSettings.SPEED_UP 100
       number DataID.horizontalScrollSpeed ProgramSettings.SPEED_LOW ProgramSettings.SPEED_UP 100
       number DataID.wheelDelta 10 500 120
       number DataID.vWheelMove 10 500 60
       number DataID.hWheelMove 10 500 60
       number DataID.firstMinThreshold 1 10 5
       number DataID.switchingThreshold 10 500 50
       number DataID.notchSoundVolume 1 100 50
       number DataID.inertialScrollStrength 1 10 5
       number DataID.dragThreshold 0 500 3 |]

// The custom table, not an item: its two arrays are read together
let private CUSTOM_KEYS = [ DataID.customAccelThreshold; DataID.customAccelMultiplier ]

let private readValue (rule: Rule) (node: JsonNode): Value option =
    match rule with
    | OnOff -> tryBool node |> Option.map Value.Bool
    | Range(low, up) -> tryInt node |> Option.filter (fun n -> n >= low && n <= up) |> Option.map Value.Int
    | Choice nameOf -> tryText node |> Option.bind nameOf |> Option.map Value.Text

let private SETTINGS = "settings"
let private PROFILES = "profiles"

// The value used, of an item: the default one if it is not set, or not valid
let valueOf (machine: Machine) (profile: JsonObject option) (item: Item): Value =
    profile
    |> Option.bind (fun p -> get p SETTINGS) |> Option.bind asObject
    |> Option.bind (fun settings -> get settings item.name)
    |> Option.bind (readValue item.rule)
    |> Option.defaultWith (fun () -> item.defaultValue machine)

type CustomTableError =
    | OneMissing
    | NotNumbers
    | LengthsDiffer
    | ThresholdsInvalid
    | MultipliersInvalid

type CustomTable =
    | NotWritten
    | Invalid of CustomTableError
    | Table of thresholds: int[] * multipliers: double[]

// Why a custom table cannot be used: the thresholds are looked up in ascending order
// (Windows.getNearestIndex), and a multiplier that is not a number (NaN, Infinity) would make the delta
// invalid
let checkCustomTable (thresholds: int[]) (multipliers: double[]): CustomTableError option =
    let isAscending = thresholds |> Array.pairwise |> Array.forall (fun (a, b) -> a < b)
    if thresholds.Length <> multipliers.Length then Some LengthsDiffer
    elif not (thresholds |> Array.forall (fun n -> n >= 0) && isAscending) then Some ThresholdsInvalid
    elif not (multipliers |> Array.forall (fun d -> Double.IsFinite d && d >= 0.0)) then Some MultipliersInvalid
    else None

let private customNodes (profile: JsonObject option): JsonNode option list =
    let settings = profile |> Option.bind (fun p -> get p SETTINGS) |> Option.bind asObject
    CUSTOM_KEYS |> List.map (fun key -> settings |> Option.bind (fun s -> get s key))

let getCustomTable (profile: JsonObject option): CustomTable =
    // None: not an array, or one of its values is not a number (of the type)
    let numbers (tryNumber: JsonNode -> 'a option) (node: JsonNode): 'a[] option =
        asArray node |> Option.bind (fun a ->
            let ns = a |> Seq.map tryNumber |> Array.ofSeq
            if Array.forall Option.isSome ns then Some(Array.choose id ns) else None)
    match customNodes profile with
    | [ Some ts; Some ms ] ->
        match numbers tryInt ts, numbers tryDouble ms with
        | Some [||], Some [||] -> NotWritten
        | Some ts, Some ms ->
            match checkCustomTable ts ms with
            | Some error -> Invalid error
            | None -> Table(ts, ms)
        | _ -> Invalid NotNumbers
    | [ None; None ] -> NotWritten
    | _ -> Invalid OneMissing

// What the dialog that edits the table starts from if it is not valid: the numbers and the texts as they
// are written, another value empty
let getCustomTexts (profile: JsonObject option): string[] * string[] =
    let texts (node: JsonNode option) =
        match node |> Option.bind asArray with
        | None -> [||]
        | Some a ->
            a |> Seq.map (fun n ->
                match kindOf n with
                | JsonValueKind.Number | JsonValueKind.String -> anyText n
                | _ -> "") |> Array.ofSeq
    match customNodes profile with
    | [ ts; ms ] -> texts ts, texts ms
    | _ -> [||], [||]

// The profiles

let DEFAULT_PROFILE = "Default"

// The longest name that a command can send (--sendLoadProp), in UTF-16 code units
let NAME_MAX = 255

let private isDefaultName (name: string) =
    String.Equals(name, DEFAULT_PROFILE, StringComparison.OrdinalIgnoreCase)

// Whether a name is that of a profile: another one in the file (e.g. not possible as an argument) is kept
// as what is not known here
let isProfileName (name: string): bool =
    name = DEFAULT_PROFILE
    || not (String.IsNullOrWhiteSpace name || name.StartsWith("--", StringComparison.Ordinal) || isDefaultName name
            || name.Length > NAME_MAX || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)

let private profilesIn (root: JsonObject): KeyValuePair<string, JsonNode>[] =
    match get root PROFILES |> Option.bind asObject with
    | Some profiles -> profiles |> Seq.filter (fun p -> isProfileName p.Key) |> Array.ofSeq
    | None -> [||]

// Default first (always: with its default values if it is not in the file), then the others in the order
// of their names
let profileNames (root: JsonObject): string[] =
    let others = profilesIn root |> Array.map (fun p -> p.Key) |> Array.filter (fun n -> n <> DEFAULT_PROFILE)
    Array.append [| DEFAULT_PROFILE |] (Array.sortWith Apps.entryOrder others)

// The name of a profile as it is in the file, whatever the case of the one given: the same one first
let findProfile (root: JsonObject) (name: string): string option =
    if isDefaultName name then
        Some DEFAULT_PROFILE
    else
        let names = profileNames root
        names |> Array.tryFind (fun n -> n = name)
        |> Option.orElseWith (fun () -> names |> Array.tryFind (fun n -> Apps.entryComparer.Equals(n, name)))

// None: a profile with nothing set (Default not in the file)
let getProfile (root: JsonObject) (name: string): JsonObject option =
    get root PROFILES |> Option.bind asObject |> Option.bind (fun ps -> get ps name) |> Option.bind asObject

let private profileToChange (root: JsonObject) (name: string): JsonObject =
    objectIn (objectIn root PROFILES) name

let setValue (root: JsonObject) (profile: string) (name: string) (value: Value): unit =
    (objectIn (profileToChange root profile) SETTINGS).[name] <- nodeOf value

let internal setCustomThresholds (root: JsonObject) (profile: string) (thresholds: int[]): unit =
    (objectIn (profileToChange root profile) SETTINGS).[DataID.customAccelThreshold] <-
        JsonArray(thresholds |> Array.map (fun n -> JsonValue.Create n :> JsonNode))

let internal setCustomMultipliers (root: JsonObject) (profile: string) (multipliers: double[]): unit =
    (objectIn (profileToChange root profile) SETTINGS).[DataID.customAccelMultiplier] <-
        JsonArray(multipliers |> Array.map (fun d -> JsonValue.Create d :> JsonNode))

let setCustomTable (root: JsonObject) (profile: string) (thresholds: int[]) (multipliers: double[]): unit =
    setCustomThresholds root profile thresholds
    setCustomMultipliers root profile multipliers

// A copy of another one, with what is not known here
let addProfile (root: JsonObject) (source: string) (name: string): unit =
    let copy =
        match getProfile root source with
        | Some p -> p.DeepClone()
        | None ->
            let p = JsonObject()
            p.[SETTINGS] <- JsonObject()
            p
    (objectIn root PROFILES).[name] <- copy

let removeProfile (root: JsonObject) (name: string): unit =
    get root PROFILES |> Option.bind asObject |> Option.iter (fun ps -> ps.Remove name |> ignore)

// The lists of programs of a profile

let PROGRAMS = "programs"
let EXCLUSIONS = "exclusions"
let HSCROLL = "hscroll"

let private LISTS = [ PROGRAMS; EXCLUSIONS; HSCROLL ]
let private PROGRAM = "program"

let private defaultEntries (machine: Machine) (list: string): string[] =
    if list = HSCROLL then [| Path.Combine(machine.windowsDir, "explorer.exe") |] else [||]

// The entry (Apps) of an element of a list, None if it is not one: ignored, but kept
let private entryOf (list: string) (element: JsonNode): string option =
    (if list = PROGRAMS then asObject element |> Option.bind (fun o -> get o PROGRAM) else Some element)
    |> Option.bind tryText |> Option.map Apps.normalizeEntry |> Option.filter (fun e -> e <> "")

let private sameEntry (a: string) (b: string) = Apps.entryComparer.Equals(a, b)

let private entrySet (entries: string seq) = HashSet<string>(entries, Apps.entryComparer)

let private distinctEntries (entries: string seq): string[] =
    let known = HashSet<string>(Apps.entryComparer)
    entries |> Seq.filter known.Add |> Array.ofSeq

let private arrayOf (profile: JsonObject option) (list: string): JsonArray option =
    profile |> Option.bind (fun p -> get p list) |> Option.bind asArray

// The entries of a list, in its order: the first element of each
let getEntries (machine: Machine) (profile: JsonObject option) (list: string): string[] =
    match arrayOf profile list with
    | Some a -> a |> Seq.choose (entryOf list) |> distinctEntries
    | None -> defaultEntries machine list

let private newElement (list: string) (entry: string): JsonNode =
    let text = JsonValue.Create entry
    if list = PROGRAMS then
        let o = JsonObject()
        o.[PROGRAM] <- text
        o
    else
        text

let private removeElements (a: JsonArray) (isRemoved: JsonNode -> bool): unit =
    for i in a.Count - 1 .. -1 .. 0 do
        if isRemoved a.[i] then a.RemoveAt i

// A list with these entries: the elements of the others removed (with those ignored as they are already
// in), and those not in it added at its end. It is not written if it has only its default entries.
let setEntries (machine: Machine) (root: JsonObject) (profile: string) (list: string) (entries: string[]): unit =
    let current = getEntries machine (getProfile root profile) list
    let wanted = entries |> Seq.map Apps.normalizeEntry |> Seq.filter (fun e -> e <> "") |> distinctEntries
    let wantedSet = entrySet wanted
    if not (wantedSet.SetEquals current) then
        let p = profileToChange root profile
        let a =
            match arrayOf (Some p) list with
            | Some a -> a
            // The default entries where they are in these, which may not be the first (OldSettings)
            | None ->
                let a = JsonArray()
                p.[list] <- a
                a
        removeElements a (fun element ->
            match entryOf list element with
            | Some e -> not (wantedSet.Contains e)
            | None -> false)
        let kept = entrySet (Seq.choose (entryOf list) a)
        for e in wanted do
            if not (kept.Contains e) then a.Add(newElement list e)
        let defaults, now = defaultEntries machine list, getEntries machine (Some p) list
        let isDefault = now.Length = defaults.Length && Array.forall2 sameEntry now defaults
        if isDefault && a |> Seq.forall (fun element -> (entryOf list element).IsSome) then
            p.Remove list |> ignore

let private readOverrides (o: JsonObject): ProgramSettings.Overrides =
    let onOff name = get o name |> Option.bind tryBool
    let speed name =
        get o name |> Option.bind tryInt
        |> Option.filter (fun n -> n >= ProgramSettings.SPEED_LOW && n <= ProgramSettings.SPEED_UP)
    { horizontalScroll = onOff DataID.horizontalScroll
      verticalScrollSpeed = speed DataID.verticalScrollSpeed
      horizontalScrollSpeed = speed DataID.horizontalScrollSpeed
      inertialScroll = onOff DataID.inertialScroll
      realWheelMode = onOff DataID.realWheelMode }

// The elements of each program: the first one, and those after it. Of all of them at once: the list may be
// long, and is looked through at each store.
let private elementsByEntry (profile: JsonObject option): Dictionary<string, List<JsonObject>> =
    let byEntry = Dictionary<string, List<JsonObject>>(Apps.entryComparer)
    for element in Option.toList (arrayOf profile PROGRAMS) |> Seq.collect id do
        match entryOf PROGRAMS element, asObject element with
        | Some e, Some o ->
            match byEntry.TryGetValue e with
            | true, elements -> elements.Add o
            | _ -> byEntry.[e] <- List<JsonObject>([ o ])
        | _ -> ()
    byEntry

// The settings of the programs that have some of their own
let getPrograms (machine: Machine) (profile: JsonObject option): (string * ProgramSettings.Overrides)[] =
    let elements = elementsByEntry profile
    getEntries machine profile PROGRAMS |> Array.map (fun e -> e, readOverrides elements.[e].[0])

// Only those that change are written. The elements of the same program after its first one are removed:
// they would be used once the first one is not there any more.
let private setOverrides (elements: List<JsonObject>) (overrides: ProgramSettings.Overrides): unit =
    let first = elements.[0]
    let current = readOverrides first
    let set (name: string) (toValue: 'a -> Value) (before: 'a option) (after: 'a option) =
        if before <> after then
            match after with
            | Some v -> first.[name] <- nodeOf (toValue v)
            | None -> first.Remove name |> ignore
    if overrides <> current then
        set DataID.horizontalScroll Value.Bool current.horizontalScroll overrides.horizontalScroll
        set DataID.verticalScrollSpeed Value.Int current.verticalScrollSpeed overrides.verticalScrollSpeed
        set DataID.horizontalScrollSpeed Value.Int current.horizontalScrollSpeed overrides.horizontalScrollSpeed
        set DataID.inertialScroll Value.Bool current.inertialScroll overrides.inertialScroll
        set DataID.realWheelMode Value.Bool current.realWheelMode overrides.realWheelMode
        for o in Seq.skip 1 elements do o.Parent.AsArray().Remove o |> ignore

// The list of the programs, and the settings of each
let setPrograms (machine: Machine) (root: JsonObject) (profile: string) (programs: (string * ProgramSettings.Overrides)[]): unit =
    setEntries machine root profile PROGRAMS (Array.map fst programs)
    let elements = elementsByEntry (getProfile root profile)
    for entry, overrides in programs do
        match elements.TryGetValue entry with
        | true, elements -> setOverrides elements overrides
        | _ -> ()

// The settings and the lists of a profile back to their default values: the language and the numbers of
// the custom table are kept, and what is not known here in the settings
let resetProfile (root: JsonObject) (name: string): unit =
    getProfile root name |> Option.iter (fun p ->
        get p SETTINGS |> Option.bind asObject |> Option.iter (fun settings ->
            for item in items do
                if item.name <> DataID.uiLanguage then settings.Remove item.name |> ignore)
        for list in LISTS do p.Remove list |> ignore)

// The common mapping of the buttons (Remap), and the settings of the devices

let BUTTONS = [| "left"; "right"; "middle"; "x1"; "x2" |]

let private REMAP = "remap"
let private ENABLED = "enabled"
let private DEVICES = "devices"
let private ID = "id"
let private SCROLL = "scroll"

// The keys of the mapping of a device
let DEVICE_REMAP_KEYS: string list = REMAP :: List.ofArray BUTTONS

// Whether the common mapping is on (an error if the value is not valid), and the text of the target of a
// button (None: not set)
let getRemapEnabled (root: JsonObject): Result<bool, string> =
    match get root REMAP |> Option.bind asObject |> Option.bind (fun o -> get o ENABLED) with
    | None -> Ok false
    | Some node ->
        match tryBool node with
        | Some b -> Ok b
        | None -> Error(anyText node)

let getRemapText (root: JsonObject) (button: string): string option =
    get root REMAP |> Option.bind asObject |> Option.bind (fun o -> get o button) |> Option.map anyText

let setRemapEnabled (root: JsonObject) (b: bool): unit =
    (objectIn root REMAP).[ENABLED] <- JsonValue.Create b

let setRemapText (root: JsonObject) (button: string) (target: string): unit =
    (objectIn root REMAP).[button] <- JsonValue.Create target

let private sameId (a: string) (b: string) = String.Equals(a, b, StringComparison.OrdinalIgnoreCase)

let private idOf (element: JsonNode): string option =
    asObject element |> Option.bind (fun o -> get o ID) |> Option.bind tryText
    |> Option.filter (fun id -> not (String.IsNullOrWhiteSpace id))

// A device with a setting known here: another one is ignored
let private isUsedDevice (element: JsonNode): bool =
    (idOf element).IsSome
    && SCROLL :: DEVICE_REMAP_KEYS |> List.exists (fun key -> element.AsObject().ContainsKey key)

let private devicesIn (root: JsonObject): JsonArray option = get root DEVICES |> Option.bind asArray

// The devices with some settings, each by its hardware ID, in their order: the first element of each
let getDevices (root: JsonObject): (string * JsonObject)[] =
    let known = HashSet<string>(StringComparer.OrdinalIgnoreCase)
    match devicesIn root with
    | None -> [||]
    | Some a ->
        [| for element in a do
            if isUsedDevice element then
                let id = (idOf element).Value
                if known.Add id then yield id, element.AsObject() |]

// Whether W10Wheel is used with a device (its triggers and its mapping work): true if it is not set, or not
// valid
let isScroll (device: JsonObject): bool =
    get device SCROLL |> Option.bind tryBool |> Option.defaultValue true

let getDeviceText (device: JsonObject) (key: string): string option =
    get device key |> Option.map anyText

// Settings of a device (keys) replaced by others (values). Written in its element: the first one used,
// else the first of those ignored (a newer version, which knows what they have, would use it, not one
// added after it), else a new one. The others used are removed: the next one would be used instead of the
// first once it is not there any more. An element with nothing left but its ID is removed.
let private setDevice (root: JsonObject) (id: string) (keys: string list) (values: (string * Value) list): unit =
    let elements =
        match devicesIn root with
        | Some a -> a |> Seq.filter (fun e -> match idOf e with Some i -> sameId i id | None -> false) |> List.ofSeq
        | None -> []
    let used, ignored = elements |> List.partition isUsedDevice
    let device =
        match used @ ignored with
        | _ when used.IsEmpty && values.IsEmpty -> None
        | first :: _ -> Some(first.AsObject())
        | [] ->
            let a =
                match devicesIn root with
                | Some a -> a
                | None ->
                    let a = JsonArray()
                    root.[DEVICES] <- a
                    a
            let o = JsonObject()
            o.[ID] <- JsonValue.Create id
            a.Add(o :> JsonNode)
            Some o
    device |> Option.iter (fun o ->
        for key in keys do
            if not (values |> List.exists (fun (k, _) -> k = key)) then o.Remove key |> ignore
        for (key: string, value) in values do o.[key] <- nodeOf value
        let a = o.Parent.AsArray()
        for other in used |> List.skip (min 1 used.Length) do a.Remove other |> ignore
        if o.Count = 1 then a.Remove o |> ignore
        if a.Count = 0 then root.Remove DEVICES |> ignore)

// The default is not written
let setScroll (root: JsonObject) (id: string) (b: bool): unit =
    let current = getDevices root |> Array.tryFind (fun (i, _) -> sameId i id) |> Option.map (snd >> isScroll)
    if defaultArg current true <> b then
        setDevice root id [ SCROLL ] (if b then [] else [ SCROLL, Value.Bool false ])

let setDeviceRemap (root: JsonObject) (id: string) (values: (string * string) list): unit =
    setDevice root id DEVICE_REMAP_KEYS (values |> List.map (fun (key, text) -> key, Value.Text text))

// Whatever is set for it here: its elements ignored stay
let removeDevice (root: JsonObject) (id: string): unit =
    devicesIn root |> Option.iter (fun a ->
        removeElements a (fun e -> isUsedDevice e && sameId (idOf e).Value id)
        if a.Count = 0 then root.Remove DEVICES |> ignore)

// The document

let private VERSION_KEY = "version"

let newDocument (): JsonObject =
    let root = JsonObject()
    root.[VERSION_KEY] <- JsonValue.Create VERSION
    root

// The texts (e.g. Japanese) as they are, not as \uXXXX (nor "&" and "'": it is not put in HTML)
let private writeOptions =
    JsonSerializerOptions(WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping)

let toText (root: JsonObject): string = root.ToJsonString writeOptions

// A key twice would be an error later, when its object is used
let private readOptions = JsonDocumentOptions(AllowDuplicateProperties = false)

// The parts must be objects or arrays: the whole file is not read otherwise. A profile without a name of
// one is not looked at.
let private checkParts (root: JsonObject): unit =
    let check (isPart: JsonNode -> bool) (o: JsonObject) (name: string) =
        match get o name with
        | Some node when not (isPart node) -> raise (FormatException(sprintf "Not valid: %s" name))
        | _ -> ()
    let isObject node = (asObject node).IsSome
    let isArray node = (asArray node).IsSome
    check isObject root REMAP
    check isArray root DEVICES
    check isObject root PROFILES
    for profile in profilesIn root do
        match asObject profile.Value with
        | None -> raise (FormatException(sprintf "Not valid: %s" profile.Key))
        | Some p ->
            check isObject p SETTINGS
            for list in LISTS do check isArray p list

// The document of a text: path is for its error
let parse (path: string) (text: string): Result<JsonObject, LoadError> =
    try
        match asObject (JsonNode.Parse(text, Nullable(), readOptions)) with
        | None -> raise (FormatException "Not a JSON object")
        | Some root ->
            let version =
                get root VERSION_KEY |> Option.filter (fun node -> kindOf node = JsonValueKind.Number)
                |> Option.bind (fun node ->
                    match Int64.TryParse(node.ToJsonString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) with
                    | true, n -> Some n
                    | _ -> None)
            match version with
            | Some n when n > int64 VERSION -> Error NewerVersion
            | Some n when n = int64 VERSION ->
                checkParts root
                // Some texts are not valid only when they are used (half of a surrogate pair)
                toText root |> ignore
                Ok root
            | _ -> raise (FormatException "Not valid: version")
    with e -> Error(NotRead(path, e))

// The file

// The folder of the settings: the user's profile (mutable: the tests use a folder of their own)
let mutable USER_DIR = Environment.GetFolderPath Environment.SpecialFolder.UserProfile

let getPath (): string = Path.Combine(USER_DIR, sprintf ".%s.json" AppDef.PROGRAM_NAME)

let mutable private document = newDocument ()
// Read, and not failed to be since: only then it is stored
let mutable private loaded = false
// Read once: the document is what the file had then (else it has the default values only)
let mutable private everLoaded = false
let mutable private loadError: LoadError option = None
let mutable private storeError: exn option = None
// How many times the file was written, for the dialogs: whether it could be since an error
let mutable private writes = 0
// The text of the document as it was read or stored, not that of the file (another version writes the same
// values in another way). None: not stored yet (made of the files of an older version).
let mutable private stored: string option = Some(toText document)

let getDocument (): JsonObject = document
let getLoadError (): LoadError option = loadError
let getStoreError (): exn option = storeError
let getWrites (): int = writes
let isEverLoaded (): bool = everLoaded
// Also the changes made while the file cannot be read
let isUnstored (): bool = stored <> Some(toText document)

let private readWith (readBytes: string -> byte[] option): Result<JsonObject option, LoadError> =
    let path = getPath ()
    try
        match readBytes path with
        | None -> Ok None
        | Some bytes -> parse path (AtomicFile.decode bytes) |> Result.map Some
    with e -> Error(NotRead(path, e))

// The settings of the files of an older version, None if there are none (OldSettings.migrate)
type Migrate = unit -> Result<JsonObject option, LoadError>

// The document as load would read it, but nothing is written, renamed or kept: before the lock of the
// second instance (e.g. the language of its error)
let peek (migrate: Migrate): Result<JsonObject, LoadError> =
    match readWith AtomicFile.read with
    | Ok None -> migrate () |> Result.map (Option.defaultWith newDocument)
    | Ok(Some root) -> Ok root
    | Error e -> Error e

// Writes the document if it has changed since it was read or stored. If it cannot be written: with the
// next change.
let store (): unit =
    if loaded then
        let text = toText document
        if stored <> Some text then
            try
                AtomicFile.write (getPath ()) (Encoding.UTF8.GetBytes text)
                writes <- writes + 1
                stored <- Some text
                storeError <- None
            with e ->
                Debug.WriteLine("Settings.store: " + e.Message)
                storeError <- Some e
        else
            // As stored (e.g. a change that could not be stored, undone)
            storeError <- None

// A change that is made only if it can be stored, with what could not be before. The document is another
// one then.
let tryStore (change: JsonObject -> unit): Result<unit, exn> =
    try
        if not loaded then raise (IOException "The settings file has not been read")
        let changed = document.DeepClone().AsObject()
        change changed
        let text = toText changed
        if stored <> Some text then
            AtomicFile.write (getPath ()) (Encoding.UTF8.GetBytes text)
            writes <- writes + 1
        document <- changed
        stored <- Some text
        storeError <- None
        Ok ()
    with e ->
        Debug.WriteLine("Settings.tryStore: " + e.Message)
        Error e

// At startup (after the lock) and at a Reload. If it cannot be read: the document stays (that of the
// default values at startup), not stored until it can. None of the files: nothing is written before the
// first change.
let load (migrate: Migrate): Result<unit, LoadError> =
    let read =
        readWith (fun path ->
            // Before the files of an older version are looked for: the backup has the last settings
            AtomicFile.recover path
            AtomicFile.read path)
    let set root text =
        document <- root
        stored <- text
        loaded <- true
        everLoaded <- true
        loadError <- None
        storeError <- None
        Ok ()
    let fail e =
        loaded <- false
        loadError <- Some e
        Error e
    match read with
    | Error e -> fail e
    | Ok(Some root) ->
        AtomicFile.deleteBackup (getPath ())
        set root (Some(toText root))
    | Ok None ->
        match migrate () with
        | Error e -> fail e
        | Ok None ->
            let root = newDocument ()
            set root (Some(toText root))
        | Ok(Some root) ->
            let res = set root None
            store ()
            res

// For the tests (W10Wheel.Tests)
module internal ForTests =
    // As before the first load
    let reset () =
        document <- newDocument ()
        loaded <- false
        everLoaded <- false
        loadError <- None
        storeError <- None
        stored <- Some(toText document)
