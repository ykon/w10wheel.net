module DeviceRemapDialogTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The remapping in the dialog of the devices (DeviceForm), shown hidden and never activated
// (DeviceForm.showHiddenForTests)

open System
open System.IO
open System.Runtime.InteropServices
open System.Runtime.ExceptionServices
open System.Threading
open System.Windows.Forms
open Xunit
open Harness

let private BALL = nativeint 101
let private MOUSE = nativeint 202
let private BALL_ID = @"HID\VID_0001&PID_0001&REV_0100"
let private MOUSE_ID = @"HID\VID_0002&PID_0002&REV_0100"
let private section (id: string) = sprintf "[%s]" id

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

// The dialog of the test
let mutable private current: DeviceForm.DeviceDialog option = None

// Until what has changed is shown (a little later)
let private pump () =
    let isPending () = current |> Option.exists (fun d -> d.IsRefreshPending)
    let limit = Environment.TickCount64 + 2000L
    for _ in 1 .. 3 do
        Application.DoEvents()
        Thread.Sleep(5)
    while isPending () && Environment.TickCount64 < limit do
        Application.DoEvents()
        Thread.Sleep(5)

let private ballOwn = [ section BALL_ID; "remap=own"; "right=Middle"; "middle=Right" ]

// The settings file loaded as at a start, a trackball and a mouse connected
let private withFiles (trigger: string) (common: string list) (devices: string list) (test: unit -> unit) =
    reset trigger DataID.None
    deleteFiles ()
    try
        writeRemap common
        writeDevices devices
        connectNamed BALL (Some BALL_ID) "Track & Ball"
        connectNamed MOUSE (Some MOUSE_ID) "USB Mouse"
        Ctx.ForTests.loadDevices ()
        test ()
    finally
        deleteFiles ()
        reset DataID.Middle DataID.None

let private withDialogOn (tab: DeviceForm.Tab) (lang: string) (conv: string -> string) (test: DeviceForm.DeviceDialog -> unit) =
    runOnSta (fun () ->
        DeviceForm.showHiddenForTests <- true
        try
            use d = new DeviceForm.DeviceDialog(conv, Locale.convRemapTarget lang, Host.isAdmin, ignore, (fun () -> false),
                                                      setScroll = (fun id b -> Ctx.ForTests.setDeviceScroll id b; Settings.store ()))
            d.Show(tab)
            current <- Some d
            pump ()
            Assert.Null(Form.ActiveForm)
            test d
        finally
            current <- None
            DeviceForm.showHiddenForTests <- false)
let private withDialogIn (lang: string) = withDialogOn DeviceForm.Tab.Remapping lang (Locale.convLang lang)
let private withDialog test = withDialogIn DataID.English test

let private texts (cb: ComboBox) = [ for item in cb.Items -> string item ]
let private devices (d: DeviceForm.DeviceDialog) = texts d.DeviceCombo
let private rows (d: DeviceForm.DeviceDialog) = [ for cb in d.Combos -> cb.Text ]
let private select (d: DeviceForm.DeviceDialog) (index: int) =
    d.DeviceCombo.SelectedIndex <- index
    pump ()
let private choose (d: DeviceForm.DeviceDialog) (text: string) =
    d.MappingCombo.SelectedIndex <- d.MappingCombo.Items.IndexOf(text)
    pump ()
let private clear (d: DeviceForm.DeviceDialog) = d.ClearButton.PerformClick(); pump ()
let private areRowsEnabled (d: DeviceForm.DeviceDialog) = d.Combos |> Array.forall (fun cb -> cb.Enabled)
let private left, private right, private middle, private x1 = 0, 1, 2, 3
let private OWN, private COMMON, private NONE = "Own mapping", "Common mapping", "No remapping"
let private APPLY_TEXT = "Click Apply to save and activate changes"
let private TURNED_OFF = "Turned off in Target Devices"
let private NOT_SAVED = "The changes could not be saved to the settings file"

[<Fact>]
let ``the devices are listed after the common mapping, and the last one used is told while the dialog is shown`` () =
    withFiles DataID.LR [ "enabled=true"; "x1=Right" ] [] (fun () ->
        withDialog (fun d ->
            Assert.Equal<string list>([ "Common mapping"; "Track & Ball"; "USB Mouse" ], devices d)
            // As without the devices
            Assert.Equal(0, d.DeviceCombo.SelectedIndex)
            Assert.False(d.MappingCombo.Visible)
            Assert.Equal<string list>([ ""; ""; ""; "Right"; "" ], rows d)
            Assert.Equal("Last used device: -", d.LastUsedText ())
            moveBy MOUSE (10, 10) (1, 0) 1000 |> ignore
            pump ()
            Assert.Equal("Last used device: USB Mouse", d.LastUsedText ())
            // Also while paused, the hook not looking for the devices
            setPaused true
            moveBy BALL (10, 10) (1, 0) 1100 |> ignore
            pump ()
            Assert.Equal("Last used device: Track & Ball", d.LastUsedText ())
            let taken = rawTaken
            down Middle 10 10 1200 |> ignore
            up Middle 10 10 1250 |> ignore
            Assert.Equal(taken, rawTaken)
            setPaused false
            Assert.NotEqual(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
            d.Form.Hide()
            Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
            d.Show()
            pump ()
            Assert.Equal(3, d.DeviceCombo.Items.Count))
        Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered))

