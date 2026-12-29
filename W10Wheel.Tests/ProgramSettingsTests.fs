module ProgramSettingsTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The settings of the scroll by program (ProgramSettings, Ctx.programSettings): their file, and the
// scroll of a program with settings of its own (Windows.initScroll)

open System
open System.IO
open Xunit
open Harness
open ProgramSettings

let private APP = @"C:\Apps\one.exe"
let private OTHER_APP = @"C:\Apps\two.exe"
let private set (programs: (string * Overrides) list) = Ctx.programSettings.SetPrograms (Array.ofList programs)

let private ALL =
    { horizontalScroll = Some false; verticalScrollSpeed = Some 50; horizontalScrollSpeed = Some 200
      inertialScroll = Some true; realWheelMode = Some false }

// The file

[<Fact>]
let ``the lines written are read back as the same programs, in their order`` () =
    let programs =
        [| APP, ALL
           @"C:\Apps\a#b [x]\c=d].exe", { noOverrides with realWheelMode = Some true }
           "aumid:" + UWP_APP, noOverrides
           // Not an .exe (LibreOffice)
           @"C:\Program Files\LibreOffice\program\soffice.bin", { noOverrides with verticalScrollSpeed = Some 55 } |]
    let lines = toLines programs
    Assert.Equal<(string * Overrides)[]>(programs, parse lines)
    Assert.Equal<string[]>(
        [| "[" + APP + "]"; "horizontalScroll=false"; "verticalScrollSpeed=50"; "horizontalScrollSpeed=200"
           "inertialScroll=true"; "realWheelMode=false" |], lines.[..5])
    Assert.Empty(toLines [||])
    Assert.Empty(parse [||])

[<Fact>]
let ``a setting not valid or not known is as not set, the last of a name is read`` () =
    let read (lines: string list) = snd (Array.exactlyOne (parse (Array.ofList ("[" + APP + "]" :: lines))))
    Assert.Equal(noOverrides, read [ "verticalScrollSpeed=9"; "horizontalScrollSpeed=201"; "realWheelMode=yes"
                                     "inertialScroll="; "horizontalScroll"; "swapScroll=true"; "# memo" ])
    Assert.Equal({ noOverrides with verticalScrollSpeed = Some 10; horizontalScroll = Some true; realWheelMode = Some false },
                 read [ " verticalScrollSpeed = 10 "; "horizontalScroll=True"; "realWheelMode=FALSE" ])
    Assert.Equal({ noOverrides with verticalScrollSpeed = Some 60 }, read [ "verticalScrollSpeed=50"; "verticalScrollSpeed=60" ])
    Assert.Equal(noOverrides, read [ "verticalScrollSpeed=50"; "verticalScrollSpeed=x" ])

[<Fact>]
let ``the settings after a program already in or a line not valid are not given to another program`` () =
    let one = { noOverrides with verticalScrollSpeed = Some 50 }
    for bad in [ "[]"; "[ ]"; "["; "[" + OTHER_APP; "[" + APP.ToUpperInvariant() + "]"; "[C:/Apps/x/../one.exe]"
                 "[\"" + APP + "\"]" ] do
        let lines = [| "realWheelMode=true"; "[" + APP + "]"; "verticalScrollSpeed=50"; bad; "verticalScrollSpeed=100"; "realWheelMode=true" |]
        Assert.Equal<(string * Overrides)[]>([| APP, one |], parse lines)

[<Fact>]
let ``the programs of the list keep their settings, those added have none`` () =
    let programs = [| APP, ALL; OTHER_APP, { noOverrides with realWheelMode = Some true } |]
    // Added again (in another case), one added, one removed
    Assert.Equal<(string * Overrides)[]>(
        [| APP, ALL; "aumid:" + UWP_APP, noOverrides |],
        withEntries [| APP; "AUMID: " + UWP_APP; APP.ToUpperInvariant() |] programs)
    Assert.Equal<(string * Overrides)[]>(
        [| APP, noOverrides; programs.[1] |], update (APP.ToUpperInvariant()) (fun _ -> noOverrides) programs)

