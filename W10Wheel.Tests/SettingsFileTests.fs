module SettingsFileTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The settings file (AtomicFile, and the state of Settings): when it is written, and what is left of it
// when it cannot be. In a folder of its own (Settings.USER_DIR), not the user's.

open System
open System.IO
open System.Text
open System.Text.Json.Nodes
open Xunit
open Harness

let private MACHINE: Settings.Machine = { language = "en"; windowsDir = @"C:\Windows" }

let private path () = Settings.getPath ()
let private backup () = path () + AtomicFile.BACKUP_SUFFIX
let private load () = Settings.load (OldSettings.migrate MACHINE)
let private write (path: string) (text: string) = File.WriteAllText(path, text)
let private read (path: string) = File.ReadAllText path
let private oldPath () = OldSettings.propertiesPath DEFAULT

let private withTimeout (ms: int) = sprintf """{ "version": 1, "profiles": { "Default": { "settings": { "pollTimeout": %d } } } }""" ms

let private timeoutOf (root: JsonObject) =
    match Settings.valueOf MACHINE (Settings.getProfile root DEFAULT) (Settings.items |> Array.find (fun i -> i.name = DataID.pollTimeout)) with
    | Settings.Value.Int n -> n
    | v -> failwithf "%A" v

let private timeout () = timeoutOf (Settings.getDocument ())
let private timeoutIn (path: string) =
    match Settings.parse path (read path) with
    | Ok root -> timeoutOf root
    | Error e -> failwithf "%A" e

let private setTimeout (ms: int) = Settings.setValue (Settings.getDocument ()) DEFAULT DataID.pollTimeout (Settings.Value.Int ms)

let private assertLoaded (result: Result<unit, Settings.LoadError>) =
    match result with
    | Ok () -> Assert.True((Settings.getLoadError ()).IsNone)
    | Error e -> Assert.Fail(sprintf "%A" e)

let private assertNotRead (path: string) (result: Result<unit, Settings.LoadError>) =
    match result with
    | Error(Settings.NotRead(p, _)) -> Assert.Equal(path, p)
    | r -> Assert.Fail(sprintf "%A" r)
    Assert.True((Settings.getLoadError ()).IsSome)

let private realReplace = AtomicFile.replaceFile

let private files (dir: string) = Directory.GetFiles(dir) |> Array.map Path.GetFileName |> Array.sort

let private inFolder (test: string -> unit) =
    reset DataID.RightDrag DataID.None
    let dir = Directory.CreateTempSubdirectory("W10Wheel.Tests-settings-").FullName
    let before = Settings.USER_DIR
    Settings.USER_DIR <- dir
    Settings.ForTests.reset ()
    try test dir
    finally
        AtomicFile.replaceFile <- realReplace
        Settings.ForTests.reset ()
        Settings.USER_DIR <- before
        for f in Directory.GetFiles dir do File.SetAttributes(f, FileAttributes.Normal)
        Directory.Delete(dir, true)

let private opened (path: string) (share: FileShare) = new FileStream(path, FileMode.Open, FileAccess.Read, share)

[<Fact>]
let ``nothing is written before the first change, then only what is changed`` () =
    inFolder (fun dir ->
        // Not loaded: a change is not stored
        setTimeout 300
        Settings.store ()
        assertLoaded (load ())
        Settings.store ()
        Assert.Empty(files dir)
        Assert.Equal(200, timeout ())
        setTimeout 300
        Assert.True(Settings.isUnstored ())
        Settings.store ()
        Assert.False(Settings.isUnstored ())
        Assert.Equal<string[]>([| ".W10Wheel.json" |], files dir)
        let expected = [ "{"; "  \"version\": 1,"; "  \"profiles\": {"; "    \"Default\": {"; "      \"settings\": {"
                         "        \"pollTimeout\": 300"; "      }"; "    }"; "  }"; "}" ]
        Assert.Equal<byte[]>(Encoding.UTF8.GetBytes(String.Join(Environment.NewLine, expected)), File.ReadAllBytes(path ())))

[<Fact>]
let ``a file read and not changed is not written again`` () =
    inFolder (fun _ ->
        let text = (withTimeout 300).Replace("\"settings\"", "\"future\": [ 1.50, \"日本 & <a>\" ], \"settings\"")
        write (path ()) text
        assertLoaded (load ())
        Settings.store ()
        Assert.Equal(text, read (path ()))
        // The order is kept, and the texts are written as they are
        setTimeout 400
        Settings.store ()
        let stored = read (path ())
        Assert.Contains("1.50", stored)
        Assert.Contains("日本 & <a>", stored)
        Assert.True(stored.IndexOf "future" < stored.IndexOf "settings"))

