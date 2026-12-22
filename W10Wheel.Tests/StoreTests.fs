module StoreTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// What Ctx knows of the properties files (loaded, the errors of a load and of a store), as the
// Rust version tests it (w10wheel.rs, properties.rs). In a folder of the tests (Properties.USER_DIR, set by Harness),
// not the user's.

open System
open System.IO
open Xunit
open Harness

let private propertiesPath () = Properties.getPath Properties.DEFAULT_DEF
let private exclusionsPath () = Properties.getExclusionsPath Properties.DEFAULT_DEF

// The folder emptied, the Default properties loaded from it (none: the default values)
let private loadEmpty () =
    reset DataID.RightDrag DataID.None
    for f in Directory.GetFiles(Properties.USER_DIR) do
        File.SetAttributes(f, FileAttributes.Normal)
        File.Delete(f)
    Ctx.setSelectedProperties Properties.DEFAULT_DEF
    Ctx.loadProperties ()

// The file opened by another program that shares nothing (e.g. an editor writing it): it can be
// neither read nor written
let private locked (path: string) =
    new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)

let private readOnly (path: string) (b: bool) =
    File.SetAttributes(path, if b then FileAttributes.ReadOnly else FileAttributes.Normal)

let private status () = Ctx.ForTests.storeStatus ()

let private NOT_SAVED = Some "The changes could not be saved to the properties file"
let private NOT_READ = Some "The properties file could not be read"
let private EXCLUSIONS_NOT_SAVED = Some "The changes could not be saved to the exclusions file"
let private EXCLUSIONS_NOT_READ = Some "The exclusions file could not be read: changes are not saved"

[<Fact>]
let ``a Reload that fails keeps the properties loaded, and the stores after it`` () =
    loadEmpty ()
    Assert.Equal(None, status ())
    Ctx.ForTests.setNumber DataID.pollTimeout 300
    Ctx.storeProperties ()
    Assert.True(File.Exists(propertiesPath ()))
    Assert.Equal(None, status ())

    // The file cannot be read: the settings stay, still stored, with why
    do
        use _f = locked (propertiesPath ())
        Assert.False(Ctx.ForTests.reloadProperties ())
        Assert.Equal(NOT_READ, status ())

        // A change while it cannot be written: not stored, told before the error of the load
        Ctx.ForTests.setNumber DataID.pollTimeout 350
        Ctx.storeProperties ()
        Assert.Equal(NOT_SAVED, status ())

    // Stored when it can be written again; the error of the load is kept until a load succeeds
    Ctx.storeProperties ()
    Assert.Equal(NOT_READ, status ())
    Assert.Contains("pollTimeout=350", File.ReadAllText(propertiesPath ()))
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Equal(None, status ())

[<Fact>]
let ``the properties not read at startup are not stored`` () =
    loadEmpty ()
    Ctx.ForTests.setNumber DataID.pollTimeout 300
    Ctx.storeProperties ()
    let before = File.ReadAllText(propertiesPath ())
    do
        use _f = locked (propertiesPath ())
        Ctx.loadProperties ()
        Assert.Equal(Some "The properties file could not be read: changes are not saved", status ())
    Ctx.ForTests.setNumber DataID.pollTimeout 400
    Ctx.storeProperties ()
    Assert.Equal(before, File.ReadAllText(propertiesPath ()))

[<Fact>]
let ``other properties than Default not found at startup are not loaded, nor written again`` () =
    // Deleted during the question of the administrator (they existed when they were selected)
    loadEmpty ()
    Ctx.setSelectedProperties "Game"
    try
        Ctx.loadProperties ()
        Assert.Equal(Some "The properties file could not be read: changes are not saved", status ())
        Ctx.ForTests.setNumber DataID.pollTimeout 400
        Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
        Ctx.storeProperties ()
        Assert.Empty(Directory.GetFiles(Properties.USER_DIR))
    finally
        loadEmpty ()
    // Default may have no file yet
    Assert.Equal(None, status ())

