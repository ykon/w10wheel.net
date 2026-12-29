module SettingsDialogTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The cards of the settings dialog (SettingsForm.SettingsDialog), shown hidden and never activated
// (SettingsForm.showHiddenForTests): the explanations wrapped in them at the width of the dialog, the
// area of the pages scrolled, the search of the settings

open System
open System.Drawing
open System.Runtime.ExceptionServices
open System.Threading
open System.Windows.Forms
open Xunit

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

let private LONG =
    "A long explanation of the setting, longer than the width of the page, so that it has to be wrapped "
    + "into several lines in its card, with its switch kept on the right of the card"

// The text of a label wrapped (its lines broken between words: by a space)
let private textOf (l: Label) = l.Text.Replace("\n", " ")

// A dialog with the pages made by addPages, shown hidden; closed after test
let private withDialog (addPages: SettingsForm.SettingsDialog -> unit) (test: Form -> unit) =
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = SettingsForm.SettingsDialog(id)
        addPages d
        d.Show()
        let form = d.Form
        try
            pump ()
            test form
        finally
            form.Dispose())

[<Fact>]
let ``a long explanation is wrapped in its card, the switch on its right`` () =
    withDialog (fun d ->
        let page = d.AddPage "Page"
        page.AddCheck("Name", (fun () -> true), ignore, tip = LONG, key = "name")
        page.AddCheck("Option", (fun () -> false), ignore, indent = true, tip = LONG, key = "option")) (fun form ->
        let cards = all form |> Seq.filter (fun c -> c :? SettingsForm.Card) |> Array.ofSeq
        Assert.Equal(2, cards.Length)
        for card in cards do
            let check = all card |> Seq.pick (function :? CheckBox as c -> Some c | _ -> None)
            let explanation = all card |> Seq.pick (function :? Label as l when textOf l = LONG -> Some l | _ -> None)
            let inCard (c: Control) = card.RectangleToClient(c.RectangleToScreen(c.ClientRectangle))
            // Wrapped: more than a line, left of the switch, in the card
            Assert.True(explanation.Height >= 2 * explanation.Font.Height, sprintf "Height %d" explanation.Height)
            Assert.True((inCard explanation).Right <= (inCard check).Left)
            Assert.True((inCard check).Right <= card.ClientSize.Width)
            // The name shown by the card, not by the switch
            Assert.Equal("", check.Text))

// As in the settings of Windows: 14 and 12 pixels at 96 DPI (10.5 and 9 points)
[<Fact>]
let ``the names and the controls are larger than the font of Windows, the explanations are not`` () =
    withDialog (fun d ->
        let page = d.AddPage "Page"
        page.AddHeading("Heading", tip = "Heading tip")
        page.AddCheck("Name", (fun () -> true), ignore, tip = "Explanation")
        page.AddNumber("Number", 0, 500, (fun () -> 3), ignore)
        page.AddButton("Button", ignore)
        page.AddNote "Note") (fun form ->
        let normal = Control.DefaultFont.Size
        let sizeOf (text: string) = (all form |> Seq.find (fun c -> c.Text = text)).Font.Size
        for text in [ "Name"; "Number"; "3"; "Button"; "Page"; "Close" ] do
            Assert.Equal(normal * 10.5f / 9.0f, sizeOf text, 3)
        for text in [ "Heading tip"; "Explanation"; "0 - 500"; "Note"; "Changes are applied and saved at once" ] do
            Assert.Equal(normal, sizeOf text, 3)
        Assert.True(sizeOf "Heading" > sizeOf "Name"))

[<Fact>]
let ``another page is shown from its top`` () =
    withDialog (fun d ->
        // Higher than any working area: the area of the pages scrolls
        let high = d.AddPage "High"
        for i in 1 .. 60 do
            high.AddCheck(sprintf "Setting %d" i, (fun () -> false), ignore, tip = "Explanation", key = "k")
        let other = d.AddPage "Other"
        other.AddCheck("Setting", (fun () -> false), ignore)) (fun form ->
        let content = all form |> Seq.pick (function :? Panel as p when p.AutoScroll -> Some p | _ -> None)
        Assert.True(content.VerticalScroll.Visible)
        Assert.True(form.Height <= Screen.FromControl(form).WorkingArea.Height)
        content.AutoScrollPosition <- Point(0, 200)
        Assert.NotEqual(0, content.AutoScrollPosition.Y)
        let nav = all form |> Seq.choose (function :? RadioButton as r when r.Appearance = Appearance.Button -> Some r | _ -> None)
                  |> Array.ofSeq
        nav.[1].Checked <- true
        pump ()
        Assert.Equal(0, content.AutoScrollPosition.Y))

[<Fact>]
let ``a wider dialog wraps the explanations at its width`` () =
    withDialog (fun d ->
        let page = d.AddPage "Page"
        page.AddCheck("Name", (fun () -> true), ignore, tip = LONG, key = "name")) (fun form ->
        let explanation = all form |> Seq.pick (function :? Label as l when textOf l = LONG -> Some l | _ -> None)
        // From its least width, not the first one: Windows lets a window be about as wide as the
        // screen only, not much wider than the first width on a small one (1024 on the CI)
        let narrowest () =
            form.Width <- 100
            pump ()
            Assert.Equal(form.MinimumSize.Width, form.Width)
        narrowest ()
        let before = explanation.Height
        Assert.True(before >= 3 * explanation.Font.Height, sprintf "Height %d" before)
        form.Width <- form.Width + 1000
        pump ()
        Assert.True(explanation.Height < before, sprintf "Height %d, before %d" explanation.Height before)
        // Not narrower than its least size (the explanation wrapped again)
        narrowest ()
        Assert.Equal(before, explanation.Height))

// Closed and opened again: the texts are set again while the dialog is hidden (maybe in another
// language), the page chosen (not the first) wrapped as it was, by W10Wheel (its lines in its text),
// not by the label
[<Fact>]
let ``the page shown is wrapped again when the dialog is opened again`` () =
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let mutable suffix = ""
        let d = SettingsForm.SettingsDialog(fun s -> if s = LONG then s + suffix else s)
        d.AddPage("First").AddCheck("One", (fun () -> true), ignore, tip = LONG, key = "one")
        let page = d.AddPage "Second"
        page.AddCheck("Two", (fun () -> true), ignore, tip = LONG, key = "two")
        page.AddCheck("Three", (fun () -> true), ignore, indent = true, tip = LONG, key = "three")
        d.Show()
        let form = d.Form
        try
            pump ()
            form.Width <- 0
            d.SelectPage "Second"
            pump ()
            let explanations () =
                all form |> Seq.choose (function :? Label as l when l.Visible && (textOf l).StartsWith LONG -> Some l | _ -> None)
                |> Array.ofSeq
            let state () = explanations () |> Array.map (fun l -> l.Text, l.Bounds, l.Parent.Parent.Bounds)
            let before = state ()
            Assert.Equal(2, before.Length)
            for text, _, _ in before do Assert.Contains("\n", text)
            let reopen () =
                form.Close()
                Assert.False(form.Visible)
                d.Show()
                pump ()
            reopen ()
            Assert.Equal<(string * Rectangle * Rectangle)[]>(before, state ())
            // Other texts (as another language)
            suffix <- " and more words"
            reopen ()
            let after = explanations ()
            Assert.Equal(2, after.Length)
            for l in after do
                Assert.Equal(LONG + suffix, textOf l)
                Assert.Contains("\n", l.Text)
        finally
            form.Dispose())

// About from the tray menu: the last page chosen before the dialog is shown, its card and the focus
// on its item of the list of the pages
[<Fact>]
let ``a page chosen before the dialog is shown is the one shown`` () =
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = SettingsForm.SettingsDialog(id)
        let general = d.AddPage "General"
        general.AddCheck("Setting", (fun () -> false), ignore)
        let about = d.AddPage "About"
        about.AddInfo("W10Wheel.NET", [ "Version", (fun () -> "1.2.3") ])
        d.SelectPage "About"
        d.Show()
        let form = d.Form
        try
            pump ()
            let version = all form |> Seq.pick (function :? Label as l when l.Text = "1.2.3" -> Some l | _ -> None)
            Assert.True(version.Visible)
            let setting = all form |> Seq.pick (function :? CheckBox as c when c.AccessibleName = "Setting" -> Some c | _ -> None)
            Assert.False(setting.Visible)
            let nav = all form |> Seq.choose (function :? RadioButton as r when r.Appearance = Appearance.Button -> Some r | _ -> None)
                      |> Array.ofSeq
            Assert.True(nav.[1].Checked)
            Assert.Same(nav.[1], form.ActiveControl)
        finally
            form.Dispose())