[<Fact>]
let ``a store that fails leaves the file, and is done with the next change`` () =
    inFolder (fun dir ->
        write (path ()) (withTimeout 300)
        assertLoaded (load ())
        do
            use _f = opened (path ()) FileShare.ReadWrite
            setTimeout 400
            Settings.store ()
            Assert.True((Settings.getStoreError ()).IsSome)
            Assert.True(Settings.isUnstored ())
        Assert.Equal(withTimeout 300, read (path ()))
        Assert.Equal<string[]>([| ".W10Wheel.json" |], files dir)
        // Undone: nothing is left to store
        setTimeout 300
        Settings.store ()
        Assert.True((Settings.getStoreError ()).IsNone)
        Assert.Equal(withTimeout 300, read (path ()))
        setTimeout 400
        Settings.setScroll (Settings.getDocument ()) "A" false
        Settings.store ()
        Assert.True((Settings.getStoreError ()).IsNone)
        Assert.Equal(400, timeoutIn (path ()))
        Assert.Contains("\"scroll\": false", read (path ())))

[<Fact>]
let ``a change of tryStore is made only if it is stored, with those not stored before`` () =
    inFolder (fun _ ->
        write (path ()) (withTimeout 300)
        assertLoaded (load ())
        do
            use _f = opened (path ()) FileShare.ReadWrite
            setTimeout 400
            Settings.store ()
            Assert.True((Settings.tryStore (fun root -> Settings.addProfile root DEFAULT "a")).IsError)
            Assert.Equal<string[]>([| DEFAULT |], Settings.profileNames (Settings.getDocument ()))
            Assert.Equal(400, timeout ())
        Assert.True((Settings.tryStore (fun root -> Settings.addProfile root DEFAULT "a")).IsOk)
        Assert.Equal<string[]>([| DEFAULT; "a" |], Settings.profileNames (Settings.getDocument ()))
        Assert.False(Settings.isUnstored ())
        Assert.Equal(400, timeoutIn (path ()))
        Settings.ForTests.reset ()
        assertLoaded (load ())
        Assert.Equal<string[]>([| DEFAULT; "a" |], Settings.profileNames (Settings.getDocument ())))

[<Fact>]
let ``a read-only file is not replaced, and stays read-only`` () =
    inFolder (fun dir ->
        write (path ()) (withTimeout 300)
        File.SetAttributes(path (), FileAttributes.ReadOnly)
        assertLoaded (load ())
        setTimeout 400
        Settings.store ()
        Assert.True(Settings.getStoreError () |> Option.exists (fun e -> e :? UnauthorizedAccessException))
        Assert.Equal(withTimeout 300, read (path ()))
        Assert.True(File.GetAttributes(path ()).HasFlag FileAttributes.ReadOnly)
        Assert.Equal<string[]>([| ".W10Wheel.json" |], files dir)
        // A hidden one is, and stays hidden
        File.SetAttributes(path (), FileAttributes.Hidden)
        Settings.store ()
        Assert.Equal(400, timeoutIn (path ()))
        Assert.True(File.GetAttributes(path ()).HasFlag FileAttributes.Hidden))

[<Fact>]
let ``after a load that fails nothing is stored until one succeeds, and the settings stay`` () =
    inFolder (fun _ ->
        write (path ()) (withTimeout 300)
        assertLoaded (load ())
        write (path ()) "{ broken"
        assertNotRead (path ()) (load ())
        Assert.Equal(300, timeout ())
        setTimeout 400
        Settings.store ()
        Assert.True((Settings.tryStore (fun root -> Settings.addProfile root DEFAULT "a")).IsError)
        Assert.Equal("{ broken", read (path ()))
        write (path ()) """{ "version": 2 }"""
        match load () with
        | Error Settings.NewerVersion -> ()
        | r -> Assert.Fail(sprintf "%A" r)
        Settings.store ()
        Assert.Equal("""{ "version": 2 }""", read (path ()))
        write (path ()) (withTimeout 350)
        assertLoaded (load ())
        Assert.Equal(350, timeout ())
        setTimeout 360
        Settings.store ()
        Assert.Equal(360, timeoutIn (path ())))