let private pathOf (name: string) = Properties.getListPath Properties.PROGRAMS_EXT name
let private path () = pathOf Properties.DEFAULT_DEF

let private deleteFiles () =
    for f in Directory.GetFiles(Properties.USER_DIR) do
        File.SetAttributes(f, FileAttributes.Normal)
        File.Delete(f)

// The Default properties loaded from an empty folder; none left after test
let private withFiles (test: unit -> unit) =
    reset DataID.Middle DataID.None
    let clear () =
        deleteFiles ()
        Ctx.setSelectedProperties Properties.DEFAULT_DEF
        Ctx.loadProperties ()
    clear ()
    try
        Ctx.ForTests.setTrigger DataID.Middle
        test ()
    finally
        clear ()
        reset DataID.RightDrag DataID.None

let private NOT_READ = Some "The program settings file could not be read: changes are not saved"

[<Fact>]
let ``the settings of the programs are stored in a file of their own, deleted with the last program`` () =
    withFiles (fun () ->
        Ctx.storeProperties ()
        Assert.False(File.Exists(path ()))
        Assert.EndsWith(".W10Wheel.programs", path ())
        set [ APP, ALL; OTHER_APP, noOverrides ]
        Ctx.storeProperties ()
        Assert.Equal<string[]>(toLines [| APP, ALL; OTHER_APP, noOverrides |], File.ReadAllLines(path ()))
        // A setting changed alone is stored too
        set [ APP, ALL; OTHER_APP, { noOverrides with inertialScroll = Some true } ]
        Ctx.storeProperties ()
        Assert.EndsWith("inertialScroll=true\r\n", File.ReadAllText(path ()))
        set []
        Assert.True(Ctx.ForTests.reloadProperties ())
        Assert.Equal(2, Ctx.programSettings.Programs.Length)
        set []
        Ctx.storeProperties ()
        Assert.False(File.Exists(path ())))

[<Fact>]
let ``a file that cannot be read is told and not written, a Reload keeps the settings running`` () =
    withFiles (fun () ->
        set [ APP, ALL ]
        Ctx.storeProperties ()
        do
            use _f = new FileStream(path (), FileMode.Open, FileAccess.Read, FileShare.None)
            Assert.True(Ctx.ForTests.reloadProperties ())
            Assert.Equal(NOT_READ, Ctx.ForTests.storeStatus ())
            Assert.Equal<(string * Overrides)[]>([| APP, ALL |], Ctx.programSettings.Programs)
            // Other properties: not those running
            File.WriteAllText(Properties.getPath "Test", "")
            File.WriteAllLines(pathOf "Test", [| "[" + OTHER_APP + "]" |])
            Ctx.switchPropertiesTo "Test"
            Assert.Equal<(string * Overrides)[]>([| OTHER_APP, noOverrides |], Ctx.programSettings.Programs)
            Ctx.switchPropertiesTo Properties.DEFAULT_DEF
            Assert.Empty(Ctx.programSettings.Programs)
            set [ OTHER_APP, noOverrides ]
            Ctx.storeProperties ()
        Assert.Equal<string[]>(toLines [| APP, ALL |], File.ReadAllLines(path ())))