// A setting that cannot be changed (e.g. the accel table with Real Wheel Mode): its switch disabled,
// its texts not (a disabled label is drawn darker than its background: unreadable in the dark mode)
// but grayed
[<Fact>]
let ``a card not active has its switch disabled, its texts readable`` () =
    withDialog (fun d ->
        let page = d.AddPage "Page"
        page.AddCheck("Name", (fun () -> false), ignore, enabled = (fun () -> false), tip = "Explanation")) (fun form ->
        let switch = all form |> Seq.pick (function :? CheckBox as c when c.AccessibleName = "Name" -> Some c | _ -> None)
        Assert.False(switch.Enabled)
        let label (text: string) = all form |> Seq.pick (function :? Label as l when l.Text = text -> Some l | _ -> None)
        Assert.True((label "Name").Enabled)
        Assert.Equal(SystemColors.GrayText, (label "Name").ForeColor)
        Assert.True((label "Explanation").Enabled)
        Assert.Equal(SettingsForm.Card.DimColor, (label "Explanation").ForeColor))

// The mouse events of a control raised, not made by the mouse (it is the user's)
let private raiseMouse (name: string) (c: Control) (e: EventArgs) =
    typeof<Control>.GetMethod(name, Reflection.BindingFlags.Instance ||| Reflection.BindingFlags.NonPublic)
        .Invoke(c, [| box e |]) |> ignore

// The mouse on the middle of target (disabled), as its container source is told of it
let private moveOn (source: Control) (target: Control) =
    let pt = source.PointToClient(target.PointToScreen(Point(target.Width / 2, target.Height / 2)))
    raiseMouse "OnMouseMove" source (MouseEventArgs(MouseButtons.None, 0, pt.X, pt.Y, 0))

let private leave (source: Control) = raiseMouse "OnMouseLeave" source EventArgs.Empty

// The mouse over a disabled control: its container, which gets the mouse messages, has no tooltip of
// its own meanwhile (else it was shown and hidden again and again after a click: the ToolTip finds the
// disabled control under the mouse, not the container). The tip of the control is shown by the page.
[<Fact>]
let ``a container has no tooltip while the mouse is on a disabled control in it`` () =
    let mutable usable = false
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = SettingsForm.SettingsDialog(id)
        let page = d.AddPage "Page"
        page.AddCheck("Name", (fun () -> false), ignore, enabled = (fun () -> false), key = "name")
        page.AddRadioButtons([ "a", "Table A"; "c", "Custom Table" ], (fun id -> id = "a"), ignore, key = "table",
                             itemEnabled = (fun id -> id = "a" || usable),
                             itemTip = (fun id -> if id = "c" then Some("Made with Edit", "custom") else None))
        d.Show()
        let form = d.Form
        try
            pump ()
            let switch = all form |> Seq.pick (function :? CheckBox as c when c.AccessibleName = "Name" -> Some(c :> Control) | _ -> None)
            let card = switch.Parent
            Assert.Equal("name", d.TipOf card)
            moveOn card switch
            Assert.Equal("", d.TipOf card)
            Assert.Equal("name", d.TipOf switch)
            // Refreshed, the switch as it was (e.g. after a number has been stored): not ended
            d.RefreshValues()
            Assert.Equal("", d.TipOf card)
            // The texts set again meanwhile (e.g. another language): ended until the mouse moves
            d.RetextLater()
            pump ()
            Assert.Equal("name", d.TipOf card)
            moveOn card switch
            Assert.Equal("", d.TipOf card)
            leave card
            Assert.Equal("name", d.TipOf card)
            let radio (text: string) = all form |> Seq.pick (function :? RadioButton as r when r.Text = text -> Some(r :> Control) | _ -> None)
            let custom = radio "Custom Table"
            let panel = custom.Parent
            Assert.Equal("table", d.TipOf panel)
            moveOn panel custom
            Assert.Equal("", d.TipOf panel)
            // From one container to another: the leave of the first one, coming after, is not that of
            // the second one
            moveOn card switch
            Assert.Equal("table", d.TipOf panel)
            Assert.Equal("", d.TipOf card)
            leave panel
            Assert.Equal("", d.TipOf card)
            leave card
            Assert.Equal("name", d.TipOf card)
            // The choice enabled meanwhile, without a move of the mouse
            moveOn panel custom
            usable <- true
            d.RefreshValues()
            Assert.Equal("table", d.TipOf panel)
            moveOn panel custom
            Assert.Equal("table", d.TipOf panel)
        finally
            form.Dispose())

// A card not shown stays where it was, under the one that took its place: not found under the mouse,
// the search having hidden it or the settings (shownIf)
[<Fact>]
let ``a card not shown is not taken for the one under the mouse`` () =
    let mutable shown = true
    let mutable used = true
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = SettingsForm.SettingsDialog(id)
        let page = d.AddPage "Page"
        // Without a tooltip: taken for the one under the mouse, none would be found
        page.AddNumber("First", 10, 500, (fun () -> 120), ignore, shownIf = (fun () -> shown))
        page.AddNumber("Second", 10, 500, (fun () -> 120), ignore, enabled = (fun () -> false),
                       shownIf = (fun () -> used), key = "second")
        d.Show()
        let form = d.Form
        try
            pump ()
            let second = all form |> Seq.pick (function :? NumericUpDown as n when not n.Enabled -> Some(n :> Control) | _ -> None)
            let source = second.Parent
            let card = source.Parent
            let top = card.Top
            let check () =
                pump ()
                Assert.True(card.Top < top, sprintf "Top %d, before %d" card.Top top)
                Assert.Equal("second", d.TipOf source)
                moveOn source second
                Assert.Equal("", d.TipOf source)
                leave source
                Assert.Equal("second", d.TipOf source)
            let box = all form |> Seq.pick (function :? SearchBox.SearchBox as t -> Some t | _ -> None)
            box.Text <- "second"
            check ()
            box.Text <- ""
            shown <- false
            d.RefreshValues()
            check ()
            // Not shown any more while the mouse is on it: its tooltip ended, without a move of the mouse
            moveOn source second
            Assert.Equal("", d.TipOf source)
            used <- false
            d.RefreshValues()
            Assert.False(second.Visible)
            Assert.Equal("second", d.TipOf source)
        finally
            form.Dispose())

// A text of two lines or more wrapped in as many lines as at the width it has, but with lines about
// as long: as narrow as it can be without one more line
[<Fact>]
let ``an explanation is wrapped with its lines about as long`` () =
    runOnSta (fun () ->
        use l = new Label(AutoSize = true, Text = LONG)
        // Wrapped by Windows at 500
        l.MaximumSize <- Size(500, 0)
        let h = l.GetPreferredSize(Size(500, Int32.MaxValue)).Height
        Assert.True(h > 2 * l.Font.Height)
        SettingsForm.wrapBalanced l 500
        Assert.Equal(LONG, textOf l)
        Assert.Equal(h, l.GetPreferredSize(Size.Empty).Height)
        let widths = l.Text.Split('\n') |> Array.map (fun line -> TextRenderer.MeasureText(line, l.Font).Width)
        Assert.True(Array.max widths < 500)
        Assert.True(Array.min widths * 4 >= Array.max widths * 3, sprintf "Lines %A" widths))

// The page shown is wrapped again at each change of a setting: a text wrapped so already is left as
// it is, one set since or at another width is wrapped again
[<Fact>]
let ``a text is wrapped again only if something has changed`` () =
    runOnSta (fun () ->
        use l = new Label(AutoSize = true, Text = LONG)
        SettingsForm.wrapBalanced l 500
        let at500 = l.Text
        let mutable set = 0
        l.TextChanged.Add(fun _ -> set <- set + 1)
        SettingsForm.wrapBalanced l 500
        Assert.Equal(0, set)
        SettingsForm.wrapBalanced l 300
        Assert.NotEqual<string>(at500, l.Text)
        SettingsForm.wrapBalanced l 500
        Assert.Equal(at500, l.Text)
        // The same text set again (e.g. by a retext), then another
        l.Text <- LONG
        SettingsForm.wrapBalanced l 500
        Assert.Equal(at500, l.Text)
        l.Text <- "Other " + LONG
        SettingsForm.wrapBalanced l 500
        Assert.Equal("Other " + LONG, textOf l)
        Assert.Contains("\n", l.Text)
        // Another font
        let lines = l.Text
        use font = new Font(l.Font.FontFamily, l.Font.Size * 1.5f)
        l.Font <- font
        SettingsForm.wrapBalanced l 500
        Assert.True(l.Text.Split('\n').Length > lines.Split('\n').Length))

