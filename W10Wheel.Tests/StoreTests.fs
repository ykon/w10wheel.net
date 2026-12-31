module StoreTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The settings of the selected profile loaded from the settings file, and stored in it (Ctx, on Settings): in
// a folder of the tests (Properties.USER_DIR, set by Harness), not the user's. The file itself:
// SettingsFileTests.

open System
open System.IO
open System.Text.Json
open Xunit
open Harness

let private start () =
    reset DataID.RightDrag DataID.None
    loadEmpty ()

let private status () = Ctx.ForTests.storeStatus ()

let private NOT_SAVED = Some "The changes could not be saved to the properties file"
let private NOT_READ = Some "The properties file could not be read: changes are not saved"

let private load (lines: string list) =
    writeProfile DEFAULT lines
    Assert.True(Ctx.ForTests.reloadProperties ())

let private setTimeout (ms: int) = Ctx.ForTests.setNumber DataID.pollTimeout ms

let private writeText (text: string) = File.WriteAllText(settingsPath (), text)

[<Fact>]
let ``after a Reload that fails the settings stay, and nothing is stored until one succeeds`` () =
    start ()
    setTimeout 300
    Ctx.storeProperties ()
    Assert.Equal(None, status ())
    let before = File.ReadAllText(settingsPath ())
    do
        use _f = lockSettings ()
        Assert.False(Ctx.ForTests.reloadProperties ())
    Assert.Equal(NOT_READ, status ())
    Assert.Equal(300, Ctx.getPollTimeout ())

    // Changed: in use only
    setTimeout 350
    Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
    Ctx.storeProperties ()
    Assert.Equal(before, File.ReadAllText(settingsPath ()))
    Assert.Equal(350, Ctx.getPollTimeout ())
    Assert.Contains(settingsPath (), (Ctx.ForTests.unstoredReason ()).Value)

    // Read again: the changes are lost, the next ones are stored
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Equal(None, status ())
    Assert.Equal(None, Ctx.ForTests.unstoredReason ())
    Assert.Equal(300, Ctx.getPollTimeout ())
    Assert.Empty(Ctx.getExcludedPrograms ())
    setTimeout 360
    Ctx.storeProperties ()
    Assert.Equal<string list>([ "pollTimeout=360" ], storedSettings DEFAULT)

[<Fact>]
let ``the settings not read at startup are the default values, their changes not stored`` () =
    start ()
    load [ "pollTimeout=300"; "firstTrigger=MiddleTrigger" ]
    writeList DEFAULT Settings.EXCLUSIONS [| EXCLUDED_PROGRAM |]
    let before = File.ReadAllText(settingsPath ())
    // As at a start: nothing read yet
    Settings.ForTests.reset ()
    do
        use _f = lockSettings ()
        loadProfile DEFAULT
    Assert.Equal(NOT_READ, status ())
    Assert.Equal(200, Ctx.getPollTimeout ())
    Assert.True(Ctx.isTrigger Mouse.RightDragTrigger)
    Assert.Empty(Ctx.getExcludedPrograms ())
    Assert.Equal(1, (Ctx.getHScrollPrograms ()).Length)
    Assert.Equal(None, Ctx.ForTests.unstoredReason ())
    setTimeout 400
    Ctx.storeNoAdminCheck ()
    Ctx.storeProperties ()
    Assert.True((Ctx.ForTests.unstoredReason ()).IsSome)
    Assert.Equal(before, File.ReadAllText(settingsPath ()))
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Equal(300, Ctx.getPollTimeout ())
    Assert.Equal<string[]>([| EXCLUDED_PROGRAM |], Ctx.getExcludedPrograms ())

[<Fact>]
let ``a file of a newer version is told as such, and left as it is`` () =
    start ()
    let newer = """{ "version": 2, "profiles": { "Default": { "settings": { "pollTimeout": 300 } } } }"""
    writeText newer
    Settings.ForTests.reset ()
    loadProfile DEFAULT
    Assert.Equal(Some "The settings file is of a newer version: changes are not saved", status ())
    Assert.Equal(200, Ctx.getPollTimeout ())
    setTimeout 400
    Ctx.storeProperties ()
    Assert.Equal(newer, File.ReadAllText(settingsPath ()))
    Ctx.showStartupLoadError ()
    let shown = Assert.Single(takeErrorsShown ())
    Assert.StartsWith(Ctx.convLang "The settings file is of a newer version", shown)
    Assert.Contains(settingsPath (), shown)
    loadEmpty ()