[<Fact>]
let ``do not ask again is stored in the properties selected, not in a new file of other than Default`` () =
    loadEmpty ()
    let game = Properties.getPath "Game"
    Ctx.setSelectedProperties "Game"
    try
        // Its other lines are kept
        File.WriteAllText(game, "pollTimeout=400\r\n")
        Ctx.storeNoAdminCheck ()
        let text = File.ReadAllText(game)
        Assert.Contains("pollTimeout=400", text)
        Assert.Contains("adminCheck=False", text)

        // Deleted during the question of the administrator
        File.Delete(game)
        Ctx.storeNoAdminCheck ()
        Assert.Empty(Directory.GetFiles(Properties.USER_DIR))
    finally
        loadEmpty ()

    // Default may have no file yet
    Ctx.storeNoAdminCheck ()
    Assert.Contains("adminCheck=False", File.ReadAllText(propertiesPath ()))
    loadEmpty ()

[<Fact>]
let ``the lists of programs are read and stored though the properties are not read at startup``() =
    loadEmpty ()
    Ctx.storeProperties ()
    Properties.writeExclusions (exclusionsPath ()) [| EXCLUDED_PROGRAM |]
    use _f = locked (propertiesPath ())
    Ctx.loadProperties ()
    Assert.Equal<string[]>([| EXCLUDED_PROGRAM |], Ctx.getExcludedPrograms ())
    Assert.NotEmpty(Ctx.getHScrollPrograms ())
    Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM; @"C:\Games\other.exe" |]
    Ctx.storeProperties ()
    Assert.Equal(2, File.ReadAllLines(exclusionsPath ()).Length)

[<Fact>]
let ``the exclusions' store error is kept through a Reload that cannot read them`` () =
    loadEmpty ()
    Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
    Ctx.storeProperties ()
    Assert.True(File.Exists(exclusionsPath ()))

    // Read-only: their change is not stored
    readOnly (exclusionsPath ()) true
    try
        Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM; @"C:\Other\other.exe" |]
        Ctx.storeProperties ()
        Assert.Equal(EXCLUSIONS_NOT_SAVED, status ())

        // A Reload that cannot read them keeps the list running and the error of its store
        do
            use _f = locked (exclusionsPath ())
            Assert.True(Ctx.ForTests.reloadProperties ())
            Assert.Equal(EXCLUSIONS_NOT_READ, status ())
            Assert.Equal<string[]>([| EXCLUDED_PROGRAM; @"C:\Other\other.exe" |], Ctx.getExcludedPrograms ())
            match Ctx.ForTests.unstoredReason false with
            | Some(:? UnauthorizedAccessException) -> ()
            | other -> failwithf "not the error of the store: %A" other
    finally
        readOnly (exclusionsPath ()) false

    // Read again: the list of the file, nothing left not stored
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Equal(None, status ())
    Assert.Equal<string[]>([| EXCLUDED_PROGRAM |], Ctx.getExcludedPrograms ())

[<Fact>]
let ``the reason of the changes not stored, of both files`` () =
    loadEmpty ()
    Ctx.ForTests.setNumber DataID.pollTimeout 300
    Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
    Ctx.storeProperties ()

    readOnly (propertiesPath ()) true
    readOnly (exclusionsPath ()) true
    try
        Ctx.ForTests.setNumber DataID.pollTimeout 350
        Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM; @"C:\Other\other.exe" |]
        Ctx.storeProperties ()
        let reason settings =
            match Ctx.ForTests.unstoredReason settings with
            | Some e -> e.Message
            | None -> ""
        // Of the settings if some are left, else of the excluded programs
        Assert.Contains(Path.GetFileName(propertiesPath ()), reason true)
        Assert.Contains(Path.GetFileName(exclusionsPath ()), reason false)
    finally
        readOnly (propertiesPath ()) false
        readOnly (exclusionsPath ()) false