// The write of the file may take a while: a change is stored after the dialog shows it, and the dialog
// is refreshed again only if what it tells of the store has changed
[<Fact>]
let ``a change is stored once the dialog shows it`` () =
    let mutable on = false
    let mutable refreshed = 0
    let mutable failed = false
    let events = ResizeArray<string>()
    let mutable dialog: SettingsForm.SettingsDialog option = None
    withDialog (fun d ->
        dialog <- Some d
        let page = d.AddPage "Page"
        page.AddCheck("Switch", (fun () -> refreshed <- refreshed + 1; on), (fun b -> on <- b), key = "switch")
        page.AddCheck("Option", (fun () -> false), ignore, shownIf = (fun () -> on), key = "option")
        d.Status <- (fun () -> if failed then Some(DialogParts.NoteKind.Warning, "Not stored") else None)) (fun form ->
        let d = dialog.Value
        let cards () = all form |> Seq.filter (fun c -> c :? SettingsForm.Card && c.Visible) |> Seq.length
        let note () = all form |> Seq.exists (fun c -> c.Visible && c.Text = "Not stored")
        let mutable fails = false
        d.Changed <- (fun () ->
            events.Add(sprintf "stored, %d cards, %d refreshed" (cards ()) refreshed)
            failed <- fails)
        let switch = all form |> Seq.pick (function :? CheckBox as c when d.TipOf c = "switch" -> Some c | _ -> None)
        refreshed <- 0
        switch.Checked <- true
        Assert.Equal<string seq>([ "stored, 2 cards, 1 refreshed" ], events)
        Assert.Equal(1, refreshed)
        // The store fails: told at once
        fails <- true
        switch.Checked <- false
        Assert.Equal("stored, 1 cards, 2 refreshed", events.[1])
        Assert.Equal(3, refreshed)
        Assert.True(note ())
        // Stored again: the warning ends
        fails <- false
        switch.Checked <- true
        Assert.False(note ())
        Assert.Equal(3, events.Count))

// A change of the language: refreshed with its texts once (not in the language before first), then
// stored, also if the dialog is closed before
[<Fact>]
let ``a change of the language is shown once, then stored, also when closed before`` () =
    let mutable language = "en"
    let mutable refreshed = 0
    let stored = ResizeArray<string>()
    let mutable dialog: SettingsForm.SettingsDialog option = None
    withDialog (fun d ->
        dialog <- Some d
        let page = d.AddPage "Page"
        page.AddCheck("Japanese", (fun () -> refreshed <- refreshed + 1; language = "ja"),
                      (fun b ->
                        language <- (if b then "ja" else "en")
                        d.RetextLater()), key = "language")
        d.Changed <- (fun () -> stored.Add(sprintf "%s, %d refreshed" language refreshed))) (fun form ->
        let switch = all form |> Seq.pick (function :? CheckBox as c when dialog.Value.TipOf c = "language" -> Some c | _ -> None)
        refreshed <- 0
        switch.Checked <- true
        Assert.Empty(stored)
        pump ()
        Assert.Equal<string seq>([ "ja, 1 refreshed" ], stored)
        switch.Checked <- false
        form.Close()
        Assert.Equal(2, stored.Count)
        Assert.StartsWith("en", stored.[1])
        pump ()
        Assert.Equal(2, stored.Count))

// A Japanese text broken between its phrases, not at any character as Windows does ("キ" at the end of
// a line, "ー割り当て" at the start of the next, "(" at the end of one): after the particles, 、 and
// the spaces, before a parenthesis; a phrase longer than a line inside it, not before a long vowel
[<Fact>]
let ``a Japanese text is broken between its phrases`` () =
    // Each character 10 wide
    let measure (s: string) = s.Length * 10
    Assert.Equal<string list>([ "マクロ、キー割り当て"; "ツールなど" ], SettingsForm.breakLines measure 120 "マクロ、キー割り当てツールなど")
    Assert.Equal<string list>([ "オフにすると"; "(キーボード)" ], SettingsForm.breakLines measure 100 "オフにすると (キーボード)")
    Assert.Equal<string list>([ "トリガーにせず"; "ボタンを" ], SettingsForm.breakLines measure 80 "トリガーにせずボタンを")
    // Not before a particle after a space (the line full before it), but after a colon
    Assert.Equal<string list>([ "キー"; "(ツールなど) は"; "トリガーです" ], SettingsForm.breakLines measure 100 "キー (ツールなど) はトリガーです")
    Assert.Equal<string list>([ "管理者の"; "W10Wheel の"; "優先度です" ], SettingsForm.breakLines measure 120 "管理者の W10Wheel の優先度です")
    Assert.Equal<string list>([ "切り替え:"; "さらに移動で" ], SettingsForm.breakLines measure 80 "切り替え: さらに移動で")
    // Not inside a compound word (り between two kanji), but after a particle between them
    Assert.Equal<string list>([ "キー"; "割り当て" ], SettingsForm.breakLines measure 60 "キー 割り当て")
    Assert.Equal<string list>([ "移動で方向を"; "切り替えます" ], SettingsForm.breakLines measure 80 "移動で方向を切り替えます")
    Assert.Equal<string list>([ "初回に"; "移動した" ], SettingsForm.breakLines measure 50 "初回に移動した")
    // Longer than a line: inside it, not before ー
    Assert.Equal<string list>([ "スク"; "ロール"; "モード" ], SettingsForm.breakLines measure 30 "スクロールモード")
    let text = "他のソフトが送ったキー (自動入力、マクロ、キー割り当てツールなど) はトリガーになりません"
    for width in 60 .. 10 .. 400 do
        let lines = SettingsForm.breakLines measure width text
        Assert.Equal(text.Replace(" ", ""), String.Join("", lines).Replace(" ", ""))
        for line in lines.Tail do
            Assert.False("、。)ーっ".Contains line.[0], sprintf "%d: %A" width lines)
        for line in lines do
            Assert.False(line.EndsWith("("), sprintf "%d: %A" width lines)

// The least width of the dialog leaves the texts of each card a column of 160 (at 96 DPI) beside its
// switch, and its choice whole on its line under them: a long choice (e.g. VK_NONCONVERT
// (Muhenkan) of the keyboard trigger) beside the texts left them a column of 43, the explanation
// in 19 lines
[<Fact>]
let ``the least width leaves room for the explanation and for a wide choice under it`` () =
    withDialog (fun d ->
        let page = d.AddPage "Page"
        let items = [ "a", "A choice with a long name, longer than the others (1)"; "b", "B" ]
        page.AddCheckComboBox("Keyboard", (fun () -> true), ignore, "Trigger key", items, (fun id -> id = "a"), ignore,
                              tip = LONG)) (fun form ->
        form.Width <- 0
        pump ()
        Assert.Equal(form.MinimumSize.Width, form.Width)
        let explanation = all form |> Seq.pick (function :? Label as l when textOf l = LONG -> Some l | _ -> None)
        let switch = all form |> Seq.pick (function :? CheckBox as c when c.AccessibleName = "Keyboard" -> Some c | _ -> None)
        let texts = explanation.Parent
        Assert.True(switch.Left - texts.Left >= texts.LogicalToDeviceUnits(160),
                    sprintf "Texts from %d, switch from %d" texts.Left switch.Left)
        // The name of the choice, then its box, in the card
        let box = all form |> Seq.pick (function :? ComboBox as c -> Some c | _ -> None)
        let name = all form |> Seq.pick (function :? Label as l when l.Text = "Trigger key" -> Some l | _ -> None)
        let row = box.Parent
        let card = row.Parent
        Assert.True(name.Right <= box.Left, sprintf "Name to %d, box from %d" name.Right box.Left)
        Assert.True(row.Left + box.Right <= card.ClientSize.Width - card.Padding.Right,
                    sprintf "Box to %d, card %d" (row.Left + box.Right) card.ClientSize.Width))

// The search of the settings: its box above the list of the pages, the pages in the list (their
// items not hidden by it), and the labels shown
let private searchBoxOf (form: Form) =
    all form |> Seq.pick (function :? SearchBox.SearchBox as t -> Some t | _ -> None)

let private navOf (form: Form) =
    all form |> Seq.choose (function :? RadioButton as r when r.Appearance = Appearance.Button -> Some r | _ -> None)
    |> Array.ofSeq

let private navShown (form: Form) = navOf form |> Array.filter (fun r -> r.Visible) |> Array.map (fun r -> r.Text)
let private navChecked (form: Form) = navOf form |> Array.filter (fun r -> r.Checked) |> Array.map (fun r -> r.Text)

let private isShown (form: Form) (text: string) =
    all form |> Seq.exists (function :? Label as l -> l.Visible && textOf l = text | _ -> false)

let private searchPages (d: SettingsForm.SettingsDialog) =
    let general = d.AddPage "General"
    general.AddComboBox("Language", [ "en", "English"; "ja", "Japanese" ], (fun id -> id = "en"), ignore,
                        tip = "The language of the menu", key = "uiLanguage")
    general.AddSwitch("Auto start", (fun () -> false), ignore, tip = LONG)
    general.AddStatus(fun () -> Some(DialogParts.NoteKind.Plain, "Not registered"))
    let real = d.AddPage "Real Wheel Mode"
    real.AddCheck("Enabled", (fun () -> true), ignore, tip = "Scrolls a notch at a time", key = "realWheelMode")
    real.AddNumber("Wheel delta", 10, 500, (fun () -> 120), ignore, tip = "The value of a notch", key = "wheelDelta")
    real.AddNote "A note of the page"
    let table = d.AddPage "アクセルテーブル"
    table.AddRadioButtons([ "a", "Table A"; "c", "Custom Table" ], (fun id -> id = "a"), ignore, key = "accelMultiplier",
                          itemTip = (fun id -> if id = "c" then Some("Made with Edit", "customAccelTable") else None))
    let list = d.AddPage "Excluded Programs"
    list.AddHeading("Scrolling Disabled", tip = "The programs to exclude")
    list.AddList((fun () -> [||]), ignore, [ "Browse...", (fun () -> [||]) ], "Remove", (fun s -> s, true))