[<Fact>]
let ``a file that is not valid is told once at startup, with its path and why`` () =
    start ()
    writeText "{ broken"
    Settings.ForTests.reset ()
    loadProfile DEFAULT
    Ctx.showStartupLoadError ()
    let shown = Assert.Single(takeErrorsShown ())
    Assert.StartsWith(Ctx.convLang "The properties file could not be read", shown)
    Assert.Contains(settingsPath (), shown)
    // Longer than these two: why
    Assert.True(shown.Split('\n').Length >= 4, shown)
    loadEmpty ()

[<Fact>]
let ``the profile of the argument is that of the file, else Default`` () =
    start ()
    for name in [ "Game"; "Ünï" ] do writeProfile name [ "pollTimeout=400" ]
    editSettings (fun root -> root.["profiles"].["default"] <- Nodes.JsonNode.Parse """{ "settings": { "pollTimeout": 450 } }""")
    let selected (name: string option) =
        let found = Ctx.readSettings name
        found, Ctx.getSelectedProperties ()
    Assert.Equal((true, DEFAULT), selected None)
    for name, expected in [ "Game", (true, "Game"); "gAME", (true, "Game"); "ünÏ", (true, "Ünï")
                            "DEFAULT", (true, DEFAULT); "default", (true, DEFAULT)
                            "Missing", (false, DEFAULT); "", (false, DEFAULT); "a|b", (false, DEFAULT) ] do
        Assert.Equal((name, expected), (name, selected (Some name)))
    // Not read: there is no telling, but for the names that no profile can have
    Settings.ForTests.reset ()
    use _f = lockSettings ()
    for name, expected in [ "Game", (true, "Game"); "gAME", (true, "gAME"); "Missing", (true, "Missing")
                            "default", (true, DEFAULT); "a|b", (false, DEFAULT); " ", (false, DEFAULT) ] do
        Assert.Equal((name, expected), (name, selected (Some name)))
    Assert.Equal((true, "Missing"), selected (Some "Missing"))
    Ctx.applySettings ()
    // Neither switched nor listed
    Assert.Equal(None, Ctx.findProperties "Game")
    Ctx.switchPropertiesTo "Game"
    Assert.Equal("Missing", Ctx.getSelectedProperties ())
    // Once it is read
    _f.Dispose()
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Equal(DEFAULT, Ctx.getSelectedProperties ())
    Assert.Equal(Some "Game", Ctx.findProperties "game")
    loadEmpty ()

[<Fact>]
let ``the language of the errors before the lock is read without writing anything`` () =
    start ()
    let old name = Properties.getPath name
    let ERROR = "Error"
    let shown () = Ctx.convStartupLang ERROR
    File.WriteAllText(old DEFAULT, "uiLanguage=en")
    File.WriteAllText(old "Game", "uiLanguage=ja")
    for profile, expected in [ None, "Error"; Some "game", "エラー"; Some "Missing", "Error" ] do
        Ctx.peekLanguage profile
        Assert.Equal(expected, shown ())
    Assert.False(File.Exists(settingsPath ()))
    // Then migrated
    Assert.True(Ctx.readSettings (Some "Game"))
    Assert.Equal("エラー", shown ())
    Assert.Equal<string list>([ DEFAULT; "Game" ], storedProfiles ())
    Ctx.applySettings ()
    Assert.Equal(DataID.Japanese, Ctx.getUILanguage ())
    loadEmpty ()