[<Fact>]
let ``the reason of the changes not stored is of the list changed, not of another not read`` () =
    loadEmpty ()
    let hScrollPath = Properties.getListPath Properties.HSCROLL_EXT Properties.DEFAULT_DEF
    Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
    Ctx.setHScrollPrograms [| @"C:\Apps\one.exe" |]
    Ctx.storeProperties ()
    // The excluded programs not read at a Reload (not changed), H-Scroll Compatibility changed and
    // not written (read-only)
    do
        use _f = locked (exclusionsPath ())
        Assert.True(Ctx.ForTests.reloadProperties ())
    readOnly hScrollPath true
    try
        Ctx.setHScrollPrograms [| @"C:\Apps\one.exe"; @"C:\Apps\two.exe" |]
        Ctx.storeProperties ()
        match Ctx.ForTests.unstoredReason false with
        | Some(:? UnauthorizedAccessException as e) -> Assert.Contains(Path.GetFileName(hScrollPath), e.Message)
        | other -> failwithf "not the error of the H-Scroll Compatibility file: %A" other
        // And the warning of the settings dialog
        Assert.Equal(Some "The changes could not be saved to the H-Scroll Compatibility file", status ())
    finally
        readOnly hScrollPath false

[<Fact>]
let ``dragThreshold is loaded in 0 - 500, else it is its default 3`` () =
    loadEmpty ()
    Assert.Equal(Some "3", Ctx.ForTests.defaultSetting DataID.dragThreshold)
    let load (lines: string list) =
        File.WriteAllText(propertiesPath (), String.Join("\r\n", lines) + "\r\n")
        Assert.True(Ctx.ForTests.reloadProperties ())
        Ctx.getDragThreshold ()
    Assert.Equal(500, load [ "dragThreshold=500" ])
    // 0 stored (the default before 3) is kept
    Assert.Equal(0, load [ "dragThreshold=0" ])
    Assert.Equal(3, load [ "dragThreshold=501" ])
    Assert.Equal(7, load [ "dragThreshold=7" ])
    Assert.Equal(3, load [ "dragThreshold=-1" ])
    Assert.Equal(7, load [ "dragThreshold=7" ])
    Assert.Equal(3, load [ "dragThreshold=x" ])
    // Missing (the properties of 2.16.1 and before)
    Assert.Equal(7, load [ "dragThreshold=7" ])
    Assert.Equal(3, load [ "cursorChange=true" ])
    Ctx.ForTests.setNumber DataID.dragThreshold 0

[<Fact>]
let ``the modifier keys of the drag triggers and reinstallHooks are loaded, else their defaults`` () =
    loadEmpty ()
    let modifiers =
        [ DataID.ignoreDragWithShift, Ctx.isIgnoreDragWithShift; DataID.ignoreDragWithCtrl, Ctx.isIgnoreDragWithCtrl
          DataID.ignoreDragWithAlt, Ctx.isIgnoreDragWithAlt; DataID.ignoreDragWithWin, Ctx.isIgnoreDragWithWin ]
    for id, _ in modifiers do
        Assert.Equal(Some false, Ctx.ForTests.defaultSetting id |> Option.map Boolean.Parse)
    Assert.Equal(Some true, Ctx.ForTests.defaultSetting DataID.reinstallHooks |> Option.map Boolean.Parse)
    let load (lines: string list) =
        File.WriteAllText(propertiesPath (), String.Join("\r\n", lines) + "\r\n")
        Assert.True(Ctx.ForTests.reloadProperties ())
    for id, isSet in modifiers do
        load [ id + "=true" ]
        Assert.True(isSet ())
        // Missing (the properties of 2.17.0 and before)
        load [ "cursorChange=true" ]
        Assert.False(isSet ())
    load [ "reinstallHooks=false" ]
    Assert.False(Ctx.isReinstallHooksAfterResume ())
    load [ "cursorChange=true" ]
    Assert.True(Ctx.isReinstallHooksAfterResume ())