// Without a font of icons, the box has none (DialogParts.glyphFont)
[<Fact>]
let ``the text of the search box is on the right of its icon`` () =
    withDialog searchPages (fun form ->
        let box = searchBoxOf form
        box.Text <- "wheelDelta"
        let icon = box.Controls |> Seq.cast<Control> |> Seq.tryExactlyOne
        Assert.Equal(DialogParts.glyphFont.Value.IsSome, icon.IsSome)
        icon |> Option.iter (fun icon ->
            let check () =
                pump ()
                let x = box.GetPositionFromCharIndex(0).X
                Assert.True(icon.Left = 0 && icon.Width > box.Font.Height / 2 && icon.Width <= x && x <= icon.Width + 4,
                            sprintf "Icon %d to %d, text from %d" icon.Left icon.Right x)
                Assert.Equal(box.ClientSize.Height, icon.Height)
            check ()
            // The dialog scaled to the DPI of its display: not the icon too, as wide as the margin
            box.Scale(SizeF(2.0f, 2.0f))
            check ()
            let width = icon.Width
            // A larger font (another DPI)
            use larger = new Font(box.Font.FontFamily, box.Font.Size * 2.0f)
            box.Font <- larger
            check ()
            Assert.True(icon.Width > width, sprintf "%d, %d" width icon.Width)
            // The mouse goes to the box (WM_NCHITTEST: HTTRANSPARENT)
            Assert.Equal(-1n, WinAPI.SendMessage(icon.Handle, 0x0084u, 0n, 0n))
            box.ResetFont())
        // Tab goes from the box to the list of the pages, and back: not to the icon
        let page = navOf form |> Array.find (fun r -> r.Checked)
        form.ActiveControl <- box
        Assert.True(form.SelectNextControl(box, true, true, true, false))
        Assert.Same(page, form.ActiveControl)
        Assert.True(form.SelectNextControl(page, false, true, true, false))
        Assert.Same(box, form.ActiveControl))

[<Fact>]
let ``the search shows the settings found and their pages only`` () =
    withDialog searchPages (fun form ->
        let box = searchBoxOf form
        let pages = navShown form
        Assert.Equal(4, pages.Length)
        let search (text: string) =
            box.Text <- text
            pump ()
        // By a key, in any case: the page of the setting shown, the other settings of it not, the
        // note of the page with it
        search "WHEELdelta"
        Assert.Equal<string[]>([| "Real Wheel Mode" |], navShown form)
        Assert.Equal<string[]>([| "Real Wheel Mode" |], navChecked form)
        Assert.True(isShown form "Wheel delta")
        Assert.False(isShown form "Enabled")
        Assert.True(isShown form "A note of the page")
        // By the name of the page: all of it
        search " real wheel mode "
        Assert.True(isShown form "Wheel delta")
        Assert.True(isShown form "Enabled")
        // By the explanation, across the lines it is wrapped in; the state of the setting with it
        search LONG
        Assert.Equal<string[]>([| "General" |], navShown form)
        Assert.True(isShown form "Auto start")
        Assert.True(isShown form "Not registered")
        Assert.False(isShown form "Language")
        // By a choice of a list, without the state of another setting
        search "japanese"
        Assert.True(isShown form "Language")
        Assert.False(isShown form "Not registered")
        // By the key of a choice, and a Japanese name in hiragana or half width katakana
        for text in [ "customAccelTable"; "あくせる"; "ｱｸｾﾙ" ] do
            search text
            Assert.Equal<string[]>([| "アクセルテーブル" |], navShown form)
        // A list with its heading
        search "browse"
        Assert.Equal<string[]>([| "Excluded Programs" |], navShown form)
        Assert.True(isShown form "Scrolling Disabled")
        Assert.True(all form |> Seq.exists (fun c -> c :? ListView && c.Visible))
        // Nothing found, then all again: the first page, the one chosen before the search
        search "no such setting"
        Assert.Empty(navShown form)
        Assert.True(isShown form "No settings found")
        Assert.False(isShown form "Scrolling Disabled")
        search ""
        Assert.Equal<string[]>(pages, navShown form)
        Assert.Equal<string[]>([| "General" |], navChecked form)
        Assert.False(isShown form "No settings found")
        for text in [ "Language"; "Auto start"; "Not registered" ] do Assert.True(isShown form text, text)
        // Each setting of the other pages shown again with its page
        for i, texts in [ 1, [ "Enabled"; "Wheel delta"; "A note of the page" ]; 3, [ "Scrolling Disabled" ] ] do
            (navOf form).[i].Checked <- true
            for text in texts do Assert.True(isShown form text, text))

[<Fact>]
let ``the page chosen is shown again after the search`` () =
    withDialog searchPages (fun form ->
        let box = searchBoxOf form
        let nav = navOf form
        nav.[1].Checked <- true
        // Found on other pages only, then also on the page chosen
        box.Text <- "uiLanguage"
        Assert.Equal<string[]>([| "General" |], navChecked form)
        box.Text <- "e"
        Assert.Equal<string[]>([| "Real Wheel Mode" |], navChecked form)
        // Another page chosen among those found: kept
        nav.[3].Checked <- true
        box.Text <- ""
        Assert.Equal<string[]>([| "Excluded Programs" |], navChecked form)
        // Also the page shown by the search, clicked
        box.Text <- "table"
        Assert.Equal<string[]>([| "アクセルテーブル" |], navChecked form)
        nav.[2].PerformClick()
        box.Text <- ""
        Assert.Equal<string[]>([| "アクセルテーブル" |], navChecked form))

// One setting found, then another as high (the page keeps its size), each at the top of the page: also
// the first of a group of settings (AddGap)
[<Fact>]
let ``the setting found is at the top of its page`` () =
    withDialog (fun d ->
        let page = d.AddPage "Page"
        for name in [ "First"; "Second"; "Third" ] do
            page.AddGap ()
            page.AddCheck(name, (fun () -> true), ignore, tip = "Explanation", key = name)) (fun form ->
        let box = searchBoxOf form
        let cards = all form |> Seq.filter (fun c -> c :? SettingsForm.Card) |> Array.ofSeq
        let tops = cards |> Array.map (fun c -> c.Top)
        Assert.Equal(3, tops |> Array.distinct |> Array.length)
        for i, name in [ 1, "second"; 2, "third"; 0, "first"; 1, "second" ] do
            box.Text <- name
            pump ()
            Assert.Equal<bool[]>([| for j in 0 .. 2 -> i = j |], cards |> Array.map (fun c -> c.Visible))
            Assert.Equal(0, cards.[i].Top)
        box.Text <- ""
        Assert.Equal<int[]>(tops, cards |> Array.map (fun c -> c.Top)))

// The settings without a use (shownIf: e.g. Dragged Lock for a drag trigger only): a page with a mode
// (a setting turned on elsewhere in it), what depends on it between and after the settings always
// shown, each group apart (AddGap)
let private modePage (mode: unit -> bool) (sound: unit -> bool) (d: SettingsForm.SettingsDialog) =
    let page = d.AddPage "Page"
    page.AddCheck("Mode", mode, ignore, key = "mode")
    page.AddGap ()
    page.AddNumber("Move", 10, 500, (fun () -> 120), ignore, shownIf = mode, enabled = (fun () -> false), key = "move")
    page.AddStatus(fun () -> Some(DialogParts.NoteKind.Plain, "State of the move"))
    page.AddGap ()
    page.AddCheckComboBox("Sound", sound, ignore, "Kind", [ "a", "Ratchet"; "b", "Click" ], (fun id -> id = "a"), ignore,
                          shownIf = mode, key = "sound")
    page.AddGap ()
    page.AddCheck("Last", (fun () -> true), ignore, key = "last")

let private modeTexts = [ "Mode"; "Move"; "State of the move"; "Sound"; "Kind"; "Last" ]
let private shownOf (form: Form) = modeTexts |> List.filter (isShown form)

