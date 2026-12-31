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
open System.Globalization
open System.IO
open System.Text.Json.Nodes

exception private NotReadable of path: string * error: exn

// None: not found. The other errors stop the migration: what is in a file that cannot be read would be
// lost without a word.
let private reading (path: string) (f: unit -> 'a): 'a option =
    try Some(f ())
    with
        | :? FileNotFoundException | :? DirectoryNotFoundException -> None
        | e -> raise (NotReadable(path, e))

let private readProperties (path: string): Properties.Properties option =
    reading path (fun () ->
        let p = Properties.Properties()
        p.Load(path, true)
        p)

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
let private customTable (p: Properties.Properties): (int[] option * double[] option) option =
    let read (key: string) (numbers: string -> 'a[]) = p.GetPropertyOption key |> Option.map (fun _ -> numbers key)
    try
        let thresholds = read DataID.customAccelThreshold p.GetIntArray
        let multipliers = read DataID.customAccelMultiplier p.GetDoubleArray
        if multipliers |> Option.exists (Array.exists (Double.IsFinite >> not)) then None
        else Some(thresholds, multipliers)
    with :? FormatException | :? OverflowException -> None

let private migrateProperties (root: JsonObject) (name: string) (p: Properties.Properties): unit =
    let valueOf (item: Settings.Item) = p.GetPropertyOption item.name |> Option.bind (tryValue item.rule)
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
    [ Settings.PROGRAMS, Properties.getListPath Properties.PROGRAMS_EXT name
      Settings.EXCLUSIONS, Properties.getListPath Properties.EXCLUSIONS_EXT name
      Settings.HSCROLL, Properties.getListPath Properties.HSCROLL_EXT name ]

let private migrateList (machine: Settings.Machine) (root: JsonObject) (name: string) (list: string, path: string): unit =
    // Not Properties.readList, which gives the default list for a file not found
    reading path (fun () -> File.ReadAllLines path)
    |> Option.iter (fun lines ->
        if list = Settings.PROGRAMS then
            let programs = ProgramSettings.parse lines
            Settings.setEntries machine root name list (Array.map fst programs)
            for entry, overrides in programs do Settings.setOverrides root name entry overrides
        else
            Settings.setEntries machine root name list lines)

let private migrateProfile (machine: Settings.Machine) (root: JsonObject) (name: string): unit =
    // An empty one: there is none of its name to copy yet
    Settings.addProfile root name name
    readProperties (Properties.getPath name) |> Option.iter (migrateProperties root name)
    listFiles name |> List.iter (migrateList machine root name)

// Not if a value is not valid: remapping was off then too
let private migrateRemap (root: JsonObject): bool =
    match readProperties (Remap.getFilePath ()) with
    | None -> false
    | Some p ->
        match Remap.parseProperties p with
        | Error _ -> ()
        | Ok _ ->
            p.GetPropertyOption Remap.KEY_ENABLED |> Option.iter (fun s -> Settings.setRemapEnabled root (Boolean.Parse s))
            for button in Settings.BUTTONS do
                p.GetPropertyOption button |> Option.iter (Settings.setRemapText root button)
        true

// The document made of the files, None if there are none. An error if one of them cannot be read: all of
// them are tried again at the next load. The settings of the devices are not among them: they were never
// in a file of a released version.
let migrate (machine: Settings.Machine) (): Result<JsonObject option, Settings.LoadError> =
    try
        let root = Settings.newDocument ()
        let hasRemap = migrateRemap root
        let names =
            [| if Properties.getDefaultPath () :: List.map snd (listFiles Settings.DEFAULT_PROFILE) |> List.exists File.Exists then
                yield Settings.DEFAULT_PROFILE
               yield! Properties.getPropFiles () |> Array.map Properties.getUserDefName |]
        for name in names do migrateProfile machine root name
        if hasRemap || names.Length > 0 then Ok(Some root) else Ok None
    with
        | NotReadable(path, e) -> Error(Settings.NotRead(path, e))
        | e -> Error(Settings.NotRead(Properties.USER_DIR, e))