[<Fact>]
let ``Add copies the programs to the new properties, Delete deletes their file`` () =
    withFiles (fun () ->
        let programs = [| APP, ALL; OTHER_APP, noOverrides |]
        set (List.ofArray programs)
        Ctx.ForTests.addProperties "Test"
        Assert.Equal("Test", Ctx.getSelectedProperties ())
        Assert.Equal<(string * Overrides)[]>(programs, Ctx.programSettings.Programs)
        Assert.Equal<string[]>(toLines programs, File.ReadAllLines(pathOf "Test"))
        // Its own: those copied stay as they are
        set [ OTHER_APP, ALL ]
        Ctx.storeProperties ()
        Assert.Equal<string[]>(toLines [| OTHER_APP, ALL |], File.ReadAllLines(pathOf "Test"))
        Assert.Equal<string[]>(toLines programs, File.ReadAllLines(path ()))

        // Canceled, then confirmed
        Ctx.ForTests.deleteProperties ()
        Assert.Equal("Test", Ctx.getSelectedProperties ())
        Assert.True(File.Exists(pathOf "Test"))
        answerDialog <- (fun _ -> true)
        Ctx.ForTests.deleteProperties ()
        Assert.Equal(Properties.DEFAULT_DEF, Ctx.getSelectedProperties ())
        Assert.False(File.Exists(pathOf "Test"))
        Assert.Equal<(string * Overrides)[]>(programs, Ctx.programSettings.Programs)
        Assert.Equal<string[]>(toLines programs, File.ReadAllLines(path ()))

        // With no program: not those of a file left of earlier properties of the name
        set []
        File.WriteAllLines(pathOf "Test", toLines programs)
        Ctx.ForTests.addProperties "Test"
        Assert.Empty(Ctx.programSettings.Programs)
        Assert.False(File.Exists(pathOf "Test")))

[<Fact>]
let ``Reset to defaults removes the programs, also those only in the file`` () =
    withFiles (fun () ->
        set [ APP, ALL ]
        Ctx.storeProperties ()
        Ctx.ForTests.resetToDefaults ()
        Assert.Empty(Ctx.programSettings.Programs)
        Assert.False(File.Exists(path ()))
        File.WriteAllLines(path (), [| "[" + APP + "]" |])
        Ctx.ForTests.resetToDefaults ()
        Assert.False(File.Exists(path ())))

// The scroll: (100, 100) is in a window of PROGRAM, (300, 300) in one of another program

let private PROGRAM = EXCLUDED_PROGRAM

let private start (trigger: string) (key: string) =
    reset trigger key
    addExcludedPoint 100 100
    Ctx.ForTests.setNumber DataID.horizontalThreshold 0
    Ctx.ForTests.setBoolean DataID.accelTable false

let private deltasOf (flag: int) (inputs: WinAPI.MINPUT list): int list =
    inputs |> List.filter (fun i -> int i.mi.dwFlags &&& flag <> 0) |> List.map (fun i -> int i.mi.mouseData)
let private takeDeltas () =
    let sent = takeSent Int32.MaxValue 50
    deltasOf WinAPI.Event.MOUSEEVENTF_WHEEL sent, deltasOf WinAPI.Event.MOUSEEVENTF_HWHEEL sent

// A scroll of the middle trigger from a point with these moves (right and down are positive): the
// deltas sent of the vertical and of the horizontal wheel
let private scrollAt (x: int) (y: int) (moves: (int * int) list) =
    down Middle x y 100 |> ignore
    Assert.True(isScrolling ())
    for dx, dy in moves do Windows.ForTests.sendWheelRaw dx dy
    up Middle x y 1000 |> ignore
    Assert.False(isScrolling ())
    takeDeltas ()

let private inProgram moves = scrollAt 100 100 moves
let private inOther moves = scrollAt 300 300 moves

[<Fact>]
let ``with no program, no window is looked up`` () =
    start DataID.Middle DataID.None
    let mutable found = 0
    let windowFromPoint = Host.windowFromPoint
    Host.windowFromPoint <- (fun pt ->
        found <- found + 1
        windowFromPoint pt)
    try
        Assert.Equal((([ -10 ], [ 10 ])), inProgram [ 10, 10 ])
        Assert.Equal(0, found)
        // Once for H-Scroll Compatibility, also with a program with settings
        Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
        inProgram [ 10, 10 ] |> ignore
        Assert.Equal(1, found)
        set [ PROGRAM, ALL ]
        inOther [ 10, 10 ] |> ignore
        Assert.Equal(2, found)
    finally
        Host.windowFromPoint <- windowFromPoint