[<Fact>]
let ``a file open in another program is not read, at startup neither migrated`` () =
    inFolder (fun dir ->
        write (path ()) (withTimeout 300)
        write (oldPath ()) "pollTimeout=400"
        do
            use _f = opened (path ()) FileShare.None
            assertNotRead (path ()) (load ())
            Assert.Equal(200, timeout ())
            Settings.store ()
        Assert.Equal(withTimeout 300, read (path ()))
        Assert.Equal(2, (files dir).Length))

// The backup

[<Fact>]
let ``a file left under the name of its backup gets its name back at once`` () =
    inFolder (fun dir ->
        write (path ()) (withTimeout 300)
        assertLoaded (load ())
        let mutable calls = 0
        // As ReplaceFile fails with ERROR_UNABLE_TO_MOVE_REPLACEMENT_2
        AtomicFile.replaceFile <- (fun source target backup ->
            calls <- calls + 1
            if calls < 3 then
                File.Move(target, backup, true)
                raise (IOException("The replacement could not be renamed", int 0x80070499u))
            else
                Assert.Equal(withTimeout 300, read target)
                realReplace source target backup)
        setTimeout 400
        Settings.store ()
        Assert.Equal(3, calls)
        Assert.True((Settings.getStoreError ()).IsNone)
        Assert.Equal(400, timeoutIn (path ()))
        Assert.Equal<string[]>([| ".W10Wheel.json" |], files dir)

        // It cannot: the store ends there, and the next load does it, whatever the old files
        write (oldPath ()) "pollTimeout=250"
        let mutable held: FileStream option = None
        calls <- 0
        AtomicFile.replaceFile <- (fun _ target backup ->
            calls <- calls + 1
            File.Move(target, backup, true)
            held <- Some(opened backup FileShare.ReadWrite)
            raise (IOException("The replacement could not be renamed", int 0x80070499u)))
        setTimeout 450
        Settings.store ()
        Assert.Equal(1, calls)
        Assert.True((Settings.getStoreError ()).IsSome)
        Assert.Equal<string[]>([| ".W10Wheel.json.replace-backup"; ".W10Wheel.properties" |], files dir)

        // Read, but not renamed: not loaded, not migrated, not stored, and the backup stays
        AtomicFile.replaceFile <- realReplace
        Settings.ForTests.reset ()
        assertNotRead (path ()) (load ())
        Assert.Equal(200, timeout ())
        setTimeout 460
        Settings.store ()
        Assert.Equal<string[]>([| ".W10Wheel.json.replace-backup"; ".W10Wheel.properties" |], files dir)
        held.Value.Dispose()
        // Before the lock: only read
        match Settings.peek (OldSettings.migrate MACHINE) with
        | Ok root -> Assert.Equal(400, timeoutOf root)
        | Error e -> Assert.Fail(sprintf "%A" e)
        Assert.False(File.Exists(path ()))
        assertLoaded (load ())
        Assert.Equal(400, timeout ())
        Assert.Equal<string[]>([| ".W10Wheel.json"; ".W10Wheel.properties" |], files dir))

[<Fact>]
let ``a backup left is deleted by a load, not needed for one, and does not come back by a store`` () =
    inFolder (fun dir ->
        write (path ()) (withTimeout 300)
        write (backup ()) (withTimeout 250)
        do
            use _f = opened (backup ()) FileShare.ReadWrite
            assertLoaded (load ())
            Assert.Equal(300, timeout ())
            Assert.True(File.Exists(backup ()))
            // It cannot be replaced by the file: not stored
            setTimeout 400
            Settings.store ()
            Assert.True((Settings.getStoreError ()).IsSome)
            Assert.Equal(300, timeoutIn (path ()))
        Settings.store ()
        Assert.Equal<string[]>([| ".W10Wheel.json" |], files dir)
        write (backup ()) (withTimeout 250)
        assertLoaded (load ())
        Assert.Equal<string[]>([| ".W10Wheel.json" |], files dir)

        // The file deleted meanwhile: written again, not that of the backup
        write (backup ()) (withTimeout 250)
        File.Delete(path ())
        setTimeout 410
        Settings.store ()
        Assert.Equal(410, timeoutIn (path ()))
        Assert.Equal<string[]>([| ".W10Wheel.json" |], files dir)

        // Not if the file is not valid
        write (path ()) "{ broken"
        write (backup ()) (withTimeout 250)
        assertNotRead (path ()) (load ())
        Assert.Equal(2, (files dir).Length))