[<Fact>]
let ``the mapping of each device is shown and edited, all applied together`` () =
    withFiles DataID.LR [ "enabled=true"; "x1=Right" ] [] (fun () ->
        withDialog (fun d ->
            d.SelectTarget middle (Remap.Target.Button left)
            select d 1
            Assert.True(d.MappingCombo.Visible)
            // The common one, as edited, in gray
            Assert.Equal(COMMON, d.MappingCombo.Text)
            Assert.Equal<string list>([ ""; ""; "Left"; "Right"; "" ], rows d)
            Assert.False(areRowsEnabled d)
            Assert.False(d.ClearButton.Enabled)
            // Its own starts as the common one
            choose d OWN
            Assert.Equal<string list>([ ""; ""; "Left"; "Right"; "" ], rows d)
            Assert.True(areRowsEnabled d)
            d.SelectTarget x1 (Remap.Target.Button middle)
            select d 2
            choose d NONE
            Assert.Equal<string list>([ ""; ""; ""; ""; "" ], rows d)
            Assert.False(areRowsEnabled d)
            // What was edited is kept, Clear is for the one shown
            select d 1
            Assert.Equal<string list>([ ""; ""; "Left"; "Middle"; "" ], rows d)
            select d 0
            Assert.Equal<string list>([ ""; ""; "Left"; "Right"; "" ], rows d)
            clear d
            Assert.Equal<string list>([ ""; ""; ""; ""; "" ], rows d)
            select d 1
            Assert.Equal<string list>([ ""; ""; "Left"; "Middle"; "" ], rows d)
            Assert.Empty(Remap.getDevices ())
            Assert.True(d.ApplyEnabled ())
            Assert.True(d.TryApply ())
            Assert.False(d.ApplyEnabled ())
            Assert.False(d.IsDirty ())
            // Still shown
            Assert.Equal<string list>([ ""; ""; "Left"; "Middle"; "" ], rows d)
            Assert.Equal<string list>([ section BALL_ID; "remap=own"; "middle=Left"; "x1=Middle"
                                        section MOUSE_ID; "remap=none" ], storedDevices ())
            Assert.Equal<Remap.Target[]>(Array.create 5 Remap.Target.NoChange, (Remap.getConfig ()).targets)
            // Its own is kept while another is selected, and dropped once applied
            choose d COMMON
            choose d OWN
            Assert.Equal<string list>([ ""; ""; "Left"; "Middle"; "" ], rows d)
            Assert.False(d.IsDirty ())
            choose d COMMON
            select d 2
            choose d COMMON
            Assert.True(d.TryApply ())
            Assert.Empty(storedDevices ())))

[<DllImport("user32.dll")>]
extern nativeint private GetDC(nativeint hWnd)
[<DllImport("user32.dll")>]
extern int private ReleaseDC(nativeint hWnd, nativeint hdc)
[<DllImport("gdi32.dll")>]
extern uint32 private GetPixel(nativeint hdc, int x, int y)

// The color in the middle of a box as it is in its window: DrawToBitmap would draw it again
let private shownColor (cb: ComboBox) =
    let dc = GetDC(cb.Handle)
    try Drawing.ColorTranslator.FromWin32(int (GetPixel(dc, cb.Width / 2, cb.Height / 2)))
    finally ReleaseDC(cb.Handle, dc) |> ignore

[<Fact>]
let ``the boxes that cannot be changed stay dark when another device is shown`` () =
    withFiles DataID.LR [ "enabled=true"; "x1=Right" ] ballOwn (fun () ->
        Application.SetColorMode SystemColorMode.Dark
        try
            withDialog (fun d ->
                // As in W10Wheel (Program)
                d.Form.VisualStylesMode <- VisualStylesMode.Net11
                pump ()
                let assertDark () =
                    for cb in d.Combos do
                        let color = shownColor cb
                        Assert.True(color.GetBrightness() < 0.4f, sprintf "%A" color)
                select d 1
                assertDark ()
                choose d COMMON
                Assert.False(areRowsEnabled d)
                assertDark ()
                select d 2
                choose d NONE
                assertDark ()
                select d 1
                Assert.False(areRowsEnabled d)
                Assert.Equal<string list>([ ""; ""; ""; "Right"; "" ], rows d)
                assertDark ())
        finally Application.SetColorMode SystemColorMode.Classic)

