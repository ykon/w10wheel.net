module ProgramSettingsDialogTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The page of the settings by program in the settings dialog of W10Wheel, shown hidden and never
// activated (SettingsForm.showHiddenForTests), and the settings of the other pages that a program needs

open System
open System.Drawing
open System.IO
open System.Runtime.ExceptionServices
open System.Threading
open System.Windows.Forms
open Xunit
open Harness
open ProgramSettings

let private runOnSta (action: unit -> unit) =
    let mutable err: exn option = None
    let t = new Thread(fun () ->
        try action ()
        with e -> err <- Some e)
    t.SetApartmentState(ApartmentState.STA)
    t.Start()
    t.Join()
    match err with
    | Some e -> ExceptionDispatchInfo.Capture(e).Throw()
    | None -> ()

let private pump () =
    for _ in 1 .. 5 do
        Application.DoEvents()
        Thread.Sleep(10)

let rec private all (c: Control) : Control seq =
    seq {
        yield c
        for child in c.Controls do yield! all child }

let private deleteFiles () =
    for f in Directory.GetFiles(Properties.USER_DIR) do File.Delete(f)

let private set (programs: (string * Overrides) list) = Ctx.programSettings.SetPrograms (Array.ofList programs)
let private ownOf (entry: string) = ProgramSettings.find entry Ctx.programSettings.Programs

let private PAGE = "Program Settings"

let private showPage (d: SettingsForm.SettingsDialog) (name: string) =
    let nav =
        all d.Form
        |> Seq.pick (function :? RadioButton as r when r.Appearance = Appearance.Button && r.Text = name -> Some r | _ -> None)
    nav.Checked <- true
    pump ()

let private loadLanguage (lang: string) =
    File.WriteAllLines(Properties.getPath Properties.DEFAULT_DEF, [ "uiLanguage=" + lang ])
    Ctx.setSelectedProperties Properties.DEFAULT_DEF
    Ctx.loadProperties ()

// The settings dialog in English, in the folder of the tests, with the settings made by prepare, a page
// shown; its files deleted after
let private withDialog (name: string) (prepare: unit -> unit) (test: SettingsForm.SettingsDialog -> unit) =
    reset DataID.RightDrag DataID.None
    let language = Ctx.getUILanguage ()
    deleteFiles ()
    try
        loadLanguage "en"
        reset DataID.RightDrag DataID.None
        deleteFiles ()
        prepare ()
        runOnSta (fun () ->
            SettingsForm.showHiddenForTests <- true
            let d = Ctx.ForTests.newSettingsDialog ()
            d.Show()
            try
                pump ()
                showPage d name
                test d
            finally
                d.Form.Dispose())
    finally
        loadLanguage language
        deleteFiles ()
        reset DataID.RightDrag DataID.None

let private withPrograms programs = withDialog PAGE (fun () -> set programs)

let private listOf (d: SettingsForm.SettingsDialog) =
    all d.Form |> Seq.pick (function :? ListView as l when l.Visible -> Some l | _ -> None)
let private select (d: SettingsForm.SettingsDialog) (indices: int list) =
    let list = listOf d
    list.SelectedItems.Clear()
    for i in indices do list.Items.[i].Selected <- true
    pump ()

let private textOf (l: Control) = l.Text.Replace("\n", " ")
let private isShown (d: SettingsForm.SettingsDialog) (text: string) =
    all d.Form |> Seq.exists (fun c -> c :? Label && c.Visible && textOf c = text)

// The controls of a setting in its card, by its name
let private combo (d: SettingsForm.SettingsDialog) (name: string) =
    let card = all d.Form |> Seq.find (fun c -> c :? SettingsForm.Card && c.Visible
                                               && all c |> Seq.exists (fun l -> l :? Label && textOf l = name))
    all card |> Seq.pick (function :? ComboBox as c -> Some c | _ -> None)
let private sliders (d: SettingsForm.SettingsDialog) =
    all d.Form |> Seq.choose (function :? SliderBox.SliderBox as s when s.Visible -> Some s | _ -> None) |> List.ofSeq
let private textsOf (c: ComboBox) = c.Items |> Seq.cast<obj> |> Seq.map string |> List.ofSeq
let private chosen (d: SettingsForm.SettingsDialog) (name: string) = string (combo d name).SelectedItem
let private choose (d: SettingsForm.SettingsDialog) (name: string) (index: int) =
    (combo d name).SelectedIndex <- index
    pump ()

let private WM_KEYDOWN = 0x100u
let private press (c: Control) (key: Keys) =
    WinAPI.SendMessage(c.Handle, WM_KEYDOWN, nativeint (int key), 1n) |> ignore
    pump ()

