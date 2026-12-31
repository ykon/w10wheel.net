module DeviceSettings

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The settings of the devices (mice, trackballs...), common to all the properties: which ones are not
// used for scrolling. Only those that differ from the default are in the file (.W10Wheel.devices),
// each by its hardware ID in brackets, then its settings (key=value). A device is that of an entry if
// its first hardware ID is the same text (not parsed), in any case.
//
// What is not known here, or not valid, is written back as it was read (e.g. the settings of a newer
// version): only the lines of a setting that is changed are.

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Threading

// The lines of a device as they are in the file (trimmed)
type Entry = { id: string; lines: string list }

let private idComparer = StringComparer.OrdinalIgnoreCase
let private SCROLL = "scroll"

let sameId (a: string) (b: string) = idComparer.Equals(a, b)

// The name and the value of a line (key=value)
let private settingOf (line: string): (string * string) option =
    match line.Split('=', 2) with
    | [| k; v |] -> Some(k.Trim(), v.Trim())
    | _ -> None

let private isLineOf (name: string) (line: string) =
    settingOf line |> Option.exists (fun (k, _) -> k = name)

// The sections as those of the programs (ProgramSettings.parse): the lines after a device already in,
// a line in brackets that is not valid, or before the first device, are dropped. A device with nothing
// set is not kept.
let parse (lines: string[]): Entry[] =
    let entries = List<string * List<string>>()
    let known = HashSet<string>(idComparer)
    let mutable current: List<string> option = None
    for line in lines do
        let l = line.Trim()
        if l.StartsWith('[') then
            let id = if l.Length > 2 && l.EndsWith(']') then l.[1 .. l.Length - 2].Trim() else ""
            current <-
                if id <> "" && known.Add id then
                    let ls = List<string>()
                    entries.Add((id, ls))
                    Some ls
                else
                    None
        elif l <> "" then
            current |> Option.iter (fun ls -> ls.Add l)
    [| for (id, ls) in entries do if ls.Count > 0 then yield { id = id; lines = List.ofSeq ls } |]

// An empty line between the devices. A device with nothing set is not written.
let toLines (entries: Entry[]): string[] =
    [| for i, e in entries |> Array.filter (fun e -> not e.lines.IsEmpty) |> Array.indexed do
        if i > 0 then yield ""
        yield sprintf "[%s]" e.id
        yield! e.lines |]

// The value of a setting of a device: the last one of a name, as in the properties file
let valueOf (name: string) (e: Entry): string option =
    e.lines |> List.choose settingOf |> List.filter (fun (k, _) -> k = name) |> List.tryLast |> Option.map snd

// Whether a device is used for scrolling: true if it is not set, or not valid
let isScroll (e: Entry): bool =
    match valueOf SCROLL e with
    | Some v ->
        match Boolean.TryParse v with
        | true, b -> b
        | _ -> true
    | None -> true

// The entries with whether a device is used for scrolling: the default is not written
let withScroll (id: string) (b: bool) (entries: Entry[]): Entry[] =
    let change (e: Entry) =
        let others = e.lines |> List.filter (isLineOf SCROLL >> not)
        { e with lines = if b then others else SCROLL + "=false" :: others }
    let changed =
        if entries |> Array.exists (fun e -> sameId e.id id) then
            entries |> Array.map (fun e -> if sameId e.id id && isScroll e <> b then change e else e)
        else
            Array.append entries [| change { id = id; lines = [] } |]
    changed |> Array.filter (fun e -> not e.lines.IsEmpty)

// The entries with settings of a device (names) replaced by others (lines; its remapping: Remap)
let withSettings (names: string list) (id: string) (lines: string list) (entries: Entry[]): Entry[] =
    let isKept (line: string) = not (names |> List.exists (fun name -> isLineOf name line))
    let changed =
        if entries |> Array.exists (fun e -> sameId e.id id) then
            entries |> Array.map (fun e -> if sameId e.id id then { e with lines = List.filter isKept e.lines @ lines } else e)
        else
            Array.append entries [| { id = id; lines = lines } |]
    changed |> Array.filter (fun e -> not e.lines.IsEmpty)