[<Fact>]
let ``changes back to what is applied are none`` () =
    withFiles DataID.LR [ "enabled=true" ] ballOwn (fun () ->
        withDialog (fun d ->
            select d 1
            Assert.Equal(OWN, d.MappingCombo.Text)
            Assert.Equal<string list>([ ""; "Middle"; "Right"; ""; "" ], rows d)
            d.SelectTarget x1 (Remap.Target.Button left)
            Assert.True(d.ApplyEnabled ())
            d.SelectTarget x1 Remap.Target.NoChange
            Assert.False(d.IsDirty ())
            choose d NONE
            Assert.True(d.IsDirty ())
            // Closed with the changes discarded
            d.Form.Hide()
            d.Show()
            pump ()
            Assert.False(d.IsDirty ())
            Assert.Equal(OWN, d.MappingCombo.Text)))

[<Fact>]
let ``an error of a device not shown is told with its name, in the width of the dialog`` () =
    withFiles DataID.Middle [ "enabled=true" ] [] (fun () ->
        let longName = "Wireless Trackball with a Long Name and a Longer Description of the Receiver"
        disconnect BALL
        connectNamed (nativeint 303) (Some BALL_ID) longName
        withDialog (fun d ->
            let width = d.DialogWidth ()
            select d 1
            choose d OWN
            d.SelectTarget left (Remap.Target.Button middle)
            Assert.Equal("No Left button", d.StatusText ())
            d.SelectTarget middle (Remap.Target.Button left)
            Assert.Equal("Middle Button conflicts with the trigger", d.StatusText ())
            Assert.False(d.ApplyEnabled ())
            select d 2
            Assert.StartsWith("Wireless", d.StatusText ())
            Assert.Contains("…", d.StatusText ())
            Assert.EndsWith(": Middle Button conflicts with the trigger", d.StatusText ())
            Assert.False(d.ApplyEnabled ())
            // The names in the list too
            Assert.Contains("…", (devices d).[1])
            moveBy (nativeint 303) (10, 10) (1, 0) 1000 |> ignore
            pump ()
            Assert.Contains("…", d.LastUsedText ())
            Assert.Equal(width, d.DialogWidth ())
            // The common mapping has its name too
            select d 0
            d.SelectTarget right (Remap.Target.Disabled)
            Assert.Equal("No Right button", d.StatusText ())
            // Not looked for while remapping is off
            d.EnabledCheck.Checked <- false
            Assert.Equal(APPLY_TEXT, d.StatusText ())
            Assert.True(d.ApplyEnabled ())
            Assert.Equal(width, d.DialogWidth ())))

[<Fact>]
let ``a device stopped by the trigger does not hold back the changes of the others`` () =
    withFiles DataID.LR [ "enabled=true"; "x1=Right" ]
        [ section BALL_ID; "remap=own"; "left=Middle"; "middle=Left" ] (fun () ->
        withDialog (fun d ->
            select d 1
            Assert.Equal(APPLY_TEXT, d.StatusText ())
            Ctx.ForTests.setTrigger DataID.Middle
            d.RefreshState ()
            pump ()
            Assert.Equal("Remapping is paused: Middle Button conflicts with the trigger", d.StatusText ())
            select d 2
            Assert.Equal(APPLY_TEXT, d.StatusText ())
            choose d NONE
            Assert.True(d.ApplyEnabled ())
            Assert.True(d.TryApply ())
            Assert.True((Remap.getDevices ()) |> Array.exists (fun m -> m.stopped = Some(Remap.Stopped.ByTrigger 2)))
            // Turned off, then on: it is looked at
            d.EnabledCheck.Checked <- false
            Assert.True(d.TryApply ())
            d.EnabledCheck.Checked <- true
            Assert.Equal("Track & Ball: Middle Button conflicts with the trigger", d.StatusText ())
            Assert.False(d.ApplyEnabled ())
            // The & of a name is shown
            let rec all (c: Control): Control seq = seq { yield c
                                                          for child in c.Controls do yield! all child }
            for c in all d.Form do
                match c with
                | :? Label as l when l.Text.Contains "Track" -> Assert.False(l.UseMnemonic)
                | _ -> ()))

