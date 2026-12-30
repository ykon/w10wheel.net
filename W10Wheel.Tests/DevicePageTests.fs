module DevicePageTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The page of the devices in the settings dialog of W10Wheel, shown hidden and never activated
// (SettingsForm.showHiddenForTests)

open System
open System.IO
open System.Runtime.ExceptionServices
open System.Threading
open System.Windows.Forms
open Xunit
open Harness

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
// Until the list is shown again (AddSwitches: a little later)
let private pumpList () =
    let until = Environment.TickCount64 + 250L
    while Environment.TickCount64 < until do
        Application.DoEvents()
        Thread.Sleep(10)

let rec private all (c: Control) : Control seq =
    seq {
        yield c
        for child in c.Controls do yield! all child }

let private deleteFiles () =
    for f in Directory.GetFiles(Properties.USER_DIR) do File.Delete(f)

let private PAGE = "Target Devices"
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

// The settings dialog in English, in the folder of the tests, with the devices connected by prepare
// (and the file of their settings), the first page shown; its files deleted after
let private withDialog (prepare: unit -> unit) (test: SettingsForm.SettingsDialog -> unit) =
    reset DataID.Middle DataID.None
    let language = Ctx.getUILanguage ()
    deleteFiles ()
    try
        loadLanguage "en"
        reset DataID.Middle DataID.None
        deleteFiles ()
        prepare ()
        Ctx.loadDevices ()
        runOnSta (fun () ->
            SettingsForm.showHiddenForTests <- true
            let d = Ctx.ForTests.newSettingsDialog ()
            d.Show()
            try
                pump ()
                test d
            finally
                d.Form.Dispose())
        Assert.Equal(DeviceSettings.hasExcluded (), rawRegistered <> WinAPI.RawInput.RIDEV_REMOVE)
    finally
        loadLanguage language
        deleteFiles ()
        reset DataID.Middle DataID.None

let private BALL = nativeint 101
let private MOUSE = nativeint 202
let private BALL_ID = @"HID\VID_0001&PID_0001&REV_0100"
let private MOUSE_ID = @"HID\VID_0002&PID_0002&REV_0100"
let private both () =
    connectNamed BALL (Some BALL_ID) "Track & Ball"
    connectNamed MOUSE (Some MOUSE_ID) "USB Mouse"

let private cards (d: SettingsForm.SettingsDialog) =
    all d.Form |> Seq.choose (function :? SettingsForm.Card as c when c.Visible -> Some c | _ -> None) |> List.ofSeq
let private switchOf (card: SettingsForm.Card) = all card |> Seq.pick (function :? CheckBox as c -> Some c | _ -> None)
// The texts of the rows shown (name, ID, state), and their switches
let private rows (d: SettingsForm.SettingsDialog) =
    [ for c in cards d ->
        [ for l in all c do if l :? Label && l.Visible then yield l.Text ], (switchOf c).Checked ]
let private isShown (d: SettingsForm.SettingsDialog) (text: string) =
    all d.Form |> Seq.exists (fun c -> c :? Label && c.Visible && c.Text.Replace("\n", " ") = text)
let private flip (d: SettingsForm.SettingsDialog) (index: int) =
    let s = switchOf (cards d).[index]
    s.Checked <- not s.Checked
    pumpList ()
let private moveOf (device: nativeint) =
    queueRaw (rawOf device 0us 1 1) 1000
    deliverRaw ()
    pumpList ()
let private always = WinAPI.RawInput.RIDEV_INPUTSINK ||| WinAPI.RawInput.RIDEV_DEVNOTIFY
let private readFile () = File.ReadAllLines(DeviceSettings.getFilePath ()) |> List.ofArray

[<Fact>]
let ``the devices are listed while the page is shown, the last one used told`` () =
    withDialog both (fun d ->
        Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
        showPage d PAGE
        pumpList ()
        Assert.Equal(always, rawRegistered)
        Assert.Equal<(string list * bool) list>(
            [ [ "Track & Ball"; BALL_ID ], true; [ "USB Mouse"; MOUSE_ID ], true ], rows d)
        moveOf MOUSE
        Assert.Equal<(string list * bool) list>(
            [ [ "Track & Ball"; BALL_ID ], true; [ "USB Mouse"; MOUSE_ID; "In use" ], true ], rows d)
        moveOf BALL
        Assert.Equal<string list>([ "Track & Ball"; BALL_ID; "In use" ], fst (rows d).[0])
        Assert.Equal<string list>([ "USB Mouse"; MOUSE_ID ], fst (rows d).[1])
        // Another page, then this one again
        showPage d "General"
        Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
        showPage d PAGE
        Assert.Equal(always, rawRegistered)
        // The dialog hidden and shown again
        d.Form.Hide()
        pump ()
        Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
        d.Show()
        pumpList ()
        Assert.Equal(always, rawRegistered)
        Assert.Equal(2, (rows d).Length))

