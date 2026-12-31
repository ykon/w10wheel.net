module SettingsSampleTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The settings document (Settings, OldSettings) with the samples shared with the Java and Rust versions
// (settings-samples: see its README.md)

open System
open System.IO
open System.Text.Json
open System.Text.Json.Nodes
open Xunit
open Harness

let private MACHINE: Settings.Machine = { language = "en"; windowsDir = @"C:\Windows" }

let private samplesDir = Path.Combine(__SOURCE_DIRECTORY__, "settings-samples")

let internal fileOf (kind: string) (sample: string) (name: string) = Path.Combine(samplesDir, kind, sample, name)

let private jsonOf (path: string): JsonNode = JsonNode.Parse(File.ReadAllText path)

// The folders of a kind, as the arguments of its test
let private samplesOf (kind: string): seq<obj[]> =
    Directory.GetDirectories(Path.Combine(samplesDir, kind)) |> Seq.map (fun d -> [| box (Path.GetFileName d) |])

let migrateSamples () = samplesOf "migrate"
let readSamples () = samplesOf "read"
let storeSamples () = samplesOf "store"

// The first difference of two JSON values, by their contents: a number by its text, but those of the
// multipliers by their value
let rec private difference (path: string) (expected: JsonNode) (actual: JsonNode): string option =
    let text (n: JsonNode) = if isNull n then "null" else n.ToJsonString()
    let differ () = Some(sprintf "%s: expected %s, got %s" path (text expected) (text actual))
    match expected, actual with
    | (:? JsonObject as e), (:? JsonObject as a) ->
        let keys (o: JsonObject) = o |> Seq.map (fun p -> p.Key) |> Set.ofSeq
        if keys e <> keys a then differ ()
        else keys e |> Seq.tryPick (fun k -> difference (sprintf "%s/%s" path k) e.[k] a.[k])
    | (:? JsonArray as e), (:? JsonArray as a) ->
        if e.Count <> a.Count then differ ()
        else Seq.zip e a |> Seq.indexed |> Seq.tryPick (fun (i, (x, y)) -> difference (sprintf "%s/%d" path i) x y)
    | null, null -> None
    | null, _ | _, null -> differ ()
    | e, a when e.GetValueKind() <> a.GetValueKind() -> differ ()
    | e, a when e.GetValueKind() = JsonValueKind.Number && (path.Contains "ultiplier") ->
        if Double.Parse(text e, Globalization.CultureInfo.InvariantCulture) = Double.Parse(text a, Globalization.CultureInfo.InvariantCulture)
        then None else differ ()
    | e, a when e.GetValueKind() = JsonValueKind.String -> if e.GetValue<string>() = a.GetValue<string>() then None else differ ()
    | e, a -> if text e = text a then None else differ ()

let private assertSameIn (path: string) (expected: JsonNode) (actual: JsonNode) =
    difference path expected actual |> Option.iter (fun d -> Assert.Fail d)

let private assertSame (expected: JsonNode) (actual: JsonNode) = assertSameIn "" expected actual

let private parse (text: string): JsonObject =
    match Settings.parse "sample" text with
    | Ok root -> root
    | Error e -> failwithf "not read: %A" e

let private readSample (kind: string) (sample: string) =
    AtomicFile.decode (File.ReadAllBytes(fileOf kind sample ".W10Wheel.json"))

let private get (o: JsonObject) (name: string): JsonNode option = if o.ContainsKey name then Some o.[name] else None

let private str (s: string): JsonNode = JsonValue.Create s
let private strs (ss: string seq): JsonNode = JsonArray(ss |> Seq.map str |> Array.ofSeq)
let private obj' (items: (string * JsonNode) list): JsonNode =
    let o = JsonObject()
    for (k: string), v in items do o.[k] <- v
    o

// In a folder of its own (Properties.USER_DIR)
let private inFolder (test: string -> unit) =
    reset DataID.RightDrag DataID.None
    let dir = Directory.CreateTempSubdirectory("W10Wheel.Tests-settings-").FullName
    let before = Properties.USER_DIR
    Properties.USER_DIR <- dir
    try test dir
    finally
        Properties.USER_DIR <- before
        Directory.Delete(dir, true)

[<Theory; MemberData(nameof migrateSamples)>]
let ``the files of an older version are migrated as in the samples`` (sample: string) =
    inFolder (fun dir ->
        let old = Directory.GetFiles(fileOf "migrate" sample "old")
        Assert.NotEmpty old
        for f in old do File.Copy(f, Path.Combine(dir, Path.GetFileName f))
        let expected = fileOf "migrate" sample ".W10Wheel.json"
        match OldSettings.migrate MACHINE () with
        | Error e -> Assert.Fail(sprintf "%A" e)
        | Ok None -> Assert.False(File.Exists expected)
        | Ok(Some root) ->
            Assert.True(File.Exists expected)
            assertSame (jsonOf expected) (parse (Settings.toText root))
        // The old ones are only read
        for f in old do Assert.Equal<byte[]>(File.ReadAllBytes f, File.ReadAllBytes(Path.Combine(dir, Path.GetFileName f)))
        Assert.Equal(old.Length, Directory.GetFiles(dir).Length))