[<Fact>]
let ``the new double triggers are read by both names, stored by the long one when changed`` () =
    // Not written while it is the default, written when set (a file there: only the settings
    // changed are written)
    loadEmpty ()
    File.WriteAllText(propertiesPath (), "pollTimeout=250\r\n")
    Assert.True(Ctx.ForTests.reloadProperties ())
    Ctx.ForTests.setNumber DataID.pollTimeout 300
    Ctx.storeProperties ()
    Assert.DoesNotContain("firstTrigger", File.ReadAllText(propertiesPath ()))
    Ctx.ForTests.setTrigger DataID.LX1
    Ctx.storeProperties ()
    Assert.Contains("firstTrigger=LX1Trigger\r\n", File.ReadAllText(propertiesPath ()))
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.True(Ctx.isTrigger Mouse.LX1Trigger)

    let load (line: string) =
        File.WriteAllText(propertiesPath (), line + "\r\n")
        Assert.True(Ctx.ForTests.reloadProperties ())
    for name, t in [ DataID.LX1, Mouse.LX1Trigger; DataID.LX2, Mouse.LX2Trigger
                     DataID.RX1, Mouse.RX1Trigger; DataID.RX2, Mouse.RX2Trigger ] do
        load ("firstTrigger=" + name)
        Assert.True(Ctx.isTrigger t)
        load ("firstTrigger=" + name + "Trigger")
        Assert.True(Ctx.isTrigger t)

[<Fact>]
let ``the defaults are those of a start, not the settings of a test`` () =
    // Reset to defaults sets them back (resetSettings): kept before the tests changed any setting
    loadEmpty ()
    Assert.Equal(Some "RightDragTrigger", Ctx.ForTests.defaultSetting DataID.firstTrigger)
    Assert.Equal(Some DataID.VK_NONCONVERT, Ctx.ForTests.defaultSetting DataID.targetVKCode)
    Assert.Equal(Some "200", Ctx.ForTests.defaultSetting DataID.pollTimeout)

[<Fact>]
let ``a Reload that excludes the program under a waiting LR trigger ends its wait`` () =
    // The LR trigger waits over a program, then a Reload excludes it (the input thread handles the
    // down while the UI thread loads): the wait ends as by a move, its down resent (the trigger
    // pressed there passes), and the other button pressed there does not start scroll mode
    loadEmpty ()
    Ctx.ForTests.setTrigger DataID.LR
    Ctx.storeProperties ()
    addExcludedPoint 100 100
    Assert.Equal(Suppress, down Left 100 100 1000)
    Properties.writeExclusions (exclusionsPath ()) [| EXCLUDED_PROGRAM |]
    Assert.True(Ctx.ForTests.reloadProperties ())
    let downs = takeSent 1 1000
    Assert.Equal<(Button * bool) list>([ (Left, true) ], downs |> List.choose buttonOfInput)
    Assert.Equal(Pass, receive downs.Head)
    Assert.False(waitTimesOut ())
    Assert.Equal(Pass, down Right 100 100 1050)
    Assert.False(isScrolling ())
    // The up of the resent down passes, and the other button's
    Assert.Equal(Pass, up Left 100 100 1100)
    Assert.True(noneSent 50)
    Assert.Equal(Pass, up Right 100 100 1150)

[<Fact>]
let ``H-Scroll Compatibility has Explorer by default, keeps an empty list, and Reset sets it back`` () =
    let path () = Properties.getListPath Properties.HSCROLL_EXT Properties.DEFAULT_DEF
    let explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")
    // Its file not found: Explorer, and no file written for it
    loadEmpty ()
    Assert.Equal<string[]>([| explorer |], Ctx.getHScrollPrograms ())
    Ctx.storeProperties ()
    Assert.False(File.Exists(path ()))

    // Explorer removed: an empty file, read as none
    Ctx.setHScrollPrograms [||]
    Ctx.storeProperties ()
    Assert.True(File.Exists(path ()))
    Assert.Equal("", File.ReadAllText(path ()))
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Empty(Ctx.getHScrollPrograms ())

    // Reset to defaults: Explorer again, the file deleted; the excluded programs none
    Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
    Ctx.ForTests.resetToDefaults ()
    Assert.Equal<string[]>([| explorer |], Ctx.getHScrollPrograms ())
    Assert.Empty(Ctx.getExcludedPrograms ())
    Assert.False(File.Exists(path ()))
    Assert.False(File.Exists(exclusionsPath ()))
    Assert.Equal(None, status ())