[<Fact>]
let ``do not ask again is stored at once in the profile selected`` () =
    start ()
    writeProfile "Game" [ "pollTimeout=400" ]
    Assert.True(Ctx.readSettings (Some "Game"))
    Assert.True(Ctx.isAdminCheckStored ())
    Ctx.storeNoAdminCheck ()
    Assert.Equal<string list>([ "pollTimeout=400"; "adminCheck=false" ], storedSettings "Game")
    Assert.False(Ctx.isAdminCheckStored ())
    Ctx.applySettings ()
    Ctx.storeProperties ()
    Assert.Equal<string list>([ "Game" ], storedProfiles ())
    // Without a file
    start ()
    Ctx.storeNoAdminCheck ()
    Assert.Equal<string list>([ "adminCheck=false" ], storedSettings DEFAULT)
    loadEmpty ()

[<Fact>]
let ``what cannot be stored is told, in use, and stored with the next change`` () =
    start ()
    setTimeout 300
    Ctx.storeProperties ()
    setSettingsReadOnly true
    try
        setTimeout 350
        Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
        Ctx.setHScrollPrograms [||]
        Ctx.storeProperties ()
        Assert.Equal(NOT_SAVED, status ())
        Assert.Contains(settingsPath (), (Ctx.ForTests.unstoredReason ()).Value)
        Assert.Equal<string list>([ "pollTimeout=300" ], storedSettings DEFAULT)
        // Undone: nothing is left
        setTimeout 300
        Ctx.setExcludedPrograms [||]
        Ctx.ForTests.resetToDefaults ()
        setTimeout 300
        Ctx.storeProperties ()
        Assert.Equal(None, status ())
        Assert.Equal(None, Ctx.ForTests.unstoredReason ())
        setTimeout 350
        Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
        Ctx.storeProperties ()
    finally
        setSettingsReadOnly false
    Ctx.setHScrollPrograms [||]
    Ctx.storeProperties ()
    Assert.Equal(None, status ())
    Assert.Equal<string list>([ "pollTimeout=350" ], storedSettings DEFAULT)
    Assert.Equal<string[]>([| EXCLUDED_PROGRAM |], storedList DEFAULT Settings.EXCLUSIONS)
    Assert.True(isListStored DEFAULT Settings.HSCROLL)
    Assert.Empty(storedList DEFAULT Settings.HSCROLL)

[<Fact>]
let ``only the settings changed are written, what is not valid or not known stays`` () =
    start ()
    load [ "future=1"; "firstTrigger=RightDrag"; "pollTimeout=9999"; "cursorChange=yes"; "targetVKCode=null" ]
    editSettings (fun root ->
        Settings.setEntries { language = "en"; windowsDir = "" } root DEFAULT Settings.EXCLUSIONS [| EXCLUDED_PROGRAM |]
        (Settings.getProfile root DEFAULT).Value.[Settings.EXCLUSIONS].AsArray().Add(5))
    Assert.True(Ctx.ForTests.reloadProperties ())
    let text = File.ReadAllText(settingsPath ())
    Ctx.storeProperties ()
    Assert.Equal(text, File.ReadAllText(settingsPath ()))
    Ctx.ForTests.setNumber DataID.scrollLocktime 250
    Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM; @"C:\Games\other.exe" |]
    Ctx.storeProperties ()
    Assert.Equal<string list>(
        [ "future=1"; "firstTrigger=RightDrag"; "pollTimeout=9999"; "cursorChange=yes"; "targetVKCode=null"; "scrollLocktime=250" ],
        storedSettings DEFAULT)
    let list = (Nodes.JsonNode.Parse(File.ReadAllText(settingsPath ()))).["profiles"].[DEFAULT].[Settings.EXCLUSIONS].AsArray()
    Assert.Equal(3, list.Count)
    // Changed, and back to the value it had been read as
    setTimeout 210
    Ctx.storeProperties ()
    setTimeout 200
    Ctx.storeProperties ()
    Assert.Contains("pollTimeout=200", storedSettings DEFAULT)