let private H, V_SPEED, H_SPEED = "Horizontal Scroll", "Vertical scroll speed", "Horizontal scroll speed"
let private INERTIA, REAL = "Inertial Scroll", "Real Wheel Mode"
let private NAMES = [ H; V_SPEED; H_SPEED; INERTIA; REAL ]
let private HINT = "Select one program to change its settings"

let private A = @"C:\Apps\a & b.exe"
let private B = @"C:\Apps\two.bin"
let private C = @"C:\Apps\three.exe"

[<Fact>]
let ``the settings are shown while one program is selected`` () =
    withPrograms [ A, noOverrides; B, { noOverrides with verticalScrollSpeed = Some 50 } ] (fun d ->
        let shownNames () = NAMES |> List.filter (isShown d)
        Assert.True(isShown d HINT)
        Assert.Empty(shownNames ())
        select d [ 0 ]
        Assert.False(isShown d HINT)
        Assert.Equal<string list>(NAMES, shownNames ())
        Assert.True(isShown d "Settings of a & b.exe")
        for name in NAMES do Assert.StartsWith("Global setting (", chosen d name)
        Assert.Empty(sliders d)
        select d [ 1 ]
        Assert.True(isShown d "Settings of two.bin")
        Assert.Equal("Custom", chosen d V_SPEED)
        Assert.Equal(50, (List.exactlyOne (sliders d)).Value)
        select d [ 0; 1 ]
        Assert.True(isShown d HINT)
        Assert.Empty(shownNames ())
        // The last ones removed
        (listOf d).Focus() |> ignore
        press (listOf d) Keys.Delete
        Assert.Empty(Ctx.programSettings.Programs)
        Assert.True(isShown d HINT)
        Assert.Empty(shownNames ())
        // Nothing set by showing them
        Assert.False(File.Exists(Properties.getPath Properties.DEFAULT_DEF)
                     && File.ReadAllText(Properties.getPath Properties.DEFAULT_DEF).Contains("verticalScrollSpeed=50")))

[<Fact>]
let ``a setting is chosen for the program selected, which stays selected`` () =
    withPrograms [ A, noOverrides; B, noOverrides ] (fun d ->
        select d [ 0 ]
        Assert.Equal<string list>([ "Global setting (On)"; "On"; "Off" ], textsOf (combo d H))
        Assert.Equal<string list>([ "Global setting (100%)"; "Custom" ], textsOf (combo d V_SPEED))
        Assert.Equal<string list>([ "Global setting (Off)"; "On"; "Off" ], textsOf (combo d REAL))
        choose d INERTIA 1
        choose d V_SPEED 1
        choose d H 2
        Assert.Equal<int list>([ 0 ], (listOf d).SelectedIndices |> Seq.cast<int> |> List.ofSeq)
        Assert.Equal({ noOverrides with inertialScroll = Some true; verticalScrollSpeed = Some 100; horizontalScroll = Some false },
                     ownOf A)
        Assert.Equal(noOverrides, ownOf B)
        // Stored at once
        Assert.Equal<(string * Overrides)[]>(
            Ctx.programSettings.Programs, parse (File.ReadAllLines(Path.Combine(Properties.USER_DIR, ".W10Wheel.programs"))))
        // Its own value kept until the global one is chosen
        choose d H 0
        Assert.Equal(None, (ownOf A).horizontalScroll)
        choose d V_SPEED 0
        Assert.Empty(sliders d)
        Assert.Equal({ noOverrides with inertialScroll = Some true }, ownOf A))

[<Fact>]
let ``the global values are those of the settings, the first of a speed of its own too`` () =
    withDialog PAGE (fun () ->
        Ctx.ForTests.setNumber DataID.verticalScrollSpeed 55
        Ctx.ForTests.setBoolean DataID.horizontalScroll false
        set [ A, noOverrides ]) (fun d ->
        select d [ 0 ]
        Assert.Equal("Global setting (55%)", chosen d V_SPEED)
        Assert.Equal("Global setting (Off)", chosen d H)
        let width = (combo d V_SPEED).Width
        choose d V_SPEED 1
        Assert.Equal(Some 55, (ownOf A).verticalScrollSpeed)
        press (List.exactlyOne (sliders d)) Keys.Right
        Assert.Equal(Some 65, (ownOf A).verticalScrollSpeed)
        // Changed in another page (or by a command)
        Ctx.ForTests.setNumber DataID.verticalScrollSpeed 200
        d.RefreshValues()
        pump ()
        choose d V_SPEED 0
        Assert.Equal("Global setting (200%)", chosen d V_SPEED)
        Assert.Equal(width, (combo d V_SPEED).Width))