[<Fact>]
let ``the speeds of a program are instead of those of all, in its windows only`` () =
    start DataID.Middle DataID.None
    Ctx.ForTests.setNumber DataID.verticalScrollSpeed 50
    set [ PROGRAM, { noOverrides with verticalScrollSpeed = Some 200 } ]
    Assert.Equal((([ -20 ], [ 10 ])), inProgram [ 10, 10 ])
    Assert.Equal((([ -5 ], [ 10 ])), inOther [ 10, 10 ])
    // One not set follows that of all
    Ctx.ForTests.setNumber DataID.horizontalScrollSpeed 30
    Assert.Equal((([ -20 ], [ 3 ])), inProgram [ 10, 10 ])
    // Nothing left of a scroll in the other
    set [ PROGRAM, { noOverrides with verticalScrollSpeed = Some 10 } ]
    Assert.Equal((([], [])), inProgram [ 0, 9 ])
    Assert.Equal((([], [])), inOther [ 0, 1 ])
    Assert.Equal((([], [])), inProgram [ 0, 1 ])

[<Fact>]
let ``the horizontal scroll is turned off, or on, in a program`` () =
    for common in [ true; false ] do
        start DataID.Middle DataID.None
        Ctx.ForTests.setBoolean DataID.horizontalScroll common
        set [ PROGRAM, { noOverrides with horizontalScroll = Some(not common) } ]
        let expected horizontal = [ -10 ], (if horizontal then [ 10 ] else [])
        Assert.Equal(expected (not common), inProgram [ 10, 10 ])
        Assert.Equal(expected common, inOther [ 10, 10 ])
        // Swapped: that of the scroll, a move to the right scrolls vertically
        Ctx.ForTests.setBoolean DataID.swapScroll true
        Assert.Equal((([ -10 ], (if common then [] else [ 7 ]))), inProgram [ 10, 7 ])

[<Fact>]
let ``VH Adjuster is used in a program by its horizontal scroll`` () =
    for common in [ true; false ] do
        start DataID.Middle DataID.None
        Ctx.ForTests.setBoolean DataID.vhAdjusterMode true
        Ctx.ForTests.setBoolean DataID.horizontalScroll common
        Ctx.ForTests.setNumber DataID.verticalThreshold 15
        set [ PROGRAM, { noOverrides with horizontalScroll = Some(not common) } ]
        // Without it: both directions, over the thresholds. With it: the larger move first.
        let adjusted, notAdjusted = (if common then inOther, inProgram else inProgram, inOther)
        Assert.Equal((([], [ 20 ])), adjusted [ 20, 9 ])
        Assert.Equal((([], [])), notAdjusted [ 20, 9 ])
        Assert.Equal((([ -16 ], [])), notAdjusted [ 40, 16 ])

[<Fact>]
let ``the cursor of a drag is by the VH Adjuster of the program`` () =
    // With VH Adjuster the cursor is changed once the direction is known, else as the drag starts
    for x, horizontal, changed in [ 100, false, true; 300, false, false; 100, true, false; 300, true, true ] do
        start DataID.RightDrag DataID.None
        Ctx.ForTests.setBoolean DataID.cursorChange true
        Ctx.ForTests.setBoolean DataID.vhAdjusterMode true
        Ctx.ForTests.setBoolean DataID.horizontalScroll (not horizontal)
        set [ PROGRAM, { noOverrides with horizontalScroll = Some horizontal } ]
        down Right x x 100 |> ignore
        let before = cursorChanges
        move (x + 10) x 110 |> ignore
        Assert.Equal(changed, cursorChanges > before)
        up Right (x + 10) x 200 |> ignore