[<Fact>]
let ``the keyboard hook that cannot be installed stays on in the file`` () =
    start ()
    load [ "uiLanguage=en"; "targetVKCode=VK_PAUSE" ]
    let stored () = storedSettings DEFAULT |> List.filter (fun s -> s.StartsWith DataID.keyboardHook)
    writeProfile DEFAULT [ "uiLanguage=en"; "targetVKCode=VK_PAUSE"; "keyboardHook=true" ]
    keyboardHookFails <- true
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.False(Ctx.isKeyboardHook ())
    setTimeout 300
    Ctx.storeProperties ()
    Assert.Equal<string list>([ "keyboardHook=true" ], stored ())
    // Copied so by an Add
    Ctx.ForTests.addProperties "Test"
    Assert.Contains("keyboardHook=true", storedSettings "Test")
    Ctx.switchPropertiesTo DEFAULT

    // Turned on by the user, then off
    keyboardHookFails <- false
    Ctx.ForTests.setBoolean DataID.keyboardHook true
    Ctx.storeProperties ()
    Assert.Equal<string list>([ "keyboardHook=true" ], stored ())
    Ctx.ForTests.setBoolean DataID.keyboardHook false
    Ctx.storeProperties ()
    Assert.Equal<string list>([ "keyboardHook=false" ], stored ())
    // Tried again by a load
    writeProfile DEFAULT [ "uiLanguage=en"; "targetVKCode=VK_PAUSE"; "keyboardHook=true" ]
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.True(Ctx.isKeyboardHook ())
    takeErrorsShown () |> ignore
    loadEmpty ()

[<Fact>]
let ``dragThreshold is loaded in 0 - 500, else it is its default 3`` () =
    start ()
    let load (lines: string list) =
        load lines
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
    start ()
    let modifiers =
        [ DataID.ignoreDragWithShift, Ctx.isIgnoreDragWithShift; DataID.ignoreDragWithCtrl, Ctx.isIgnoreDragWithCtrl
          DataID.ignoreDragWithAlt, Ctx.isIgnoreDragWithAlt; DataID.ignoreDragWithWin, Ctx.isIgnoreDragWithWin ]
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
    start ()
    load [ "pollTimeout=250" ]
    Ctx.ForTests.setTrigger DataID.LX1
    Ctx.storeProperties ()
    Assert.Equal<string list>([ "pollTimeout=250"; "firstTrigger=LX1Trigger" ], storedSettings DEFAULT)
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.True(Ctx.isTrigger Mouse.LX1Trigger)
    for name, t in [ DataID.LX1, Mouse.LX1Trigger; DataID.LX2, Mouse.LX2Trigger
                     DataID.RX1, Mouse.RX1Trigger; DataID.RX2, Mouse.RX2Trigger ] do
        load [ "firstTrigger=" + name ]
        Assert.True(Ctx.isTrigger t)
        load [ "firstTrigger=" + name + "Trigger" ]
        Assert.True(Ctx.isTrigger t)

[<Fact>]
let ``a Reload that excludes the program under a waiting LR trigger ends its wait`` () =
    // The LR trigger waits over a program, then a Reload excludes it (the input thread handles the
    // down while the UI thread loads): the wait ends as by a move, its down resent (the trigger
    // pressed there passes), and the other button pressed there does not start scroll mode
    start ()
    Ctx.ForTests.setTrigger DataID.LR
    Ctx.storeProperties ()
    addExcludedPoint 100 100
    Assert.Equal(Suppress, down Left 100 100 1000)
    writeList DEFAULT Settings.EXCLUSIONS [| EXCLUDED_PROGRAM |]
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
    let explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")
    let isStored () = isListStored DEFAULT Settings.HSCROLL
    start ()
    Assert.Equal<string[]>([| explorer |], Ctx.getHScrollPrograms ())
    Ctx.storeProperties ()
    Assert.False(File.Exists(settingsPath ()))

    // Explorer removed: an empty list
    Ctx.setHScrollPrograms [||]
    Ctx.storeProperties ()
    Assert.True(isStored ())
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Empty(Ctx.getHScrollPrograms ())

    // Reset to defaults: Explorer again, the list removed; the excluded programs none
    Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM |]
    Ctx.ForTests.resetToDefaults ()
    Assert.Equal<string[]>([| explorer |], Ctx.getHScrollPrograms ())
    Assert.Empty(Ctx.getExcludedPrograms ())
    Assert.False(isStored ())
    Assert.False(isListStored DEFAULT Settings.EXCLUSIONS)
    Assert.Equal(None, status ())