[<Fact>]
let ``a device not valid in the file is changed once a value is set or cleared, not when it is shown`` () =
    let lines = [ section BALL_ID; "remap=own"; "right=Midle"; "middle=Right" ]
    let invalid = "The settings file contains invalid settings: this device is not remapped"
    withFiles DataID.LR [ "enabled=true" ] lines (fun () ->
        withDialog (fun d ->
            let width = d.DialogWidth ()
            select d 1
            // The value not valid blank
            Assert.Equal<string list>([ ""; ""; "Right"; ""; "" ], rows d)
            Assert.Equal(invalid, d.StatusText ())
            Assert.Equal(width, d.DialogWidth ())
            Assert.False(d.IsDirty ())
            // Another device applied: its lines stay
            select d 2
            choose d NONE
            Assert.True(d.TryApply ())
            Assert.Equal<string list>(lines @ [ section MOUSE_ID; "remap=none" ], storedDevices ())
            select d 1
            Assert.Equal(invalid, d.StatusText ())
            // As shown, but changed
            d.SelectTarget middle Remap.Target.NoChange
            d.SelectTarget middle (Remap.Target.Button right)
            Assert.Equal(APPLY_TEXT, d.StatusText ())
            Assert.True(d.TryApply ())
            Assert.Equal<string list>([ section BALL_ID; "remap=own"; "middle=Right" ], List.take 3 (storedDevices ()))
            Assert.True((Remap.getDevices ()).[0].isActive)))

    withFiles DataID.LR [ "enabled=false" ] [ section BALL_ID; "remap=own"; "right=Midle" ] (fun () ->
        withDialog (fun d ->
            // Turned on: it stays stopped, and does not hold it back
            d.EnabledCheck.Checked <- true
            Assert.True(d.TryApply ())
            Assert.Contains("right=Midle", storedDevices ())
            select d 1
            Assert.Equal(invalid, d.StatusText ())
            clear d
            Assert.True(d.TryApply ())
            Assert.Equal<string list>([ section BALL_ID; "remap=own" ], storedDevices ())))

[<Fact>]
let ``a device with changes stays in the list when it is removed, until they are applied`` () =
    withFiles DataID.LR [ "enabled=true" ] [] (fun () ->
        withDialog (fun d ->
            select d 1
            choose d OWN
            disconnect BALL
            pump ()
            Assert.Equal<string list>([ COMMON; "USB Mouse"; "Track & Ball (Not connected)" ], devices d)
            Assert.Equal(2, d.DeviceCombo.SelectedIndex)
            Assert.Equal(OWN, d.MappingCombo.Text)
            disconnect MOUSE
            pump ()
            Assert.Equal<string list>([ COMMON; "Track & Ball (Not connected)" ], devices d)
            // Applied: set, so listed
            Assert.True(d.TryApply ())
            Assert.Equal<string list>([ COMMON; "Track & Ball (Not connected)" ], devices d)
            choose d COMMON
            Assert.True(d.TryApply ())
            Assert.Equal<string list>([ COMMON ], devices d)
            Assert.Equal(0, d.DeviceCombo.SelectedIndex)
            Assert.False(d.MappingCombo.Visible)))

[<Fact>]
let ``devices of the same name have their ID after it`` () =
    withFiles DataID.LR [ "enabled=true" ] [] (fun () ->
        disconnect MOUSE
        connectNamed (nativeint 303) (Some @"HID\A") "Track & Ball"
        connectNamed (nativeint 404) (Some @"HID\B") ""
        withDialog (fun d ->
            let names = devices d
            Assert.Equal(4, names.Length)
            Assert.Equal(@"Track & Ball - HID\A", names.[1])
            Assert.Equal(@"HID\B", names.[2])
            Assert.StartsWith("Track & Ball - ", names.[3])))

[<Fact>]
let ``not as administrator, the mappings of the devices can only be looked at`` () =
    withFiles DataID.LR [ "enabled=true" ] ballOwn (fun () ->
        setAdmin false
        withDialog (fun d ->
            Assert.True(d.DeviceCombo.Enabled)
            select d 1
            Assert.Equal<string list>([ ""; "Middle"; "Right"; ""; "" ], rows d)
            Assert.False(d.MappingCombo.Enabled || areRowsEnabled d || d.ClearButton.Enabled || d.ApplyEnabled ())))

// The buttons of the questions asked (their texts), answered with the last one (Cancel)
let private asked (test: Collections.Generic.List<string list> -> unit) =
    let questions = Collections.Generic.List<string list>()
    let showTaskDialog = Host.showTaskDialog
    Host.showTaskDialog <- (fun _ page ->
        questions.Add [ for b in page.Buttons -> b.Text ]
        page.Buttons.[page.Buttons.Count - 1])
    try test questions finally Host.showTaskDialog <- showTaskDialog

let private NOT_READ = "The settings file could not be read: the devices cannot be changed"

