module OldSettings

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The settings files of the versions before .W10Wheel.json, made a document of (Settings) if it is not
// there: a .properties file and three lists of programs for each profile, and the button remapping. They
// are only read: an older version can still use them.
//
// The settings must work as before: only what is in the files is written in the document, and what is not
// valid there is as not set.

open System
open System.Collections.Generic
open System.Globalization
open System.IO
open System.Text.Json.Nodes
open System.Text.RegularExpressions

// The files: .W10Wheel.<ext> (Default, and the remapping), .W10Wheel.<name>.<ext>

let private PREFIX = "." + AppDef.PROGRAM_NAME

let private pathOf (ext: string) (name: string): string =
    let ofProfile = if name = Settings.DEFAULT_PROFILE then "" else "." + name
    Path.Combine(Settings.USER_DIR, sprintf "%s%s.%s" PREFIX ofProfile ext)

let propertiesPath (name: string): string = pathOf "properties" name
let programsPath (name: string): string = pathOf "programs" name
let exclusionsPath (name: string): string = pathOf "exclusions" name
let hscrollPath (name: string): string = pathOf "hscroll" name
let remapPath (): string = pathOf "remap" Settings.DEFAULT_PROFILE

let private nameRegex = Regex(sprintf @"^%s\.(?!--)(.+)\.properties$" (Regex.Escape PREFIX))

// Those of the files but Default, in the order of their names without case. A file of the name Default,
// whatever its case, was never one of a profile.
let profileNames (): string[] =
    Directory.GetFiles Settings.USER_DIR
    |> Array.choose (fun path ->
        let m = nameRegex.Match(Path.GetFileName path)
        if m.Success then Some m.Groups.[1].Value else None)
    |> Array.filter (fun name -> not (name.Equals(Settings.DEFAULT_PROFILE, StringComparison.OrdinalIgnoreCase)))
    |> Array.sortWith Apps.entryOrder

// key=value: the value can have spaces and "=", the key cannot. The last one of a key; "#" starts a
// comment.
let private lineRegex = Regex(@"^([^\s=]+)\s*=\s*(\S.*)$")

let parseProperties (lines: string[]): Map<string, string> =
    lines
    |> Array.choose (fun line ->
        let m = lineRegex.Match(line.Split('#').[0].Trim())
        if m.Success then Some(m.Groups.[1].Value, m.Groups.[2].Value) else None)
    |> Map.ofArray

// Each program in brackets (the first and the last of its line: a path can have some), then its settings
// (key=value). Not lines of the properties: a path can have "#". A setting not valid (e.g. out of its
// range) is as not set. The settings after a program already in, a line in brackets that is not valid, or
// before the first program, are dropped: never given to another program.
let parsePrograms (lines: string[]): (string * ProgramSettings.Overrides)[] =
    let programs = List<string * Dictionary<string, string>>()
    let known = HashSet<string>(Apps.entryComparer)
    let mutable current: Dictionary<string, string> option = None
    for line in lines do
        let l = line.Trim()
        if l.StartsWith('[') then
            let entry = if l.Length > 2 && l.EndsWith(']') then Apps.normalizeEntry l.[1 .. l.Length - 2] else ""
            current <-
                if entry <> "" && known.Add entry then
                    let values = Dictionary<string, string>()
                    programs.Add((entry, values))
                    Some values
                else
                    None
        else
            match current, l.Split('=', 2) with
            // The last one of a name
            | Some values, [| k; v |] -> values.[k.Trim()] <- v.Trim()
            | _ -> ()
    let valueOf (values: Dictionary<string, string>) (name: string) =
        match values.TryGetValue name with
        | true, v -> Some v
        | _ -> None
    [| for (entry, values) in programs do
        let boolOf name =
            valueOf values name |> Option.bind (fun v ->
                match Boolean.TryParse v with
                | true, b -> Some b
                | _ -> None)
        let speedOf name =
            valueOf values name |> Option.bind (fun v ->
                match Int32.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture) with
                | true, n when n >= ProgramSettings.SPEED_LOW && n <= ProgramSettings.SPEED_UP -> Some n
                | _ -> None)
        entry, { horizontalScroll = boolOf DataID.horizontalScroll
                 verticalScrollSpeed = speedOf DataID.verticalScrollSpeed
                 horizontalScrollSpeed = speedOf DataID.horizontalScrollSpeed
                 inertialScroll = boolOf DataID.inertialScroll
                 realWheelMode = boolOf DataID.realWheelMode } |]

exception private NotReadable of path: string * error: exn