[<Fact>]
let ``a custom table set is stored, and read back as the same`` () =
    start ()
    Ctx.ForTests.setCustomTable [| 1; 5; 10 |] [| 1.0; 2.5; 9.222222222222221 |]
    Ctx.ForTests.setBoolean DataID.customAccelTable true
    Ctx.storeProperties ()
    let stored = [ "customAccelThreshold=[1,5,10]"; "customAccelMultiplier=[1,2.5,9.222222222222221]" ]
    Assert.Equal<string list>(stored @ [ "customAccelTable=true" ], storedSettings DEFAULT)
    Assert.True(Ctx.ForTests.reloadProperties ())
    Assert.Equal<int[]>([| 1; 5; 10 |], Ctx.getAccelThreshold ())
    Assert.Equal<double[]>([| 1.0; 2.5; 9.222222222222221 |], Ctx.getAccelMultiplier ())

    // Not valid: not used, and left as it is until another is set
    load [ "customAccelThreshold=[10,5,1]"; "customAccelMultiplier=[1.0,2.5,4.0]"; "customAccelTable=true" ]
    Assert.NotEqual(3, (Ctx.getAccelThreshold ()).Length)
    setTimeout 300
    Ctx.storeProperties ()
    Assert.Contains("customAccelThreshold=[10,5,1]", storedSettings DEFAULT)
    Assert.Contains("customAccelMultiplier=[1.0,2.5,4.0]", storedSettings DEFAULT)
    Ctx.ForTests.setCustomTable [| 0; 20 |] [| 0.5; 3.25 |]
    Assert.Equal<int[]>([| 0; 20 |], Ctx.getAccelThreshold ())
    Ctx.storeProperties ()
    Assert.Contains("customAccelThreshold=[0,20]", storedSettings DEFAULT)
    Assert.Contains("customAccelMultiplier=[0.5,3.25]", storedSettings DEFAULT)
    // That of the profile before is not kept
    load [ "customAccelTable=true" ]
    Assert.Equal(12, (Ctx.getAccelThreshold ()).Length)

[<Fact>]
let ``Reset to defaults removes the settings, but the language, the custom table and what is not known`` () =
    start ()
    load [ "future=1"; "uiLanguage=ja"; "customAccelThreshold=[1,3]"; "customAccelMultiplier=[1.0,2.0]"
           "customAccelTable=true"; "pollTimeout=9999"; "cursorChange=false"; "firstTrigger=MiddleTrigger" ]
    Ctx.ForTests.setCustomTable [| 2; 4 |] [| 1.5; 2.5 |]
    Ctx.ForTests.setUILanguage DataID.English
    Ctx.ForTests.resetToDefaults ()
    Assert.Equal<string list>(
        [ "future=1"; "uiLanguage=en"; "customAccelThreshold=[2,4]"; "customAccelMultiplier=[1.5,2.5]" ], storedSettings DEFAULT)
    for item in Settings.items do
        if item.name <> DataID.uiLanguage then
            Assert.Equal((item.name, Ctx.ForTests.defaultSetting item.name), (item.name, Ctx.ForTests.currentSetting item))
    Assert.Equal(DataID.English, Ctx.getUILanguage ())
    Assert.Equal(None, status ())
    loadEmpty ()

// The profiles

[<Fact>]
let ``Add copies the profile selected with what is not known, Default without a file too`` () =
    start ()
    Ctx.ForTests.addProperties "Empty"
    Assert.Equal("Empty", Ctx.getSelectedProperties ())
    // Default is not written
    Assert.Equal<string list>([ "Empty" ], storedProfiles ())
    Assert.Empty(storedSettings "Empty")
    writeProfile "Game" [ "future=1"; "pollTimeout=9999" ]
    Assert.True(Ctx.ForTests.reloadProperties ())
    Ctx.switchPropertiesTo "Game"
    // Changed, not stored yet
    Ctx.ForTests.setNumber DataID.scrollLocktime 250
    Ctx.ForTests.addProperties "Copy"
    let expected = [ "future=1"; "pollTimeout=9999"; "scrollLocktime=250" ]
    Assert.Equal<string list>(expected, storedSettings "Copy")
    Assert.Equal<string list>(expected, storedSettings "Game")
    Assert.Empty(takeErrorsShown ())
    loadEmpty ()