[<Fact>]
let ``a setting without a use is not shown until it has one`` () =
    let mutable mode = false
    let mutable sound = false
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = SettingsForm.SettingsDialog(id)
        modePage (fun () -> mode) (fun () -> sound) d
        d.Show()
        let form = d.Form
        try
            pump ()
            let cards = all form |> Seq.filter (fun c -> c :? SettingsForm.Card) |> Array.ofSeq
            let size = form.Size
            let refresh () =
                d.RefreshValues()
                pump ()
            let space (a: int) (b: int) = cards.[b].Top - cards.[a].Bottom
            Assert.Equal<string list>([ "Mode"; "Last" ], shownOf form)
            // The spaces of the groups not shown are not added up
            let apart = space 0 3
            mode <- true
            refresh ()
            // The choice of the sound only while its switch is on
            Assert.Equal<string list>([ "Mode"; "Move"; "State of the move"; "Sound"; "Last" ], shownOf form)
            Assert.Equal(apart, space 0 1)
            Assert.Equal(apart, space 2 3)
            let low = cards.[2].Height
            sound <- true
            refresh ()
            Assert.Equal<string list>(modeTexts, shownOf form)
            Assert.True(cards.[2].Height > low)
            // Shown, but disabled for another reason
            let number = all form |> Seq.pick (function :? NumericUpDown as n -> Some n | _ -> None)
            Assert.False(number.Enabled)
            let box = all form |> Seq.pick (function :? ComboBox as c when c.Items.Contains "Ratchet" -> Some c | _ -> None)
            Assert.True(box.Enabled)
            mode <- false
            refresh ()
            Assert.Equal<string list>([ "Mode"; "Last" ], shownOf form)
            Assert.Equal(apart, space 0 3)
            Assert.Equal(size, form.Size)
            form.Close()
            mode <- true
            d.Show()
            pump ()
            Assert.Equal<string list>(modeTexts, shownOf form)
            // As high from the first as a dialog first shown with all of them (its size is that of the
            // first time, whatever is shown after)
            let all = SettingsForm.SettingsDialog(id)
            modePage (fun () -> true) (fun () -> true) all
            all.Show()
            try
                pump ()
                Assert.Equal<string list>(modeTexts, shownOf all.Form)
                Assert.Equal(all.Form.Size, size)
            finally
                all.Form.Dispose()
        finally
            form.Dispose())

// Looked for, it is there: disabled, not missing. With the name of its page, as without a search.
[<Fact>]
let ``the search shows also a setting without a use, disabled`` () =
    withDialog (modePage (fun () -> false) (fun () -> false)) (fun form ->
        let box = searchBoxOf form
        let search (text: string) =
            box.Text <- text
            pump ()
        search "move"
        Assert.Equal<string list>([ "Move"; "State of the move" ], shownOf form)
        search "ratchet"
        Assert.Equal<string list>([ "Sound"; "Kind" ], shownOf form)
        for c in all form |> Seq.filter (fun c -> c.Visible && (c :? ComboBox || c :? CheckBox)) do Assert.False(c.Enabled)
        search "page"
        Assert.Equal<string list>([ "Mode"; "Last" ], shownOf form)
        search ""
        Assert.Equal<string list>([ "Mode"; "Last" ], shownOf form))

// A key given to c as the message loop does: to the dialog first (Esc: its Close button), then to c
// if it is not taken. Without its modifiers (the keyboard is the user's).
let private press (c: Control) (key: Keys) =
    let mutable m = Message.Create(c.Handle, 0x100, nativeint (int key), 0n)
    if c.PreProcessControlMessage(&m) <> PreProcessControlState.MessageProcessed then
        WinAPI.SendMessage(c.Handle, 0x100u, nativeint (int key), 0n) |> ignore
    pump ()

[<Fact>]
let ``Esc ends the search, then closes the dialog`` () =
    withDialog searchPages (fun form ->
        let box = searchBoxOf form
        form.ActiveControl <- box
        box.Text <- "uiLanguage"
        press box Keys.Enter
        Assert.Equal("uiLanguage", box.Text)
        press box Keys.Escape
        Assert.Equal("", box.Text)
        Assert.Equal(4, (navShown form).Length)
        Assert.True(form.Visible)
        press box Keys.Escape
        Assert.False(form.Visible))

// Esc on a setting found (its number clicked): the search ended as from its box, the number typed
// kept. The page shown again is another: the focus is not left on a control hidden.
[<Fact>]
let ``Esc on a setting found ends the search`` () =
    let mutable delta = 120
    withDialog (fun d ->
        d.AddPage("General").AddCheck("Setting", (fun () -> true), ignore)
        d.AddPage("Wheel").AddNumber("Wheel delta", 10, 500, (fun () -> delta), (fun n -> delta <- n), key = "wheelDelta"))
        (fun form ->
            let search = searchBoxOf form
            search.Text <- "wheelDelta"
            let number = all form |> Seq.pick (function :? NumericUpDown as n -> Some n | _ -> None)
            let edit = number.Controls |> Seq.cast<Control> |> Seq.pick (function :? TextBox as t -> Some t | _ -> None)
            form.ActiveControl <- number
            edit.Text <- "200"
            press edit Keys.Escape
            Assert.True(form.Visible)
            Assert.Equal("", search.Text)
            Assert.Equal(200, delta)
            Assert.Equal<string[]>([| "General" |], navChecked form)
            Assert.Same(search, form.ActiveControl)
            // No search: closed, as before
            press search Keys.Escape
            Assert.False(form.Visible))

[<Fact>]
let ``Ctrl+F goes to the search, its text selected`` () =
    withDialog searchPages (fun form ->
        let search = searchBoxOf form
        search.Text <- "wheel"
        Assert.NotSame(search, form.ActiveControl)
        Assert.True(form.KeyPreview)
        // Raised by the dialog, not typed: Ctrl is the user's
        let e = KeyEventArgs(Keys.Control ||| Keys.F)
        typeof<Form>.GetMethod("OnKeyDown", Reflection.BindingFlags.Instance ||| Reflection.BindingFlags.NonPublic)
            .Invoke(form, [| box e |]) |> ignore
        Assert.True(e.SuppressKeyPress)
        Assert.Same(search, form.ActiveControl)
        Assert.Equal("wheel", search.SelectedText))

// The size of the dialog does not follow the search, also refreshed during it (e.g. a setting found
// changed); closed or on another page (About from the tray menu), the search is ended
[<Fact>]
let ``the search keeps the size of the dialog and ends when it is closed`` () =
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = SettingsForm.SettingsDialog(id)
        searchPages d
        d.Show()
        let form = d.Form
        try
            pump ()
            let box = searchBoxOf form
            let sizes () = form.Size, form.MinimumSize, box.Bounds, (box.Parent.Controls |> Seq.cast<Control> |> Seq.last).Bounds
            let before = sizes ()
            // As wide as the list under it
            Assert.Equal((navOf form).[0].Width, box.Width)
            Assert.True(box.Bottom <= (navOf form).[0].Parent.Top)
            for text in [ "uiLanguage"; "no such setting" ] do
                box.Text <- text
                d.RefreshValues()
                pump ()
                Assert.Equal(before, sizes ())
            form.Close()
            Assert.Equal("", box.Text)
            d.Show()
            pump ()
            Assert.Equal(4, (navShown form).Length)
            Assert.True(isShown form "Auto start")
            box.Text <- "uiLanguage"
            d.SelectPage "Excluded Programs"
            Assert.Equal("", box.Text)
            Assert.Equal<string[]>([| "Excluded Programs" |], navChecked form)
            Assert.True(isShown form "Scrolling Disabled")
        finally
            form.Dispose())

// The switch drawn by W10Wheel (SwitchBox, until the runtime draws it as Windows 11): the thumb
// turned on white in the light mode and black in the dark one, the track turned on readable with it
// (a contrast of 3), the accent color kept when it is
[<Fact>]
let ``a switch turned on has the thumb of its mode on a track readable with it`` () =
    Assert.Equal(Color.White.ToArgb(), (SwitchBox.thumbColor false 1f 0f).ToArgb())
    Assert.Equal(Color.Black.ToArgb(), (SwitchBox.thumbColor true 1f 0f).ToArgb())
    let blue = Color.FromArgb(0, 0x78, 0xD4)
    Assert.Equal(blue, SwitchBox.onTrackColor blue false)
    for accent in [ blue; Color.Yellow; Color.Navy; Color.FromArgb(0x60, 0xCD, 0xFF) ] do
        for dark in [ false; true ] do
            let ratio = DialogParts.contrastRatio (SwitchBox.onThumbColor dark) (SwitchBox.onTrackColor accent dark)
            Assert.True(ratio >= 3f, sprintf "%A dark=%b: %f" accent dark ratio)

// The switch drawn in its size with room around: its border and antialiasing not cut at the edges
[<Fact>]
let ``a switch is drawn inside its size`` () =
    for on in [ false; true ] do
        use s = new SwitchBox.SwitchBox(AutoSize = true, BackColor = Color.White, Checked = on)
        s.Size <- s.GetPreferredSize(Size.Empty)
        use b = new Bitmap(s.Width, s.Height)
        s.DrawToBitmap(b, Rectangle(Point.Empty, s.Size))
        let edges =
            [ for x in 0 .. s.Width - 1 do yield b.GetPixel(x, 0); yield b.GetPixel(x, s.Height - 1)
              for y in 0 .. s.Height - 1 do yield b.GetPixel(0, y); yield b.GetPixel(s.Width - 1, y) ]
        Assert.All(edges, fun c -> Assert.Equal(Color.White.ToArgb(), c.ToArgb()))
        // The track drawn (not all of it in the margin)
        Assert.NotEqual(Color.White.ToArgb(), b.GetPixel(s.Width / 2, s.Height / 2).ToArgb())

// The slider (SliderBox): what the mouse, the wheel and the keys do, given to it as Windows does (the
// cursor and the keyboard are the user's)
let private WM_MOUSEMOVE = 0x0200u
let private WM_LBUTTONDOWN = 0x0201u
let private WM_LBUTTONUP = 0x0202u
let private WM_MOUSEWHEEL = 0x020Au

