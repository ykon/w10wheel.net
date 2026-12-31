module DeviceListTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The list of the devices used for scrolling in the dialog of the devices (DeviceForm), shown hidden and
// never activated (DeviceForm.showHiddenForTests)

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
// Until the list is shown again (a little later)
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

// A page of the settings dialog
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

// The dialog of the devices in English, in the folder of the tests, with the devices connected by prepare
// (and the file of their settings); its files deleted after
let private withDialog (prepare: unit -> unit) (test: DeviceForm.DeviceDialog -> unit) =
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
            DeviceForm.showHiddenForTests <- true
            SettingsForm.showHiddenForTests <- true
            Ctx.ForTests.forgetDialogs ()
            let d = Ctx.ForTests.deviceDialog ()
            d.Show()
            try
                pumpList ()
                Assert.Null(Form.ActiveForm)
                test d
            finally
                d.Form.Dispose()
                if fst (Ctx.ForTests.dialogsMade ()) then Ctx.ForTests.settingsDialog().Form.Dispose()
                Ctx.ForTests.forgetDialogs ()
                DeviceForm.showHiddenForTests <- false)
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

let private cards (d: DeviceForm.DeviceDialog) =
    all d.ListPanel |> Seq.choose (function :? SettingsForm.Card as c when c.Visible -> Some c | _ -> None) |> List.ofSeq
let private switchOf (card: SettingsForm.Card) = all card |> Seq.pick (function :? CheckBox as c -> Some c | _ -> None)
// The texts of the rows shown (name, ID, state), and their switches
let private rows (d: DeviceForm.DeviceDialog) =
    [ for c in cards d ->
        [ for l in all c do if l :? Label && l.Visible then yield l.Text ], (switchOf c).Checked ]
let private flip (d: DeviceForm.DeviceDialog) (index: int) =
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
let ``the devices are listed on the first tab while the dialog is shown, the last one used told`` () =
    withDialog both (fun d ->
        Assert.Equal(DeviceForm.Tab.Devices, d.SelectedTab)
        Assert.Equal("Changes are applied and saved at once", d.ListStatusText ())
        Assert.Equal(always, rawRegistered)
        Assert.Equal<(string list * bool) list>(
            [ [ "Track & Ball"; BALL_ID ], true; [ "USB Mouse"; MOUSE_ID ], true ], rows d)
        moveOf MOUSE
        Assert.Equal<(string list * bool) list>(
            [ [ "Track & Ball"; BALL_ID ], true; [ "USB Mouse"; MOUSE_ID; "In use" ], true ], rows d)
        moveOf BALL
        Assert.Equal<string list>([ "Track & Ball"; BALL_ID; "In use" ], fst (rows d).[0])
        Assert.Equal<string list>([ "USB Mouse"; MOUSE_ID ], fst (rows d).[1])
        // The dialog as large with either tab
        let size = d.Form.Size
        d.SelectTab DeviceForm.Tab.Remapping
        pump ()
        Assert.Equal(size, d.Form.Size)
        Assert.Equal(always, rawRegistered)
        // Hidden and shown again: on the tab it was left on, or on the one asked
        d.Form.Hide()
        pump ()
        Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
        d.Show()
        pumpList ()
        Assert.Equal(always, rawRegistered)
        Assert.Equal(DeviceForm.Tab.Remapping, d.SelectedTab)
        d.Show(DeviceForm.Tab.Devices)
        pumpList ()
        Assert.Equal(2, (rows d).Length))

[<Fact>]
let ``a device turned off is stored and not a trigger, turned on not set any more`` () =
    withDialog both (fun d ->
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
        let ball, mouse = (cards d).[0], (cards d).[1]
        disconnect MOUSE
        pumpList ()
        // Its name is kept
        Assert.Equal<(string list * bool) list>(
            [ [ "Track & Ball"; BALL_ID ], true; [ "USB Mouse (Not connected)"; MOUSE_ID ], false ], rows d)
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
            [ [ "Track & Ball"; BALL_ID ]; [ @"HID\VID_0003" ]; [ "USB Mouse (Not connected)"; MOUSE_ID ] ],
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
        Assert.Equal<(string list * bool) list>([ [ "Not connected"; MOUSE_ID ], false ], rows d))