let private nodeOf (value: Settings.Value): JsonNode =
    match value with
    | Settings.Value.Bool b -> JsonValue.Create b
    | Settings.Value.Int n -> JsonValue.Create n
    | Settings.Value.Text s -> str s

let private programNode (entry: string, o: ProgramSettings.Overrides): JsonNode =
    let bool' name (v: bool option) = v |> Option.map (fun b -> name, (JsonValue.Create b :> JsonNode))
    let int' name (v: int option) = v |> Option.map (fun n -> name, (JsonValue.Create n :> JsonNode))
    obj' (("program", str entry)
          :: List.choose id [ bool' DataID.horizontalScroll o.horizontalScroll
                              int' DataID.verticalScrollSpeed o.verticalScrollSpeed
                              int' DataID.horizontalScrollSpeed o.horizontalScrollSpeed
                              bool' DataID.inertialScroll o.inertialScroll
                              bool' DataID.realWheelMode o.realWheelMode ])

let private errorName (e: Settings.CustomTableError) =
    match e with
    | Settings.OneMissing -> "oneMissing"
    | Settings.NotNumbers -> "notNumbers"
    | Settings.LengthsDiffer -> "lengthsDiffer"
    | Settings.ThresholdsInvalid -> "thresholdsInvalid"
    | Settings.MultipliersInvalid -> "multipliersInvalid"

let private numbers (ns: 'a[]) (toNode: 'a -> JsonValue): JsonNode = JsonArray(ns |> Array.map (fun n -> toNode n :> JsonNode))

let private checkProfile (expected: JsonObject) (profile: JsonObject option) =
    // The names of the sample are all known
    let settings = expected.["settings"].AsObject()
    for p in settings do Assert.Contains(p.Key, Settings.items |> Array.map (fun i -> i.name))
    for item in Settings.items do
        let value = get settings item.name |> Option.defaultWith (fun () -> nodeOf (item.defaultValue MACHINE))
        assertSameIn item.name value (nodeOf (Settings.valueOf MACHINE profile item))
    let listed name (defaults: JsonNode) = get expected name |> Option.defaultValue defaults
    assertSame (listed "programs" (JsonArray())) (JsonArray(Settings.getPrograms MACHINE profile |> Array.map programNode))
    assertSame (listed "exclusions" (JsonArray())) (strs (Settings.getEntries MACHINE profile Settings.EXCLUSIONS))
    assertSame (listed "hscroll" (strs [ @"C:\Windows\explorer.exe" ])) (strs (Settings.getEntries MACHINE profile Settings.HSCROLL))
    let table =
        match Settings.getCustomTable profile with
        | Settings.NotWritten -> null
        | Settings.Table(t, m) ->
            obj' [ "thresholds", numbers t (fun n -> JsonValue.Create n); "multipliers", numbers m (fun d -> JsonValue.Create d) ]
        | Settings.Invalid e ->
            let t, m = Settings.getCustomTexts profile
            obj' [ "error", str (errorName e); "texts", JsonArray(strs t, strs m) ]
    assertSameIn "customTable" (listed "customTable" null) table

let private targetsNode (targets: Remap.Target[]) =
    [ for i, t in Array.indexed targets do
        if t <> Remap.Target.NoChange then yield Remap.buttonKey i, str (Remap.targetValue t) ]

[<Theory; MemberData(nameof readSamples)>]
let ``the values used are those of the samples`` (sample: string) =
    let expected = (jsonOf (fileOf "read" sample "expected.json")).AsObject()
    let result =
        try Settings.parse "sample" (readSample "read" sample)
        with e -> Error(Settings.NotRead("sample", e))
    match get expected "error", result with
    | Some e, Error Settings.NewerVersion -> Assert.Equal("newerVersion", e.GetValue<string>())
    | Some e, Error(Settings.NotRead _) -> Assert.Equal("notRead", e.GetValue<string>())
    | Some e, Ok _ -> Assert.Fail(sprintf "read, not %s" (e.ToJsonString()))
    | None, Error e -> Assert.Fail(sprintf "%A" e)
    | None, Ok root ->
        let before = Settings.toText root
        let profiles = expected.["profiles"].AsObject()
        let names = Settings.profileNames root
        Assert.Equal<Set<string>>(profiles |> Seq.map (fun p -> p.Key) |> Set.ofSeq, Set.ofArray names)
        for p in profiles do checkProfile (p.Value.AsObject()) (Settings.getProfile root p.Key)
        get expected "names" |> Option.iter (fun ns -> assertSame ns (strs names))
        get expected "find" |> Option.iter (fun find ->
            for p in find.AsObject() do
                let found = if isNull p.Value then None else Some(p.Value.GetValue<string>())
                Assert.Equal(found, Settings.findProfile root p.Key))
        let common = Remap.readCommonIn root
        let remap =
            match common with
            | Error _ -> str "invalid"
            | Ok c -> obj' (("enabled", (JsonValue.Create c.enabled :> JsonNode)) :: targetsNode c.targets)
        assertSame (get expected "remap" |> Option.defaultWith (fun () -> jsonOf (fileOf "read" "defaults" "expected.json") |> fun e -> e.["remap"])) remap
        let isOn = match common with Ok c -> c.enabled | _ -> false
        let devices =
            [| for id, device in Settings.getDevices root do
                let struct (choice, targets, isInvalid) = Remap.readDeviceIn isOn device
                let remap, targets =
                    match choice with
                    | _ when isInvalid -> "invalid", []
                    | Remap.Choice.Common -> "common", []
                    | Remap.Choice.Off -> "none", []
                    | Remap.Choice.Own -> "own", targetsNode targets
                yield obj' ([ "id", str id; "scroll", (JsonValue.Create(Settings.isScroll device) :> JsonNode); "remap", str remap ] @ targets) |]
        assertSame (get expected "devices" |> Option.defaultValue (JsonArray())) (JsonArray devices)
        // Nothing is written in it by reading
        Assert.Equal(before, Settings.toText root)

let private targetOf (text: string): Remap.Target =
    match text with
    | "NoChange" -> Remap.Target.NoChange
    | "Disabled" -> Remap.Target.Disabled
    | s -> Remap.Target.Button(Array.findIndex (fun n -> n = s) [| "Left"; "Right"; "Middle"; "X1"; "X2" |])

let private make (root: JsonObject) (c: JsonObject) =
    let text (name: string) = c.[name].GetValue<string>()
    let targets () = Settings.BUTTONS |> Array.map (fun b -> if c.ContainsKey b then targetOf (text b) else Remap.Target.NoChange)
    let entries list = Settings.getEntries MACHINE (Settings.getProfile root (text "profile")) list
    match text "change" with
    | "setting" ->
        let value =
            match c.["value"].GetValueKind() with
            | JsonValueKind.String -> Settings.Value.Text(text "value")
            | JsonValueKind.Number -> Settings.Value.Int(c.["value"].GetValue<int>())
            | _ -> Settings.Value.Bool(c.["value"].GetValue<bool>())
        Settings.setValue root (text "profile") (text "name") value
    | "customTable" ->
        let numbers (name: string) (toNumber: JsonNode -> 'a) = c.[name].AsArray() |> Seq.map toNumber |> Array.ofSeq
        Settings.setCustomTable root (text "profile") (numbers "thresholds" (fun n -> n.GetValue<int>())) (numbers "multipliers" (fun n -> n.GetValue<double>()))
    | "reset" -> Settings.resetProfile root (text "profile")
    | "addProfile" -> Settings.addProfile root (text "from") (text "profile")
    | "removeProfile" -> Settings.removeProfile root (text "profile")
    | "addProgram" ->
        Settings.setEntries MACHINE root (text "profile") (text "list") (Array.append (entries (text "list")) [| text "program" |])
    | "removeProgram" ->
        let list = text "list"
        Settings.setEntries MACHINE root (text "profile") list
                            (entries list |> Array.filter (fun e -> not (Apps.entryComparer.Equals(e, text "program"))))
    | "programSetting" ->
        let current = Settings.getPrograms MACHINE (Settings.getProfile root (text "profile")) |> ProgramSettings.find (text "program")
        Assert.Equal(DataID.verticalScrollSpeed, text "name")
        let speed = get c "value" |> Option.bind (fun v -> if isNull v then None else Some(v.GetValue<int>()))
        Settings.setOverrides root (text "profile") (text "program") { current with verticalScrollSpeed = speed }
    | "scroll" -> Settings.setScroll root (text "device") (c.["value"].GetValue<bool>())
    | "removeDevice" -> Settings.removeDevice root (text "device")
    | "remap" -> Remap.writeCommonIn root { enabled = c.["enabled"].GetValue<bool>(); targets = targets () }
    | "deviceRemap" ->
        let choice =
            match text "remap" with
            | "common" -> Remap.Choice.Common
            | "own" -> Remap.Choice.Own
            | "none" -> Remap.Choice.Off
            | s -> failwithf "unknown: %s" s
        Remap.writeDeviceIn root { id = text "device"; choice = choice; targets = targets () }
    | s -> failwithf "unknown change: %s" s

[<Theory; MemberData(nameof storeSamples)>]
let ``only what is changed is written, as in the samples`` (sample: string) =
    let root = parse (readSample "store" sample)
    for change in (jsonOf (fileOf "store" sample "changes.json")).AsArray() do make root (change.AsObject())
    assertSame (jsonOf (fileOf "store" sample "expected.json")) (parse (Settings.toText root))