let private sendMouse (c: Control) (msg: uint32) (x: int) =
    let y = c.Height / 2
    WinAPI.SendMessage(c.Handle, msg, (if msg = WM_LBUTTONUP then 0n else 1n), nativeint ((y <<< 16) ||| (x &&& 0xFFFF))) |> ignore

let private sendWheel (c: Control) (delta: int) =
    let p = c.PointToScreen(Point(c.Width / 2, c.Height / 2))
    WinAPI.SendMessage(c.Handle, WM_MOUSEWHEEL, nativeint (delta <<< 16), nativeint ((p.Y <<< 16) ||| (p.X &&& 0xFFFF))) |> ignore

let private sliderOf (form: Form) = all form |> Seq.pick (function :? SliderBox.SliderBox as s -> Some s | _ -> None)

// A page with a switch and the slider of a number, from 1 to 10; the numbers set by the user
let private sliderPage (on: unit -> bool) (get: unit -> int) (set: int -> unit) (d: SettingsForm.SettingsDialog) =
    let page = d.AddPage "Page"
    page.AddCheckSlider("Inertia", on, ignore, "Strength", 1, 10, get, set, tip = LONG, key = "strength")
    page

let private withSlider (test: Form -> SliderBox.SliderBox -> ResizeArray<int> -> unit) =
    let numbers = ResizeArray<int>()
    let mutable number = 5
    withDialog (fun d ->
        sliderPage (fun () -> true) (fun () -> number) (fun n -> number <- n; numbers.Add n) d |> ignore)
        (fun form -> test form (sliderOf form) numbers)

[<Fact>]
let ``the thumb of a slider goes to the mouse`` () =
    withSlider (fun _ slider numbers ->
        Assert.Equal(5, slider.Value)
        let last = slider.ClientSize.Width - 1
        let at (n: int) = 11 + (last - 22) * (n - 1) / 9
        // Pressed: at once, not a page toward it
        sendMouse slider WM_LBUTTONDOWN (at 9)
        Assert.Equal(9, slider.Value)
        // Dragged, also out of the slider: to its ends
        sendMouse slider WM_MOUSEMOVE (at 3)
        Assert.Equal(3, slider.Value)
        sendMouse slider WM_MOUSEMOVE (at 3 + 1)
        sendMouse slider WM_MOUSEMOVE (last + 500)
        Assert.Equal(10, slider.Value)
        sendMouse slider WM_MOUSEMOVE -500
        Assert.Equal(1, slider.Value)
        sendMouse slider WM_LBUTTONUP -500
        // Released: the mouse over it moves nothing
        sendMouse slider WM_MOUSEMOVE (at 6)
        Assert.Equal(1, slider.Value)
        // Each number set once, at once
        Assert.Equal<int list>([ 9; 3; 10; 1 ], List.ofSeq numbers))

// Pressed on its thumb, it is held where it was pressed: a click to hear the volume does not change it
[<Fact>]
let ``a click on the thumb of a slider keeps its number`` () =
    let mutable volume = 50
    let mutable played = 0
    withDialog (fun d ->
        d.AddPage("Page").AddSlider("Volume", 1, 100, (fun () -> volume), (fun n -> volume <- n),
                                    chosen = (fun () -> played <- played + 1))) (fun form ->
        let slider = sliderOf form
        let last = slider.ClientSize.Width - 22
        // The middle of the thumb (to the nearest pixel), and a place on it from there
        let at (n: int) = 11 + int (Math.Round(float (last * (n - 1)) / 99.0))
        for n in 1 .. 100 do
            for on in [ -9; -5; 0; 5; 9 ] do
                slider.Value <- n
                played <- 0
                sendMouse slider WM_LBUTTONDOWN (at n + on)
                sendMouse slider WM_MOUSEMOVE (at n + on)
                sendMouse slider WM_LBUTTONUP (at n + on)
                Assert.True((volume = n), sprintf "%d clicked %d from its middle: %d" n on volume)
                Assert.Equal(1, played)
        // Dragged from there: as far as the mouse
        for on in [ -9; 9 ] do
            slider.Value <- 30
            sendMouse slider WM_LBUTTONDOWN (at 30 + on)
            for n in [ 31; 60; 30; 1; 100 ] do
                sendMouse slider WM_MOUSEMOVE (at n + on)
                Assert.Equal(n, volume)
            sendMouse slider WM_LBUTTONUP (at 100 + on)
        // Beside the thumb: to the mouse
        slider.Value <- 50
        sendMouse slider WM_LBUTTONDOWN (at 50 + 12)
        Assert.InRange(volume, 56, 57)
        sendMouse slider WM_MOUSEMOVE (at 80)
        Assert.Equal(80, volume)
        sendMouse slider WM_LBUTTONUP (at 80))

// Each key tells its number (drawing the slider must not read its value: SliderBox.shown)
[<Fact>]
let ``the keys of a slider set its number`` () =
    withSlider (fun form slider numbers ->
        form.ActiveControl <- slider
        for key in [ Keys.Right; Keys.Up; Keys.Left; Keys.Down; Keys.PageUp; Keys.PageDown; Keys.End; Keys.Right; Keys.Home ] do
            press slider key
        // Not further than the end
        Assert.Equal<int list>([ 6; 7; 6; 5; 7; 5; 10; 1 ], List.ofSeq numbers)
        Assert.Equal(1, slider.Value))

// The wheel turned over it without the focus is for the page: the setting is not changed in passing
[<Fact>]
let ``the wheel moves a slider with the focus only, else it scrolls the page`` () =
    let mutable number = 5
    withDialog (fun d ->
        let page = sliderPage (fun () -> true) (fun () -> number) (fun n -> number <- n) d
        // Higher than any working area: the area of the pages scrolls
        for i in 1 .. 60 do
            page.AddCheck(sprintf "Setting %d" i, (fun () -> false), ignore, tip = "Explanation")) (fun form ->
        let content = all form |> Seq.pick (function :? Panel as p when p.AutoScroll -> Some p | _ -> None)
        let slider = sliderOf form
        Assert.False(slider.Focused)
        sendWheel slider -120
        Assert.Equal(5, number)
        Assert.NotEqual(0, content.AutoScrollPosition.Y)
        slider.Focus() |> ignore
        Assert.True(slider.Focused)
        let y = content.AutoScrollPosition.Y
        // A step a notch, also a notch in parts
        for delta, expected in [ 120, 6; 240, 8; -120, 7; 40, 7; 40, 7; 40, 8; 1200, 10; 120, 10; -120, 9 ] do
            sendWheel slider delta
            Assert.Equal(expected, number)
        Assert.Equal(y, content.AutoScrollPosition.Y))

// Stored once, a little after the last change (a drag changes it many times)
[<Fact>]
let ``a number set with a slider is shown at once and stored a little later`` () =
    let mutable number = 5
    let mutable on = true
    let mutable stored = 0
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = SettingsForm.SettingsDialog(id)
        sliderPage (fun () -> on) (fun () -> number) (fun n -> number <- n) d |> ignore
        d.Changed <- (fun () -> stored <- stored + 1)
        d.Show()
        let form = d.Form
        try
            pump ()
            let slider = sliderOf form
            let shown (text: string) = isShown form text
            Assert.True(shown "5")
            Assert.Equal("Strength", slider.AccessibleName)
            for n in [ 6; 7; 8 ] do slider.Value <- n
            Assert.Equal(8, number)
            Assert.True(shown "8")
            Assert.Equal(0, stored)
            Assert.True(SpinWait.SpinUntil((fun () -> Application.DoEvents(); stored > 0), 5000))
            Assert.Equal(1, stored)
            // A change of the setting elsewhere (e.g. Reload): shown, not set again
            number <- 2
            d.RefreshValues()
            Assert.Equal(2, slider.Value)
            Assert.True(shown "2")
            // Closed before it is stored: stored then
            slider.Value <- 4
            form.Close()
            Assert.Equal(2, stored)
            // Turned off: the slider not shown
            on <- false
            d.Show()
            pump ()
            Assert.False(slider.Visible)
            Assert.False(shown "Strength")
            Assert.Equal(4, number)
            // Looked for, it is there: disabled
            (searchBoxOf form).Text <- "strength"
            pump ()
            Assert.True(slider.Visible)
            Assert.False(slider.Enabled)
        finally
            form.Dispose())

// The name of the setting on all it is shown and set with, as on the other cards
[<Fact>]
let ``the number of a slider has the tooltip of its setting`` () =
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = SettingsForm.SettingsDialog(id)
        let page = sliderPage (fun () -> true) (fun () -> 5) ignore d
        page.AddSlider("Volume", 1, 100, (fun () -> 50), ignore, key = "volume")
        d.Show()
        let form = d.Form
        try
            pump ()
            let tipsOf (key: string) (texts: string list) =
                [ for c in all form do
                    match c with
                    | :? SliderBox.SliderBox when c.AccessibleName = List.last texts -> yield d.TipOf c
                    | :? Label when List.contains c.Text texts -> yield d.TipOf c
                    | _ -> () ]
                |> fun tips -> Assert.Equal<string list>([ key; key; key ], tips)
            tipsOf "strength" [ "5"; "Strength" ]
            tipsOf "volume" [ "50"; "Volume" ]
        finally
            form.Dispose())