[<Fact>]
let ``a device turned off is stored and not a trigger, turned on not set any more`` () =
    withDialog both (fun d ->
        showPage d PAGE
        pumpList ()
        flip d 1
        Assert.Equal<string list>([ sprintf "[%s]" MOUSE_ID; "scroll=false" ], readFile ())
        Assert.Equal<bool list>([ true; false ], rows d |> List.map snd)
        Assert.Equal(Pass, downBy MOUSE Middle 10 10 1000)
        Assert.Equal(Pass, upBy MOUSE Middle 10 10 1100)
        Assert.Equal(Suppress, downBy BALL Middle 10 10 1200)
        // Changed in scroll mode: it ends
        flip d 1
        Assert.False(isScrolling ())
        Assert.Equal(Suppress, upBy BALL Middle 10 10 1300)
        Assert.False(File.Exists(DeviceSettings.getFilePath ()))
        // All of them off
        flip d 0
        flip d 1
        Assert.Equal<bool list>([ false; false ], rows d |> List.map snd)
        Assert.Equal(4, (readFile () |> List.filter (fun l -> l <> "")).Length))

[<Fact>]
let ``the list follows the devices connected and removed, its other rows kept`` () =
    withDialog (fun () ->
                    both ()
                    File.WriteAllLines(DeviceSettings.getFilePath (), [ sprintf "[%s]" MOUSE_ID; "scroll=false" ])) (fun d ->
        showPage d PAGE
        pumpList ()
        let ball, mouse = (cards d).[0], (cards d).[1]
        disconnect MOUSE
        pumpList ()
        // Its name is kept
        Assert.Equal<(string list * bool) list>(
            [ [ "Track & Ball"; BALL_ID ], true; [ "USB Mouse"; MOUSE_ID; "Not connected" ], false ], rows d)
        Assert.Same(mouse, (cards d).[1])
        disconnect BALL
        pumpList ()
        Assert.Equal(1, (rows d).Length)
        Assert.True(ball.IsDisposed)
        // A device with no name; the order is that of the IDs, those not connected last
        connect (nativeint 303) @"HID\VID_0003"
        connectNamed BALL (Some BALL_ID) "Track & Ball"
        pumpList ()
        Assert.Equal<string list list>(
            [ [ "Track & Ball"; BALL_ID ]; [ @"HID\VID_0003" ]; [ "USB Mouse"; MOUSE_ID; "Not connected" ] ],
            rows d |> List.map fst)
        // From top to bottom, and with Tab
        Assert.Equal<int list>(cards d |> List.map (fun c -> c.Top) |> List.sort, cards d |> List.map (fun c -> c.Top))
        Assert.Equal<int list>([ 0; 1; 2 ], cards d |> List.map (fun c -> c.TabIndex))
        // Not connected and turned on: nothing is set, not shown any more (removed by its own switch)
        flip d 2
        Assert.Equal(2, (rows d).Length)
        Assert.True(mouse.IsDisposed))

[<Fact>]
let ``a device not connected at the start is shown by its ID`` () =
    withDialog (fun () -> File.WriteAllLines(DeviceSettings.getFilePath (), [ sprintf "[%s]" MOUSE_ID; "scroll=false" ])) (fun d ->
        showPage d PAGE
        pumpList ()
        Assert.Equal<(string list * bool) list>([ [ MOUSE_ID; "Not connected" ], false ], rows d))