[<Fact>]
let ``the number of a slider stays with its program when another is selected`` () =
    withPrograms [ A, { noOverrides with verticalScrollSpeed = Some 50 }; B, { noOverrides with verticalScrollSpeed = Some 150 } ] (fun d ->
        select d [ 0 ]
        let slider = List.exactlyOne (sliders d)
        // Not stored yet, the other selected before the messages are handled
        WinAPI.SendMessage(slider.Handle, WM_KEYDOWN, nativeint (int Keys.Right), 1n) |> ignore
        (listOf d).Items.[0].Selected <- false
        (listOf d).Items.[1].Selected <- true
        // Until then the control is of the program it shows
        WinAPI.SendMessage(slider.Handle, WM_KEYDOWN, nativeint (int Keys.Right), 1n) |> ignore
        Assert.Equal(Some 70, (ownOf A).verticalScrollSpeed)
        Assert.Equal(Some 150, (ownOf B).verticalScrollSpeed)
        pump ()
        Assert.Equal(150, slider.Value)
        press slider Keys.Left
        Assert.Equal(Some 70, (ownOf A).verticalScrollSpeed)
        Assert.Equal(Some 140, (ownOf B).verticalScrollSpeed))

[<Fact>]
let ``a setting of a program without a use is gray or not shown, its value kept`` () =
    let own = { noOverrides with verticalScrollSpeed = Some 50; horizontalScrollSpeed = Some 60; inertialScroll = Some true }
    withPrograms [ A, own ] (fun d ->
        select d [ 0 ]
        let enabled () = NAMES |> List.filter (isShown d) |> List.filter (fun n -> (combo d n).Enabled)
        Assert.Equal<string list>(NAMES, enabled ())
        // Real Wheel Mode: the speeds and the inertia gray, the sliders too
        choose d REAL 1
        Assert.Equal<string list>([ H; REAL ], enabled ())
        Assert.Equal<int list>([ 50; 60 ], sliders d |> List.map (fun s -> s.Value) |> List.sort)
        for s in sliders d do Assert.False(s.Enabled)
        // Without the horizontal scroll: not its speed
        choose d H 2
        Assert.False(isShown d H_SPEED)
        Assert.Equal({ own with realWheelMode = Some true; horizontalScroll = Some false }, ownOf A)
        choose d REAL 0
        choose d H 0
        Assert.Equal<string list>(NAMES, enabled ())
        Assert.Equal(own, ownOf A)
        Assert.Equal("Custom", chosen d H_SPEED)
        // By the settings of all, if it has none of its own
        Ctx.ForTests.setBoolean DataID.realWheelMode true
        Ctx.ForTests.setBoolean DataID.horizontalScroll false
        d.RefreshValues()
        pump ()
        Assert.Equal<string list>([ H; REAL ], enabled ())
        Assert.False(isShown d H_SPEED)
        choose d REAL 2
        choose d H 1
        Assert.Equal<string list>(NAMES, enabled ()))

[<Fact>]
let ``the settings shown follow a load with the same programs, and change nothing`` () =
    withPrograms [ A, { noOverrides with verticalScrollSpeed = Some 50 }; B, noOverrides ] (fun d ->
        let test = Properties.getPath "Test"
        let programs = Path.Combine(Properties.USER_DIR, ".W10Wheel.Test.programs")
        let other = [| A, { noOverrides with verticalScrollSpeed = Some 150; realWheelMode = Some true }; B, noOverrides |]
        File.WriteAllLines(test, [| "uiLanguage=en"; "verticalScrollSpeed=80"; "pollTimeout=300"; "swapScroll=true" |])
        File.WriteAllLines(programs, toLines other)
        select d [ 0 ]
        Ctx.switchPropertiesTo "Test"
        d.RefreshValues()
        pump ()
        Assert.Equal<int list>([ 0 ], (listOf d).SelectedIndices |> Seq.cast<int> |> List.ofSeq)
        Assert.Equal("On", chosen d REAL)
        Assert.Equal(150, (List.exactlyOne (sliders d)).Value)
        Assert.Equal<(string * Overrides)[]>(other, Ctx.programSettings.Programs)
        // The selection changed by the refresh (the programs not the same): the settings after it in
        // the dialog are not taken for changes
        Ctx.programSettings.SetPrograms [| B, noOverrides |]
        Ctx.ForTests.setNumber DataID.pollTimeout 250
        d.RefreshValues()
        pump ()
        Assert.True(isShown d HINT)
        Assert.Equal(250, Ctx.getPollTimeout ())
        Assert.Equal<(string * Overrides)[]>([| B, noOverrides |], Ctx.programSettings.Programs)
        Ctx.switchPropertiesTo Properties.DEFAULT_DEF)

