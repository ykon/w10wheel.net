module ProgramSettings

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The settings of the scroll by program (Ctx.programSettings): for each program (an entry of Apps),
// only those set for it, used instead of the settings of all the programs. How they are written in
// their file, and what a scroll uses with them (ScrollSettings).

open System
open System.Collections.Generic
open System.Globalization

// The range of the scroll speeds (%), as those of all the programs
let SPEED_LOW = 10
let SPEED_UP = 200

// The settings set for a program: None, as for all the programs
type Overrides =
    { horizontalScroll: bool option
      verticalScrollSpeed: int option
      horizontalScrollSpeed: int option
      inertialScroll: bool option
      realWheelMode: bool option }

let noOverrides =
    { horizontalScroll = None; verticalScrollSpeed = None; horizontalScrollSpeed = None
      inertialScroll = None; realWheelMode = None }

// The settings that a program can have of its own, as a scroll uses them: decided when scroll mode
// starts (Windows.initScroll), kept until it ends
type ScrollSettings =
    { horizontal: bool
      verticalSpeed: int
      horizontalSpeed: int
      inertial: bool
      realWheel: bool }

// The settings of all the programs (common) with those of a program
let withOverrides (common: ScrollSettings) (o: Overrides): ScrollSettings =
    { horizontal = defaultArg o.horizontalScroll common.horizontal
      verticalSpeed = defaultArg o.verticalScrollSpeed common.verticalSpeed
      horizontalSpeed = defaultArg o.horizontalScrollSpeed common.horizontalSpeed
      inertial = defaultArg o.inertialScroll common.inertial
      realWheel = defaultArg o.realWheelMode common.realWheel }

// The lines of a file: each program in brackets (the first and the last of its line: a path can have
// some), then its settings, by their names in the properties file (key=value). Not lines of the
// properties file: a path can have "#", which starts a comment there. A setting not valid (e.g. out
// of its range) is as not set. The settings after a program already in, a line in brackets that is
// not valid, or before the first program, are dropped: never given to another program.
let parse (lines: string[]): (string * Overrides)[] =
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
            // The last one of a name, as in the properties file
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
                | true, n when n >= SPEED_LOW && n <= SPEED_UP -> Some n
                | _ -> None)
        entry, { horizontalScroll = boolOf DataID.horizontalScroll
                 verticalScrollSpeed = speedOf DataID.verticalScrollSpeed
                 horizontalScrollSpeed = speedOf DataID.horizontalScrollSpeed
                 inertialScroll = boolOf DataID.inertialScroll
                 realWheelMode = boolOf DataID.realWheelMode } |]

// The lines written for programs, an empty line between them: a program with none set too (it stays
// in the list)
let toLines (programs: (string * Overrides)[]): string[] =
    let ofBool name = Option.map (fun b -> sprintf "%s=%s" name (if b then "true" else "false"))
    let ofSpeed name = Option.map (fun (n: int) -> sprintf "%s=%d" name n)
    [| for i, (entry, o) in Array.indexed programs do
        if i > 0 then yield ""
        yield sprintf "[%s]" entry
        yield! List.choose id
                   [ ofBool DataID.horizontalScroll o.horizontalScroll
                     ofSpeed DataID.verticalScrollSpeed o.verticalScrollSpeed
                     ofSpeed DataID.horizontalScrollSpeed o.horizontalScrollSpeed
                     ofBool DataID.inertialScroll o.inertialScroll
                     ofBool DataID.realWheelMode o.realWheelMode ] |]

// The settings of an entry (of a program not in, none set)
let find (entry: string) (programs: (string * Overrides)[]): Overrides =
    programs |> Array.tryFind (fun (e, _) -> Apps.entryComparer.Equals(e, entry))
    |> Option.map snd |> Option.defaultValue noOverrides

// The programs as the list of the settings dialog has them now (entries: some added or removed):
// those that stay keep their settings, those added have none set
let withEntries (entries: string[]) (programs: (string * Overrides)[]): (string * Overrides)[] =
    let known = HashSet<string>(Apps.entryComparer)
    entries |> Array.map Apps.normalizeEntry
    |> Array.filter (fun e -> e <> "" && known.Add e)
    |> Array.map (fun e -> e, find e programs)

// The settings of an entry changed
let update (entry: string) (change: Overrides -> Overrides) (programs: (string * Overrides)[]): (string * Overrides)[] =
    programs |> Array.map (fun (e, o) -> e, (if Apps.entryComparer.Equals(e, entry) then change o else o))
