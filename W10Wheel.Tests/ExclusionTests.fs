module ExclusionTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The excluded programs by their AUMID (Apps, Windows.isExcludedWindowAt): a UWP app, whose
// top-level window is a frame of ApplicationFrameHost.exe, and a packaged program, whose path
// changes at its updates

open Xunit
open Harness

let private isExcludedAt (x: int) (y: int) = Windows.isExcludedWindowAt (WinAPI.POINT(x, y))

[<Fact>]
let ``a UWP app is excluded by its AUMID, on its frame and in its CoreWindow`` () =
    reset DataID.Middle DataID.None
    addAppFramePoint 100 100
    addAppCorePoint 200 200
    // The path of ApplicationFrameHost.exe is not that of the app
    exclude ()
    Assert.False(isExcludedAt 100 100)
    Assert.False(isExcludedAt 200 200)

    Ctx.setExcludedPrograms [| EXCLUDED_PROGRAM; Apps.entryOfApp UWP_APP |]
    Assert.True(isExcludedAt 100 100)
    Assert.True(isExcludedAt 200 200)
    Assert.False(isExcludedAt 300 300)

    // The trigger passes there, its up too, as over an excluded program
    Assert.Equal(Pass, down Middle 200 200 100)
    Assert.False(isScrolling ())
    Assert.Equal(Pass, up Middle 200 200 150)

[<Fact>]
let ``a packaged program is excluded by its AUMID, not by another app's`` () =
    reset DataID.Middle DataID.None
    addPackagedPoint 100 100
    Ctx.setExcludedPrograms [| Apps.entryOfApp UWP_APP |]
    Assert.False(isExcludedAt 100 100)
    Ctx.setExcludedPrograms [| Apps.entryOfApp PACKAGED_APP |]
    Assert.True(isExcludedAt 100 100)

[<Fact>]
let ``with no app excluded, no AUMID is looked up`` () =
    reset DataID.Middle DataID.None
    addAppFramePoint 100 100
    addPackagedPoint 200 200
    exclude ()
    Assert.False(isExcludedAt 100 100)
    Assert.False(isExcludedAt 200 200)
    Assert.Equal(0, appIdLookups)

[<Fact>]
let ``with only apps excluded, no path is looked up`` () =
    reset DataID.Middle DataID.None
    addAppCorePoint 100 100
    Ctx.setExcludedPrograms [| Apps.entryOfApp UWP_APP |]
    Assert.True(isExcludedAt 100 100)
    Assert.False(isExcludedAt 300 300)
    Assert.Equal(0, pathLookups)

[<Fact>]
let ``the entries of the apps are kept as written, once, beside the paths`` () =
    reset DataID.Middle DataID.None
    let app = Apps.entryOfApp UWP_APP
    Ctx.setExcludedPrograms [| " AUMID: " + UWP_APP + " "; EXCLUDED_PROGRAM; app.ToUpperInvariant(); "aumid:" |]
    // "aumid:" alone has no AUMID: kept as a path (never matched), as an older version keeps it
    Assert.Equal<string[]>([| app; EXCLUDED_PROGRAM; "aumid:" |], Ctx.getExcludedPrograms ())
    Assert.True((Ctx.exclusions.Lookup.OfApp (UWP_APP.ToLowerInvariant())).IsSome)
    Assert.False((Ctx.exclusions.Lookup.OfPath app).IsSome)

[<Fact>]
let ``the programs are compared without case as Windows compares the names of files`` () =
    reset DataID.Middle DataID.None
    let path (name: string) = @"C:\Games\" + name + ".exe"
    // Files of their own (two of them can be in a folder), the same for OrdinalIgnoreCase: the micro
    // sign and the Greek capital mu, the Greek capital beta and the beta symbol
    for a, b in [ ("\u00B5", "\u039C"); ("\u0392", "\u03D0") ] do
        Ctx.setExcludedPrograms [| path a |]
        Assert.True((Ctx.exclusions.Lookup.OfPath (path a)).IsSome)
        Assert.False((Ctx.exclusions.Lookup.OfPath (path b)).IsSome)
        Ctx.setExcludedPrograms [| path a; path b |]
        Assert.Equal<string[]>([| path a; path b |], Ctx.getExcludedPrograms ())
    // The same file in another case
    for a, b in [ ("game", "GAME"); ("\u00E9t\u00E9", "\u00C9T\u00C9"); ("\u03BC", "\u039C") ] do
        Ctx.setExcludedPrograms [| path a; path b |]
        Assert.Equal<string[]>([| path a |], Ctx.getExcludedPrograms ())
        Assert.True((Ctx.exclusions.Lookup.OfPath ((path b).ToUpperInvariant())).IsSome)

[<Fact>]
let ``an entry is an app's only with its prefix`` () =
    Assert.Equal(Some UWP_APP, Apps.appIdOfEntry ("aumid:" + UWP_APP))
    Assert.Equal(None, Apps.appIdOfEntry EXCLUDED_PROGRAM)
    Assert.Equal(None, Apps.appIdOfEntry ("C:\\aumid:" + UWP_APP))

[<Fact>]
let ``the filter of the open windows keeps a window by its title, program or entry`` () =
    let w: Apps.OpenWindow = { title = "The Scala Programming Language - Mozilla Firefox"
                               entry = @"C:\Program Files\Mozilla Firefox\firefox.exe"
                               program = "firefox.exe" }
    let app: Apps.OpenWindow = { title = "Calculator"; entry = "aumid:Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"
                                 program = "Calculator" }
    let kept filter = [w; app] |> List.filter (SettingsForm.windowMatches filter) |> List.map (fun x -> x.title)
    Assert.Equal<string list>([w.title; app.title], kept "")
    Assert.Equal<string list>([w.title; app.title], kept "   ")
    // In any case, trimmed
    Assert.Equal<string list>([w.title], kept " SCALA ")
    Assert.Equal<string list>([w.title], kept "FireFox.EXE")
    // The entry: a folder of the path, the AUMID
    Assert.Equal<string list>([w.title], kept @"program files\mozilla")
    Assert.Equal<string list>([app.title], kept "8wekyb3d8bbwe")
    Assert.Equal<string list>([], kept "notepad")

[<Fact>]
let ``only programs are added from the files chosen``() =
    let programs, others = Ctx.ForTests.splitPrograms [| @"C:\a.exe"; @"C:\b.txt"; @"C:\C.EXE"; @"C:\exe"; @"C:\d.lnk" |]
    Assert.Equal<string[]>([| @"C:\a.exe"; @"C:\C.EXE" |], programs)
    Assert.Equal<string[]>([| @"C:\b.txt"; @"C:\exe"; @"C:\d.lnk" |], others)