[<Fact>]
let ``Real Wheel Mode is turned on, or off, in a program`` () =
    for common in [ true; false ] do
        start DataID.Middle DataID.None
        Ctx.ForTests.setBoolean DataID.realWheelMode common
        Ctx.ForTests.setBoolean DataID.notchSound true
        set [ PROGRAM, { noOverrides with realWheelMode = Some(not common); verticalScrollSpeed = Some 50 } ]
        let real, direct = if common then inOther, inProgram else inProgram, inOther
        // Notches of 60, the first after half; the speed not used
        Assert.Equal((([ -120; -120 ], [])), real [ 0, 95 ])
        Assert.Equal<int list>([ 2 ], takeNotchesPlayed ())
        Assert.Equal((([ (if common then -47 else -95) ], [])), direct [ 0, 95 ])
        Assert.Empty(takeNotchesPlayed ())

[<Fact>]
let ``Inertial Scroll is turned on, or off, in a program, not used with its Real Wheel Mode`` () =
    // A flick held at the end: whether the scroll goes on
    let goesOn (x: int) (y: int) =
        down Middle x y 100 |> ignore
        for _ in 1 .. 15 do
            Windows.ForTests.sendWheelRawAt (clockTime ()) 0 100
            advanceTime 8.0
        for _ in 1 .. 6 do
            advanceTime 8.0
            glideTicks ()
        let running = glideTimerRunning ()
        up Middle x y 1000 |> ignore
        takeDeltas () |> ignore
        running
    for common in [ true; false ] do
        start DataID.Middle DataID.None
        Ctx.ForTests.setBoolean DataID.inertialScroll common
        set [ PROGRAM, { noOverrides with inertialScroll = Some(not common) } ]
        Assert.Equal(not common, goesOn 100 100)
        Assert.Equal(common, goesOn 300 300)
        // Real Wheel Mode of the program, or only out of it
        set [ PROGRAM, { noOverrides with inertialScroll = Some true; realWheelMode = Some true } ]
        Assert.False(goesOn 100 100)
        Ctx.ForTests.setBoolean DataID.realWheelMode true
        set [ PROGRAM, { noOverrides with inertialScroll = Some true; realWheelMode = Some false } ]
        Assert.True(goesOn 100 100)
        Assert.False(goesOn 300 300)

[<Fact>]
let ``the settings stay those of the start of the scroll`` () =
    start DataID.Middle DataID.None
    set [ PROGRAM, { noOverrides with verticalScrollSpeed = Some 50; horizontalScroll = Some false } ]
    down Middle 100 100 100 |> ignore
    // The window there is another now, and the settings change
    addHScrollPoint 100 100 TREE_VIEW
    set []
    Ctx.ForTests.setNumber DataID.verticalScrollSpeed 200
    Windows.ForTests.sendWheelRaw 10 10
    up Middle 100 100 1000 |> ignore
    Assert.Equal((([ -5 ], [])), takeDeltas ())

[<Fact>]
let ``no scroll in a program excluded, whatever its settings`` () =
    start DataID.Middle DataID.None
    set [ PROGRAM, { noOverrides with verticalScrollSpeed = Some 50 } ]
    exclude ()
    Assert.Equal(Pass, down Middle 100 100 100)
    Assert.False(isScrolling ())
    up Middle 100 100 200 |> ignore

[<Fact>]
let ``the settings of a two-button trigger are of the point of its second button`` () =
    start DataID.LR DataID.None
    set [ PROGRAM, { noOverrides with verticalScrollSpeed = Some 50 } ]
    down Left 300 300 100 |> ignore
    down Right 100 100 110 |> ignore
    Assert.True(isScrolling ())
    Windows.ForTests.sendWheelRaw 0 10
    up Left 100 100 1000 |> ignore
    up Right 100 100 1010 |> ignore
    Assert.Equal<int list>([ -5 ], fst (takeDeltas ()))