// Its thumb not cut at both ends, and drawn where the value is
[<Fact>]
let ``a slider is drawn inside its size, its thumb at its value`` () =
    for enabled in [ true; false ] do
        for value in [ 1; 5; 10 ] do
            use s = new SliderBox.SliderBox(1, 10, BackColor = Color.White, Enabled = enabled, Value = value)
            use b = new Bitmap(s.Width, s.Height)
            s.DrawToBitmap(b, Rectangle(Point.Empty, s.Size))
            let white (x: int) (y: int) = b.GetPixel(x, y).ToArgb() = Color.White.ToArgb()
            for x in 0 .. s.Width - 1 do Assert.True(white x 0 && white x (s.Height - 1), sprintf "%d at %d" value x)
            for y in 0 .. s.Height - 1 do Assert.True(white 0 y && white (s.Width - 1) y, sprintf "%d at y %d" value y)
            // The dot of the thumb is higher than the rail
            let high = [ for x in 0 .. s.Width - 1 do if not (white x (s.Height / 2 - 4)) && not (white x (s.Height / 2)) then x ]
            let middle = (List.min high + List.max high) / 2
            let expected = 11 + int (Math.Round(float ((s.Width - 22) * (value - 1)) / 9.0))
            Assert.True(abs (middle - expected) <= 1, sprintf "%d: %d, expected %d" value middle expected)

// A volume from 1 to 100 set with a slider, that plays a sound when it is chosen: not all along a drag
[<Fact>]
let ``a slider tells the number chosen once at the end of a drag`` () =
    let mutable volume = 50
    let mutable played: int list = []
    withDialog (fun d ->
        d.AddPage("Page").AddSlider("Volume", 1, 100, (fun () -> volume), (fun n -> volume <- n),
                                    chosen = (fun () -> played <- volume :: played), tip = LONG, key = "volume")) (fun form ->
        let slider = sliderOf form
        let sounds () =
            let p = List.rev played
            played <- []
            p
        let right = slider.ClientSize.Width - 11
        // Shown and refreshed: nothing chosen
        Assert.Equal<int list>([], sounds ())
        sendMouse slider WM_LBUTTONDOWN (slider.Width / 4)
        let first = volume
        Assert.InRange(first, 15, 35)
        for x in slider.Width / 4 .. right do sendMouse slider WM_MOUSEMOVE x
        // Set at once, not played yet
        Assert.Equal(100, volume)
        Assert.Equal<int list>([], sounds ())
        sendMouse slider WM_LBUTTONUP right
        Assert.Equal<int list>([ 100 ], sounds ())
        // Clicked where it is: played too
        sendMouse slider WM_LBUTTONDOWN right
        sendMouse slider WM_LBUTTONUP right
        Assert.Equal<int list>([ 100 ], sounds ())
        // The mouse taken by another window: the end of the drag
        sendMouse slider WM_LBUTTONDOWN 11
        slider.Capture <- false
        Assert.Equal<int list>([ 1 ], sounds ())
        sendMouse slider WM_MOUSEMOVE right
        sendMouse slider WM_LBUTTONUP right
        Assert.Equal(1, volume)
        Assert.Equal<int list>([], sounds ())
        // The keys and the wheel: at each change
        form.ActiveControl <- slider
        for key in [ Keys.Right; Keys.PageUp; Keys.PageUp; Keys.PageDown; Keys.End; Keys.End ] do press slider key
        Assert.Equal<int list>([ 2; 12; 22; 12; 100 ], sounds ())
        slider.Focus() |> ignore
        sendWheel slider -120
        Assert.Equal<int list>([ 99 ], sounds ()))

// Its number is as wide with a digit as with three: the slider and the texts beside it do not move
[<Fact>]
let ``the number of a slider does not move what is beside it`` () =
    let mutable volume = 1
    let mutable used = true
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = SettingsForm.SettingsDialog(id)
        let page = d.AddPage "Page"
        page.AddSlider("Volume", 1, 100, (fun () -> volume), (fun n -> volume <- n), tip = LONG, key = "volume",
                       shownIf = (fun () -> used))
        d.Show()
        let form = d.Form
        try
            pump ()
            form.Width <- 100
            pump ()
            let slider = sliderOf form
            let texts = all form |> Seq.pick (function :? Label as l when textOf l = LONG -> Some l | _ -> None)
            let number () = all form |> Seq.pick (function :? Label as l when l.Text = string volume -> Some l | _ -> None)
            let bounds () =
                [ for c in [ slider :> Control; texts; number () ] -> form.RectangleToClient(c.RectangleToScreen(c.ClientRectangle)) ]
            let before = bounds ()
            for v in [ 10; 100 ] do
                volume <- v
                d.RefreshValues()
                pump ()
                Assert.Equal<Rectangle list>(before, bounds ())
            // The texts, the number, the slider: from left to right, in the card
            let card = slider.Parent.Parent
            Assert.True(card :? SettingsForm.Card)
            match before with
            | [ s; t; n ] ->
                Assert.True(t.Right <= n.Left && n.Right <= s.Left, sprintf "%A" before)
                Assert.True(s.Right <= form.RectangleToClient(card.RectangleToScreen(card.ClientRectangle)).Right)
            | _ -> failwith "three"
            Assert.Equal("Volume", slider.AccessibleName)
            // Found by the search without a use: disabled, its number not (unreadable in the dark mode)
            used <- false
            d.RefreshValues()
            pump ()
            Assert.False(slider.Visible)
            (searchBoxOf form).Text <- "volume"
            pump ()
            Assert.True(slider.Visible)
            Assert.False(slider.Enabled)
            Assert.True((number ()).Enabled)
            Assert.Equal(SystemColors.GrayText, (number ()).ForeColor)
        finally
            form.Dispose())

// The slider of a speed: from 10 to 200 by 10, in percent. A speed between the steps (set in the
// file) is kept until it is moved.
let private withSpeedSlider (first: int) (test: Form -> SliderBox.SliderBox -> ResizeArray<int> -> int ref -> unit) =
    let numbers = ResizeArray<int>()
    let number = ref first
    let chosen = ref 0
    withDialog (fun d ->
        (d.AddPage "Page").AddSlider("Speed", 10, 200, (fun () -> number.Value), (fun n -> number.Value <- n; numbers.Add n),
                                     step = 10, unit = "%", chosen = (fun () -> chosen.Value <- chosen.Value + 1), tip = LONG))
        (fun form -> test form (sliderOf form) numbers chosen)

[<Fact>]
let ``the keys and the wheel move a slider by its step, also from between two`` () =
    for key, expected in [ Keys.Right, 85; Keys.Up, 85; Keys.Left, 65; Keys.Down, 65; Keys.PageUp, 95; Keys.PageDown, 55
                           Keys.Home, 10; Keys.End, 200 ] do
        withSpeedSlider 75 (fun form slider numbers _ ->
            form.ActiveControl <- slider
            press slider key
            Assert.Equal<int list>([ expected ], List.ofSeq numbers))
    withSpeedSlider 75 (fun form slider numbers _ ->
        slider.Focus() |> ignore
        for delta in [ 120; -240; 3000; -6000 ] do sendWheel slider delta
        Assert.Equal<int list>([ 85; 65; 200; 10 ], List.ofSeq numbers))

[<Fact>]
let ``the mouse sets a slider to its steps, a click on the thumb leaves a number between two`` () =
    withSpeedSlider 75 (fun form slider numbers chosen ->
        let last = slider.ClientSize.Width - 1
        // The places of the ends: found by going out of it, then the thumb at 75
        let inset = slider.LogicalToDeviceUnits 11
        let at (n: int) = inset + (slider.ClientSize.Width - 2 * inset) * (n - 10) / 190
        // Pressed on the thumb and released, the mouse moved up or down only: nothing set
        for x in [ at 75; at 75 + 2; at 75 - 2 ] do
            sendMouse slider WM_LBUTTONDOWN x
            sendMouse slider WM_MOUSEMOVE x
            sendMouse slider WM_MOUSEMOVE x
            sendMouse slider WM_LBUTTONUP x
        Assert.Empty(numbers)
        Assert.Equal(75, slider.Value)
        Assert.Equal(3, chosen.Value)
        // Pressed beside the thumb: to the nearest step
        sendMouse slider WM_LBUTTONDOWN (at 163)
        Assert.Equal(160, slider.Value)
        sendMouse slider WM_MOUSEMOVE last
        sendMouse slider WM_MOUSEMOVE (last + 500)
        sendMouse slider WM_MOUSEMOVE -500
        sendMouse slider WM_LBUTTONUP -500
        Assert.Equal(10, slider.Value)
        Assert.Contains(200, numbers)
        Assert.All(numbers, fun n -> Assert.Equal(0, n % 10)))
    // Dragged by the thumb: to the steps, back at the place of the press too
    withSpeedSlider 75 (fun form slider numbers _ ->
        let inset = slider.LogicalToDeviceUnits 11
        let x = inset + (slider.ClientSize.Width - 2 * inset) * 65 / 190
        sendMouse slider WM_LBUTTONDOWN x
        sendMouse slider WM_MOUSEMOVE (x + 40)
        Assert.True(slider.Value > 100 && slider.Value % 10 = 0, string slider.Value)
        sendMouse slider WM_MOUSEMOVE x
        Assert.True(List.contains slider.Value [ 70; 80 ], string slider.Value)
        sendMouse slider WM_LBUTTONUP x)