// None: not found. The other errors stop the migration: what is in a file that cannot be read would be
// lost without a word.
let private reading (path: string) (f: unit -> 'a): 'a option =
    try Some(f ())
    with
        | :? FileNotFoundException | :? DirectoryNotFoundException -> None
        | e -> raise (NotReadable(path, e))

let private readProperties (path: string): Map<string, string> option =
    reading path (fun () -> parseProperties (File.ReadAllLines path))

let private tryValue (rule: Settings.Rule) (text: string): Settings.Value option =
    match rule with
    | Settings.OnOff ->
        match Boolean.TryParse text with
        | true, b -> Some(Settings.Value.Bool b)
        | _ -> None
    | Settings.Range(low, up) ->
        match Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture) with
        | true, n when n >= low && n <= up -> Some(Settings.Value.Int n)
        | _ -> None
    // As it is written: Settings reads the same names, and ignores the others
    | Settings.Choice _ -> Some(Settings.Value.Text text)

// The two lines of the custom table, as they are read even if they are not a valid table (the settings
// dialog tells why). Neither if one has something that is not a number: it cannot be written.
let private customTable (p: Map<string, string>): (int[] option * double[] option) option =
    let read (key: string) (number: string -> 'a) =
        p.TryFind key |> Option.map (fun text ->
            text.Split(',') |> Array.map (fun s -> s.Trim()) |> Array.filter (fun s -> s <> "") |> Array.map number)
    try
        let thresholds = read DataID.customAccelThreshold (fun s -> Int32.Parse(s, CultureInfo.InvariantCulture))
        let multipliers = read DataID.customAccelMultiplier (fun s -> Double.Parse(s, CultureInfo.InvariantCulture))
        if multipliers |> Option.exists (Array.exists (Double.IsFinite >> not)) then None
        else Some(thresholds, multipliers)
    with :? FormatException | :? OverflowException -> None

let private migrateProperties (root: JsonObject) (name: string) (p: Map<string, string>): unit =
    let valueOf (item: Settings.Item) = p.TryFind item.name |> Option.bind (tryValue item.rule)
    let itemOf name = Settings.items |> Array.find (fun i -> i.name = name)
    for item in Settings.items do
        // reverseScroll was of both directions before there was one for the horizontal scroll
        let value =
            if item.name = DataID.reverseHorizontalScroll then
                valueOf item |> Option.orElseWith (fun () -> valueOf (itemOf DataID.reverseScroll))
            else
                valueOf item
        value |> Option.iter (Settings.setValue root name item.name)
    customTable p |> Option.iter (fun (thresholds, multipliers) ->
        thresholds |> Option.iter (Settings.setCustomThresholds root name)
        multipliers |> Option.iter (Settings.setCustomMultipliers root name))

let private listFiles (name: string) =
    [ Settings.PROGRAMS, programsPath name
      Settings.EXCLUSIONS, exclusionsPath name
      Settings.HSCROLL, hscrollPath name ]

let private migrateList (machine: Settings.Machine) (root: JsonObject) (name: string) (list: string, path: string): unit =
    reading path (fun () -> File.ReadAllLines path)
    |> Option.iter (fun lines ->
        if list = Settings.PROGRAMS then
            let programs = parsePrograms lines
            Settings.setEntries machine root name list (Array.map fst programs)
            for entry, overrides in programs do Settings.setOverrides root name entry overrides
        else
            Settings.setEntries machine root name list lines)

let private migrateProfile (machine: Settings.Machine) (root: JsonObject) (name: string): unit =
    // An empty one: there is none of its name to copy yet
    Settings.addProfile root name name
    readProperties (propertiesPath name) |> Option.iter (migrateProperties root name)
    listFiles name |> List.iter (migrateList machine root name)

// Not if a value is not valid: remapping was off then too
let private migrateRemap (root: JsonObject): bool =
    match readProperties (remapPath ()) with
    | None -> false
    | Some p ->
        let write (enabled: bool option) (root: JsonObject) =
            enabled |> Option.iter (Settings.setRemapEnabled root)
            for button in Settings.BUTTONS do p.TryFind button |> Option.iter (Settings.setRemapText root button)
        let migrateWith (enabled: bool option) =
            let tried = Settings.newDocument ()
            write enabled tried
            if (Remap.readCommonIn tried).IsOk then write enabled root
        match p.TryFind "enabled" |> Option.map Boolean.TryParse with
        | None -> migrateWith None
        | Some(true, b) -> migrateWith (Some b)
        | Some _ -> ()
        true

// The document made of the files, None if there are none. An error if one of them cannot be read: all of
// them are tried again at the next load. The settings of the devices are not among them: they were never
// in a file of a released version.
let migrate (machine: Settings.Machine) (): Result<JsonObject option, Settings.LoadError> =
    try
        let root = Settings.newDocument ()
        let hasRemap = migrateRemap root
        let names =
            [| if propertiesPath Settings.DEFAULT_PROFILE :: List.map snd (listFiles Settings.DEFAULT_PROFILE) |> List.exists File.Exists then
                yield Settings.DEFAULT_PROFILE
               yield! profileNames () |]
        for name in names do migrateProfile machine root name
        if hasRemap || names.Length > 0 then Ok(Some root) else Ok None
    with
        | NotReadable(path, e) -> Error(Settings.NotRead(path, e))
        | e -> Error(Settings.NotRead(Settings.USER_DIR, e))