[<Fact>]
let ``a store succeeds even if the backup cannot be deleted`` () =
    inFolder (fun _ ->
        write (path ()) (withTimeout 300)
        assertLoaded (load ())
        let mutable held: FileStream option = None
        AtomicFile.replaceFile <- (fun source target backup ->
            realReplace source target backup
            held <- Some(opened backup FileShare.ReadWrite))
        setTimeout 400
        Settings.store ()
        held.Value.Dispose()
        Assert.True((Settings.getStoreError ()).IsNone)
        Assert.False(Settings.isUnstored ())
        Assert.Equal(400, timeoutIn (path ()))
        Assert.True(File.Exists(backup ())))

// A symbolic link, or None where this user cannot make one (without the developer mode, or not an
// administrator)
let private tryLink (path: string) (target: string): bool =
    try
        File.CreateSymbolicLink(path, target) |> ignore
        true
    with :? IOException | :? UnauthorizedAccessException -> false

[<Fact>]
let ``a symbolic link stays one, its file is replaced`` () =
    inFolder (fun dir ->
        let folder = Directory.CreateDirectory(Path.Combine(dir, "synced")).FullName
        let target = Path.Combine(folder, "settings.json")
        write target (withTimeout 300)
        if tryLink (path ()) target then
            assertLoaded (load ())
            setTimeout 400
            Settings.store ()
            Assert.Equal(target, FileInfo(path ()).LinkTarget)
            Assert.Equal(400, timeoutIn target)
            Assert.Equal<string[]>([| "settings.json" |], files folder)
            // Only the backup is left there
            File.Move(target, target + AtomicFile.BACKUP_SUFFIX)
            Settings.ForTests.reset ()
            assertLoaded (load ())
            Assert.Equal(400, timeout ())
            Assert.Equal<string[]>([| "settings.json" |], files folder)
            File.Delete(path ())
        Directory.Delete(folder, true))

// The files of an older version

[<Fact>]
let ``the old files are migrated once`` () =
    inFolder (fun dir ->
        write (oldPath ()) "pollTimeout=300"
        match Settings.peek (OldSettings.migrate MACHINE) with
        | Ok root -> Assert.Equal(300, timeoutOf root)
        | Error e -> Assert.Fail(sprintf "%A" e)
        Assert.Equal(1, (files dir).Length)
        assertLoaded (load ())
        Assert.Equal(300, timeoutIn (path ()))
        Assert.False(Settings.isUnstored ())
        write (oldPath ()) "pollTimeout=350"
        assertLoaded (load ())
        Assert.Equal(300, timeout ()))

[<Fact>]
let ``nothing is migrated if an old file cannot be read`` () =
    inFolder (fun _ ->
        write (oldPath ()) "pollTimeout=300"
        for file in [ OldSettings.propertiesPath "a"; OldSettings.programsPath "a"
                      OldSettings.exclusionsPath DEFAULT; OldSettings.remapPath () ] do
            write (OldSettings.propertiesPath "a") ""
            write file ""
            do
                use _f = opened file FileShare.None
                assertNotRead file (load ())
                Assert.Equal(200, timeout ())
                setTimeout 400
                Settings.store ()
                Assert.False(File.Exists(path ()))
            Settings.ForTests.reset ()
            File.Delete file
        assertLoaded (load ())
        Assert.Equal(300, timeoutIn (path ())))

[<Fact>]
let ``nothing is migrated if the only file of Default cannot be read, with another profile`` () =
    inFolder (fun _ ->
        write (OldSettings.propertiesPath "a") "pollTimeout=300"
        for file in [ oldPath (); OldSettings.programsPath DEFAULT; OldSettings.exclusionsPath DEFAULT; OldSettings.hscrollPath DEFAULT ] do
            // A folder: File.Exists does not find it, as a file that cannot be accessed
            Directory.CreateDirectory file |> ignore
            assertNotRead file (load ())
            Settings.ForTests.reset ()
            Directory.Delete file
        assertLoaded (load ())
        Assert.Equal<string[]>([| DEFAULT; "a" |], Settings.profileNames (Settings.getDocument ())))