[<Fact>]
let ``nothing can be changed or applied while the file cannot be read, what was not applied is kept`` () =
    withFiles DataID.LR [ "enabled=true" ] ballOwn (fun () ->
        withDialog (fun d ->
            d.SelectTarget x1 (Remap.Target.Button right)
            Assert.True(d.ApplyEnabled ())
            do
                use _f = lockSettings ()
                Ctx.ForTests.loadDevices ()
            d.RefreshState ()
            Assert.Equal(NOT_READ, d.StatusText ())
            Assert.True(d.IsDirty ())
            Assert.Equal("Right", (rows d).[x1])
            Assert.False(d.ApplyEnabled () || d.EnabledCheck.Enabled || areRowsEnabled d || d.ClearButton.Enabled)
            // The devices can be looked at
            select d 1
            Assert.Equal<string list>([ ""; "Middle"; "Right"; ""; "" ], rows d)
            Assert.False(d.MappingCombo.Enabled || areRowsEnabled d)
            // Closed: nothing to be saved with
            asked (fun questions ->
                d.Form.Close()
                Assert.True(d.Form.Visible)
                Assert.Equal<string list>([ "Discard and Close"; "Cancel" ], Assert.Single questions)
                Ctx.ForTests.loadDevices ()
                d.RefreshState ()
                Assert.True(d.ApplyEnabled ())
                d.Form.Close()
                Assert.Equal<string list>([ "Apply and Close"; "Discard and Close"; "Cancel" ], questions.[1]))))

[<Fact>]
let ``what was read again is shown, what was not applied dropped with its error`` () =
    let show = DeviceForm.showErrorPage
    DeviceForm.showErrorPage <- (fun _ _ -> ())
    try
        withFiles DataID.LR [ "enabled=true" ] ballOwn (fun () ->
            withDialog (fun d ->
                select d 1
                choose d NONE
                select d 0
                d.SelectTarget x1 (Remap.Target.Button right)
                setSettingsReadOnly true
                Assert.False(d.TryApply ())
                setSettingsReadOnly false
                Assert.NotEqual(APPLY_TEXT, d.StatusText ())
                writeRemap [ "enabled=true"; "x1=Middle" ]
                writeDevices [ section MOUSE_ID; "remap=none" ]
                Ctx.ForTests.loadDevices ()
                d.ShowLoaded ()
                Assert.False(d.IsDirty ())
                Assert.Equal(APPLY_TEXT, d.StatusText ())
                Assert.Equal<string list>([ ""; ""; ""; "Middle"; "" ], rows d)
                select d 1
                Assert.Equal(COMMON, d.MappingCombo.Text)
                select d 2
                Assert.Equal(NONE, d.MappingCombo.Text)))
    finally
        DeviceForm.showErrorPage <- show

[<Fact>]
let ``a common mapping that is not valid is told until it is applied again`` () =
    withFiles DataID.LR [ "enabled=true"; "x1=Rihgt" ] [ section BALL_ID; "remap=own"; "x1=what" ] (fun () ->
        withDialog (fun d ->
            let INVALID = "Invalid remapping in the settings file: remapping is disabled"
            Assert.False(d.EnabledCheck.Checked)
            Assert.Equal(INVALID, d.StatusText ())
            select d 1
            Assert.Equal("The settings file contains invalid settings: this device is not remapped", d.StatusText ())
            choose d COMMON
            Assert.True(d.TryApply ())
            select d 0
            Assert.Equal(INVALID, d.StatusText ())
            d.EnabledCheck.Checked <- true
            Assert.True(d.TryApply ())
            Assert.Equal(APPLY_TEXT, d.StatusText ())
            Assert.Contains("x1=NoChange", storedRemap ())))

[<Fact>]
let ``what could not be saved is told, and stays changed`` () =
    let shown = Collections.Generic.List<string * string>()
    let show = DeviceForm.showErrorPage
    DeviceForm.showErrorPage <- (fun _ page -> shown.Add((page.Heading, page.Text)))
    try
        withFiles DataID.LR [ "enabled=true" ] ballOwn (fun () ->
            withDialog (fun d ->
                d.SelectTarget x1 (Remap.Target.Button right)
                select d 1
                choose d NONE
                setSettingsReadOnly true
                Assert.False(d.TryApply ())
                Assert.Equal(NOT_SAVED, fst shown.[0])
                Assert.EndsWith("Nothing was applied.", snd shown.[0])
                Assert.Equal(NOT_SAVED, d.StatusText ())
                Assert.Equal(NONE, d.MappingCombo.Text)
                Assert.Equal(Remap.Choice.Own, (Remap.getDevices ()).[0].choice)
                Assert.Equal(Remap.Target.NoChange, (Remap.getConfig ()).targets.[x1])
                Assert.True(d.ApplyEnabled ())
                setSettingsReadOnly false
                Assert.True(d.TryApply ())
                Assert.Equal(APPLY_TEXT, d.StatusText ())
                Assert.Equal(Remap.Choice.Off, (Remap.getDevices ()).[0].choice)
                Assert.Equal(1, shown.Count)))
    finally
        DeviceForm.showErrorPage <- show