[<Fact>]
let ``a device with nothing set in the file is not listed`` () =
    withDialog (fun () ->
                    File.WriteAllLines(DeviceSettings.getFilePath (),
                                       [ sprintf "[%s]" BALL_ID; ""; sprintf "[%s]" MOUSE_ID; "scroll=false" ])) (fun d ->
        Assert.Equal<(string list * bool) list>([ [ "Not connected"; MOUSE_ID ], false ], rows d))

// The buttons that delete, one at most for each row
let private deleteButtons (d: DeviceForm.DeviceDialog) =
    [ for c in cards d -> all c |> Seq.tryFind (fun b -> b :? Windows.Forms.Button && b.Visible) |> Option.map (fun b -> b :?> Windows.Forms.Button) ]

[<Fact>]
let ``the settings of a device not connected are deleted by its button, once confirmed`` () =
    let old = [ sprintf "[%s]" MOUSE_ID; "scroll=false"; "remap=own"; "right=Middle"; "middle=Right" ]
    let ball = [ sprintf "[%s]" BALL_ID; "remap=none" ]
    let prepare () =
        connectNamed BALL (Some BALL_ID) "Track & Ball"
        File.WriteAllLines(DeviceSettings.getFilePath (), ball @ [ "" ] @ old)
    withDialog prepare (fun d ->
        // That of the tests: set by the first reset
        let showTaskDialog = Host.showTaskDialog
        // Only on the row of the one not connected
        Assert.Equal<bool list>([ false; true ], deleteButtons d |> List.map Option.isSome)
        let press () =
            (deleteButtons d |> List.pick id).PerformClick()
            pumpList ()
        let mutable asked = []
        let answer (action: bool) (meanwhile: unit -> unit) =
            Host.showTaskDialog <- (fun owner page ->
                Assert.Same(d.Form, owner)
                asked <- (page.Heading, page.Text, page.Buttons.[0].Text) :: asked
                Assert.Same(page.Buttons.[1], page.DefaultButton)
                meanwhile ()
                page.Buttons.[if action then 0 else 1])
        try
            answer false ignore
            press ()
            Assert.Equal<(string * string * string) list>([ "Delete the settings of this device?", MOUSE_ID, "Delete" ], asked)
            Assert.Equal<string list>(ball @ [ "" ] @ old, readFile ())
            // Selected on the second tab, with a change not applied
            d.DeviceCombo.SelectedIndex <- 2
            d.MappingCombo.SelectedIndex <- 2
            pump ()
            Assert.True(d.IsDirty ())
            // Connected while it is asked: kept
            answer true (fun () -> connectNamed MOUSE (Some MOUSE_ID) "USB Mouse")
            press ()
            Assert.Equal<string list>(ball @ [ "" ] @ old, readFile ())
            Assert.Equal<bool list>([ false; false ], deleteButtons d |> List.map Option.isSome)
            Assert.True(d.IsDirty ())
            // Also if its ID is still being read then, on another path (not known)
            disconnect MOUSE
            pumpList ()
            let other = nativeint 303
            keepApart <- true
            answer true (fun () -> connectNamed other (Some MOUSE_ID) "USB Mouse")
            press ()
            Assert.Equal<string list>(ball @ [ "" ] @ old, readFile ())
            Assert.Equal<bool list>([ false; true ], deleteButtons d |> List.map Option.isSome)
            Assert.True(d.IsDirty ())
            runKept ()
            keepApart <- false
            pumpList ()
            Assert.Equal<bool list>([ false; false ], deleteButtons d |> List.map Option.isSome)
            disconnect other
            // Deleted, whatever is set for it: the common mapping is shown, nothing left to apply. Not
            // kept by a device whose ID could not be read.
            connectNamed (nativeint 404) None ""
            pumpList ()
            answer true ignore
            press ()
            Assert.Equal<string * string * string>(("Delete the settings of this device?", "USB Mouse\n" + MOUSE_ID, "Delete"), asked.Head)
            Assert.Equal<string list>(ball, readFile ())
            Assert.Equal<(string list * bool) list>([ [ "Track & Ball"; BALL_ID ], true ], rows d)
            Assert.Equal(2, d.DeviceCombo.Items.Count)
            Assert.Equal(0, d.DeviceCombo.SelectedIndex)
            Assert.False(d.IsDirty ())
            Assert.False(DeviceSettings.hasExcluded ())
            // Connected again: as a new one
            connectNamed MOUSE (Some MOUSE_ID) "USB Mouse"
            pumpList ()
            Assert.Equal<string list * bool>(([ "USB Mouse"; MOUSE_ID ], true), (rows d).[1])
        finally Host.showTaskDialog <- showTaskDialog)