[<Fact>]
let ``a name that is there, or that cannot be one, is not added`` () =
    start ()
    Ctx.ForTests.addProperties "Game"
    Ctx.ForTests.addProperties (String('x', 255))
    for name in [ "Game"; "gAME"; "default"; "--x"; " x"; "a/b"; String('y', 256) ] do
        Ctx.ForTests.addProperties name
        Assert.Contains(name, Assert.Single(takeErrorsShown ()))
    Assert.Equal<string list>([ "Game"; String('x', 255) ], storedProfiles ())
    loadEmpty ()

[<Fact>]
let ``Add and Delete change nothing if they cannot be stored`` () =
    start ()
    writeProfile "Game" [ "pollTimeout=400" ]
    loadProfile "Game"
    let before = File.ReadAllText(settingsPath ())
    answerDialog <- (fun _ -> true)
    let unchanged () =
        Assert.Equal("Game", Ctx.getSelectedProperties ())
        Assert.Equal(400, Ctx.getPollTimeout ())
        Assert.Equal(before, File.ReadAllText(settingsPath ()))
        Assert.Equal(Some "Game", Ctx.findProperties "Game")
        Assert.Equal(None, Ctx.findProperties "Test")
    setSettingsReadOnly true
    try
        Ctx.ForTests.addProperties "Test"
        Assert.Single(takeErrorsShown ()) |> ignore
        unchanged ()
        Ctx.ForTests.deleteProperties ()
        // The confirmation, then the error
        Assert.Equal(2, (takeDialogsShown ()).Length)
        unchanged ()
    finally
        setSettingsReadOnly false
    Assert.Equal(None, status ())
    Ctx.ForTests.deleteProperties ()
    Assert.Equal(DEFAULT, Ctx.getSelectedProperties ())
    Assert.Empty(storedProfiles ())
    loadEmpty ()

[<Fact>]
let ``a file of the name Default is not listed, whatever its case`` () =
    start ()
    let file name = Path.Combine(Properties.USER_DIR, sprintf ".W10Wheel.%s.properties" name)
    for name in [ "default"; "Defaults" ] do File.WriteAllText(file name, "")
    Assert.Equal<string[]>([| file "Defaults" |], Properties.getPropFiles ())
    for name in [ "default"; "Defaults" ] do File.Delete(file name)

[<Fact>]
let ``the properties are listed by name without case``() =
    start ()
    let file name = Path.Combine(Properties.USER_DIR, sprintf ".W10Wheel.%s.properties" name)
    let names = [ "_x"; "Delta"; "apple"; "Banana"; "a"; "a b" ]
    for name in names do File.WriteAllText(file name, "")
    Assert.Equal<string[]>([| "a"; "a b"; "apple"; "Banana"; "Delta"; "_x" |],
                           Properties.getPropFiles () |> Array.map Properties.getUserDefName)
    for name in names do File.Delete(file name)
    Assert.True(Apps.entryOrder "A" "a" < 0)

[<Fact>]
let ``Default is found whatever its case, not a file of that name`` () =
    start ()
    let file name = Path.Combine(Properties.USER_DIR, sprintf ".W10Wheel.%s.properties" name)
    for name in [ "default"; "Defaults" ] do File.WriteAllText(file name, "")
    try
        for name in [ "Default"; "default"; "DEFAULT" ] do
            Assert.Equal(Some "Default", Properties.findName name)
        Assert.Equal(Some "Defaults", Properties.findName "defaults")
        Assert.Equal(None, Properties.findName "Missing")
    finally
        for name in [ "default"; "Defaults" ] do File.Delete(file name)

[<Fact>]
let ``properties are found by name in any case as Windows compares the names of files`` () =
    start ()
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
