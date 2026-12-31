module ProgramSettings

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The settings of the scroll by program (Ctx.programSettings): for each program (an entry of Apps),
// only those set for it, used instead of the settings of all the programs, and what a scroll uses with
// them (ScrollSettings).

open System
open System.Collections.Generic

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