// The entries without a device, whatever is set for it
let without (id: string) (entries: Entry[]): Entry[] =
    entries |> Array.filter (fun e -> not (sameId e.id id))

let getFilePath (): string =
    Path.Combine(Properties.USER_DIR, sprintf "%s.devices" Properties.PROP_NAME)

// The settings in use: replaced whole, on the input thread (InputThread), which reads them for each
// event; the UI thread reads them too. The IDs of the devices not used for scrolling, kept with them.
let private current = ref ([||]: Entry[])
let private excluded = ref (HashSet<string>(idComparer))

let private setEntries (entries: Entry[]) =
    InputThread.assertInputThread "DeviceSettings.setEntries"
    let ids = entries |> Array.filter (isScroll >> not) |> Array.map (fun e -> e.id)
    Volatile.Write(excluded, HashSet<string>(ids, idComparer))
    Volatile.Write(current, entries)

let getEntries (): Entry[] = Volatile.Read(&current.contents)

// Whether some device is not used for scrolling, and whether that of an ID is not
let hasExcluded (): bool = Volatile.Read(&excluded.contents).Count > 0
let isExcluded (id: string): bool = Volatile.Read(&excluded.contents).Contains id

// Those stored by tryStore
let apply (entries: Entry[]): unit = setEntries entries

let setScroll (id: string) (b: bool): unit =
    setEntries (withScroll id b (getEntries ()))

let remove (id: string): unit =
    setEntries (without id (getEntries ()))

// The file, on the UI thread. Read at startup only, whatever the properties. If it could not be read
// (e.g. locked), nothing is set, and nothing is stored (it would replace the file).
let mutable private stored: string[] = [||]
let mutable private loaded = false
let mutable private storeError: exn option = None
// How many times the file was written, for the dialog: whether it could be since an error
let mutable private writes = 0

let isLoaded () = loaded
let getStoreError () = storeError
let getWrites () = writes
let isUnstored () = loaded && toLines (getEntries ()) <> stored

let load (): unit =
    let entries =
        try
            let entries = parse (Properties.readList (getFilePath ()) [||])
            loaded <- true
            entries
        with e ->
            Debug.WriteLine("DeviceSettings.load: " + e.Message)
            loaded <- false
            [||]
    storeError <- None
    InputThread.invoke (fun () -> setEntries entries)
    stored <- toLines entries

// Only if they have changed since they were read or stored. The file is deleted when nothing is set.
let store (): unit =
    if isUnstored () then
        let lines = toLines (getEntries ())
        try
            Properties.writeList (getFilePath ()) [||] lines
            stored <- lines
            storeError <- None
            writes <- writes + 1
        with e ->
            Debug.WriteLine("DeviceSettings.store: " + e.Message)
            storeError <- Some e
    elif loaded then
        // As stored (e.g. a change that could not be stored, undone)
        storeError <- None

// Entries written before they are in use (apply), whole: with what could not be stored before. The
// error if they could not be (nothing has changed then).
let tryStore (entries: Entry[]): Result<unit, exn> =
    let lines = toLines entries
    try
        if not loaded then raise (IOException("The devices file has not been read"))
        Properties.writeList (getFilePath ()) [||] lines
        stored <- lines
        storeError <- None
        writes <- writes + 1
        Ok ()
    with e ->
        Debug.WriteLine("DeviceSettings.tryStore: " + e.Message)
        Error e

// For the tests (W10Wheel.Tests)
module internal ForTests =
    // As at a start with a file of these lines
    let setLines (lines: string list) =
        setEntries (parse (Array.ofList lines))
        stored <- toLines (getEntries ())
        loaded <- true
        storeError <- None
    // The devices not used for scrolling
    let setExcluded (ids: string list) =
        setLines [ for id in ids do
                    yield sprintf "[%s]" id
                    yield SCROLL + "=false" ]