[<Fact>]
let ``the ID of a device not connected is whole beside its button: all that tells it from another`` () =
    let usb = [ for pid in [ "1001"; "1002" ] -> sprintf @"HID\VID_260D&PID_%s&REV_0200&MI_01&Col01" pid ]
    // Bluetooth: longer than a line
    let bluetooth =
        [ for vid in [ "046D"; "045E" ] ->
            sprintf @"HID\{00001812-0000-1000-8000-00805F9B34FB}_DEV_VID&02%s_PID&B034_REV&0012&Col01" vid ]
    let ids = List.sort (usb @ bluetooth)
    let prepare () = File.WriteAllLines(DeviceSettings.getFilePath (), [ for id in ids do yield! [ sprintf "[%s]" id; "scroll=false" ] ])
    withDialog prepare (fun d ->
        let labels = [ for c in cards d -> all c |> Seq.find (fun l -> l :? Label && l.Text.StartsWith @"HID\") ]
        Assert.Equal<string list>(ids, labels |> List.map (fun l -> l.Text) |> List.sort)
        for card, label in List.zip (cards d) labels do
            let lines = if List.contains label.Text bluetooth then 2 else 1
            Assert.Equal(lines, int (round (float label.Height / float label.Font.Height)))
            // In its card, left of the button
            Assert.True(card.RectangleToScreen(card.ClientRectangle).Contains(label.RectangleToScreen(label.ClientRectangle)))
            let button = all card |> Seq.find (fun b -> b :? Windows.Forms.Button)
            Assert.True(label.RectangleToScreen(label.ClientRectangle).Right <= button.PointToScreen(Drawing.Point.Empty).X)
        // On one line again once connected
        connectNamed MOUSE (Some bluetooth.[0]) "Mouse"
        pumpList ()
        let shown = rows d |> List.map fst |> List.find (List.contains "Mouse")
        Assert.Contains("…", shown.[1]))

[<Fact>]
let ``a long ID is shortened in the middle, whole in its tooltip`` () =
    let id = @"HID\" + String('A', 300) + "&Col02"
    withDialog (fun () -> connectNamed BALL (Some id) "Track & Ball") (fun d ->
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
        // Not wider for it
        Assert.Equal(width, d.Form.Width)
        // Its state takes some of the place
        moveOf BALL
        Assert.True((fst (rows d).[0]).[1].Length < shown.Length))

[<Fact>]
let ``many devices are scrolled, the dialog as large`` () =
    let mutable size = Drawing.Size.Empty
    withDialog both (fun d -> size <- d.Form.Size)
    withDialog (fun () -> for i in 1 .. 12 do connectNamed (nativeint (1000 + i)) (Some(sprintf @"HID\%02d" i)) "Mouse") (fun d ->
        Assert.Equal(12, (rows d).Length)
        Assert.Equal(size, d.Form.Size)
        let panel = all d.Form |> Seq.pick (function :? Panel as p when p.AutoScroll -> Some p | _ -> None)
        Assert.True(panel.VerticalScroll.Visible)
        Assert.False(panel.HorizontalScroll.Visible))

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
            Assert.Equal<bool list>([ true; true ], rows d |> List.map snd)
            for c in cards d do Assert.False((switchOf c).Enabled)
            Assert.Equal(NOT_READ, d.ListStatusText ())
            locked.Dispose()
            Ctx.storeProperties ()
            Assert.Equal(2, File.ReadAllLines(path).Length)
            // Read (at the next start)
            Ctx.loadDevices ()
            pumpList ()
            Assert.NotEqual(NOT_READ, d.ListStatusText ())
            for c in cards d do Assert.True((switchOf c).Enabled))
    finally
        if not (isNull locked) then locked.Dispose()

[<Fact>]
let ``a change that could not be stored is told, in use, and stored with the next one`` () =
    withDialog both (fun d ->
        // A folder in the place of the file
        let path = DeviceSettings.getFilePath ()
        Directory.CreateDirectory(path) |> ignore
        try
            flip d 1
            Assert.Equal("The changes could not be saved to the devices file", d.ListStatusText ())
            Assert.False((snd (rows d).[1]))
            Assert.Equal(Pass, downBy MOUSE Middle 10 10 1000)
            Assert.Equal(Pass, upBy MOUSE Middle 10 10 1100)
        finally
            Directory.Delete(path)
        // Stored with a change of the settings too: told no more
        Ctx.storeProperties ()
        pumpList ()
        Assert.Equal("Changes are applied and saved at once", d.ListStatusText ())
        Assert.Equal(2, (readFile ()).Length)
        flip d 0
        Assert.Equal("Changes are applied and saved at once", d.ListStatusText ())
        Assert.Equal(5, (readFile ()).Length))

[<Fact>]
let ``the mapping of a device stopped by the trigger is told where it was stopped`` () =
    let PAUSED = "The mapping of a device is paused: Middle Button conflicts with the trigger"
    let own = [ sprintf "[%s]" MOUSE_ID; "scroll=false"; "remap=own"; "left=Middle"; "middle=Left" ]
    withDialog (fun () ->
                    both ()
                    File.WriteAllLines(Remap.getFilePath (), [ "enabled=true" ])
                    File.WriteAllLines(DeviceSettings.getFilePath (), own)
                    Remap.load ()) (fun d ->
        let settings = Ctx.ForTests.settingsDialog ()
        settings.Show()
        showPage settings "Trigger"
        let isTold () =
            pumpList ()
            all settings.Form |> Seq.exists (fun c -> c :? Label && c.Visible && c.Text.Replace("\n", " ") = PAUSED)
        // Not used for scrolling: the trigger does not take its button
        Assert.NotEqual(PAUSED, d.ListStatusText ())
        Assert.False(isTold ())
        flip d 1
        Assert.Equal(PAUSED, d.ListStatusText ())
        Assert.True(isTold ())
        Ctx.ForTests.setTrigger DataID.LR
        settings.RefreshValues()
        Assert.False(isTold ())
        Assert.NotEqual(PAUSED, d.ListStatusText ())
        Ctx.ForTests.setTrigger DataID.Middle
        settings.RefreshValues()
        Assert.True(isTold ())
        flip d 1
        Assert.NotEqual(PAUSED, d.ListStatusText ())
        Assert.False(isTold ())
        Assert.Equal<string list>(own, readFile ()))

[<Fact>]
let ``the devices are not among the settings of the properties`` () =
    withDialog both (fun d ->
        let settings = Ctx.ForTests.settingsDialog ()
        settings.Show()
        pump ()
        Assert.DoesNotContain("Target Devices", all settings.Form |> Seq.map (fun c -> c.Text)))

[<Fact>]
let ``only the tab selected has a line under it`` () =
    withDialog both (fun d ->
        let tabs = all d.Form |> Seq.pick (function :? TabControl as t -> Some t | _ -> None)
        let lines () =
            use bmp = new Drawing.Bitmap(tabs.Width, tabs.Height)
            tabs.DrawToBitmap(bmp, Drawing.Rectangle(0, 0, bmp.Width, bmp.Height))
            [ for i in 0 .. 1 do
                let r = tabs.GetTabRect(i)
                // Above the thin line along all of them
                bmp.GetPixel(r.X + r.Width / 2, r.Bottom - 2).ToArgb() <> bmp.GetPixel(tabs.Width - 2, r.Bottom - 2).ToArgb() ]
        Assert.Equal<bool list>([ true; false ], lines ())
        d.SelectTab DeviceForm.Tab.Remapping
        pump ()
        Assert.Equal<bool list>([ false; true ], lines ()))

[<Fact>]
let ``the devices are read once when the dialog is shown, whether they were told apart before or not`` () =
    withDialog both (fun d ->
        let rawMice = Host.rawMice
        try
            for isAlways in [ false; true ] do
                if isAlways then flip d 1
                d.Form.Hide()
                Assert.Equal(isAlways, (rawRegistered = always))
                let mutable reads = 0
                Host.rawMice <- (fun () -> reads <- reads + 1; rawMice ())
                d.Show()
                pumpList ()
                Assert.Equal(1, reads)
                Host.rawMice <- rawMice
        finally
            Host.rawMice <- rawMice)