[<Fact>]
let ``a device turned off is told at once, its mapping only looked at`` () =
    withFiles DataID.Middle [ "enabled=true" ]
        [ section BALL_ID; "remap=own"; "left=Middle"; "middle=Left" ] (fun () ->
        withDialog (fun d ->
            select d 1
            Assert.StartsWith("Remapping is paused", d.StatusText ())
            Assert.True(areRowsEnabled d)
            Ctx.ForTests.setDeviceScroll BALL_ID false
            pump ()
            let assertOff () =
                Assert.Equal(TURNED_OFF, d.StatusText ())
                Assert.False(d.MappingCombo.Enabled || d.ClearButton.Enabled)
                Assert.All(d.Combos, fun cb -> Assert.False(cb.Enabled))
            assertOff ()
            // Its mapping is kept
            Assert.Equal(OWN, d.MappingCombo.Text)
            Assert.Equal<string list>([ "Middle"; ""; "Left"; ""; "" ], rows d)
            // The others are changed
            select d 2
            Assert.Equal(APPLY_TEXT, d.StatusText ())
            Assert.True(d.MappingCombo.Enabled)
            select d 1
            assertOff ()
            Ctx.ForTests.setDeviceScroll BALL_ID true
            pump ()
            Assert.StartsWith("Remapping is paused", d.StatusText ())
            Assert.True(d.MappingCombo.Enabled && areRowsEnabled d)
            Ctx.ForTests.setDeviceScroll BALL_ID false
            Assert.Equal<string list>([ section BALL_ID; "remap=own"; "left=Middle"; "middle=Left"; "scroll=false" ],
                                      (Settings.store (); storedDevices ()))))

[<Fact>]
let ``an error of a device turned off does not hold back the changes of the others`` () =
    withFiles DataID.LR [ "enabled=true" ] [] (fun () ->
        withDialog (fun d ->
            select d 1
            choose d OWN
            d.SelectTarget left (Remap.Target.Button right)
            pump ()
            Assert.Equal("No Left button", d.StatusText ())
            Assert.False(d.ApplyEnabled ())
            Ctx.ForTests.setDeviceScroll BALL_ID false
            pump ()
            Assert.Equal(TURNED_OFF, d.StatusText ())
            Assert.True(d.ApplyEnabled ())
            Ctx.ForTests.setDeviceScroll BALL_ID true
            pump ()
            Assert.Equal("No Left button", d.StatusText ())
            Assert.False(d.ApplyEnabled ())))

[<Fact>]
let ``why the mapping of a device turned on does not work is told on both tabs`` () =
    let HINT = "Changes are applied and saved at once"
    let check (common: string list) (lines: string list) (apply: DeviceForm.DeviceDialog -> unit) (inList: string) (inRemap: string) =
        withFiles DataID.LR common (section BALL_ID :: lines) (fun () ->
            withDialog (fun d ->
                select d 1
                let turn (isOn: bool) =
                    Ctx.ForTests.setDeviceScroll BALL_ID isOn
                    pump ()
                turn false
                apply d
                Assert.Equal(TURNED_OFF, d.StatusText ())
                Assert.Equal(HINT, d.ListStatusText ())
                turn true
                for text in [ inList; inRemap ] do Assert.NotEqual<string>(text, Locale.convLang DataID.Japanese text)
                Assert.Equal(inRemap, d.StatusText ())
                Assert.Equal(inList, d.ListStatusText ())
                turn false
                Assert.Equal(HINT, d.ListStatusText ())))
    // Applied while it is off
    withFiles DataID.LR [ "enabled=true" ] [] (fun () ->
        withDialog (fun d ->
            select d 1
            choose d OWN
            d.SelectTarget left (Remap.Target.Button right)
            Ctx.ForTests.setDeviceScroll BALL_ID false
            pump ()
            Assert.True(d.TryApply ())
            Ctx.ForTests.setDeviceScroll BALL_ID true
            pump ()
            Assert.Equal("The mapping of a device is paused: No Left button", d.ListStatusText ())
            Assert.Equal("Remapping is paused: No Left button", d.StatusText ())))
    let enable (d: DeviceForm.DeviceDialog) =
        d.EnabledCheck.Checked <- true
        Assert.True(d.TryApply ())
        pump ()
    for target, missing in [ "left=Right", "No Left button"; "right=Left", "No Right button" ] do
        check [ "enabled=false" ] [ "remap=own"; target ] enable
              (sprintf "The mapping of a device is paused: %s" missing) (sprintf "Remapping is paused: %s" missing)
    check [ "enabled=true" ] [ "remap=own"; "left=Disabled"; "right=Disabled" ] ignore
          "The mapping of a device is paused: No Left or Right button" "Remapping is paused: No Left or Right button"
    check [ "enabled=true" ] [ "remap=own"; "right=Midle" ] ignore
          "The mapping of a device is paused: The settings file contains invalid settings"
          "The settings file contains invalid settings: this device is not remapped"
    // Nothing is remapped
    check [ "enabled=false" ] [ "remap=own"; "left=Right" ] ignore HINT APPLY_TEXT