[<Fact>]
let ``the keyboard trigger takes the program under the cursor, none if its position cannot be read`` () =
    for fails in [ false; true ] do
        start DataID.None DataID.VK_LMENU
        // (0, 0): the point taken without the position
        addExcludedPoint 0 0
        set [ PROGRAM, { noOverrides with verticalScrollSpeed = Some 50 } ]
        setCursor 100 100
        cursorFails <- fails
        keyDown VK_LMENU 100 |> ignore
        Assert.True(isScrolling ())
        Windows.ForTests.sendWheelRaw 0 10
        keyUp VK_LMENU 1000 |> ignore
        Assert.Equal<int list>([ (if fails then -10 else -5) ], fst (takeDeltas ()))

[<Fact>]
let ``the program of the window first, then that of its top-level window, then the app of its frame`` () =
    start DataID.Middle DataID.None
    let speed n = { noOverrides with verticalScrollSpeed = Some n }
    let sentAt x y = -(List.exactlyOne (fst (scrollAt x y [ 0, 100 ])))
    addAppCorePoint 10 10
    addAppFramePoint 20 20
    addPackagedPoint 30 30
    let frameHost = @"C:\Windows\System32\ApplicationFrameHost.exe"
    // The app of the CoreWindow before the program of its frame
    set [ frameHost, speed 50; "aumid:" + UWP_APP, speed 20 ]
    Assert.Equal(20, sentAt 10 10)
    // The frame by its path before its app
    Assert.Equal(50, sentAt 20 20)
    set [ "aumid:" + UWP_APP, speed 20 ]
    Assert.Equal(20, sentAt 20 20)
    // Only that of the top-level window in the list (a child window of another program)
    set [ frameHost, speed 50 ]
    Assert.Equal(50, sentAt 10 10)
    set [ "aumid:" + PACKAGED_APP, speed 30; PROGRAM, speed 40 ]
    Assert.Equal(30, sentAt 30 30)
    Assert.Equal(40, sentAt 100 100)
    Assert.Equal(100, sentAt 300 300)

[<Fact>]
let ``a program that is not an .exe is found by its path`` () =
    let path = @"C:\Program Files\LibreOffice\program\soffice.bin"
    start DataID.Middle DataID.None
    let fullPathOfProcess = Host.fullPathOfProcess
    Host.fullPathOfProcess <- (fun _ -> Some path)
    try
        Ctx.programSettings.SetPrograms (parse [| "[" + path.ToLowerInvariant() + "]"; "verticalScrollSpeed=50" |])
        Assert.Equal<int list>([ -5 ], fst (inProgram [ 0, 10 ]))
    finally
        Host.fullPathOfProcess <- fullPathOfProcess

[<Fact>]
let ``H-Scroll Compatibility is by the horizontal scroll of the program`` () =
    for common in [ true; false ] do
        start DataID.Middle DataID.None
        addHScrollPoint 200 200 LIST_VIEW
        Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
        Ctx.ForTests.setBoolean DataID.horizontalScroll common
        scrollAt 200 200 [ 100, 0 ] |> ignore
        Assert.Equal(common, not (takePosted ()).IsEmpty)
        set [ HSCROLL_PROGRAM, { noOverrides with horizontalScroll = Some(not common) } ]
        scrollAt 200 200 [ 100, 0 ] |> ignore
        Assert.Equal(not common, not (takePosted ()).IsEmpty)

[<Fact>]
let ``a scroll started while the properties load ends when the programs are replaced`` () =
    // The trigger pressed once the settings have been applied (which leaves scroll mode), before the
    // programs are: the scroll would keep the settings of those before
    start DataID.Middle DataID.None
    set [ PROGRAM, { noOverrides with verticalScrollSpeed = Some 50 } ]
    down Middle 100 100 100 |> ignore
    Assert.True(isScrolling ())
    Ctx.ForTests.loadProgramSettings [| "[" + PROGRAM + "]"; "verticalScrollSpeed=200" |]
    Assert.False(isScrolling ())
    up Middle 100 100 200 |> ignore
    Assert.Equal<int list>([ -20 ], fst (inProgram [ 0, 10 ]))