[<Fact>]
let ``a custom table set is stored, and its lines read are not written again`` () =
    loadEmpty ()
    Ctx.ForTests.setCustomTable [| 1; 5; 10 |] [| 1.0; 2.5; 4.0 |]
    Ctx.ForTests.setBoolean DataID.customAccelTable true
    Ctx.storeProperties ()
    let text = File.ReadAllText(propertiesPath ())
    Assert.Contains("customAccelThreshold=1, 5, 10", text)
    Assert.Contains("customAccelMultiplier=1.0, 2.5, 4.0", text)

    // Read back as the same table
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Equal<int[]>([| 1; 5; 10 |], Ctx.getAccelThreshold ())
    Assert.Equal<double[]>([| 1.0; 2.5; 4.0 |], Ctx.getAccelMultiplier ())

    // The lines as written in the file (their spaces, a comment) stay when another setting is
    // stored, valid or not
    for threshold in [ "1,5,10 # mine"; "10,5,1 # mine" ] do
        let lines = [| "customAccelThreshold=" + threshold; "customAccelMultiplier=1.0,2.5,4.0" |]
        File.WriteAllText(propertiesPath (), String.Join("\r\n", lines) + "\r\n")
        Assert.True(Ctx.ForTests.reloadProperties ())
        Ctx.ForTests.setNumber DataID.pollTimeout 300
        Ctx.storeProperties ()
        let text = File.ReadAllText(propertiesPath ())
        Assert.Contains("customAccelThreshold=" + threshold + "\r\n", text)
        Assert.Contains("customAccelMultiplier=1.0,2.5,4.0\r\n", text)
        Assert.Contains("pollTimeout=300", text)

    // Set again: written in place of the lines (the comment kept)
    Ctx.ForTests.setCustomTable [| 0; 20 |] [| 0.5; 3.25 |]
    Ctx.storeProperties ()
    let text = File.ReadAllText(propertiesPath ())
    Assert.Contains("customAccelThreshold=0, 20 # mine", text)
    Assert.Contains("customAccelMultiplier=0.5, 3.25", text)
    Assert.Equal(None, status ())

// The file edited outside W10Wheel and not reloaded
let private editFile (lines: string[]) =
    File.WriteAllText(propertiesPath (), String.Join("\r\n", lines) + "\r\n")

[<Fact>]
let ``the thresholds and the multipliers of the custom table are written together`` () =
    loadEmpty ()
    editFile [| "customAccelThreshold=1,3"; "customAccelMultiplier=1.0,2.0" |]
    Assert.True(Ctx.ForTests.reloadProperties ())
    // A row added in the file, then the multipliers only changed in the dialog
    editFile [| "customAccelThreshold=1,3,5"; "customAccelMultiplier=1.0,2.0" |]
    Ctx.ForTests.setCustomTable [| 1; 3 |] [| 1.0; 4.0 |]
    Ctx.storeProperties ()
    let text = File.ReadAllText(propertiesPath ())
    Assert.Contains("customAccelThreshold=1, 3\r\n", text)
    Assert.Contains("customAccelMultiplier=1.0, 4.0\r\n", text)

[<Fact>]
let ``a file of the name Default is not listed, whatever its case`` () =
    loadEmpty ()
    let file name = Path.Combine(Properties.USER_DIR, sprintf ".W10Wheel.%s.properties" name)
    for name in [ "default"; "Defaults" ] do File.WriteAllText(file name, "")
    Assert.Equal<string[]>([| file "Defaults" |], Properties.getPropFiles ())
    for name in [ "default"; "Defaults" ] do File.Delete(file name)