[<Fact>]
let ``a program added again keeps its settings`` () =
    let own = { noOverrides with realWheelMode = Some true }
    let programs = [| A, own; B, noOverrides |]
    Assert.Equal<(string * Overrides)[]>([| A, own; B, noOverrides; C, noOverrides |],
                                         withEntries [| A; B; A.ToUpperInvariant(); C |] programs)

[<Fact>]
let ``the search finds the page by its texts, not by the settings of a program`` () =
    withPrograms [ A, noOverrides ] (fun d ->
        let navs () =
            all d.Form
            |> Seq.choose (function :? RadioButton as r when r.Appearance = Appearance.Button && r.Visible -> Some r.Text | _ -> None)
            |> List.ofSeq
        let box = all d.Form |> Seq.pick (function :? SearchBox.SearchBox as t -> Some t | _ -> None)
        let search (text: string) =
            box.Text <- text
            pump ()
        for text in NAMES @ [ "inertialScroll"; "horizontalScroll"; "Global setting"; "Custom" ] do
            search text
            Assert.DoesNotContain(PAGE, navs ())
        for text in [ PAGE; "Settings by Program"; "settings of their own" ] do
            search text
            Assert.Equal<string list>([ PAGE ], navs ())
            Assert.True(isShown d HINT)
            Assert.False(isShown d H)
            select d [ 0 ]
            Assert.False(isShown d HINT)
            Assert.Equal<string list>(NAMES, NAMES |> List.filter (isShown d))
            Assert.Empty(sliders d)
            select d []
        search "")

[<Fact>]
let ``the title is on one line in the page, its end left out`` () =
    let long = @"C:\Apps\" + String('w', 180) + ".exe"
    withPrograms [ long, noOverrides ] (fun d ->
        select d [ 0 ]
        let title = all d.Form |> Seq.pick (function :? Label as l when l.Text.StartsWith("Settings of ") -> Some l | _ -> None)
        Assert.True(title.AutoEllipsis)
        Assert.True(title.Height < 2 * title.Font.Height)
        Assert.True(title.Width <= (listOf d).Width + 6)
        // The cards as wide as the list, in the page
        let card = all d.Form |> Seq.find (fun c -> c :? SettingsForm.Card && c.Visible)
        Assert.True(abs (card.Width - (listOf d).Width) <= 6, sprintf "%d, %d" card.Width (listOf d).Width))

[<Theory>]
[<InlineData("aumid:App!1", "Name (App!1)", "Name")>]
[<InlineData("aumid:App!1", "aumid:App!1", "App!1")>]
[<InlineData("aumid:App!1", "App!1", "App!1")>]
[<InlineData(@"C:\Apps\one.exe", @"C:\Apps\one.exe", "one.exe")>]
let ``the short name of a program is its file or its name`` (entry: string, described: string, expected: string) =
    Assert.Equal(expected, Apps.shortName entry described)

[<Fact>]
let ``draw`` () =
    match Environment.GetEnvironmentVariable "W10W_DRAW" with
    | null -> ()
    | dir ->
        for lang, name in [ "ja", "プログラムごとの設定"; "en", PAGE ] do
            withDialog PAGE (fun () ->
                set [ A, noOverrides; B, { noOverrides with verticalScrollSpeed = Some 50; inertialScroll = Some true } ]) (fun d ->
                if lang = "ja" then
                    let programs = Ctx.programSettings.Programs
                    loadLanguage "ja"
                    Ctx.programSettings.SetPrograms programs
                    d.Form.Dispose()
                let d = if lang = "ja" then (let d = Ctx.ForTests.newSettingsDialog () in d.Show(); pump (); showPage d name; d) else d
                for i, sel in [ 0, []; 1, [ 1 ] ] do
                    select d sel
                    let content = all d.Form |> Seq.pick (function :? Panel as p when p.AutoScroll -> Some p | _ -> None)
                    content.AutoScrollPosition <- Point(0, (if i = 1 then 1000 else 0))
                    pump ()
                    use b = new Bitmap(d.Form.Width, d.Form.Height)
                    d.Form.DrawToBitmap(b, Rectangle(Point.Empty, d.Form.Size))
                    b.Save(Path.Combine(dir, sprintf "ps-%s%d.png" lang i))
                d.Form.Dispose())