[<Fact>]
let ``the texts are changed with the language, the dialog as wide whatever is shown`` () =
    withFiles DataID.LR [ "enabled=true" ] ballOwn (fun () ->
        withDialogIn DataID.Japanese (fun d ->
            let width = d.DialogWidth ()
            Assert.Equal("共通のリマップ", (devices d).[0])
            Assert.Equal<string list>([ "共通のリマップ"; "専用のリマップ"; "リマップしない" ], texts d.MappingCombo)
            select d 1
            d.RetextLater ()
            pump ()
            Assert.Equal("専用のリマップ", d.MappingCombo.Text)
            Assert.Equal<string list>([ ""; "中"; "右"; ""; "" ], rows d)
            Assert.Equal(width, d.DialogWidth ())
            match Environment.GetEnvironmentVariable "W10_RENDER" with
            | null -> ()
            | dir ->
                let render (name: string) =
                    pump ()
                    use bmp = new Drawing.Bitmap(d.Form.Width, d.Form.Height)
                    d.Form.DrawToBitmap(bmp, Drawing.Rectangle(0, 0, bmp.Width, bmp.Height))
                    bmp.Save(Path.Combine(dir, name + ".png"))
                moveBy BALL (10, 10) (1, 0) 1000 |> ignore
                render "own"
                Ctx.ForTests.setDeviceScroll BALL_ID false
                render "off"
                Ctx.ForTests.setDeviceScroll BALL_ID true
                d.SelectTarget left (Remap.Target.Button middle)
                select d 0
                render "common"
                select d 2
                render "mouse"
                d.SelectTab DeviceForm.Tab.Devices
                render "list"))