[<Fact>]
let ``many programs are stored without a long wait`` () =
    let programs =
        [| for i in 1 .. 5000 -> sprintf @"C:\Apps\app%d.exe" i, { ProgramSettings.noOverrides with verticalScrollSpeed = Some(10 + i % 190) } |]
    let root = Settings.newDocument ()
    let sw = Diagnostics.Stopwatch.StartNew()
    Settings.setPrograms MACHINE root DEFAULT programs
    Settings.setPrograms MACHINE root DEFAULT programs
    Assert.Equal<(string * ProgramSettings.Overrides)[]>(programs, Settings.getPrograms MACHINE (Settings.getProfile root DEFAULT))
    // About 0.1 s, and 5 s or more if the whole list is looked through for each program
    Assert.True(sw.ElapsedMilliseconds < 2000L, sprintf "%d ms" sw.ElapsedMilliseconds)

[<Fact>]
let ``the old files migrated but not stored are with the next store, even with nothing changed`` () =
    inFolder (fun dir ->
        write (oldPath ()) "pollTimeout=300"
        // The file cannot be written: another one, read-only, is there once the old ones are read
        let migrate () =
            let res = OldSettings.migrate MACHINE ()
            write (path ()) ""
            File.SetAttributes(path (), FileAttributes.ReadOnly)
            res
        assertLoaded (Settings.load migrate)
        Assert.Equal(300, timeout ())
        Assert.True((Settings.getStoreError ()).IsSome)
        Assert.True(Settings.isUnstored ())
        File.SetAttributes(path (), FileAttributes.Normal)
        File.Delete(path ())
        setTimeout 310
        setTimeout 300
        Settings.store ()
        Assert.True((Settings.getStoreError ()).IsNone)
        Assert.Equal(300, timeoutIn (path ()))
        Assert.Equal(2, (files dir).Length))

// As W10Wheel runs with them (Ctx)

[<Fact>]
let ``without a file, W10Wheel runs with the default values`` () =
    inFolder (fun _ ->
        loadProfile DEFAULT
        for item in Settings.items do
            Assert.Equal((item.name, Ctx.ForTests.defaultSetting item.name), (item.name, Ctx.ForTests.currentSetting item)))
    loadEmpty ()

let migrateSamples () = SettingsSampleTests.migrateSamples ()

[<Theory; MemberData(nameof migrateSamples)>]
let ``the old files are migrated at startup, and W10Wheel runs with them`` (sample: string) =
    inFolder (fun dir ->
        for f in Directory.GetFiles(SettingsSampleTests.fileOf "migrate" sample "old") do
            File.Copy(f, Path.Combine(dir, Path.GetFileName f))
        let machine: Settings.Machine =
            { language = Locale.getLanguage (); windowsDir = Environment.GetFolderPath Environment.SpecialFolder.Windows }
        for name in Array.append [| DEFAULT |] (OldSettings.profileNames ()) do
            Assert.True(Ctx.readSettings (Some name))
            Ctx.applySettings ()
            Assert.Equal(name, Ctx.getSelectedProperties ())
            let profile = Settings.getProfile (Settings.getDocument ()) name
            for item in Settings.items do
                Assert.Equal((name, item.name, Settings.valueOf machine profile item), (name, item.name, Ctx.ForTests.currentSetting item))
            match Settings.getCustomTable profile with
            | Settings.Table(t, m) ->
                Ctx.ForTests.setBoolean DataID.customAccelTable true
                Assert.Equal<int[]>(t, Ctx.getAccelThreshold ())
                Assert.Equal<double[]>(m, Ctx.getAccelMultiplier ())
                loadProfile name
            | _ -> Assert.True(Ctx.ForTests.isCustomTableDisabled ())
            Assert.Equal<string[]>(Settings.getEntries machine profile Settings.EXCLUSIONS, Ctx.getExcludedPrograms ())
            Assert.Equal<string[]>(Settings.getEntries machine profile Settings.HSCROLL, Ctx.getHScrollPrograms ())
            Assert.Equal<(string * ProgramSettings.Overrides)[]>(Settings.getPrograms machine profile, Ctx.programSettings.Programs)
            // Nothing is changed by running
            Ctx.storeProperties ()
            Assert.False(Settings.isUnstored ())
        let text = Settings.toText (Settings.getDocument ())
        Assert.Equal(text, (match Settings.load (OldSettings.migrate machine) with
                            | Ok () -> Settings.toText (Settings.getDocument ())
                            | Error e -> failwithf "%A" e))
        Assert.Equal(Remap.readCommonIn (Settings.getDocument ()) |> Result.defaultWith (fun _ -> Remap.defaultConfig ()), Remap.getConfig ()))
    // The default values again, for the tests after
    loadEmpty ()
