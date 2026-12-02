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
    Assert.True(Ctx.isExcludedApp (UWP_APP.ToLowerInvariant()))
    Assert.False(Ctx.isExcludedProgram app)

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
let ``the filter of the open windows compares the texts lowercased, as the Rust version`` () =
    // İ (U+0130) is not I in any case (OrdinalIgnoreCase), but lowercased it has an i
    let w: Apps.OpenWindow = { title = "İSTANBUL"; entry = @"C:\Test\a.exe"; program = "a.exe" }
    Assert.True(SettingsForm.windowMatches "i" w)
    Assert.True(SettingsForm.windowMatches "STANBUL" w)
    Assert.False(SettingsForm.windowMatches "q" w)
    // Σ at the end of a word is ς: found as typed in lowercase or in uppercase
    let greek: Apps.OpenWindow = { title = "ΟΔΟΣ ΣΟΦΙΑΣ"; entry = @"C:\Test\b.exe"; program = "b.exe" }
    Assert.True(SettingsForm.windowMatches "οδος" greek)
    Assert.True(SettingsForm.windowMatches "ΟΔΟΣ" greek)
    Assert.True(SettingsForm.windowMatches "σοφιας" greek)
    Assert.False(SettingsForm.windowMatches "οδοσ" greek)
    // Within a word (as Rust: the characters ignored by the case skipped, e.g. a period, an
    // apostrophe, a colon): σ before them and a letter, ς before them at the end
    let within (title: string): Apps.OpenWindow = { title = title; entry = @"C:\Test\c.exe"; program = "c.exe" }
    Assert.True(SettingsForm.windowMatches "οδοσ.α" (within "ΟΔΟΣ.Α"))
    Assert.True(SettingsForm.windowMatches "οδοσ'α" (within "ΟΔΟΣ'Α"))
    Assert.True(SettingsForm.windowMatches "οδοσ:α" (within "ΟΔΟΣ:Α"))
    Assert.True(SettingsForm.windowMatches "οδος." (within "ΟΔΟΣ."))
    Assert.True(SettingsForm.windowMatches "οδος α" (within "ΟΔΟΣ Α"))
    // A cased letter after the marks: σ (Ⓐ: a cased symbol)
    Assert.True(SettingsForm.windowMatches "οδοσ\u0301α" (within "ΟΔΟΣ\u0301Α"))
    Assert.True(SettingsForm.windowMatches "οδοσⓐ" (within "ΟΔΟΣⒶ"))

[<Fact>]
let ``the texts are lowercased as str::to_lowercase of Rust`` () =
    // The characters (their code points) given by Rust 1.x for each text (to_lowercase)
    let cases = [
        "\u0130STANBUL", "0069 0307 0073 0074 0061 006E 0062 0075 006C"
        "\u039F\u0394\u039F\u03A3 \u03A3\u039F\u03A6\u0399\u0391\u03A3", "03BF 03B4 03BF 03C2 0020 03C3 03BF 03C6 03B9 03B1 03C2"
        "\u039F\u0394\u039F\u03A3.\u0391", "03BF 03B4 03BF 03C3 002E 03B1"
        "\u039F\u0394\u039F\u03A3'\u0391", "03BF 03B4 03BF 03C3 0027 03B1"
        "\u039F\u0394\u039F\u03A3:\u0391", "03BF 03B4 03BF 03C3 003A 03B1"
        "\u039F\u0394\u039F\u03A3.", "03BF 03B4 03BF 03C2 002E"
        "\u039F\u0394\u039F\u03A3 \u0391", "03BF 03B4 03BF 03C2 0020 03B1"
        "\u039F\u0394\u039F\u03A3\u0301\u0391", "03BF 03B4 03BF 03C3 0301 03B1"
        "\u039F\u0394\u039F\u03A3\u24B6", "03BF 03B4 03BF 03C3 24D0"
        "\u0391\u03A3\u02B0", "03B1 03C2 02B0"
        "\u02B0\u03A3", "02B0 03C3"
        "\u00AA\u03A3", "00AA 03C2"
        "\U0001F130\u03A3", "1F130 03C2"
        "\u03A3", "03C3"
        "\u0391\u03A3\u200D", "03B1 03C2 200D"
        "\u0391\u03A3\u00B7\u0392", "03B1 03C3 00B7 03B2"
        "\u0391\u03A3\uFF0E\u0392", "03B1 03C3 FF0E 03B2"
        "\u0391\U00010400\u03A3", "03B1 10428 03C2"
        "\u2160\u03A3", "2170 03C2"
        "\u0391\u03A3-\u0392", "03B1 03C2 002D 03B2"
        "\u0391\u03A3_\u0392", "03B1 03C2 005F 03B2"
        "\u0391\u03A31", "03B1 03C2 0031" ]
    for text, expected in cases do
        let actual =
            (SettingsForm.lowercaseAsRust text).EnumerateRunes() |> Seq.map (fun r -> r.Value.ToString("X4")) |> String.concat " "
        Assert.Equal(expected, actual)