[<Fact>]
let ``the last device used while the other tab was shown is told in the width there is`` () =
    withFiles DataID.LR [ "enabled=true" ] [] (fun () ->
        connectNamed MOUSE (Some MOUSE_ID) ("Wireless" + String('-', 100) + "Receiver")
        for lang in [ DataID.English; DataID.Japanese ] do
            let toldOn tab =
                let mutable told = "", ""
                withDialogOn tab lang (Locale.convLang lang) (fun d ->
                    let use' device =
                        d.SelectTab tab
                        moveBy device (10, 10) (1, 0) 1000 |> ignore
                        pump ()
                        d.SelectTab DeviceForm.Tab.Remapping
                        pump ()
                        d.LastUsedText ()
                    let short = use' BALL
                    told <- short, use' MOUSE)
                told
            let short, long = toldOn DeviceForm.Tab.Devices
            Assert.EndsWith(": Track & Ball", short)
            Assert.Contains("…", long)
            Assert.True(long.Length > 40, long)
            Assert.Equal((short, long), toldOn DeviceForm.Tab.Remapping))

[<Fact>]
let ``the dialog is as wide in a language chosen later as opened in it`` () =
    withFiles DataID.LR [ "enabled=true" ] [] (fun () ->
        let long (msg: string) = if msg.StartsWith "Invalid remapping" then msg + String('x', 60) else msg
        let mutable width = 0
        withDialogOn DeviceForm.Tab.Remapping DataID.English long (fun d -> width <- d.DialogWidth ())
        let mutable conv: string -> string = id
        withDialogOn DeviceForm.Tab.Remapping DataID.English (fun msg -> conv msg) (fun d ->
            Assert.True(d.DialogWidth () < width)
            conv <- long
            d.RetextLater()
            pump ()
            Assert.Equal(width, d.DialogWidth ())))

[<Fact>]
let ``an error is told no more once nothing is left to be saved, or the file was written`` () =
    let show = DeviceForm.showErrorPage
    DeviceForm.showErrorPage <- (fun _ _ -> ())
    try
        withFiles DataID.LR [] [] (fun () ->
            withDialog (fun d ->
                setSettingsReadOnly true
                // Changed back
                d.SelectTarget x1 (Remap.Target.Button right)
                d.EnabledCheck.Checked <- true
                Assert.False(d.TryApply ())
                Assert.Equal(NOT_SAVED, d.StatusText ())
                d.EnabledCheck.Checked <- false
                Assert.Equal(NOT_SAVED, d.StatusText ())
                d.SelectTarget x1 Remap.Target.NoChange
                pump ()
                Assert.False(d.IsDirty ())
                Assert.Equal(APPLY_TEXT, d.StatusText ())
                select d 1
                d.EnabledCheck.Checked <- true
                choose d NONE
                Assert.False(d.TryApply ())
                let rec all (c: Control): Control seq = seq { yield c; for x in c.Controls do yield! all x }
                let switch = all d.ListPanel |> Seq.pick (function :? CheckBox as c -> Some c | _ -> None)
                // Switched off and on again by the other tab: as stored, but nothing was written
                d.SelectTab DeviceForm.Tab.Devices
                for isOn in [ false; true ] do
                    switch.Checked <- isOn
                    pump ()
                    Assert.Equal(NOT_SAVED, d.StatusText ())
                // Not applied yet, but the file can be written: by the other tab
                setSettingsReadOnly false
                switch.Checked <- false
                pump ()
                Assert.Equal<string list>([ section BALL_ID; "scroll=false" ], storedDevices ())
                Assert.True(d.IsDirty ())
                Assert.Equal(TURNED_OFF, d.StatusText ())))
    finally
        DeviceForm.showErrorPage <- show

[<Fact>]
let ``the device selected and its card are kept while the dialog is closed`` () =
    withFiles DataID.LR [ "enabled=true" ] [] (fun () ->
        withDialog (fun d ->
            let cards () = d.ListPanel.Controls |> Seq.cast<Control> |> List.ofSeq
            // Nothing set for any device: RawInput is not received while the dialog is closed
            for isRetexted in [ false; true ] do
                select d 2
                let name, before = d.DeviceCombo.Text, cards ()
                Assert.Equal(2, before.Length)
                Assert.True(Devices.ForTests.isChangeTold ())
                d.Form.Hide()
                Assert.False(Devices.ForTests.isChangeTold ())
                if isRetexted then
                    d.RetextLater ()
                    pump ()
                d.Show()
                pump ()
                Assert.Equal(name, d.DeviceCombo.Text)
                Assert.True(d.MappingCombo.Visible || d.SelectedTab = DeviceForm.Tab.Devices)
                Assert.Equal<Control list>(before, cards ()))
        // Disposed while it was shown
        Assert.False(Devices.ForTests.isChangeTold ()))

[<Fact>]
let ``an error of a device not shown is told with its name, whole in the tooltip if it is shortened`` () =
    withFiles DataID.LR [ "enabled=true" ] [] (fun () ->
        let longName = "Wireless" + String('-', 100) + "Receiver"
        connectNamed MOUSE (Some MOUSE_ID) longName
        withDialog (fun d ->
            let error (index: int) =
                select d index
                choose d OWN
                d.SelectTarget left (Remap.Target.Button right)
                pump ()
                Assert.Equal("No Left button", d.StatusText ())
                Assert.Equal("", d.StatusTip ())
                select d 0
                let told = d.StatusText (), d.StatusTip ()
                select d index
                choose d COMMON
                Assert.Equal(APPLY_TEXT, d.StatusText ())
                Assert.Equal("", d.StatusTip ())
                told
            Assert.Equal(("Track & Ball: No Left button", ""), error 1)
            let shown, whole = error 2
            Assert.Contains("…", shown)
            Assert.EndsWith(": No Left button", shown)
            Assert.Equal(longName + ": No Left button", whole)))

[<Fact>]
let ``a mapping of the mouse of Remote Desktop in conflict with the trigger can be changed`` () =
    let RDP = @"ROOT\RDP_MOU"
    withFiles DataID.Middle [ "enabled=false"; "x1=Right" ] [ section RDP; "remap=own"; "left=Middle"; "middle=Left" ] (fun () ->
        for isConnected in [ false; true ] do
            if isConnected then connect (nativeint 303) RDP
            withDialog (fun d ->
                d.EnabledCheck.Checked <- true
                Assert.False(d.ApplyEnabled ())
                Assert.EndsWith(": Middle Button conflicts with the trigger", d.StatusText ())
                let shown = if isConnected then RDP else RDP + " (Not connected)"
                Assert.Contains(shown, devices d)
                if isConnected then
                    select d (List.findIndex ((=) shown) (devices d))
                    choose d COMMON
                    Assert.True(d.TryApply ())
                    pump ()
                    Assert.True(Remap.isActive ())
                    // Nothing is set for it any more
                    Assert.DoesNotContain(shown, devices d)))