[<Fact>]
let ``a long ID is shortened in the middle, whole in its tooltip`` () =
    let id = @"HID\" + String('A', 300) + "&Col02"
    withDialog (fun () -> connectNamed BALL (Some id) "Track & Ball") (fun d ->
        showPage d PAGE
        pumpList ()
        let width = d.Form.Width
        let shown = (fst (rows d).[0]).[1]
        Assert.StartsWith(@"HID\A", shown)
        Assert.EndsWith("&Col02", shown)
        Assert.Contains("…", shown)
        let card = (cards d).[0]
        Assert.True(card.Bounds.Right <= card.Parent.ClientSize.Width)
        let label = all card |> Seq.find (fun c -> c.Text = shown)
        Assert.True(label.PointToScreen(Drawing.Point(label.Width, 0)).X
                    <= (switchOf card).PointToScreen(Drawing.Point.Empty).X)
        // Wider: more of it
        d.Form.Width <- width + 200
        pump ()
        let wider = (fst (rows d).[0]).[1]
        Assert.True(wider.Length > shown.Length)
        // Its state takes some of the place
        moveOf BALL
        Assert.True((fst (rows d).[0]).[1].Length < wider.Length))

[<Fact>]
let ``the devices cannot be changed if their file could not be read`` () =
    let NOT_READ = "The devices file could not be read: the devices cannot be changed"
    let path = DeviceSettings.getFilePath ()
    let mutable locked: FileStream = null
    try
        withDialog (fun () ->
                        both ()
                        File.WriteAllLines(path, [ sprintf "[%s]" MOUSE_ID; "scroll=false" ])
                        locked <- new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) (fun d ->
            showPage d PAGE
            pumpList ()
            Assert.Equal<bool list>([ true; true ], rows d |> List.map snd)
            for c in cards d do Assert.False((switchOf c).Enabled)
            Assert.True(isShown d NOT_READ)
            locked.Dispose()
            Ctx.storeProperties ()
            Assert.Equal(2, File.ReadAllLines(path).Length)
            // Read (at the next start)
            Ctx.loadDevices ()
            d.RefreshValues()
            Assert.False(isShown d NOT_READ)
            for c in cards d do Assert.True((switchOf c).Enabled))
    finally
        if not (isNull locked) then locked.Dispose()

[<Fact>]
let ``a change that could not be stored is told, in use, and stored with the next one`` () =
    withDialog both (fun d ->
        showPage d PAGE
        pumpList ()
        // A folder in the place of the file
        let path = DeviceSettings.getFilePath ()
        Directory.CreateDirectory(path) |> ignore
        try
            flip d 1
            Assert.Equal(Some "The changes could not be saved to the devices file", Ctx.ForTests.storeStatus ())
            Assert.True(isShown d "The changes could not be saved to the devices file")
            Assert.False((snd (rows d).[1]))
            Assert.Equal(Pass, downBy MOUSE Middle 10 10 1000)
            Assert.Equal(Pass, upBy MOUSE Middle 10 10 1100)
        finally
            Directory.Delete(path)
        Ctx.storeProperties ()
        Assert.Equal(None, Ctx.ForTests.storeStatus ())
        Assert.Equal(2, (readFile ()).Length))

[<Fact>]
let ``the mapping of a device stopped by the trigger is told on the page of what stopped it`` () =
    let PAUSED = "The mapping of a device is paused: Middle Button conflicts with the trigger"
    let own = [ sprintf "[%s]" MOUSE_ID; "scroll=false"; "remap=own"; "left=Middle"; "middle=Left" ]
    withDialog (fun () ->
                    both ()
                    File.WriteAllLines(Remap.getFilePath (), [ "enabled=true" ])
                    File.WriteAllLines(DeviceSettings.getFilePath (), own)
                    Remap.load ()) (fun d ->
        showPage d PAGE
        pumpList ()
        // Not used for scrolling: the trigger does not take its button
        Assert.False(isShown d PAUSED)
        flip d 1
        Assert.True(isShown d PAUSED)
        showPage d "Trigger"
        Assert.True(isShown d PAUSED)
        Ctx.ForTests.setTrigger DataID.LR
        d.RefreshValues()
        Assert.False(isShown d PAUSED)
        Ctx.ForTests.setTrigger DataID.Middle
        d.RefreshValues()
        Assert.True(isShown d PAUSED)
        showPage d PAGE
        flip d 1
        Assert.False(isShown d PAUSED)
        Assert.Equal<string list>(own, readFile ()))

[<Fact>]
let ``the list is found by the search with its heading`` () =
    withDialog both (fun d ->
        let box = all d.Form |> Seq.pick (function :? SearchBox.SearchBox as t -> Some t | _ -> None)
        box.Text <- "trackballs"
        pumpList ()
        Assert.Equal(2, (rows d).Length)
        Assert.Equal(always, rawRegistered)
        box.Text <- "Dragged Lock"
        pumpList ()
        Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
        box.Text <- "")
