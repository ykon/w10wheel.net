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