[<Fact>]
let ``the properties are listed by name without case``() =
    loadEmpty ()
    let file name = Path.Combine(Properties.USER_DIR, sprintf ".W10Wheel.%s.properties" name)
    let names = [ "_x"; "Delta"; "apple"; "Banana"; "a"; "a b" ]
    for name in names do File.WriteAllText(file name, "")
    Assert.Equal<string[]>([| "a"; "a b"; "apple"; "Banana"; "Delta"; "_x" |],
                           Properties.getPropFiles () |> Array.map Properties.getUserDefName)
    for name in names do File.Delete(file name)
    Assert.True(Apps.entryOrder "A" "a" < 0)

[<Fact>]
let ``a file of the name Default is not found by its name either, whatever its case`` () =
    loadEmpty ()
    let file name = Path.Combine(Properties.USER_DIR, sprintf ".W10Wheel.%s.properties" name)
    for name in [ "default"; "Defaults" ] do File.WriteAllText(file name, "")
    try
        for name in [ "default"; "DEFAULT" ] do Assert.Equal(None, Properties.findName name)
        Assert.Equal(Some "Default", Properties.findName "Default")
        Assert.Equal(Some "Defaults", Properties.findName "defaults")
        Assert.Equal(None, Properties.findName "Missing")
    finally
        for name in [ "default"; "Defaults" ] do File.Delete(file name)

[<Fact>]
let ``properties are found by name in any case as Windows compares the names of files`` () =
    loadEmpty ()
    let file name = Path.Combine(Properties.USER_DIR, sprintf ".W10Wheel.%s.properties" name)
    // The micro sign, the Greek capital mu, and the full-width A: the Greek small mu is the second
    let names = [ "\u00B5"; "\u039C"; "\uFF21" ]
    for name in names do File.WriteAllText(file name, "")
    try
        for name in names do Assert.Equal(Some name, Properties.findName name)
        Assert.Equal(Some "\u039C", Properties.findName "\u03BC")
        Assert.Equal(Some "\uFF21", Properties.findName "\uFF41")
    finally
        for name in names do File.Delete(file name)

[<Fact>]
let ``the keys are compared and sorted by ordinal`` () =
    let p = Properties.Properties()
    p.LoadLines [| "horizontalScroll=True"; "hWheelMove=60"; "poll\u00ADTimeout=300" |]
    Assert.Equal(None, p.GetPropertyOption "pollTimeout")
    Assert.Equal<string list>([ "hWheelMove"; "horizontalScroll"; "poll\u00ADTimeout" ], p.Keys)

[<Fact>]
let ``Reset to defaults keeps the custom table of the file`` () =
    loadEmpty ()
    editFile [| "customAccelThreshold=1,3"; "customAccelMultiplier=1.0,2.0" |]
    Assert.True(Ctx.ForTests.reloadProperties ())
    // Edited in the file and not reloaded: kept, as the other keys that are not settings
    editFile [| "customAccelThreshold=1,3,5 # mine"; "customAccelMultiplier=1.0,2.0,3.0" |]
    Ctx.ForTests.resetToDefaults ()
    let text = File.ReadAllText(propertiesPath ())
    Assert.Contains("customAccelThreshold=1,3,5 # mine\r\n", text)
    Assert.Contains("customAccelMultiplier=1.0,2.0,3.0\r\n", text)
    Assert.Contains("pollTimeout=", text)

    // Set and not stored yet (e.g. the file could not be written): written by the reset
    Assert.True(Ctx.ForTests.reloadProperties ())
    do
        use _f = locked (propertiesPath ())
        Ctx.ForTests.setCustomTable [| 2; 4 |] [| 1.5; 2.5 |]
        Ctx.storeProperties ()
    Ctx.ForTests.resetToDefaults ()
    let text = File.ReadAllText(propertiesPath ())
    Assert.Contains("customAccelThreshold=2, 4 # mine\r\n", text)
    Assert.Contains("customAccelMultiplier=1.5, 2.5\r\n", text)
    Assert.Equal(None, status ())