[<Fact>]
let ``the number of a slider is shown with its unit, as wide with any number`` () =
    withSpeedSlider 10 (fun form slider _ _ ->
        let label () = all form |> Seq.pick (function :? Label as l when l.Text = sprintf "%d%%" slider.Value -> Some l | _ -> None)
        let widths = [ for key in [ Keys.Right; Keys.End; Keys.Home ] ->
                         press slider key
                         pump ()
                         let l = label ()
                         Assert.True(l.Width >= l.PreferredWidth)
                         l.Width ]
        Assert.Single(List.distinct widths) |> ignore)

// The note under several settings (AddStatus): shown with any of them
[<Fact>]
let ``the note of several settings is shown with any of them`` () =
    withDialog (fun d ->
        let page = d.AddPage "Page"
        page.AddCheck("Before", (fun () -> true), ignore)
        page.AddCheck("One", (fun () -> true), ignore)
        page.AddCheck("Two", (fun () -> true), ignore)
        page.AddCheck("Three", (fun () -> true), ignore)
        page.AddStatus((fun () -> Some(DialogParts.NoteKind.Plain, "The note")), settings = 3)
        page.AddCheck("After", (fun () -> true), ignore)) (fun form ->
        let texts = [ "Before"; "One"; "Two"; "Three"; "The note"; "After" ]
        let shown () = List.filter (isShown form) texts
        Assert.Equal<string list>(texts, shown ())
        for search, expected in [ "one", [ "One"; "The note" ]; "two", [ "Two"; "The note" ]; "three", [ "Three"; "The note" ]
                                  "before", [ "Before" ]; "after", [ "After" ]; "", texts ] do
            (searchBoxOf form).Text <- search
            pump ()
            Assert.Equal<string list>(expected, shown ()))

// The settings dialog of W10Wheel itself: its Scroll page
[<Fact>]
let ``the speeds and the reverse scrolls in the Scroll page`` () =
    // First: it sets the folder of the tests, or the file written would be the user's
    Harness.reset DataID.Middle DataID.None
    let path = Properties.getPath Properties.DEFAULT_DEF
    let language = Ctx.getUILanguage ()
    let load (language: string) =
        IO.File.WriteAllText(path, "uiLanguage=" + language)
        Ctx.setSelectedProperties Properties.DEFAULT_DEF
        Ctx.loadProperties ()
        Harness.reset DataID.Middle DataID.None
    load DataID.English
    try
      runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = Ctx.ForTests.newSettingsDialog ()
        d.SelectPage "Scroll"
        d.Show()
        let form = d.Form
        try
            pump ()
            let note = "The scroll speed and Inertial Scroll are not used while Real Wheel Mode is enabled"
            let thresholdNote = "The thresholds are not used while VH Adjuster is enabled"
            let texts = [ "Horizontal Scroll"; "Reverse Vertical Scroll"; "Reverse Horizontal Scroll"; "Swap Scroll (V.H)"
                          "Vertical scroll speed"; "Horizontal scroll speed"; "Inertial Scroll"; note
                          "Vertical scroll threshold"; "Horizontal scroll threshold"; thresholdNote ]
            let shown () = List.filter (isShown form) texts
            let refresh () =
                d.RefreshValues()
                pump ()
            let sliderNamed name =
                all form |> Seq.pick (function :? SliderBox.SliderBox as s when s.AccessibleName = name -> Some s | _ -> None)
            let speeds = [ "Vertical scroll speed"; "Horizontal scroll speed" ] |> List.map sliderNamed
            // In this order
            let top text = all form |> Seq.pick (function :? Label as l when l.Visible && textOf l = text -> Some(l.PointToScreen(Point.Empty).Y) | _ -> None)
            Assert.Equal<string list>(texts, shown ())
            Assert.Equal<string list>(texts, List.sortBy top texts)

            // Each its own, the other as it was
            let set () = Ctx.getVerticalScrollSpeed (), Ctx.getHorizontalScrollSpeed ()
            for slider, expected in List.zip speeds [ 120, 100; 100, 120 ] do
                Assert.True(slider.Enabled)
                Assert.Equal(100, slider.Value)
                press slider Keys.PageUp
                Assert.Equal(120, slider.Value)
                Assert.Equal(expected, set ())
                press slider Keys.PageDown
                Assert.Equal((100, 100), set ())

            // Without the horizontal scroll: not its settings, but found by the search, disabled
            Ctx.ForTests.setBoolean DataID.horizontalScroll false
            refresh ()
            let without = [ "Reverse Horizontal Scroll"; "Horizontal scroll speed"; "Horizontal scroll threshold" ]
            Assert.Equal<string list>(texts |> List.filter (fun t -> not (List.contains t without)), shown ())
            for search, expected in [ "horizontalScrollSpeed", [ "Horizontal scroll speed"; note ]
                                      "reverseHorizontalScroll", [ "Reverse Horizontal Scroll" ]
                                      "verticalScrollSpeed", [ "Vertical scroll speed"; note ]
                                      "inertialScroll", [ "Inertial Scroll"; note ]
                                      "verticalThreshold", [ "Vertical scroll threshold"; thresholdNote ]
                                      "horizontalThreshold", [ "Horizontal scroll threshold"; thresholdNote ] ] do
                (searchBoxOf form).Text <- search
                pump ()
                Assert.Equal<string list>(expected, shown ())
            (searchBoxOf form).Text <- "horizontalScrollSpeed"
            pump ()
            Assert.False(speeds.[1].Enabled)
            (searchBoxOf form).Text <- "reverseHorizontalScroll"
            pump ()
            let switch = all form |> Seq.filter (fun c -> c :? CheckBox && c.Visible) |> Seq.exactlyOne
            Assert.Equal("Reverse Horizontal Scroll", switch.AccessibleName)
            Assert.False(switch.Enabled)
            (searchBoxOf form).Text <- ""
            pump ()
            Ctx.ForTests.setBoolean DataID.horizontalScroll true

            // In Real Wheel Mode: shown, the speeds disabled
            Ctx.ForTests.setBoolean DataID.realWheelMode true
            refresh ()
            Assert.Equal<string list>(texts, shown ())
            for slider in speeds do Assert.False(slider.Enabled)
            Ctx.ForTests.setBoolean DataID.realWheelMode false
            refresh ()
            for slider in speeds do Assert.True(slider.Enabled)
        finally
            form.Dispose())
    finally
        // The language as before for the other tests, and no file left: the dialog has stored the
        // settings of this test in it (e.g. the trigger), which another test would load
        load language
        IO.File.Delete(path)

// The text of the default button, drawn in the accent color: white where it is readable (the blues,
// the dark green and the red of Windows), left to .NET on a lighter color, in the classic styles and in
// high contrast
[<Theory>]
[<InlineData(0x00, 0x78, 0xD4, true, false, true)>]
[<InlineData(0x00, 0x78, 0xD7, true, false, true)>]
[<InlineData(0x10, 0x89, 0x3E, true, false, true)>]
[<InlineData(0xE8, 0x11, 0x23, true, false, true)>]
[<InlineData(0xFF, 0xB9, 0x00, true, false, false)>]
[<InlineData(0x00, 0xB2, 0x94, true, false, false)>]
[<InlineData(0x00, 0xC8, 0x00, true, false, false)>]
[<InlineData(0xE7, 0x48, 0x56, true, false, false)>]
[<InlineData(0x00, 0x78, 0xD4, false, false, false)>]
[<InlineData(0x00, 0x78, 0xD4, true, true, false)>]
let ``the text of the default button is white where it is readable`` (r: int, g: int, b: int, modern: bool, highContrast: bool, white: bool) =
    let expected = if white then Color.White else Color.Empty
    Assert.Equal(expected, DialogParts.defaultButtonText (Color.FromArgb(r, g, b)) modern highContrast)

[<Fact>]
let ``the buttons of the dialog take the text color of the default button`` () =
    withDialog (fun d ->
        let page = d.AddPage "Page"
        page.AddButton("Action", ignore, links = ["Link", ignore])
        page.AddInfo("Info", [], links = ["Info link", ignore])
        d.AddPropertiesButton("Properties", ignore)
        d.AddBottomButton("Bottom", ignore)) (fun form ->
        let buttons = all form |> Seq.choose (function :? Button as b -> Some b | _ -> None) |> Array.ofSeq
        // These and Close
        Assert.Equal(6, buttons.Length)
        for b in buttons do Assert.IsType<DialogParts.DialogButton>(b) |> ignore)
