module SettingsForm

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.Drawing
open System.Windows.Forms

open DialogParts

// The settings dialog, built in code. A control changes its setting at once (then the dialog's
// Changed is called, e.g. to store the properties), and shows the setting again when the dialog
// is refreshed. The texts are English (as in the menu) converted by conv to the current language.

// What a control does when the dialog is refreshed (show its setting) and retexted (set its texts
// in the current language)
type internal Binding = { refresh: unit -> unit; retext: unit -> unit }

// The texts of c measured (f: with a measure of a text): with the device context of its dialog once
// it exists (not c's: the controls of the pages not shown yet have none): on a display of another
// DPI than the main one, the screen's would measure at the DPI of the main display
let private measuring (c: Control) (flags: TextFormatFlags) (f: (string -> Size) -> 'a): 'a =
    let form = c.FindForm()
    if not (isNull form) && form.IsHandleCreated then
        use g = form.CreateGraphics()
        f (fun text -> TextRenderer.MeasureText(g, text, c.Font, Size.Empty, flags))
    else
        f (fun text -> TextRenderer.MeasureText(text, c.Font, Size.Empty, flags))

// A ComboBox (DropDownList) does not size itself: wide enough for its longest item. Measured again
// at Load.
let private fitComboBox (cb: ComboBox) =
    let textWidth =
        measuring cb TextFormatFlags.Default (fun measure ->
            cb.Items |> Seq.cast<obj> |> Seq.map (fun item -> (measure (string item)).Width) |> Seq.fold max 0)
    let button = SystemInformation.GetVerticalScrollBarWidthForDpi(cb.DeviceDpi)
    let padding = if isModernStyles() then 40 else 10
    cb.Width <- textWidth + button + cb.LogicalToDeviceUnits(padding)

// Sets the numbers being typed in the NumericUpDowns under c: reading Value takes the text typed
// (ValueChanged then sets it, see SettingsPage.AddNumber)
let rec private commitNumbers (c: Control) =
    for child in c.Controls do
        match child with
        | :? NumericUpDown as n -> n.Value |> ignore
        | _ -> commitNumbers child

// A color mixed with the color under it (amount: 0.0 - 1.0 of c)
let private tintOn (under: Color) (c: Color) (amount: float) =
    let mix (a: byte) (b: byte) = int (float b + (float a - float b) * amount)
    Color.FromArgb(mix c.R under.R, mix c.G under.G, mix c.B under.B)

let private windowTint (c: Color) (amount: float) = tintOn SystemColors.Window c amount

// The color behind the cards of the pages. In the dark mode, that of the dialog, as the settings of
// Windows 11: the window color of Windows Forms is lighter than it there, and the cards on it lighter
// still (their gray texts hard to read).
let internal darkCards () = Application.IsDarkModeEnabled && not SystemInformation.HighContrast
let private pageColor () = if darkCards () then SystemColors.Control else SystemColors.Window

// The highlight color of the theme mixed with the window color, as the selected item in the list of
// the settings of the browsers
let private highlightTint (amount: float) = windowTint SystemColors.Highlight amount

// The lines of a text broken between its phrases: Windows (DrawText) breaks a Japanese text at any
// character ("キ" at the end of a line, "ー割り当て" at the start of the next, "(" at the end).
// Not at the start of a line: the marks that end a phrase (、。), the small kana, the long vowel; not
// at its end: an opening parenthesis.
let private noStart = "、。，．,.)）」』ー・ぁぃぅぇぉっゃゅょゎァィゥェォッャュョヮ!?！？:：;；%％"
let private noEnd = "(（「『"
let private isHiragana (c: char) = c >= '\u3041' && c <= '\u309F'
let private isKatakana (c: char) = (c >= '\u30A0' && c <= '\u30FF') || (c >= '\u31F0' && c <= '\u31FF')
let private isKanji (c: char) = (c >= '\u4E00' && c <= '\u9FFF') || (c >= '\u3400' && c <= '\u4DBF') || c = '々'
// Japanese (and the full width forms): no spaces between its words
let private isJapanese (c: char) =
    isHiragana c || isKatakana c || isKanji c || (c >= '\u3000' && c <= '\u303F') || (c >= '\uFF00' && c <= '\uFFEF')

// The hiragana that joins two kanji in a compound word (e.g. り of 切り替え and 割り当て): the endings
// of the verbs in it, not the particles (に, で...)
let private joining = "いきぎしじちびみりえけげせぜべめれ"

// Whether a line may break between a (after before) and b at the end of a phrase: after a space
// (but not before the particle of the word before it, e.g. W10Wheel の, "(...) は": hiragana after a
// space, unless a mark ends a phrase before it, e.g. "切り替え: さらに"), after 、 or 。, after the
// hiragana that ends a Japanese phrase (its particle or its inflection) before the kanji or
// katakana of the next (not inside a compound word: joining), before a parenthesis after Japanese
let private phraseBreak (before: char) (a: char) (b: char) =
    not (noStart.Contains b) && not (noEnd.Contains a)
    && ((a = ' ' && (not (isHiragana b) || ":;,.!?".Contains before)) || a = '、' || a = '。'
        || (isHiragana a && (isKanji b || isKatakana b)
            && not (isKanji before && joining.Contains a && isKanji b))
        || ((b = '(' || b = '（' || b = '「') && isJapanese a))

// Whether a line may break between a and b inside a phrase longer than a line: not inside a word
// of a language with spaces
let private charBreak (_: char) (a: char) (b: char) =
    not (noStart.Contains b) && not (noEnd.Contains a) && (a = ' ' || isJapanese a || isJapanese b)

// The parts of s that a line may end after (breakAt: between two characters, after the one before
// them, a space if none)
let private pieces (breakAt: char -> char -> char -> bool) (s: string) =
    let parts = ResizeArray<string>()
    let mutable start = 0
    for i in 1 .. s.Length - 1 do
        if breakAt (if i > 1 then s.[i - 2] else ' ') s.[i - 1] s.[i] then
            parts.Add(s.Substring(start, i - start))
            start <- i
    if s.Length > 0 then parts.Add(s.Substring(start))
    parts

// The lines of a paragraph (no line break) at most width wide (measure: the width of a text),
// broken between phrases (phraseBreak); a phrase longer than a line broken inside it (charBreak).
// The spaces at the end of a line dropped.
let internal breakLines (measure: string -> int) (width: int) (paragraph: string) : string list =
    let lines = ResizeArray<string>()
    let mutable line = ""
    let rec add (piece: string) (inside: bool) =
        let candidate = line + piece
        if line = "" || measure (candidate.TrimEnd()) <= width then
            if line = "" && not inside && measure (piece.TrimEnd()) > width then
                for p in pieces charBreak piece do add p true
            else line <- candidate
        elif not inside && measure (piece.TrimEnd()) > width then
            for p in pieces charBreak piece do add p true
        else
            lines.Add(line.TrimEnd())
            line <- ""
            add piece inside
    for p in pieces phraseBreak paragraph do add p false
    lines.Add(line.TrimEnd())
    List.ofSeq lines

// What wrapBalanced did to a label: its text, the lines it was given and what they depend on (width,
// font, and maximumSize as set, which is scaled with the DPI). The text is taken again from the
// label when it has been set since (e.g. another language).
type private Wrapped = { text: string; lines: string; width: int; font: Font; maximumSize: Size }
let private wrappedTexts = Runtime.CompilerServices.ConditionalWeakTable<Control, Wrapped>()

// text wrapped in the label l (wrapBalanced)
let private wrapText (l: Control) (width: int) (text: string) =
    let paragraphs = text.Replace("\r\n", "\n").Split('\n')
    let flags = TextFormatFlags.NoPadding ||| TextFormatFlags.NoPrefix ||| TextFormatFlags.SingleLine
    let lines =
        measuring l flags (fun measureSize ->
            let widths = Collections.Generic.Dictionary<string, int>()
            let measure (s: string) =
                match widths.TryGetValue(s) with
                | true, w -> w
                | _ ->
                    let w = (measureSize s).Width
                    widths.[s] <- w
                    w
            let linesAt (w: int) = paragraphs |> Array.collect (fun p -> breakLines measure w p |> Array.ofList)
            let at (w: int) =
                let lines = linesAt w
                // One line: nothing to balance. Else the narrowest width with no more lines (lo: more
                // lines, hi: as many).
                if lines.Length = paragraphs.Length then lines
                else
                    let mutable lo = max 1 (w / 2)
                    let mutable hi = w
                    if (linesAt lo).Length <= lines.Length then hi <- lo
                    else
                        while hi - lo > 1 do
                            let mid = (lo + hi) / 2
                            if (linesAt mid).Length <= lines.Length then hi <- mid else lo <- mid
                    linesAt hi
            let available = max 1 (width - l.Padding.Horizontal)
            let lines = at available
            // Measured by the label as wider than width (its measure of a line may be a little
            // wider): broken again that much narrower
            l.MaximumSize <- Size.Empty
            l.Text <- String.Join("\n", lines)
            let over = l.GetPreferredSize(Size.Empty).Width - width
            if over > 0 then at (max 1 (available - over)) else lines)
    let joined = String.Join("\n", lines)
    l.Text <- joined
    // Not wrapped again by the label (its lines fit); a text set later (e.g. another language) is
    // wrapped by it at width until it is wrapped here
    l.MaximumSize <- Size(max width (l.GetPreferredSize(Size.Empty).Width), 0)
    wrappedTexts.AddOrUpdate(l, { text = text; lines = joined; width = width; font = l.Font; maximumSize = l.MaximumSize })

// A text (an auto sized label) wrapped at most as wide as width, between its phrases (breakLines:
// its lines set as its text), in as many lines as at width but as narrow as they allow: its lines
// about as long, not a short last line (e.g. "Account Control" alone under a long line), not as wide
// as half of width at least. Measured with the font of the label, then by the label (its padding,
// its measure): narrower if it is wider than width. Nothing to do if it is wrapped so already (the
// page shown is wrapped again at each change of a setting, most of its texts the same: slow).
let internal wrapBalanced (l: Control) (width: int) =
    let width = max 1 width
    match wrappedTexts.TryGetValue(l) with
    | true, w when l.Text = w.lines ->
        if w.width <> width || not (w.font.Equals(l.Font)) || w.maximumSize <> l.MaximumSize then
            wrapText l width w.text
    | _ -> wrapText l width l.Text

// A text asked in a small dialog centered on owner (e.g. the name of new properties), in the
// language of W10Wheel (the input box of Visual Basic used the language of Windows and could not
// be centered on the settings dialog). None if canceled or empty.
// validate: why the text cannot be used (an English text), checked as it is typed: shown under the
// box, and OK disabled (also while the box is empty), instead of an error after OK.
let askText (owner: IWin32Window) (conv: string -> string) (title: string) (prompt: string)
            (validate: string -> string option): string option =
    use f = new Form(Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                     MinimizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent,
                     AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink)
    f.SuspendLayout()
    // Built at 96 DPI and scaled when the layout resumes (all the controls added before)
    f.AutoScaleDimensions <- SizeF(96.0f, 96.0f)
    f.AutoScaleMode <- AutoScaleMode.Dpi

    let fonts = DialogFonts(f)
    let table = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                     ColumnCount = 1, Padding = Padding(12))
    let box = new TextBox(Width = 300, Anchor = (AnchorStyles.Left ||| AnchorStyles.Right))
    let label = new Label(AutoSize = true)
    let error = new Label(AutoSize = true)
    let ok = new DialogButton(AutoSize = true, DialogResult = DialogResult.OK)
    let cancel = new DialogButton(AutoSize = true, DialogResult = DialogResult.Cancel)
    // OK on the left of Cancel, both on the right: added in this order, so that Tab goes from the
    // box to OK, then Cancel (RightToLeft with Cancel added first went to Cancel first)
    let buttons = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                      WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding(0, 8, 0, 0))
    buttons.Controls.Add(ok)
    buttons.Controls.Add(cancel)
    table.Controls.Add(label)
    table.Controls.Add(box)
    table.Controls.Add(error)
    table.Controls.Add(buttons)
    f.Controls.Add(table)
    f.AcceptButton <- ok
    f.CancelButton <- cancel
    f.ResumeLayout(false)
    // The texts after the scaling (as SettingsDialog.retext): set before, the auto sized buttons
    // were scaled again (twice as high at 175%)
    label.Text <- prompt
    ok.Text <- conv "OK"
    cancel.Text <- conv "Cancel"
    // The reason keeps a line when there is none (the dialog does not change its size as it is
    // typed): the reasons are short enough for a line (else they wrap at the width of the box)
    fonts.SetSmall error
    error.MaximumSize <- Size(box.Width, 0)
    error.MinimumSize <- Size(0, error.Font.Height)

    let check () =
        let why = if box.Text = "" then None else validate box.Text
        error.Text <- why |> Option.map conv |> Option.defaultValue ""
        ok.Enabled <- box.Text <> "" && why.IsNone
    box.TextChanged.Add(fun _ -> check ())
    check ()

    if f.ShowDialog(owner) = DialogResult.OK && box.Text <> "" then Some(box.Text) else None

// A multiplier of an accel table as it is shown and written in the properties: invariant, with its
// decimal point (1.0, as the tables in the Readme); "R": read back as the same number
let multiplierText (d: double) =
    let s = d.ToString("R", Globalization.CultureInfo.InvariantCulture)
    if s.Contains('.') || s.Contains('E') then s else s + ".0"

type internal CustomTableDialog =
    { form: Form; grid: DataGridView; tables: ComboBox; copy: Button; insert: Button; delete: Button
      ok: Button; error: Label; table: unit -> (int[] * double[]) option
      // Fits the grid for the dialog to be at most this high (the working area)
      fitHeight: int -> unit }

// The custom accel table edited in a dialog (askCustomTable): a row for each step, its threshold and
// its multiplier, in the order of the file (the thresholds ascending). Started from the texts of
// initial (the cells of the rows, e.g. the numbers of a table in the file that is not valid, to be
// fixed), or from one of tables (its text, its thresholds, its multipliers) copied into it. A row is
// added on the last row of the grid, inserted before the current one (Insert Row); the rows of the
// selected cells are deleted (Delete Row). No row headers: the current row is shown by its selected
// cell, the last row is the one of a new step, and rows are deleted by Delete Row. A row left empty is not a step. The numbers are checked as they are entered: why they cannot be used
// is shown under the grid (validate: as the file is checked, an English text), the cells that are
// not numbers marked, and checked again by OK. A number is read in the invariant culture (as in the
// file), else in the current one (e.g. a decimal comma). hidden: shown in the tests (DialogForm).
let internal customTableDialog (conv: string -> string) (title: string) (initial: string[] * string[])
                               (tables: (string * int[] * double[]) list)
                               (validate: int[] -> double[] -> string option) (hidden: bool): CustomTableDialog =
    let f = new DialogForm(hidden, Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                           MinimizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent,
                           AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink)
    if hidden then f.Opacity <- 0.0
    f.SuspendLayout()
    // Built at 96 DPI and scaled when the layout resumes, as askText
    f.AutoScaleDimensions <- SizeF(96.0f, 96.0f)
    f.AutoScaleMode <- AutoScaleMode.Dpi

    let table = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                     ColumnCount = 1, Padding = Padding(12))
    let fonts = DialogFonts(f)
    // At 96 DPI, lower on a small display (fitHeight)
    let GRID_HEIGHT = 360
    let grid = new DataGridView(Width = 300, Height = GRID_HEIGHT, AllowUserToAddRows = true, AllowUserToDeleteRows = false,
                                RowHeadersVisible = false,
                                AllowUserToResizeRows = false, AllowUserToOrderColumns = false,
                                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                                BackgroundColor = SystemColors.Window,
                                Anchor = (AnchorStyles.Left ||| AnchorStyles.Right))
    // The column headers in the colors of the dialog: drawn by the visual styles, they stay light in
    // dark mode. Not highlighted for a selected cell (the selection is in the cells).
    grid.EnableHeadersVisualStyles <- false
    // Flat, in the color of the grid lines (Raised: light and dark edges)
    grid.ColumnHeadersBorderStyle <- DataGridViewHeaderBorderStyle.Single
    let style = grid.ColumnHeadersDefaultCellStyle
    style.BackColor <- SystemColors.Control
    style.ForeColor <- SystemColors.ControlText
    style.SelectionBackColor <- SystemColors.Control
    style.SelectionForeColor <- SystemColors.ControlText
    grid.DefaultCellStyle.SelectionForeColor <- selectionText SystemColors.Highlight SystemInformation.HighContrast
    // Left aligned: the icon of a cell that is not a number is drawn on the right, over its text
    let column () =
        let c = new DataGridViewTextBoxColumn(SortMode = DataGridViewColumnSortMode.NotSortable)
        grid.Columns.Add(c) |> ignore
        c
    let thresholdColumn = column ()
    let multiplierColumn = column ()
    // How a move is accelerated (Windows.getNearestIndex), above the grid
    let hint = new Label(AutoSize = true, ForeColor = SystemColors.GrayText, Margin = Padding(3, 0, 3, 6))
    let insert = new DialogButton(AutoSize = true)
    let delete = new DialogButton(AutoSize = true)
    let rowButtons = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                         WrapContents = false, Anchor = AnchorStyles.Left, Margin = Padding(0, 6, 0, 0))
    rowButtons.Controls.Add(insert)
    rowButtons.Controls.Add(delete)
    // Copy from: a table chosen, copied by Copy
    let copyLabel = new Label(AutoSize = true, Anchor = AnchorStyles.Left)
    let tablesBox = new ComboBox(DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left)
    let copy = new DialogButton(AutoSize = true, Anchor = AnchorStyles.Left)
    let copyRow = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                      WrapContents = false, Anchor = AnchorStyles.Left, Margin = Padding(0, 6, 0, 0))
    copyRow.Controls.Add(copyLabel)
    copyRow.Controls.Add(tablesBox)
    copyRow.Controls.Add(copy)
    let noteRow, noteIcon, error, setNoteIcon = makeNoteRow ()
    noteRow.Margin <- Padding(3, 8, 3, 0)
    let ok = new DialogButton(AutoSize = true)
    let cancel = new DialogButton(AutoSize = true, DialogResult = DialogResult.Cancel)
    // OK on the left of Cancel, both on the right (as askText)
    let buttons = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                      WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding(0, 8, 0, 0))
    buttons.Controls.Add(ok)
    buttons.Controls.Add(cancel)
    table.Controls.Add(hint)
    table.Controls.Add(grid)
    table.Controls.Add(rowButtons)
    table.Controls.Add(copyRow)
    table.Controls.Add(noteRow)
    table.Controls.Add(buttons)
    f.Controls.Add(table)
    f.AcceptButton <- ok
    f.CancelButton <- cancel
    f.ActiveControl <- grid
    f.ResumeLayout(false)
    // The texts after the scaling, as askText
    hint.Text <- conv "A move is multiplied by the multiplier of the nearest threshold"
    thresholdColumn.HeaderText <- conv "Threshold"
    multiplierColumn.HeaderText <- conv "Multiplier"
    insert.Text <- conv "Insert Row"
    delete.Text <- conv "Delete Row"
    copyLabel.Text <- conv "Copy from:"
    tables |> List.iter (fun (text, _, _) -> tablesBox.Items.Add(conv text) |> ignore)
    if tablesBox.Items.Count > 0 then tablesBox.SelectedIndex <- 0
    copy.Text <- conv "Copy"
    ok.Text <- conv "OK"
    cancel.Text <- conv "Cancel"

    let inv = Globalization.CultureInfo.InvariantCulture
    let cur = Globalization.CultureInfo.CurrentCulture
    let parseInt (s: string) =
        match Int32.TryParse(s, Globalization.NumberStyles.Integer, inv) with
        | true, n -> Some n
        | _ ->
            match Int32.TryParse(s, Globalization.NumberStyles.Integer, cur) with
            | true, n -> Some n
            | _ -> None
    let parseDouble (s: string) =
        match Double.TryParse(s, Globalization.NumberStyles.Float, inv) with
        | true, d -> Some d
        | _ ->
            match Double.TryParse(s, Globalization.NumberStyles.Float, cur) with
            | true, d -> Some d
            | _ -> None
    let cellText (c: DataGridViewCell) =
        match c.Value with
        | null -> ""
        | v -> (string v).Trim()

    // The steps of the rows (Error: why not, an English text), the cells that are not numbers marked
    let read (): Result<int[] * double[], string> =
        let rows = grid.Rows |> Seq.cast<DataGridViewRow> |> Seq.filter (fun r -> not r.IsNewRow) |> List.ofSeq
        let mutable why = None
        let mark (c: DataGridViewCell) (ok: bool) (engText: string) =
            c.ErrorText <- if ok then "" else conv engText
            if not ok && why.IsNone then why <- Some engText
        let steps =
            rows |> List.choose (fun r ->
                let tc, mc = r.Cells.[0], r.Cells.[1]
                let tt, mt = cellText tc, cellText mc
                if tt = "" && mt = "" then
                    mark tc true ""
                    mark mc true ""
                    None
                else
                    let t = parseInt tt
                    let m = parseDouble mt
                    mark tc t.IsSome "The thresholds must be whole numbers"
                    mark mc m.IsSome "The multipliers must be numbers"
                    match t, m with
                    | Some t, Some m -> Some(t, m)
                    | _ -> None)
        match why with
        | Some w -> Error w
        | None when steps.IsEmpty -> Error "Enter at least one row"
        | None ->
            let t = steps |> List.map fst |> Array.ofList
            let m = steps |> List.map snd |> Array.ofList
            match validate t m with
            | Some w -> Error w
            | None -> Ok(t, m)

    let check () =
        match read () with
        | Ok _ -> showNote noteIcon error setNoteIcon NoteKind.Plain ""
        | Error w -> showNote noteIcon error setNoteIcon NoteKind.Warning (conv w)

    let setRows (thresholds: string[]) (multipliers: string[]) =
        grid.Rows.Clear()
        let at (a: string[]) i = if i < a.Length then a.[i] else ""
        for i in 0 .. max thresholds.Length multipliers.Length - 1 do
            grid.Rows.Add(box (at thresholds i), box (at multipliers i)) |> ignore

    // The sizes that follow the texts, at the DPI of the dialog: at Load (with its handle, on its
    // display: fitComboBox measures with it) and after it has moved to a display of another DPI (its
    // controls scaled first). The hint and the reason wrap at the width of the grid: the reason after
    // its icon (as high as a line, square: see makeNoteRow), not to widen the dialog. The reason keeps
    // a line when there is none (the dialog does not change its size as it is entered). Checked again:
    // the icon of the reason made at that DPI.
    let fit () =
        fonts.Update()
        fonts.SetSmall hint
        fonts.SetSmall error
        // The rows as high as their font needs (by default as that of the dialogs of Windows)
        let height = grid.Font.Height + grid.LogicalToDeviceUnits(6)
        grid.RowTemplate.Height <- height
        for i in 0 .. grid.Rows.Count - 1 do grid.Rows.[i].Height <- height
        fitComboBox tablesBox
        hint.MaximumSize <- Size(grid.Width, 0)
        error.MaximumSize <- Size(grid.Width - error.Font.Height - error.Margin.Left, 0)
        error.MinimumSize <- Size(0, error.Font.Height)
        check ()

    // The dialog cannot be sized by the user: the grid (its rows scroll) made lower when the dialog
    // would be higher than available (e.g. 1080 pixels at 175 %), not to leave OK out of the screen.
    // At least its headers and three rows.
    let fitHeight (available: int) =
        let full = grid.LogicalToDeviceUnits(GRID_HEIGHT)
        grid.Height <- full
        f.PerformLayout()
        let over = f.Height - available
        if over > 0 then
            grid.Height <- max (grid.ColumnHeadersHeight + 3 * grid.RowTemplate.Height) (full - over)
            f.PerformLayout()

    setRows (fst initial) (snd initial)
    fit ()
    f.Load.Add(fun _ ->
        fit ()
        // On the display of its owner, on which it is centered
        let screen = Screen.FromControl(if isNull f.Owner then f :> Form else f.Owner)
        fitHeight screen.WorkingArea.Height
        // It was centered at its full height: its title may be above the screen
        moveIntoWorkingArea f)
    f.DpiChanged.Add(fun _ ->
        f.BeginInvoke(Action(fun () ->
            if not f.IsDisposed then
                fit ()
                fitHeight (Screen.FromControl(f).WorkingArea.Height))) |> ignore)
    grid.CellValueChanged.Add(fun _ -> check ())
    grid.RowsRemoved.Add(fun _ -> check ())

    insert.Click.Add(fun _ ->
        grid.EndEdit() |> ignore
        // Before the current row, else at the end (before the row of a new one)
        let index =
            match grid.CurrentCell with
            | null -> grid.Rows.Count - (if grid.AllowUserToAddRows then 1 else 0)
            | c -> c.RowIndex
        grid.Rows.Insert(index, 1)
        grid.CurrentCell <- grid.Rows.[index].Cells.[0]
        grid.Focus() |> ignore)

    delete.Click.Add(fun _ ->
        grid.EndEdit() |> ignore
        let rows =
            grid.SelectedCells |> Seq.cast<DataGridViewCell> |> Seq.map (fun c -> c.OwningRow)
            |> Seq.filter (fun r -> not r.IsNewRow) |> Seq.distinct |> List.ofSeq
        for r in rows do grid.Rows.Remove(r)
        grid.Focus() |> ignore)

    copy.Click.Add(fun _ ->
        if tablesBox.SelectedIndex >= 0 then
            grid.EndEdit() |> ignore
            let _, t, m = List.item tablesBox.SelectedIndex tables
            setRows (t |> Array.map (fun n -> n.ToString(inv))) (m |> Array.map multiplierText)
            check ())

    // Closed only with a table that can be used: the cell being edited first
    ok.Click.Add(fun _ ->
        grid.EndEdit() |> ignore
        check ()
        match read () with
        | Ok _ -> f.DialogResult <- DialogResult.OK
        | Error _ -> ())

    { form = f; grid = grid; tables = tablesBox; copy = copy; insert = insert; delete = delete
      ok = ok; error = error
      table = (fun () -> match read () with Ok t -> Some t | Error _ -> None)
      fitHeight = fitHeight }

// The custom accel table edited in a dialog centered on owner (customTableDialog): its thresholds and
// its multipliers, None if canceled
let askCustomTable (owner: IWin32Window) (conv: string -> string) (title: string) (initial: string[] * string[])
                   (tables: (string * int[] * double[]) list)
                   (validate: int[] -> double[] -> string option): (int[] * double[]) option =
    let dialog = customTableDialog conv title initial tables validate false
    use f = dialog.form
    if f.ShowDialog(owner) = DialogResult.OK then dialog.table () else None

// A label of a path on a line, cut in its middle when it is too long (as Explorer does: the file
// name kept). Its Text is read whole by a screen reader.
type private PathLabel() =
    inherit Label()
    override this.OnPaint(e) =
        TextRenderer.DrawText(e.Graphics, this.Text, this.Font, this.ClientRectangle, this.ForeColor,
                              TextFormatFlags.Left ||| TextFormatFlags.VerticalCenter ||| TextFormatFlags.SingleLine |||
                              TextFormatFlags.NoPrefix ||| TextFormatFlags.PathEllipsis)

// Whether a window is kept by the filter of askWindows (a text typed, trimmed): its title, its
// program or its entry has it, in any case (OrdinalIgnoreCase, the comparison of .NET: a few
// characters may compare otherwise than in the Rust version, which lowercases them). An empty
// filter keeps them all.
let windowMatches (filter: string) (w: Apps.OpenWindow) =
    let filter = filter.Trim()
    filter = "" ||
    [w.title; w.program; w.entry] |> List.exists (fun text -> text.Contains(filter, StringComparison.OrdinalIgnoreCase))

// The dialog of askWindows built (not shown), its controls for the tests, and the entries of the
// windows selected
type internal WindowsDialog =
    { form: Form; filter: TextBox; list: ListView; entry: Label; chosen: unit -> string[] }

// The dialog of the programs of open windows (askWindows). A window by its icon, its title and its
// program (an app's name, or the file name of the .exe; the entry in its tooltip); several can be
// chosen (as the file dialog does). The windows are filtered by a text typed above the list
// (windowMatches): a window is found without the keys of the list. The entry of the window chosen
// is shown under the list: two windows of the same title and program can be told apart. Listed
// again by Refresh, e.g. after the window of a program not listed is opened. The windows and the
// icons are looked up on a thread of their own (STA, for the shell), not to stop the dialog: listed
// once found (Refresh disabled meanwhile). entryIcon: the icon of an entry (Apps.entryIcon), owned
// by the dialog. hidden: shown in the tests (DialogForm).
let internal windowsDialog (conv: string -> string) (title: string) (listWindows: unit -> Apps.OpenWindow list)
                           (entryIcon: string -> Bitmap option) (hidden: bool): WindowsDialog =
    let f = new DialogForm(hidden, Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                            MinimizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent,
                            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink)
    if hidden then f.Opacity <- 0.0
    f.SuspendLayout()
    // Built at 96 DPI and scaled when the layout resumes, as askText
    f.AutoScaleDimensions <- SizeF(96.0f, 96.0f)
    f.AutoScaleMode <- AutoScaleMode.Dpi

    let table = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                     ColumnCount = 1, Padding = Padding(12))
    let fonts = DialogFonts(f)
    // The filter: its label on the left, the box the rest of the width
    let filterLabel = new Label(AutoSize = true, Anchor = AnchorStyles.Left)
    let filterBox = new TextBox(Anchor = (AnchorStyles.Left ||| AnchorStyles.Right))
    let top = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2,
                                   Anchor = (AnchorStyles.Left ||| AnchorStyles.Right), Margin = Padding(0, 0, 0, 8))
    top.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
    top.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
    top.Controls.Add(filterLabel, 0, 0)
    top.Controls.Add(filterBox, 1, 0)
    let list = new ListView(View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false,
                            HeaderStyle = ColumnHeaderStyle.Nonclickable, ShowItemToolTips = true,
                            Width = 560, Height = 300, Anchor = (AnchorStyles.Left ||| AnchorStyles.Right))
    let windowColumn = list.Columns.Add("")
    let programColumn = list.Columns.Add("")
    // The entry of the window chosen: as wide as the list, a line high (set after the scaling)
    let entry = new PathLabel(AutoSize = false, UseMnemonic = false, Anchor = (AnchorStyles.Left ||| AnchorStyles.Right),
                              Margin = Padding(3, 6, 3, 0))
    let note = new Label(AutoSize = true, ForeColor = SystemColors.GrayText, Margin = Padding(3, 6, 3, 0))
    let refresh = new DialogButton(AutoSize = true, Anchor = AnchorStyles.Left)
    let ok = new DialogButton(AutoSize = true, DialogResult = DialogResult.OK, Enabled = false)
    let cancel = new DialogButton(AutoSize = true, DialogResult = DialogResult.Cancel)
    // Refresh on the left, OK and Cancel on the right
    let bottom = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2,
                                      Anchor = (AnchorStyles.Left ||| AnchorStyles.Right), Margin = Padding(0, 8, 0, 0))
    bottom.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
    bottom.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
    let buttons = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                      WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding(0))
    buttons.Controls.Add(ok)
    buttons.Controls.Add(cancel)
    bottom.Controls.Add(refresh, 0, 0)
    bottom.Controls.Add(buttons, 1, 0)
    table.Controls.Add(top)
    table.Controls.Add(list)
    table.Controls.Add(entry)
    table.Controls.Add(note)
    table.Controls.Add(bottom)
    f.Controls.Add(table)
    f.AcceptButton <- ok
    f.CancelButton <- cancel
    // The filter typed first (Tab goes on to the list)
    f.ActiveControl <- filterBox
    f.ResumeLayout(false)
    // The texts after the scaling, as askText
    filterLabel.Text <- conv "Filter:"
    windowColumn.Text <- conv "Window"
    programColumn.Text <- conv "Program"
    fonts.SetSmall entry
    entry.Height <- entry.Font.Height
    fonts.SetSmall note
    note.Text <- conv "A program not listed: open its window, then Refresh"
    refresh.Text <- conv "Refresh"
    ok.Text <- conv "OK"
    cancel.Text <- conv "Cancel"

    // The icons of the programs, one for each entry: as small icons at the DPI of the dialog (made at
    // Load, on its display; SmallIconSize is of the main display)
    let images = new ImageList(ColorDepth = ColorDepth.Depth32Bit)
    f.Disposed.Add(fun _ -> images.Dispose())

    // The windows found (all of them, the filter aside): an item's Tag is its index
    let mutable windows: Apps.OpenWindow[] = [||]
    let windowOf (item: ListViewItem) = windows.[item.Tag :?> int]

    // OK enabled with a window selected, and the entry it adds shown: of the window with the focus
    // (the last clicked) if it is selected, else of the first selected
    let updateChoice () =
        ok.Enabled <- list.SelectedItems.Count > 0
        let focused = list.FocusedItem
        let chosen =
            if not (isNull focused) && focused.Selected then Some focused
            else list.SelectedItems |> Seq.cast<ListViewItem> |> Seq.tryHead
        entry.Text <- chosen |> Option.map (fun i -> (windowOf i).entry) |> Option.defaultValue ""

    // The program as wide as the programs of all the windows found and its header (measured:
    // HeaderSize on the last column would give it the rest of the list), the window's title the
    // rest. Measured once they are found, not as the filter changes: the column does not move as
    // the filter is typed. NoPrefix: an & of a program is shown (not a mnemonic: measured narrower).
    let mutable programWidth = 0
    let measurePrograms () =
        programWidth <-
            measuring list TextFormatFlags.NoPrefix (fun measure ->
                windows |> Seq.map (fun w -> w.program) |> Seq.append [programColumn.Text]
                |> Seq.map (fun text -> (measure text).Width) |> Seq.fold max 0)
            + list.LogicalToDeviceUnits(16)
    let fitColumns () =
        programColumn.Width <- programWidth
        windowColumn.Width <- max (list.ClientSize.Width - programColumn.Width) (list.ClientSize.Width / 2)

    // The selection mark of the list (LVM_GETSELECTIONMARK, LVM_SETSELECTIONMARK): the item a Shift
    // selection starts from
    let getMark () =
        if list.IsHandleCreated then int (WinAPI.SendMessage(list.Handle, 0x1042u, 0n, 0n)) else -1
    let setMark (index: int) =
        if list.IsHandleCreated then WinAPI.SendMessage(list.Handle, 0x1043u, 0n, nativeint index) |> ignore

    // While the list is made again (show): the changes of its selection are not followed one by one
    // (the entry shown for a list half made, an update posted for each window selected), the list
    // is followed once made
    let mutable showing = false

    // The windows kept by the filter shown. keep: those selected still selected if kept (the filter
    // changed), the focus on the same window, and a Shift selection still from the same window (the
    // list made again has no mark: it went on from the focus); else none (other windows found).
    // The window with the focus filtered out, the focus goes to the window the selection starts
    // from if it is selected, else to the first selected, and the selection starts from it (else
    // the list gives the focus to its first item, out of view, and Shift with an arrow key selects
    // the windows from there or from a mark elsewhere).
    let show (keep: bool) =
        let selected =
            if keep then Collections.Generic.HashSet<int>(list.SelectedItems |> Seq.cast<ListViewItem> |> Seq.map (fun i -> i.Tag :?> int))
            else Collections.Generic.HashSet<int>()
        let focused = if keep && not (isNull list.FocusedItem) then Some(list.FocusedItem.Tag :?> int) else None
        let marked =
            let mark = getMark ()
            if keep && mark >= 0 && mark < list.Items.Count then Some(list.Items.[mark].Tag :?> int) else None
        let mutable focusedItem = None
        let mutable markedItem = None
        // Read once (a message to the box each time)
        let filter = filterBox.Text
        showing <- true
        list.BeginUpdate()
        try
            list.Items.Clear()
            windows |> Array.iteri (fun i w ->
                if windowMatches filter w then
                    let item = ListViewItem(w.title, w.entry, Tag = i, ToolTipText = w.entry)
                    item.SubItems.Add(w.program) |> ignore
                    list.Items.Add(item) |> ignore
                    if selected.Contains i then item.Selected <- true
                    if focused = Some i then focusedItem <- Some item
                    if marked = Some i then markedItem <- Some item)
            let focus =
                match focusedItem, markedItem with
                | Some item, _ -> Some item
                | None, Some item when item.Selected -> Some item
                | None, _ -> list.SelectedItems |> Seq.cast<ListViewItem> |> Seq.tryHead
            let mark = if focusedItem.IsSome then Option.orElse focus markedItem else focus
            // The mark last: setting the focus may set it
            focus |> Option.iter (fun item -> item.Focused <- true)
            mark |> Option.iter (fun item -> setMark item.Index)
        finally
            list.EndUpdate()
            showing <- false
        // Once the vertical scroll bar is shown or hidden for the windows shown (until EndUpdate,
        // the width is that of the windows shown before)
        fitColumns ()
        // The list made again is scrolled to its top: the window with the focus scrolled back into
        // view, as it would be hidden when Tab goes back to the list
        if not (isNull list.FocusedItem) then list.FocusedItem.EnsureVisible()
        updateChoice ()

    // The windows found, and the icons of the entries that had none
    let fill (found: Apps.OpenWindow list) (icons: (string * Bitmap) list) =
        for (entry, icon) in icons do
            if not (images.Images.ContainsKey(entry)) then images.Images.Add(entry, icon)
            icon.Dispose()
        windows <- Array.ofList found
        measurePrograms ()
        show false

    // The last listing started: an earlier one is dropped
    let mutable listing = 0
    let load () =
        listing <- listing + 1
        let id = listing
        refresh.Enabled <- false
        let known = Collections.Generic.HashSet<string>(images.Images.Keys |> Seq.cast<string>)
        let find () =
            let windows = try listWindows () with e -> Diagnostics.Debug.WriteLine("listWindows: " + e.Message); []
            let icons =
                windows |> List.map (fun w -> w.entry) |> List.distinct |> List.filter (known.Contains >> not)
                |> List.choose (fun entry -> (try entryIcon entry with _ -> None) |> Option.map (fun icon -> entry, icon))
            windows, icons
        let found (windows, icons: (string * Bitmap) list) =
            if id = listing && not f.IsDisposed then
                fill windows icons
                refresh.Enabled <- true
            else
                for (_, icon) in icons do icon.Dispose()
        // Found on the dialog's thread: posted to the dialog itself, not to the current context,
        // which may not be that of its thread (e.g. the default one after DoEvents in the tests).
        // The dialog closed meanwhile (before the post, or after it: the post is then dropped without
        // being run, seen by EndInvoke): the icons dropped here, as found was not given them.
        if not f.IsHandleCreated then
            found (find ())
        else
            let t = Threading.Thread((fun () ->
                let windows, icons = find ()
                let given = ref false
                try
                    let posted = f.BeginInvoke(Action(fun () ->
                        given.Value <- true
                        found (windows, icons)))
                    f.EndInvoke(posted) |> ignore
                with _ -> ()
                if not given.Value then
                    for (_, icon) in icons do icon.Dispose()), IsBackground = true, Name = "List windows")
            t.SetApartmentState(Threading.ApartmentState.STA)
            t.Start()

    // The entry shown again once a key or a click on the list is handled (posted): the list moves its
    // focus after it changes the selection (Shift with an arrow key), and moves it alone (Ctrl with
    // an arrow key) with no event. Once for the changes of a key or a click.
    let mutable choiceLater = false
    let updateChoiceLater () =
        if not choiceLater && f.IsHandleCreated && not f.IsDisposed && not f.Disposing then
            choiceLater <- true
            f.BeginInvoke(Action(fun () ->
                choiceLater <- false
                if not f.IsDisposed then updateChoice ())) |> ignore
    list.SelectedIndexChanged.Add(fun _ ->
        if not showing then
            updateChoice ()
            updateChoiceLater ())
    list.KeyDown.Add(fun _ -> updateChoiceLater ())
    list.MouseUp.Add(fun _ -> updateChoiceLater ())
    list.ItemActivate.Add(fun _ -> if list.SelectedItems.Count > 0 then f.DialogResult <- DialogResult.OK)
    filterBox.TextChanged.Add(fun _ -> show true)
    refresh.Click.Add(fun _ -> load (); list.Focus() |> ignore)
    f.Load.Add(fun _ ->
        images.ImageSize <- list.LogicalToDeviceUnits(Size(16, 16))
        list.SmallImageList <- images
        // The header alone until the windows are found (e.g. a filter typed meanwhile)
        measurePrograms ()
        fitColumns ()
        load ())

    { form = f; filter = filterBox; list = list; entry = entry
      chosen = (fun () ->
          list.SelectedItems |> Seq.cast<ListViewItem> |> Seq.map (fun i -> (windowOf i).entry) |> Seq.distinct |> Array.ofSeq) }

// The programs of open windows chosen in a dialog centered on owner (e.g. the programs to exclude):
// their entries (Apps), none if canceled (windowsDialog)
let askWindows (owner: IWin32Window) (conv: string -> string) (title: string)
               (listWindows: unit -> Apps.OpenWindow list): string[] =
    let dialog = windowsDialog conv title listWindows Apps.entryIcon false
    use f = dialog.form
    if f.ShowDialog(owner) = DialogResult.OK then dialog.chosen () else [||]

// A note of a page (makeNoteRow; getNote: its kind and its text, already converted; None: empty),
// and how it is refreshed and retexted. It keeps the height of a line when empty, so that its page
// does not grow beyond its area when it shows (the area is fitted at Show). Its wrap: the text
// wrapped to fit in a width (that of a page: a long note does not go out of it). setSmall: gives a text
// the size of the explanations (DialogFonts).
let private noteRow (setSmall: Control -> unit) (getNote: unit -> (NoteKind * string) option)
                    : Control * Binding * (int -> unit) =
    let panel, icon, l, setIcon = makeNoteRow ()
    let show () =
        match getNote() with
        | Some(kind, text) -> showNote icon l setIcon kind text
        | None -> showNote icon l setIcon NoteKind.Plain ""
    // The place of the icon (as high as a line: as wide) kept, also when it is hidden
    let wrap (width: int) =
        let w = width - panel.Margin.Horizontal - l.Font.Height - l.Margin.Horizontal
        l.MaximumSize <- Size(max 1 w, 0)
    panel :> Control,
    { refresh = show
      retext = (fun () ->
          setSmall l
          l.MinimumSize <- Size(0, l.Font.Height)
          show ()) },
    wrap

// The space of the pages at 96 DPI (scaled with the dialog): their width when the dialog is first
// shown (the area of the pages, as wide as this or as the rows above and below it) and the least
// one (the dialog made narrower, wider if a card needs it: MIN_TEXT_WIDTH), the least width of the
// texts of a card beside its controls (e.g. a wide list of keys and a switch: else its explanation
// was wrapped in a narrow column of 20 lines), the indent of an option of the setting above
// (e.g. of the mouse trigger), the space of the texts in a card from its sides, and the space added
// between the groups of the settings (SettingsPage.AddGap)
let private PAGE_WIDTH = 740
let private MIN_PAGE_WIDTH = 400
let private MIN_TEXT_WIDTH = 160
let private INDENT = 24
let private CARD_PADDING = 12
let private GAP = 12

// A card of a page (SettingsPage): a setting, its name and its explanation on the left, its controls
// on the right, on a background of its own with rounded corners (as in the settings of Windows 11).
// Its labels and check boxes take its color (BackColor, set by the page). In high contrast, a frame
// in the color of the texts on the color of the window.
type internal Card() as this =
    inherit TableLayoutPanel()
    let mutable active = true
    do this.DoubleBuffered <- true

    // The color of a card and of its frame: a little of the text color in the color of the page
    // (lighter in the dark mode, darker in the light one)
    static member Color =
        if SystemInformation.HighContrast then SystemColors.Window else tintOn (pageColor ()) SystemColors.WindowText 0.05
    static member FrameColor =
        if SystemInformation.HighContrast then SystemColors.WindowText else tintOn (pageColor ()) SystemColors.WindowText 0.1

    // The color of a button on a card in the dark mode (else Empty, its own): that of Windows Forms is
    // about the color of the card, only its text was seen
    static member ButtonColor = if darkCards () then tintOn Card.Color SystemColors.WindowText 0.07 else Color.Empty

    // The gray texts of a card not active: less of the gray text color, still readable on the card
    // (a disabled label is drawn in a darker color than its background: unreadable in the dark mode)
    static member DimColor =
        if SystemInformation.HighContrast then SystemColors.GrayText else windowTint SystemColors.GrayText 0.6

    // Its parts (SettingsPage.card): its names, its gray texts (e.g. its explanation, the range of a
    // number) and the controls that change the setting
    member val Names: Control list = [] with get, set
    member val Grays: Control list = [] with get, set
    member val Inputs: Control list = [] with get, set
    // Its controls on the right of its texts (e.g. a switch), if any
    member val Right: Control option = None with get, set
    // Its rows not wrapped, as wide as they are (e.g. the name with its check boxes, the name of a
    // choice and its box under the explanation)
    member val Rows: Control list = [] with get, set

    // The width of the page it needs for its texts to be textWidth wide at least, beside its
    // controls on the right (its margins, its padding, the margins of its texts), and for its rows
    member this.LeastWidth (textWidth: int) =
        let right = this.Right |> Option.map (fun r -> r.GetPreferredSize(Size.Empty).Width + r.Margin.Horizontal)
        let textMargin = this.Names @ this.Grays |> List.map (fun t -> t.Margin.Horizontal) |> List.fold max 0
        let rows = this.Rows |> List.map (fun r -> r.GetPreferredSize(Size.Empty).Width + r.Margin.Horizontal) |> List.fold max 0
        this.Margin.Horizontal + this.Padding.Horizontal + max (textWidth + textMargin + defaultArg right 0) rows

    // Whether the setting can be changed (e.g. the accel table not with Real Wheel Mode): else its
    // controls are disabled, its texts grayed (not disabled: readable)
    member this.Active
        with get () = active
        and set (b: bool) =
            active <- b
            for c in this.Inputs do c.Enabled <- b
            for c in this.Names do c.ForeColor <- (if b then Color.Empty else SystemColors.GrayText)
            for c in this.Grays do c.ForeColor <- (if b then SystemColors.GrayText else Card.DimColor)

    override this.OnPaintBackground(e: PaintEventArgs) =
        let g = e.Graphics
        g.Clear(if isNull this.Parent then pageColor () else this.Parent.BackColor)
        // Nothing to draw in a card of no size (e.g. before it is laid out): a rectangle of no
        // width or height is not valid for the rounded rectangles
        if this.Width > 1 && this.Height > 1 then
            g.SmoothingMode <- Drawing2D.SmoothingMode.AntiAlias
            let r = Rectangle(0, 0, this.Width - 1, this.Height - 1)
            let corner = Size(this.LogicalToDeviceUnits(8), this.LogicalToDeviceUnits(8))
            use fill = new SolidBrush(this.BackColor)
            g.FillRoundedRectangle(fill, r, corner)
            use frame = new Pen(Card.FrameColor)
            g.DrawRoundedRectangle(frame, r, corner)

// Whether a text has the query of the search of the dialog (not empty, trimmed): in any case, full
// or half width, hiragana or katakana (あくせる finds アクセルテーブル)
let internal searchMatches (query: string) (text: string) =
    let options =
        Globalization.CompareOptions.IgnoreCase ||| Globalization.CompareOptions.IgnoreWidth
        ||| Globalization.CompareOptions.IgnoreKanaType
    Globalization.CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, query, options) >= 0

// A control of a page shown or hidden (SearchPage): set only when it changes. Its Visible cannot
// tell: false for all the controls of a page not shown.
type internal PageRow(c: Control) =
    let mutable shown = true
    member _.Show (b: bool) =
        if b <> shown then
            shown <- b
            c.Visible <- b

// What the search of the dialog finds, shown or hidden as one: the rows of a setting (its card, its
// state under it) or of a list (its heading, the list and its buttons). Words: its texts as given to
// SettingsPage (English, converted when they are searched: the labels have the line breaks of
// wrapBalanced); Keys: its names in the properties file.
type internal SearchEntry() =
    member val Rows = ResizeArray<PageRow>()
    member val Words = ResizeArray<string>()
    member val Keys = ResizeArray<string>()
    // Whether it has a use with the other settings of its page (shownIf of the Add methods), and its
    // controls that have one only with it (e.g. the keys of the keyboard trigger while it is on):
    // else not shown
    member val Used: unit -> bool = (fun () -> true) with get, set
    member val Parts = ResizeArray<PageRow * (unit -> bool)>()
    // Set by the search: whether it is one of those shown, and whether it was found itself (not only
    // the name of its page): shown then also without a use (disabled), as it was looked for
    member val Listed = true with get, set
    member val Found = false with get, set

    member this.Shown = this.Listed && (this.Found || this.Used())

// The entries of a page, and the spaces between the groups of its settings (AddGap), each with the
// index of the entry after it. Its notes on no setting alone (AddNote) are not in it: always shown.
type internal SearchPage() =
    member val Entries = ResizeArray<SearchEntry>()
    member val Gaps = ResizeArray<PageRow * int>()
    // Those of the settings of an item of a list (AddList: details), in a row of the entry of the list:
    // not found by the search one by one, shown with the list by their own uses
    member val Inner = ResizeArray<SearchPage>()

    // Shows the entries that have a use or were found, and the others not. A space only between two
    // groups shown (before what follows the last entry, e.g. a note: after a group shown), none
    // while the search shows some of the entries only.
    member this.ShowUsed () =
        for page in this.Inner do page.ShowUsed()
        let shown = [| for e in this.Entries -> e.Shown |]
        // A row of several entries (AddStatus) is shown with any of them
        let rows = Collections.Generic.HashSet<PageRow>(HashIdentity.Reference)
        Seq.iter2 (fun (e: SearchEntry) b -> if b then rows.UnionWith e.Rows) this.Entries shown
        for e in this.Entries do
            for row in e.Rows do row.Show(rows.Contains row)
            for part, used in e.Parts do part.Show(e.Found || used())
        let filtered = this.Entries |> Seq.exists (fun e -> not e.Listed)
        // The entry after the last space shown
        let mutable from = 0
        for gap, index in this.Gaps do
            let next = this.Gaps |> Seq.map snd |> Seq.filter (fun i -> i > index) |> Seq.fold min shown.Length
            let anyIn first last = Seq.exists (fun i -> shown.[i]) (seq { first .. last - 1 })
            let b = not filtered && anyIn from index && (index = shown.Length || anyIn index next)
            gap.Show b
            if b then from <- index

    // All of it, e.g. to measure the page at its highest (ShowUsed after)
    member this.ShowAll () =
        for page in this.Inner do page.ShowAll()
        for e in this.Entries do
            for row in e.Rows do row.Show true
            for part, _ in e.Parts do part.Show true
        for gap, _ in this.Gaps do gap.Show true

// A text on one line of width at most: its middle left out (…) if it is longer (e.g. a hardware ID, its
// last part tells the devices of a receiver apart)
let private shortenMiddle (l: Label) (width: int) (text: string) =
    measuring l (TextFormatFlags.NoPrefix ||| TextFormatFlags.SingleLine) (fun measure ->
        let fits (s: string) = (measure s).Width + l.Padding.Horizontal <= width
        let kept (n: int) =
            let head = (n + 1) / 2
            let tail = text.Length - (n - head)
            // Not between the halves of a surrogate pair
            let head = if head > 0 && Char.IsHighSurrogate(text.[head - 1]) then head - 1 else head
            let tail = if tail < text.Length && Char.IsLowSurrogate(text.[tail]) then tail + 1 else tail
            text.Substring(0, head) + "…" + text.Substring(tail)
        if fits text then text
        else
            // The most characters kept that fit
            let mutable lo = 0
            let mutable hi = text.Length
            while hi - lo > 1 do
                let mid = (lo + hi) / 2
                if fits (kept mid) then lo <- mid else hi <- mid
            kept lo)

// A row of a list of switches (SettingsPage.AddSwitches), known by its id: its texts shown as they are
// (already converted). detail: under its name; state: before its switch ("": none)
type SwitchRow = { id: string; name: string; detail: string; state: string; isOn: bool }

// The controls of a row: what shows it, sets its texts and fits them in the width of the page
type private SwitchCard = { card: Card; show: SwitchRow -> unit; retext: unit -> unit; fit: int -> unit }

// The settings of an item of a list (SettingsPage.AddList), in a page under it: title, that of an item
// (from the item and its text in the list), already converted; hint: the text while none or several
// are selected (English); add: adds the settings to the page, those of the item it is given (None
// while they are not shown).
type ListDetails =
    { title: string -> string -> string
      hint: string
      add: SettingsPage -> (unit -> string option) -> unit }

// A page: a card for each setting (Card: its name, its explanation and its controls), notes and
// buttons between them. A change by the user sets the setting and calls changed (changedLater for
// a number); a change by refresh (isRefreshing) does not. isReloading: the settings have been
// loaded (Reload, a switch of the properties): a number being typed is dropped. tip (of the Add
// methods): an English text, converted as the other texts, shown as the explanation of the
// setting in its card; key: the name of the setting in the properties file, the tooltip of the
// card and of its controls (setTip: to find it in the file and the Readme). addFit: what wraps
// the texts of the page at its width (the dialog calls it with the width when it fits the pages).
// search: the entries of the page for the search of the dialog. setSmall: gives a text the size of the
// explanations (the font of the dialog is that of the names and of the controls), at each retext.
// withRefreshing: runs what sets the controls from the settings (isRefreshing meanwhile).
and SettingsPage internal (conv: string -> string, table: TableLayoutPanel, register: Binding -> unit,
                            isRefreshing: unit -> bool, changed: unit -> unit, changedLater: unit -> unit,
                            flushChanged: unit -> unit, setTip: Control -> string option -> string option -> unit,
                            isReloading: unit -> bool, watchTips: Control -> unit, addFit: (int -> unit) -> unit,
                            search: SearchPage, setSmall: Control -> unit,
                            withRefreshing: (unit -> unit) -> unit) =
    let mutable gap = false

    // The entry of the heading just added, for the list under it (AddHeading, AddList): none once a
    // card follows it
    let mutable headed: SearchEntry option = None

    let addEntry (rows: Control list) (words: string list) (key: string option) =
        let e = SearchEntry()
        for row in rows do e.Rows.Add(PageRow row)
        e.Words.AddRange words
        e.Keys.AddRange(Option.toList key)
        search.Entries.Add e
        e

    // The tooltip of the name of the setting alone (its explanation shown in its card)
    let keyTipOn (controls: Control list) (key: string option) =
        key |> Option.iter (fun k -> for c in controls do setTip c None (Some k))

    // The tooltip of the explanation (and of the name of the setting, if any): on a control that
    // does not show it (e.g. a button, a choice of its own)
    let fullTipOn (controls: Control list) (tip: string option) (key: string option) =
        tip |> Option.iter (fun t -> for c in controls do setTip c (Some t) key)

    // A row of the page: across it
    let rec addRow (c: Control) =
        // The space between the groups of settings (AddGap): a row of its own, hidden by the search
        if gap then
            gap <- false
            let space = new Panel(Size = Size(1, GAP), Margin = Padding.Empty)
            addRow space
            // The entry of the row added after it is the next one
            search.Gaps.Add((PageRow space, search.Entries.Count))

        let row = table.RowCount
        table.RowCount <- row + 1
        table.RowStyles.Add(RowStyle(SizeType.AutoSize)) |> ignore
        table.Controls.Add(c, 0, row)
        table.SetColumnSpan(c, table.ColumnCount)

    let label (engText: string) =
        let l = new Label(AutoSize = true, Anchor = AnchorStyles.Left)
        register { refresh = ignore; retext = (fun () -> l.Text <- conv engText) }
        l

    // The explanation of a setting, in gray under its name, smaller than it
    let explanation (engText: string) =
        let l = new Label(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(3, 2, 3, 0),
                          ForeColor = SystemColors.GrayText)
        register {
            refresh = ignore
            retext = (fun () ->
                setSmall l
                l.Text <- conv engText) }
        l

    // A card added to the page (Card): title (the name of the setting, if any) and tip (its
    // explanation) on the left, wrapped to leave the place of right, which is on the right
    // (centered on them); beside after the title, on its line (e.g. check boxes: not beside the
    // explanation, which has the width of the card); below under them (e.g. the choices). indent: an option of the setting
    // above. key: the tooltip of the card and of its texts (keyTipOn: the callers put it on their
    // controls). The tooltips of its disabled controls shown by the card (watchTips). words: its texts
    // that the search finds, with tip (its name, its choices).
    let card (words: string list) (title: Label option) (beside: Control option) (tip: string option) (right: Control option)
             (below: Control option) (indent: bool) (key: string option) =
        let c = new Card(ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                         Anchor = (AnchorStyles.Left ||| AnchorStyles.Right),
                         Padding = Padding(CARD_PADDING - 3, 8, CARD_PADDING, 8),
                         Margin = Padding((if indent then INDENT else 0), 0, 0, 4))
        c.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        c.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        // At each retext (as the tints of the list of the pages)
        register { refresh = ignore; retext = (fun () -> c.BackColor <- Card.Color) }
        let names = Option.toList title |> List.map (fun l -> l :> Control)
        let grays = Option.toList tip |> List.map (fun t -> explanation t :> Control)
        let texts = names @ grays
        c.Names <- names
        c.Grays <- grays
        c.Inputs <- Option.toList right @ Option.toList below
        c.Right <- right
        // The texts one under the other in one cell: a higher right (e.g. a number and its range)
        // does not space them
        let left = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                       FlowDirection = FlowDirection.TopDown, WrapContents = false,
                                       Anchor = AnchorStyles.Left, Margin = Padding.Empty)
        match beside, title with
        | Some b, Some t ->
            let line = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                           WrapContents = false, Margin = Padding.Empty)
            t.Anchor <- AnchorStyles.Left
            b.Anchor <- AnchorStyles.Left
            line.Controls.Add(t)
            line.Controls.Add(b)
            left.Controls.Add(line)
            grays |> List.iter left.Controls.Add
            c.Rows <- [ line ]
            watchTips b
        | _ -> texts |> List.iter left.Controls.Add
        c.Controls.Add(left, 0, 0)
        right |> Option.iter (fun r ->
            r.Anchor <- AnchorStyles.Right
            c.Controls.Add(r, 1, 0))
        below |> Option.iter (fun b ->
            c.Controls.Add(b, 0, 1)
            c.SetColumnSpan(b, 2))
        addFit (fun width ->
            let rightWidth =
                right |> Option.map (fun r -> r.GetPreferredSize(Size.Empty).Width + r.Margin.Horizontal)
                |> Option.defaultValue 0
            let w = width - c.Margin.Horizontal - c.Padding.Horizontal - rightWidth
            // Laid out once, not at each width tried
            c.SuspendLayout()
            left.SuspendLayout()
            try
                for t in texts do wrapBalanced t (w - t.Margin.Horizontal)
            finally
                left.ResumeLayout(true)
                c.ResumeLayout(true))
        keyTipOn (c :> Control :: texts) key
        // The tips of its controls disabled: the mouse on one is seen by its parent, the card or
        // the container of the controls on its right, which stays enabled (e.g. the number box of
        // a card not active, the list of keys while its switch is off)
        watchTips c
        right |> Option.iter watchTips
        addRow c
        addEntry [ c ] (words @ Option.toList tip) key |> ignore
        headed <- None
        c

    // The card just added shown only while the setting has a use with the others of its page (shownIf:
    // e.g. Dragged Lock for a drag trigger), and what is returned: whether it can be changed (also
    // enabled: what does not depend on its page, e.g. a setting of another page). The search shows it
    // also without a use, disabled.
    let usedIf (shownIf: (unit -> bool) option) (enabled: (unit -> bool) option) : unit -> bool =
        shownIf |> Option.iter (fun f -> search.Entries.[search.Entries.Count - 1].Used <- f)
        fun () -> Option.forall (fun f -> f()) shownIf && Option.forall (fun f -> f()) enabled

    // As usedIf, the card active while the setting can be changed
    let activeIf (c: Card) (shownIf: (unit -> bool) option) (enabled: (unit -> bool) option) =
        let usable = usedIf shownIf enabled
        if shownIf.IsSome || enabled.IsSome then
            register { refresh = (fun () -> c.Active <- usable()); retext = ignore }

    // A button on a card: in its color (Card.ButtonColor), set at each retext as that of the card
    let colorOnCard (b: Button) =
        register { refresh = ignore; retext = (fun () -> b.BackColor <- Card.ButtonColor) }

    // The setter of the icon (a stock icon of Windows, none if None) before the text of a label: drawn
    // in its left padding (in the middle of its height), not its Image, drawn inside its padding (over
    // the text)
    let labelIconSetter (l: Label) =
        let mutable image: Image = null
        let mutable shown = false
        let setImage = stockIconSetter l l (fun () -> image) (fun i -> image <- i)
        l.Paint.Add(fun e ->
            if shown && not (isNull image) then
                e.Graphics.DrawImage(image, 0, (l.Height - image.Height) / 2, image.Width, image.Height))
        fun (icon: StockIconId option) ->
            icon |> Option.iter setImage
            shown <- icon.IsSome
            l.Padding <- if shown then Padding(image.Width + l.LogicalToDeviceUnits(4), 0, 0, 0) else Padding.Empty
            l.Invalidate()

    // The buttons of links on a card: their texts and what they do (e.g. open GitHub in the browser)
    let linkButtons (links: (string * (unit -> unit)) list) =
        links |> List.map (fun (engText, onClick) ->
            let b = new DialogButton(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left,
                                     Padding = Padding(8, 2, 8, 2))
            colorOnCard b
            b.Click.Add(fun _ -> onClick ())
            register { refresh = ignore; retext = (fun () -> b.Text <- conv engText) }
            b :> Control)

    // The controls on the right of a card, side by side
    let side (controls: Control list) =
        let panel = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                        WrapContents = false, Margin = Padding.Empty)
        controls |> List.iter panel.Controls.Add
        panel

    let onChange (set: unit -> unit) =
        if not (isRefreshing()) then
            set ()
            changed ()

    // items: the IDs of the choices and their texts (converted, read again at each refresh: they may
    // follow the settings); isCurrent: whether the ID is the setting. widest: the other texts that
    // the items may have (its width does not change with them).
    let comboBoxOf (items: (string * (unit -> string)) list) (widest: unit -> string list)
                   (isCurrent: string -> bool) (set: string -> unit) =
        let ids = items |> List.map fst |> Array.ofList
        let cb = new ComboBox(DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left)
        cb.SelectedIndexChanged.Add(fun _ ->
            if cb.SelectedIndex >= 0 then onChange (fun () -> set ids.[cb.SelectedIndex]))
        register {
            refresh = (fun () ->
                items |> List.iteri (fun i (_, text) ->
                    let text = text()
                    if i < cb.Items.Count && string cb.Items.[i] <> text then cb.Items.[i] <- text)
                cb.SelectedIndex <- Array.tryFindIndex isCurrent ids |> Option.defaultValue -1)
            retext = (fun () ->
                let fill (texts: string list) =
                    cb.Items.Clear()
                    for text in texts do cb.Items.Add(text) |> ignore
                let texts = items |> List.map (fun (_, text) -> text())
                fill (texts @ widest())
                fitComboBox cb
                fill texts) }
        cb

    let comboBox (items: (string * string) list) (isCurrent: string -> bool) (set: string -> unit) =
        comboBoxOf (items |> List.map (fun (id, engText) -> id, (fun () -> conv engText))) (fun () -> []) isCurrent set

    // Sets the font of c, scale times as large as that of the page (style), made at retext (at the DPI
    // of the dialog) when its size changes. The fonts made are disposed with c only: one replaced was
    // still used by it (measured with a disposed font, "Parameter is not valid").
    let fontSetter (c: Control) (scale: float32) (style: FontStyle) =
        let fonts = ResizeArray<Font>()
        c.Disposed.Add(fun _ -> for f in fonts do f.Dispose())
        fun () ->
            let size = table.Font.Size * scale
            if fonts.Count = 0 || fonts.[fonts.Count - 1].Size <> size then
                fonts.Add(new Font(table.Font.FontFamily, size, style, table.Font.Unit))
                c.Font <- fonts.[fonts.Count - 1]

    // toggle: drawn as a switch (an on/off setting, as in the settings of Windows), not as a check
    // box (one of several choices, e.g. the modifier keys). The switch is drawn with the modern
    // styles only (isModernStyles): a check box with the classic ones. A switch has no text: its
    // card shows the name (engText, its accessible name). The switch is drawn as large as its font
    // (28 x 14 with a font of 9 points at 96 DPI): its font is larger, as large as the switches of
    // Windows (40 x 20), made from that of the page at retext (at the DPI of the dialog) when its size
    // changes (fontSetter). byUser: called with what the user checked (not by refresh).
    // register: that of the page, or of a row made later (AddSwitches).
    let makeCheckBoxWith (register: Binding -> unit) (toggle: bool) (engText: string) (get: unit -> bool)
                         (byUser: bool -> unit) =
        let switch = toggle && isModernStyles()
        // Drawn by W10Wheel until the runtime draws it as Windows 11 (SwitchBox; to go back: a
        // CheckBox with Appearance.ToggleSwitch)
        let cb = if switch then new SwitchBox.SwitchBox() :> CheckBox else new CheckBox()
        cb.AutoSize <- true
        cb.Anchor <- AnchorStyles.Left
        let setFont = fontSetter cb 1.2f table.Font.Style
        cb.CheckedChanged.Add(fun _ -> if not (isRefreshing()) then byUser cb.Checked)
        register {
            refresh = (fun () -> cb.Checked <- get())
            retext = (fun () ->
                if switch then setFont ()
                if toggle then cb.AccessibleName <- conv engText else cb.Text <- conv engText) }
        cb

    let makeCheckBox = makeCheckBoxWith register

    // A check box (or a switch) of a setting: set, then changed
    let checkBox (toggle: bool) (engText: string) (get: unit -> bool) (set: bool -> unit) =
        makeCheckBox toggle engText get (fun b -> onChange (fun () -> set b))

    // A note of the page (noteRow), where the texts of the cards start (indent: of the indented
    // cards), wrapped at the width of the page. Its row returned (see SearchEntry).
    let addNote (getNote: unit -> (NoteKind * string) option) (indent: bool) =
        let row, binding, wrap = noteRow setSmall getNote
        row.Margin <- Padding((if indent then INDENT else 0) + CARD_PADDING, 0, 3, 4)
        register binding
        addFit wrap
        addRow row
        row

    // A setting (main: its control, e.g. a switch) with the control of a choice of it (input), shown
    // while it has a use (choiceShown, e.g. the switch is on): main on the right of the name and the
    // explanation, input on a line under them after choiceText, its name (as in the settings of
    // Windows: the explanation as wide as the card, not beside input). value: what input is set to, if
    // it does not show it, before it. choices: their texts, for the search. choiceEnabled: whether input
    // can be changed; None: as main, while it has a use. enabled, shownIf: as AddCheck.
    let choiceWith (engText: string) (main: Control) (choiceText: string) (choices: string list)
                   (value: Label option) (input: Control) (choiceShown: unit -> bool)
                   (choiceEnabled: (unit -> bool) option) (enabled: (unit -> bool) option)
                   (shownIf: (unit -> bool) option) (tip: string option) (key: string option) =
        input.Anchor <- AnchorStyles.Right
        let choice = label choiceText
        let row = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3,
                                       Anchor = (AnchorStyles.Left ||| AnchorStyles.Right), Margin = Padding(0, 6, 0, 0))
        row.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        row.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        row.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        row.Controls.Add(choice, 0, 0)
        value |> Option.iter (fun v -> row.Controls.Add(v, 1, 0))
        row.Controls.Add(input, 2, 0)
        let words = engText :: choiceText :: choices
        let c = card words (Some(label engText)) None tip (Some main) (Some row) false key
        search.Entries.[search.Entries.Count - 1].Parts.Add((PageRow row, choiceShown))
        let usable = usedIf shownIf enabled
        // The control enabled by refresh (while it has a use: the search shows it also when it has
        // none), its name grayed with it: the row not disabled (a disabled label is unreadable in the
        // dark mode)
        c.Inputs <- [ main ]
        c.Rows <- [ row ]
        watchTips row
        register {
            refresh = (fun () ->
                let b = usable()
                c.Active <- b
                input.Enabled <- (match choiceEnabled with Some f -> f() | None -> b && choiceShown())
                for l in choice :: Option.toList value do
                    l.ForeColor <- (if input.Enabled then Color.Empty else SystemColors.GrayText))
            retext = ignore }
        keyTipOn ([ main; input; choice ] @ (Option.toList value |> List.map (fun v -> v :> Control))) key

    // A switch with the control of its choice (choiceWith), shown while it is on (e.g. the keyboard
    // trigger and its key)
    let switchWith (engText: string) (get: unit -> bool) (set: bool -> unit) (choiceText: string) (choices: string list)
                   (value: Label option) (input: Control) (choiceShown: (unit -> bool) option)
                   (choiceEnabled: (unit -> bool) option) (enabled: (unit -> bool) option)
                   (shownIf: (unit -> bool) option) (tip: string option) (key: string option) =
        let check = checkBox true engText get set
        let isOn () = check.Checked
        choiceWith engText check choiceText choices value input (defaultArg choiceShown isOn) choiceEnabled
                   enabled shownIf tip key

    // A slider (SliderBox) of a number from low to up by step, by its name engText, and its number with
    // its unit (e.g. %), to be shown before it: for a number that means little by itself (e.g. a
    // strength, a volume). For the others:
    // AddNumber. chosen: called when the user has chosen a number, at each change by the keys or the
    // wheel, but once at the end of a drag (e.g. to play it).
    let slider (engText: string) (low: int) (up: int) (step: int) (unit: string)
               (get: unit -> int) (set: int -> unit) (chosen: unit -> unit) =
        let s = new SliderBox.SliderBox(low, up, step, Anchor = AnchorStyles.Right)
        let value = new Label(AutoSize = true, Anchor = AnchorStyles.Right, TextAlign = ContentAlignment.MiddleRight)
        let textOf (n: int) = string n + unit
        let showValue () = value.Text <- textOf s.Value
        s.ValueChanged.Add(fun _ ->
            showValue ()
            // Applied at once, stored a little later: a drag changes it many times (as AddNumber)
            if not (isRefreshing()) then
                set s.Value
                changedLater ()
                if not s.Dragging then chosen ())
        s.DragEnded.Add chosen
        register {
            refresh = (fun () ->
                s.Value <- Math.Clamp(get(), low, up)
                showValue ())
            retext = (fun () ->
                // Else its name would be the label before it: the number
                s.AccessibleName <- conv engText
                // As wide as the widest number: the texts beside it keep their place
                value.MinimumSize <- Size.Empty
                value.Text <- textOf up
                value.MinimumSize <- Size(value.GetPreferredSize(Size.Empty).Width, 0)
                showValue ()) }
        s, value

    member _.AddGap () =
        gap <- true

    // A heading at the top of the page, larger and bold (e.g. what a list of programs is for, to
    // tell the pages of the lists apart). Its font made from that of the page at retext (at the DPI
    // of the dialog: fontSetter). tip: its explanation under it, wrapped at the width of the page.
    member _.AddHeading (engText: string, ?tip: string) =
        let l = new Label(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(3, 0, 3, 6))
        let setFont = fontSetter l 1.3f FontStyle.Bold
        register {
            refresh = ignore
            retext = (fun () ->
                setFont ()
                l.Text <- conv engText) }
        addRow l
        let entry = addEntry [ l ] (engText :: Option.toList tip) None
        headed <- Some entry
        tip |> Option.iter (fun t ->
            let e = explanation t
            e.Margin <- Padding(3, 0, 3, 8)
            addFit (fun width -> wrapBalanced e (width - e.Margin.Horizontal))
            addRow e
            entry.Rows.Add(PageRow e))

    // A title in the page, larger and bold, on one line (its end left out if it is longer than it). getText:
    // the text, already converted, that follows the settings. Returns what shows it again alone.
    member _.AddTitle (getText: unit -> string): unit -> unit =
        let l = new Label(AutoSize = false, AutoEllipsis = true, UseMnemonic = false,
                          Anchor = (AnchorStyles.Left ||| AnchorStyles.Right), Margin = Padding(3, 0, 3, 6))
        let setFont = fontSetter l 1.2f FontStyle.Bold
        let showText () = l.Text <- getText ()
        register {
            refresh = showText
            retext = (fun () ->
                setFont ()
                l.Height <- l.PreferredHeight) }
        addRow l
        addEntry [ l ] [] None |> ignore
        showText

    // An on/off setting: a switch in its card. shownIf: whether it has a use with the other settings
    // of its page (e.g. Dragged Lock for a drag trigger only), else its card is not shown; enabled:
    // whether it can be changed, for a reason not on its page (e.g. a setting of another page), else
    // its card is grayed, a text of the page telling why; indent: an option of the setting above
    // (e.g. of the mouse trigger).
    member _.AddCheck (engText: string, get: unit -> bool, set: bool -> unit, ?enabled: unit -> bool,
                       ?shownIf: unit -> bool, ?indent: bool, ?tip: string, ?key: string) =
        let cb = checkBox true engText get set
        let c = card [ engText ] (Some(label engText)) None tip (Some cb) None (defaultArg indent false) key
        activeIf c shownIf enabled
        keyTipOn [cb] key

    // A switch of an action, not of a setting (e.g. the auto start, registered when it is turned
    // on): get, what it shows (e.g. registered); toggled, called with what the user turned it to
    // (nothing stored, changed not called: the action refreshes the dialog when it is done).
    // enabled: of the switch only, as the button of AddButton (its explanation stays readable).
    member _.AddSwitch (engText: string, get: unit -> bool, toggled: bool -> unit, ?enabled: unit -> bool,
                        ?tip: string) =
        let sw =
            makeCheckBox true engText get (fun on ->
                // A number waiting to be stored first, as the buttons of the dialog do
                flushChanged ()
                toggled on)
        card [ engText ] (Some(label engText)) None tip (Some sw) None false None |> ignore
        enabled |> Option.iter (fun f -> register { refresh = (fun () -> sw.Enabled <- f()); retext = ignore })

    // Check boxes side by side after labelText, on its line in its card (e.g. the modifier keys of
    // the drag triggers; the explanation under them as wide as the card): each its text, how it is
    // read and set. enabled, shownIf, indent: as AddCheck.
    member _.AddChecks (labelText: string, checks: (string * (unit -> bool) * (bool -> unit)) list,
                        ?enabled: unit -> bool, ?shownIf: unit -> bool, ?indent: bool, ?tip: string, ?key: string) =
        let made = [ for (engText, get, set) in checks -> checkBox false engText get set :> Control ]
        let boxes = side made
        // Apart from the name as the boxes are from each other
        boxes.Margin <- Padding(12, 0, 0, 0)
        let words = labelText :: [ for (engText, _, _) in checks -> engText ]
        let c = card words (Some(label labelText)) (Some boxes) tip None None (defaultArg indent false) key
        c.Inputs <- made
        activeIf c shownIf enabled
        keyTipOn made key

    // A switch with the ComboBox of its choice (switchWith)
    member _.AddCheckComboBox (engText: string, get: unit -> bool, set: bool -> unit, choiceText: string,
                               items: (string * string) list, isCurrent: string -> bool, setItem: string -> unit,
                               ?enabled: unit -> bool, ?shownIf: unit -> bool, ?tip: string, ?key: string) =
        let cb = comboBox items isCurrent setItem
        switchWith engText get set choiceText (List.map snd items) None cb None None enabled shownIf tip key

    // A switch with the slider of its number (switchWith, slider). choiceShown, choiceEnabled: whether
    // the number has a use and can be changed, if not only by the switch (choiceWith).
    member _.AddCheckSlider (engText: string, get: unit -> bool, set: bool -> unit, choiceText: string,
                             low: int, up: int, getNumber: unit -> int, setNumber: int -> unit,
                             ?choiceShown: unit -> bool, ?choiceEnabled: unit -> bool,
                             ?enabled: unit -> bool, ?shownIf: unit -> bool, ?tip: string, ?key: string) =
        let s, value = slider choiceText low up 1 "" getNumber setNumber ignore
        switchWith engText get set choiceText [] (Some value) s choiceShown choiceEnabled enabled shownIf tip key

    // A choice whose texts follow the settings (items, widest: comboBoxOf). enabled, shownIf: as AddCheck.
    member _.AddChoice (engText: string, items: (string * (unit -> string)) list, widest: unit -> string list,
                        isCurrent: string -> bool, set: string -> unit,
                        ?enabled: unit -> bool, ?shownIf: unit -> bool, ?tip: string, ?key: string) =
        let cb = comboBoxOf items widest isCurrent set
        let c = card [ engText ] (Some(label engText)) None tip (Some cb) None false key
        activeIf c shownIf enabled
        keyTipOn [cb] key

    // As AddChoice, with the slider of a number shown with one of the choices (choiceShown)
    member _.AddChoiceSlider (engText: string, items: (string * (unit -> string)) list, widest: unit -> string list,
                              isCurrent: string -> bool, set: string -> unit,
                              choiceText: string, low: int, up: int, step: int, unit: string,
                              getNumber: unit -> int, setNumber: int -> unit, choiceShown: unit -> bool,
                              ?enabled: unit -> bool, ?shownIf: unit -> bool, ?tip: string, ?key: string) =
        let cb = comboBoxOf items widest isCurrent set
        let s, value = slider engText low up step unit getNumber setNumber ignore
        choiceWith engText cb choiceText [] (Some value) s choiceShown None enabled shownIf tip key

    // A number set with a slider in its card (slider), by step (1 if none), with its unit (e.g. %).
    // enabled, shownIf: as AddCheck.
    member _.AddSlider (engText: string, low: int, up: int, get: unit -> int, set: int -> unit,
                        ?step: int, ?unit: string, ?chosen: unit -> unit, ?enabled: unit -> bool,
                        ?shownIf: unit -> bool, ?tip: string, ?key: string) =
        let s, value = slider engText low up (defaultArg step 1) (defaultArg unit "") get set (defaultArg chosen ignore)
        let c = card [ engText ] (Some(label engText)) None tip (Some(side [ value; s ])) None false key
        // Not active: the slider disabled, its number grayed as the name
        c.Inputs <- [ s ]
        c.Names <- c.Names @ [ value ]
        activeIf c shownIf enabled
        keyTipOn [ s; value ] key

    // A button of an action (e.g. Restart as administrator) in a card, with its explanation (tip),
    // and an icon before its text (a stock icon of Windows, sized as the icons of the notes: also on
    // a display of another DPI). enabled: as AddCheck (e.g. not while the action is in progress),
    // the button only; shownIf: as AddCheck; indent: as AddCheck (e.g. an action of the choice above). warning: the name
    // of the card, after the warning icon (what the button is for, e.g. not running as
    // administrator), as it is while the button is disabled. links: more buttons after it, as those of
    // AddInfo. result: what the action has come to (its icon if any and its text, already converted;
    // None if none), not with warning: in place of the explanation, bold and larger: seen when it comes.
    // key: as AddCheck (e.g. the settings that the action makes).
    member _.AddButton (engText: string, onClick: unit -> unit, ?icon: StockIconId, ?enabled: unit -> bool,
                        ?shownIf: unit -> bool, ?tip: string, ?indent: bool, ?warning: string,
                        ?links: (string * (unit -> unit)) list,
                        ?result: unit -> (StockIconId option * string) option, ?key: string) =
        // GrowAndShrink: GrowOnly kept a size scaled twice with an image (twice as high at 175%)
        let b = new DialogButton(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left,
                                 TextImageRelation = TextImageRelation.ImageBeforeText, Padding = Padding(8, 2, 8, 2))
        colorOnCard b
        let setIcon = stockIconSetter b b (fun () -> b.Image) (fun i -> b.Image <- i)
        // A number waiting to be stored first, as the buttons of the dialog do
        b.Click.Add(fun _ ->
            flushChanged ()
            onClick ())
        register {
            refresh = ignore
            retext = (fun () ->
                b.Text <- conv engText
                icon |> Option.iter setIcon) }
        let title =
            match warning, result with
            | Some engText, _ ->
                let l = label engText
                let setIcon = labelIconSetter l
                register { refresh = ignore; retext = (fun () -> setIcon (Some StockIconId.Warning)) }
                Some l
            | None, Some _ -> Some(new Label(AutoSize = true, Anchor = AnchorStyles.Left, Visible = false))
            | None, None -> None
        let links = defaultArg links []
        let right = if links.IsEmpty then b :> Control else side (b :: linkButtons links) :> Control
        let words = engText :: List.map fst links @ Option.toList warning
        let c = card words title None tip (Some right) None (defaultArg indent false) key
        match warning, result, title with
        | None, Some get, Some l ->
            let setFont = fontSetter l 1.2f FontStyle.Bold
            let setIcon = labelIconSetter l
            let show () =
                let r = get()
                r |> Option.iter (fun (icon, text) ->
                    l.Text <- text
                    setIcon icon)
                l.Visible <- r.IsSome
                for t in c.Grays do t.Visible <- r.IsNone
            register {
                refresh = show
                retext = (fun () ->
                    setFont ()
                    show ()) }
        | _ -> ()
        let usable = usedIf shownIf enabled
        register { refresh = (fun () -> b.Enabled <- usable()); retext = ignore }
        keyTipOn [b] key

    // A card of facts (e.g. About): its heading (bold, larger: fontSetter), then each name
    // (converted, in gray) and its value (read when the texts are set, e.g. Yes or No in the
    // language). links: the texts of buttons on its right and what they do (e.g. open GitHub in the
    // browser).
    member _.AddInfo (heading: string, rows: (string * (unit -> string)) list,
                      ?links: (string * (unit -> unit)) list) =
        let title = label heading
        let setFont = fontSetter title 1.2f FontStyle.Bold
        register { refresh = ignore; retext = setFont }
        let grid = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2,
                                        Margin = Padding(0, 6, 0, 0))
        rows |> List.iteri (fun i (name, value) ->
            let n = new Label(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(3, 2, 24, 2),
                              ForeColor = SystemColors.GrayText)
            let v = new Label(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(3, 2, 3, 2))
            register {
                refresh = ignore
                retext = (fun () ->
                    n.Text <- conv name
                    v.Text <- value ()) }
            grid.Controls.Add(n, 0, i)
            grid.Controls.Add(v, 1, i))
        let buttons = linkButtons (defaultArg links [])
        let right = if buttons.IsEmpty then None else Some(side buttons :> Control)
        let words = heading :: List.map fst rows @ List.map fst (defaultArg links [])
        card words (Some title) None None right (Some grid) false None |> ignore

    // A short note (e.g. what a setting of the page depends on): Info if no kind
    member _.AddNote (engText: string, ?kind: NoteKind) =
        let kind = defaultArg kind NoteKind.Info
        addNote (fun () -> Some(kind, conv engText)) false |> ignore

    // A note that follows the settings (getNote: its kind and its text, already converted; None if
    // none): e.g. the state of the custom table. indent: as AddCheck. ofPage: of the page (e.g.
    // scrolling disabled), else of the setting above it, shown with it and found with it by the search;
    // settings: of how many above it (1 if none), shown with any of them. shownIf: of the page, shown
    // only then.
    member _.AddStatus (getNote: unit -> (NoteKind * string) option, ?indent: bool, ?ofPage: bool, ?settings: int,
                        ?shownIf: unit -> bool) =
        let note = addNote getNote (defaultArg indent false)
        let row = PageRow note
        if shownIf.IsSome then
            (addEntry [ note ] [] None).Used <- shownIf.Value
        elif not (defaultArg ofPage false) then
            // One row in all of them: it knows whether it is shown
            let entries = search.Entries
            for i in max 0 (entries.Count - defaultArg settings 1) .. entries.Count - 1 do
                entries.[i].Rows.Add row

    // A number in its card, its range under it. A number out of its range cannot be entered
    // (NumericUpDown keeps it in the range). enabled, shownIf: as AddCheck; unit: shown after the range (e.g.
    // ms).
    member _.AddNumber (name: string, low: int, up: int, get: unit -> int, set: int -> unit, ?enabled: unit -> bool,
                        ?shownIf: unit -> bool, ?unit: string, ?tip: string, ?key: string) =
        // Wider in the modern styles: their up and down buttons are side by side (at 96 DPI, scaled
        // with the dialog)
        let n = new NumericUpDown(Minimum = decimal low, Maximum = decimal up,
                                  Width = (if isModernStyles() then 90 else 70),
                                  Anchor = AnchorStyles.Left, TextAlign = HorizontalAlignment.Right)
        // The value last shown (set by refresh or by the user): reading n.Value would also take a
        // number being typed
        let mutable shown = Int32.MinValue
        // As NumericUpDown shows a number (no decimals, no thousands separator)
        let numberText (v: int) = (decimal v).ToString("F0", Globalization.CultureInfo.CurrentCulture)
        n.ValueChanged.Add(fun _ ->
            shown <- int n.Value
            // Applied at once, stored a little later: holding a button or turning the wheel on the
            // box changes it many times
            if not (isRefreshing()) then
                set shown
                changedLater ())
        register {
            refresh = (fun () ->
                let v = Math.Clamp(get(), low, up)
                // Only if the setting has changed, or the settings have been loaded (Reload,
                // --sendReloadProp: the file is taken, even if its number is the same), or the box
                // has been emptied (not while it is typed in): a number being typed is dropped
                // first (reading Value takes it, while refreshing: not set), or setting Value would
                // parse and keep it. Otherwise it is left as typed, to be set when it is entered.
                if v <> shown || isReloading() || (String.IsNullOrWhiteSpace(n.Text) && not n.ContainsFocus) then
                    n.Value |> ignore
                    n.Value <- decimal v
                    shown <- v
                    // The text too: an emptied box keeps it if the value does not change
                    if n.Text <> numberText v then n.Text <- numberText v)
            retext = ignore }
        // Left empty: the number shown again (else it stays empty, the setting unchanged)
        n.Leave.Add(fun _ -> if String.IsNullOrWhiteSpace(n.Text) then n.Text <- numberText shown)

        let rangeText =
            match unit with
            | Some u -> sprintf "%d - %d %s" low up u
            | None -> sprintf "%d - %d" low up
        // Both centered (Anchor None): the range may be wider than the box (e.g. with ms)
        n.Anchor <- AnchorStyles.None
        let range = new Label(AutoSize = true, Anchor = AnchorStyles.None, Text = rangeText,
                              ForeColor = SystemColors.GrayText)
        register { refresh = ignore; retext = (fun () -> setSmall range) }
        let right = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
                                         Margin = Padding.Empty)
        right.Controls.Add(n, 0, 0)
        right.Controls.Add(range, 0, 1)
        let c = card [ name ] (Some(label name)) None tip (Some right) None false key
        // Not active: the box disabled, its range grayed as the explanation
        c.Inputs <- [ n ]
        c.Grays <- c.Grays @ [ range ]
        activeIf c shownIf enabled
        keyTipOn [n] key

    // items: the IDs of the choices and their texts; isCurrent: whether the ID is the setting
    member _.AddComboBox (engText: string, items: (string * string) list, isCurrent: string -> bool, set: string -> unit,
                          ?tip: string, ?key: string) =
        let cb = comboBox items isCurrent set
        card (engText :: List.map snd items) (Some(label engText)) None tip (Some cb) None false key |> ignore
        keyTipOn [cb] key

    // A list of items (e.g. the entries of the excluded programs) with the Add buttons and Remove
    // under it. get: the items; set: the items as they are to be (a change by the user). adds: the
    // text of each Add button and its ask: the items to add (e.g. chosen in a file dialog), none if
    // canceled; they are selected once added. Remove (or the Delete key) removes the selected
    // items. describe: an item as it is shown, and whether it is found (else it is gray after a
    // warning icon, e.g. an uninstalled program), looked up when the items change, and again when
    // the list is shown (its page, or the dialog shown again: a program may have been uninstalled
    // meanwhile). It is called for each item on a thread of its own (STA, for the shell), not to
    // stop the dialog (e.g. File.Exists waiting for a network share that does not answer), nor the
    // other items (up to 4 at a time, the others waiting): each is shown once looked up, meanwhile
    // as it was, or as it is written and found. An item still being looked up (or waiting) is not
    // looked up again. A long item scrolls horizontally: the list keeps its width (that of the page).
    // No card: its explanation is that of the heading of the page (AddHeading). missingNote: what the
    // warning icon means, under the list while some items are not found. details: the settings of an
    // item, under the list while one is selected (ListDetails).
    member _.AddList (get: unit -> string[], set: string[] -> unit, adds: (string * (unit -> string[])) list,
                      removeText: string, describe: string -> string * bool, ?key: string, ?missingNote: string,
                      ?details: ListDetails) =
        // One column with no header: the items not found in gray after a warning icon. A key typed
        // selects an item by its text shown now (the search of the list, on the texts of its items).
        let lv = new ListView(View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true,
                              MultiSelect = true, HideSelection = false, Height = 200,
                              Anchor = (AnchorStyles.Left ||| AnchorStyles.Right))
        let column = lv.Columns.Add("")
        // The items shown (set by refresh), and their texts and whether they are found
        let mutable shown: string[] = [||]
        let mutable described: (string * bool)[] = [||]
        let addButtons =
            adds |> List.map (fun (text, ask) ->
                text, ask, new DialogButton(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(0, 0, 6, 0)))
        let remove = new DialogButton(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(0),
                                      Enabled = false)  // Nothing selected: also when there is no item (never shown)
        let buttons = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                          WrapContents = false, Anchor = AnchorStyles.Left, Margin = Padding(3, 3, 3, 3))
        for (_, _, add) in addButtons do buttons.Controls.Add(add)
        buttons.Controls.Add(remove)

        // The warning icon of the items not found (the stock icon, as on the notes), as high as the
        // text. The list has the icons only while some are not found: with them, the texts of all the
        // items start after the place of an icon (else at the left of the list). Else an image list
        // of no image, 1 pixel wide: once it has had icons, a list view keeps their place when its
        // image list is removed (it takes the size of another one).
        let images = new ImageList(ColorDepth = ColorDepth.Depth32Bit)
        let noIcons = new ImageList(ImageSize = Size(1, 1))
        lv.SmallImageList <- noIcons
        lv.Disposed.Add(fun _ ->
            images.Dispose()
            noIcons.Dispose())
        // A list view shows 259 characters of a text: a longer one (e.g. a path) shown with its middle
        // left out (…), its end shown (e.g. the file name)
        let MAX_SHOWN = 259
        let shownText (text: string) =
            if text.Length <= MAX_SHOWN then text
            else
                // Not between the halves of a surrogate pair
                let head = if Char.IsHighSurrogate(text.[99]) then 99 else 100
                let tail = text.Length - (MAX_SHOWN - 1 - head)
                let tail = if Char.IsLowSurrogate(text.[tail]) then tail + 1 else tail
                text.Substring(0, head) + "…" + text.Substring(tail)
        let setRow (row: ListViewItem) (text: string, found: bool) =
            let image, color = if found then -1, lv.ForeColor else 0, SystemColors.GrayText
            let text = shownText text
            if row.Text <> text then row.Text <- text
            if row.ImageIndex <> image then row.ImageIndex <- image
            if row.ForeColor <> color then row.ForeColor <- color

        let missing =
            missingNote |> Option.map (fun engText ->
                let row, binding, wrap = noteRow setSmall (fun () -> Some(NoteKind.Plain, conv engText))
                row.Visible <- false
                register binding
                addFit wrap
                row)

        // The column as wide as the longest text (scrolled), at least as the list: the selection is
        // drawn across the list
        let fitColumn () =
            if lv.IsHandleCreated then
                lv.AutoResizeColumn(0, ColumnHeaderAutoResizeStyle.ColumnContent)
            column.Width <- max (if lv.IsHandleCreated then column.Width else 0) lv.ClientSize.Width
        // The icon made again when the font changes (another DPI), and the column fitted. Again at
        // retext (the dialog shown, on its display), and when the vertical scroll bar may have been
        // shown or hidden (the items changed: after EndUpdate).
        let fitList () =
            let height = max 1 (measuring lv TextFormatFlags.Default (fun measure -> (measure "Ag").Height))
            let size = max 8 (height - lv.LogicalToDeviceUnits(2))
            if images.Images.Count = 0 || images.ImageSize.Height <> size then
                use icon = SystemIcons.GetStockIcon(StockIconId.Warning, size)
                images.Images.Clear()
                images.ImageSize <- Size(size, size)
                images.Images.Add(icon)
            let icons = if described |> Array.forall snd then noIcons else images
            if not (obj.ReferenceEquals(lv.SmallImageList, icons)) then lv.SmallImageList <- icons
            missing |> Option.iter (fun row -> row.Visible <- obj.ReferenceEquals(icons, images))
            fitColumn ()
        lv.FontChanged.Add(fun _ -> fitList ())
        // The dialog sized, or the list of the pages wider in another language (the lists laid out
        // after retext): the column left wider than the list showed a scroll bar for nothing. Once the
        // list view has its new size: fitted while it is sized, the scroll bar stayed. Only for a new
        // width of the list, not of the inside of it: the column fitted shows or hides the scroll bars,
        // which change that one (raising SizeChanged too), and it was fitted again without end.
        let mutable fittedWidth = -1
        lv.SizeChanged.Add(fun _ ->
            if lv.IsHandleCreated && lv.Width <> fittedWidth then
                fittedWidth <- lv.Width
                lv.BeginInvoke(Action(fun () -> if not lv.IsDisposed then fitColumn ())) |> ignore)
        // Once the list view has its column and its items (added after HandleCreated is raised)
        lv.HandleCreated.Add(fun _ ->
            lv.BeginInvoke(Action(fun () -> if not lv.IsDisposed then fitList ())) |> ignore)

        let updateRemove () = remove.Enabled <- lv.SelectedIndices.Count > 0
        // The item whose settings are shown (details), None if none or several are selected: set as they
        // are refreshed, so that their controls set the item they show
        let mutable chosen: string option = None
        let choose () =
            chosen <- if lv.SelectedIndices.Count = 1 then Array.tryItem lv.SelectedIndices.[0] shown else None
        let mutable showDetails: unit -> unit = ignore
        let mutable showTitle: unit -> unit = ignore
        // New items, as they are described: none selected
        let showDescribed (texts: (string * bool)[]) =
            described <- texts
            lv.BeginUpdate()
            try
                lv.Items.Clear()
                lv.Items.AddRange(texts |> Array.map (fun text -> let row = ListViewItem() in setRow row text; row))
            finally
                lv.EndUpdate()
            fitList ()
            updateRemove ()

        // An item looked up: shown where it is still (the items may have changed meanwhile), its row
        // changed in place (the list is not made again: its selection, its focus and its scroll are
        // kept)
        let showLookedUp (item: string) (text: string * bool) =
            if not lv.IsDisposed then
                let texts = Array.zip shown described |> Array.map (fun (i, t) -> if i = item then text else t)
                if texts <> described then
                    described <- texts
                    texts |> Array.iteri (fun i t -> if i < lv.Items.Count then setRow lv.Items.[i] t)
                    fitList ()
                    // The title of the details alone (the selection has not changed): refreshed too, a
                    // choice open would lose the item highlighted in its list
                    if chosen = Some item then showTitle ()

        // The items being looked up or waiting for it, those waiting, and how many threads look
        // up (only read and changed on the UI thread): a thread for each item (one that does not
        // return keeps its own), at most MAX_LOOKUPS at a time
        let MAX_LOOKUPS = 4
        let lookingUp = Collections.Generic.HashSet<string>()
        let waiting = Collections.Generic.Queue<string>()
        let mutable running = 0
        let rec startLookups (ui: Threading.SynchronizationContext) =
            // None once the list is disposed (with the dialog)
            while running < MAX_LOOKUPS && waiting.Count > 0 && not lv.IsDisposed do
                let item = waiting.Dequeue()
                // Removed meanwhile: not looked up
                if not (Array.contains item shown) then
                    lookingUp.Remove(item) |> ignore
                else
                    running <- running + 1
                    let t = Threading.Thread((fun () ->
                        let text = try Some(describe item) with e -> Diagnostics.Debug.WriteLine("describe: " + e.Message); None
                        ui.Post((fun _ ->
                            running <- running - 1
                            lookingUp.Remove(item) |> ignore
                            text |> Option.iter (showLookedUp item)
                            startLookups ui), null)),
                        IsBackground = true, Name = "Describe item")
                    t.SetApartmentState(Threading.ApartmentState.STA)
                    t.Start()
        let describeLater () =
            // Null in the tests (no message loop): then not looked up
            let ui = Threading.SynchronizationContext.Current
            if not (isNull ui) then
                for item in Array.distinct shown do
                    if lookingUp.Add(item) then waiting.Enqueue(item)
                startLookups ui

        let show (items: string[]) =
            // An item already shown keeps its text until it is looked up again
            let known = Collections.Generic.Dictionary<string, string * bool>()
            Array.zip shown described |> Array.iter (fun (item, text) -> known.[item] <- text)
            shown <- items
            showDescribed (items |> Array.map (fun item ->
                match known.TryGetValue(item) with
                | true, text -> text
                | _ -> (item, true)))
            describeLater ()

        // The details once a click or a key is handled (posted): another item selected, the one before is
        // first unselected (none selected, for a moment)
        let mutable detailsLater = false
        let showDetailsLater () =
            if details.IsSome && lv.IsHandleCreated && not detailsLater then
                detailsLater <- true
                lv.BeginInvoke(Action(fun () ->
                    detailsLater <- false
                    if not lv.IsDisposed then showDetails ())) |> ignore
        lv.SelectedIndexChanged.Add(fun _ ->
            updateRemove ()
            showDetailsLater ())
        // The change shows the items again (changed refreshes the dialog): made again, the list has
        // no selection mark, a Shift selection goes on from the focus
        let setItems (items: string[]) = onChange (fun () -> set items)
        let select (index: int) =
            let row = lv.Items.[index]
            row.Selected <- true
            row.Focused <- true
            row.EnsureVisible()
        let removeSelected () =
            let selected = Collections.Generic.HashSet<int>(lv.SelectedIndices |> Seq.cast<int>)
            if selected.Count > 0 then
                let index = Seq.min selected
                setItems (shown |> Array.indexed |> Array.filter (fun (i, _) -> not (selected.Contains i)) |> Array.map snd)
                // The item after the removed ones selected, as Explorer does: Delete again goes on
                if lv.Items.Count > 0 then select (min index (lv.Items.Count - 1))

        for (_, ask, add) in addButtons do
            add.Click.Add(fun _ ->
                // A number waiting to be stored first, as the buttons of the dialog do
                flushChanged ()
                let added = ask ()
                if added.Length > 0 then
                    let chosen = Collections.Generic.HashSet<string>(added, Apps.entryComparer)
                    setItems (Array.append shown added)
                    // The items chosen selected and shown: the new ones, and those already in the list
                    // (where they were)
                    lv.SelectedItems.Clear()
                    shown |> Array.iteri (fun i item -> if chosen.Contains item then select i)
                    lv.Focus() |> ignore)
        remove.Click.Add(fun _ ->
            flushChanged ()
            removeSelected ()
            lv.Focus() |> ignore)
        lv.KeyDown.Add(fun e ->
            if e.KeyCode = Keys.Delete then
                flushChanged ()
                removeSelected ()
                e.Handled <- true)
        register {
            // Only if they have changed: the selection is kept. The details refreshed after it (their
            // bindings), also if the items have not changed (e.g. their settings: other properties).
            refresh = (fun () ->
                let items = get()
                if items <> shown then show items
                choose ())
            retext = (fun () ->
                for (text, _, add) in addButtons do add.Text <- conv text
                remove.Text <- conv removeText
                fitList ()) }
        keyTipOn [lv] key
        addRow lv
        missing |> Option.iter addRow
        addRow buttons
        // Found with its heading by the search. Not the row of missing: shown by fitList alone.
        let entry = headed |> Option.defaultWith (fun () -> addEntry [] [] None)
        headed <- None
        for row in [ lv :> Control; buttons ] do entry.Rows.Add(PageRow row)
        details |> Option.iter (fun d ->
            // A page in a row of this one: its settings, and a text while no item (or several) is
            // selected. Its uses are its own (SearchPage.Inner): the search shows all the parts of an
            // entry found.
            let panel = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
                                             Anchor = (AnchorStyles.Left ||| AnchorStyles.Right),
                                             Margin = Padding(0, GAP, 0, 0))
            panel.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
            let bindings = ResizeArray<Binding>()
            let innerSearch = SearchPage()
            let inner =
                SettingsPage(conv, panel, (fun b -> bindings.Add b; register b), isRefreshing, changed, changedLater,
                             flushChanged, setTip, isReloading, watchTips, addFit, innerSearch, setSmall, withRefreshing)
            // On one line, its end left out if it is longer
            showTitle <- inner.AddTitle(fun () ->
                match chosen with
                | Some item ->
                    let text = Array.zip shown described |> Array.tryPick (fun (i, (t, _)) -> if i = item then Some t else None)
                    d.title item (defaultArg text item)
                | None -> "")
            d.add inner (fun () -> chosen)
            for e in innerSearch.Entries do
                let used = e.Used
                e.Used <- (fun () -> chosen.IsSome && used())
            inner.AddStatus((fun () -> Some(NoteKind.Plain, conv d.hint)), shownIf = (fun () -> chosen.IsNone))
            search.Inner.Add innerSearch
            addRow panel
            entry.Rows.Add(PageRow panel)
            showDetails <- (fun () ->
                choose ()
                panel.SuspendLayout()
                try
                    withRefreshing (fun () -> for b in bindings do b.refresh())
                    innerSearch.ShowUsed()
                finally
                    panel.ResumeLayout(true)))
        entry.Words.AddRange [ for (text, _) in adds do yield text
                               yield removeText ]
        entry.Keys.AddRange(Option.toList key)

        // The items looked up again when the list is shown
        let describeAgain () = describeLater ()
        lv.VisibleChanged.Add(fun _ -> if lv.Visible then describeAgain ())
        // The dialog shown again (hidden, its pages raise no VisibleChanged): once, the handle may be
        // created again
        let mutable formHooked = false
        lv.HandleCreated.Add(fun _ ->
            let form = lv.FindForm()
            if not formHooked && not (isNull form) then
                formHooked <- true
                // Only if the list is shown (its page): else when its page is shown (VisibleChanged above)
                form.VisibleChanged.Add(fun _ -> if form.Visible && lv.Visible then describeAgain ()))

    // A list of switches, a card for each, that changes while it is shown (e.g. the devices connected):
    // get: its rows, read at each refresh; set: the id of a row and its switch; enabled: whether they
    // can be changed; setShown: called when the list is shown or not any more (its page, the dialog).
    // Found by the search with its heading (AddHeading), not by its rows. Returns what shows it again a
    // little later, once for several calls.
    member _.AddSwitches (get: unit -> SwitchRow[], set: string -> bool -> unit, enabled: unit -> bool,
                          setShown: bool -> unit): unit -> unit =
        let panel = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
                                         Anchor = (AnchorStyles.Left ||| AnchorStyles.Right), Margin = Padding.Empty)
        panel.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        // The texts shortened, whole: as the tooltips of the dialog
        let tips = new ToolTip(AutoPopDelay = 20000, InitialDelay = 500)
        let cards = Collections.Generic.Dictionary<string, SwitchCard>(StringComparer.OrdinalIgnoreCase)
        // The width of the page, once known (addFit)
        let mutable pageWidth = 0

        // Made once the dialog is scaled (its handle created, see showRows): at its DPI
        let makeCard (first: SwitchRow) =
            let scaled (l, t, r, b) =
                let f = panel.FindForm().LogicalToDeviceUnits: int -> int
                Padding(f l, f t, f r, f b)
            let mutable row = first
            let bindings = ResizeArray<Binding>()
            let textLabel margin = new Label(AutoSize = true, UseMnemonic = false, Anchor = AnchorStyles.Left, Margin = scaled margin)
            let name = textLabel (3, 0, 3, 0)
            let detail = textLabel (3, 2, 3, 0)
            let state = textLabel (3, 0, 9, 0)
            let switch = makeCheckBoxWith bindings.Add true "" (fun () -> row.isOn) (fun b -> onChange (fun () -> set row.id b))
            switch.Margin <- scaled (3, 3, 3, 3)
            let right = side [ state; switch ]
            right.Anchor <- AnchorStyles.Right
            let left = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                           FlowDirection = FlowDirection.TopDown, WrapContents = false,
                                           Anchor = AnchorStyles.Left, Margin = Padding.Empty)
            left.Controls.Add(name)
            left.Controls.Add(detail)
            let c = new Card(ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                             Anchor = (AnchorStyles.Left ||| AnchorStyles.Right),
                             Padding = scaled (CARD_PADDING - 3, 8, CARD_PADDING, 8), Margin = scaled (0, 0, 0, 4),
                             Names = [ name ], Grays = [ detail; state ], Inputs = [ switch ])
            c.Right <- Some(right :> Control)
            c.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
            c.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
            c.Controls.Add(left, 0, 0)
            c.Controls.Add(right, 1, 0)
            let fit (width: int) =
                let w = width - c.Margin.Horizontal - c.Padding.Horizontal - right.GetPreferredSize(Size.Empty).Width
                        - right.Margin.Horizontal
                for l, text in [ name, row.name; detail, row.detail ] do
                    let shown = shortenMiddle l (w - l.Margin.Horizontal) text
                    if l.Text <> shown then l.Text <- shown
                    let tip = if shown = text then "" else text
                    if tips.GetToolTip(l) <> tip then tips.SetToolTip(l, tip)
            { card = c
              show = (fun r ->
                  row <- r
                  detail.Visible <- r.detail <> ""
                  state.Visible <- r.state <> ""
                  state.Text <- r.state
                  c.Active <- enabled ()
                  for b in bindings do b.refresh())
              retext = (fun () ->
                  c.BackColor <- Card.Color
                  setSmall detail
                  setSmall state
                  for b in bindings do b.retext()
                  switch.AccessibleName <- (if row.detail = "" then row.name else row.name + ", " + row.detail))
              fit = fit }

        let layingOut (f: unit -> unit) =
            panel.SuspendLayout()
            try f () finally panel.ResumeLayout(true)

        // The cards kept for the rows still there (their focus): the others removed, the new ones added
        let showRows () =
            let form = panel.FindForm()
            if not (isNull form) && form.IsHandleCreated then
                let rows = get ()
                layingOut (fun () ->
                    let ids = Collections.Generic.HashSet<string>(rows |> Array.map (fun r -> r.id), cards.Comparer)
                    for id in Array.ofSeq cards.Keys do
                        if not (ids.Contains id) then
                            let c = cards.[id].card
                            cards.Remove(id) |> ignore
                            panel.Controls.Remove(c)
                            // Later: it may be its switch that is being handled
                            form.BeginInvoke(Action(c.Dispose)) |> ignore
                    rows |> Array.iteri (fun i row ->
                        if not (cards.ContainsKey row.id) then
                            let c = makeCard row
                            cards.[row.id] <- c
                            panel.Controls.Add(c.card)
                        let c = cards.[row.id]
                        if panel.Controls.GetChildIndex(c.card) <> i then panel.Controls.SetChildIndex(c.card, i)
                        c.card.TabIndex <- i
                        c.show row
                        // Its name too (the accessible name of its switch)
                        c.retext ()
                        if pageWidth > 0 then c.fit pageWidth))

        register { refresh = showRows; retext = (fun () -> for c in cards.Values do c.retext ()) }
        addFit (fun width ->
            pageWidth <- width
            layingOut (fun () -> for c in cards.Values do c.fit width))
        addRow panel
        let entry = headed |> Option.defaultWith (fun () -> addEntry [] [] None)
        headed <- None
        entry.Rows.Add(PageRow panel)

        // Not at each call: two devices moved together would show it again without end
        let later = new System.Windows.Forms.Timer(Interval = 100)
        later.Tick.Add(fun _ ->
            later.Stop()
            withRefreshing showRows)

        let mutable isShown = false
        let update (b: bool) =
            if b <> isShown then
                isShown <- b
                setShown b
        // A page hidden, or the dialog, raises no VisibleChanged of what is in it
        let mutable formHooked = false
        let follow () =
            let form = panel.FindForm()
            if not formHooked && not (isNull form) then
                formHooked <- true
                form.VisibleChanged.Add(fun _ -> update (form.Visible && panel.Visible))
            update (panel.Visible && not (isNull form) && form.Visible)
        panel.VisibleChanged.Add(fun _ -> follow ())
        table.VisibleChanged.Add(fun _ -> follow ())
        panel.HandleCreated.Add(fun _ -> follow ())
        panel.Disposed.Add(fun _ ->
            update false
            later.Dispose()
            tips.Dispose())
        fun () -> if not panel.IsDisposed && not later.Enabled then later.Start()

    // A group of its own (one panel): the other radio buttons of the page are not unchecked. In a
    // card, under the explanation (tip). enabled, shownIf: as AddCheck. itemEnabled: whether a choice (its
    // ID) can be chosen (e.g. the custom table only if it is valid). itemTip: the tip and the key of
    // a choice, its tooltip (e.g. the custom table, of another setting).
    member _.AddRadioButtons (items: (string * string) list, isCurrent: string -> bool, set: string -> unit,
                              ?enabled: unit -> bool, ?shownIf: unit -> bool, ?tip: string, ?key: string,
                              ?itemEnabled: string -> bool, ?itemTip: string -> (string * string) option) =
        let panel = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                        FlowDirection = FlowDirection.TopDown, WrapContents = false,
                                        Margin = Padding(0, 4, 0, 0))
        items |> List.iter (fun (id, engText) ->
            let rb = new RadioButton(AutoSize = true)
            rb.CheckedChanged.Add(fun _ -> if rb.Checked then onChange (fun () -> set id))
            register {
                refresh = (fun () ->
                    itemEnabled |> Option.iter (fun f -> rb.Enabled <- f id)
                    rb.Checked <- isCurrent id)
                retext = (fun () -> rb.Text <- conv engText) }
            match itemTip |> Option.bind (fun f -> f id) with
            | Some(t, k) -> fullTipOn [rb] (Some t) (Some k)
            | None -> keyTipOn [rb] key
            panel.Controls.Add(rb))
        // The tip of a choice disabled alone (itemEnabled): the mouse over it is seen by the panel,
        // not by the card
        watchTips panel
        let c = card (List.map snd items) None None tip None (Some panel) false key
        // The tooltips of the choices too
        let entry = search.Entries.[search.Entries.Count - 1]
        for t, k in items |> List.choose (fun (id, _) -> itemTip |> Option.bind (fun f -> f id)) do
            entry.Words.Add t
            entry.Keys.Add k
        activeIf c shownIf enabled

// The settings dialog shown hidden and never activated, for the tests (as RemapForm)
let mutable internal showHiddenForTests = false

// The dialog: the properties at the top (AddPropertiesComboBox, AddPropertiesButton), the pages
// (AddPage) with their list on the left, and Close. Closing hides it: it is made once, and shown
// again (Show), until it is disposed (another is made in another color mode: Ctx.followColorMode).
type SettingsDialog(conv: string -> string) =
    let bindings = ResizeArray<Binding>()
    let mutable refreshing = false
    // Set by RefreshAll: the list of the properties is read again (the files may have been added
    // or deleted), not at every change of a setting
    let mutable readLists = false
    let mutable changed: unit -> unit = (fun () -> ())
    // A change by the user is not stored yet (storeChanged)
    let mutable unstored = false
    // A change of the language waits for its texts to be set (RetextLater)
    let mutable retextWaiting = false
    // Why the changes are not stored (e.g. the properties file could not be written), shown at
    // the bottom instead of the hint that they are (Status)
    let mutable status: unit -> (NoteKind * string) option = (fun () -> None)
    // Called when the dialog is activated (OnActivated)
    let mutable activated: unit -> unit = ignore

    // Called when the dialog is closed (OnClosed)
    let mutable closed: unit -> unit = ignore

    // A number has been changed, to be stored a little later (changedLater)
    let changedTimer = new System.Windows.Forms.Timer(Interval = 300)

    // A change waiting to be stored, dropped by the button being clicked (dropPending): it waits
    // again if RestorePending is called (e.g. Reload could not read the file)
    let mutable dropped = false

    let form = new DialogForm(showHiddenForTests)
    let fonts = DialogFonts(form)
    // The layout is suspended until the first Show: see Show
    let mutable laidOut = false
    // Sized once, when it is first shown (fitPages): then as the user sizes it
    let mutable sized = false
    // Where it is first shown (StartAt), None: centered
    let mutable place: Place option = None
    // The rows across the dialog, the middle one (the list and the pages) taking the rest of its
    // height
    let root = new TableLayoutPanel(ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill, Padding = Padding(8))
    let top = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                  WrapContents = false, Anchor = (AnchorStyles.Left ||| AnchorStyles.Right),
                                  Margin = Padding(3, 3, 3, 8))
    // The pages are chosen in a list on the left (as in the settings of the browsers), and shown
    // on the right, one at a time
    let middle = new TableLayoutPanel(ColumnCount = 2, RowCount = 2, Dock = DockStyle.Fill)
    // The search of the settings, above the list, as wide as its items (fitPages)
    let searchBox = new SearchBox.SearchBox(Anchor = AnchorStyles.Left, Margin = Padding(3, 3, 8, 6))
    let nav = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                  FlowDirection = FlowDirection.TopDown, WrapContents = false,
                                  Anchor = (AnchorStyles.Top ||| AnchorStyles.Left), Margin = Padding(3, 3, 8, 3))
    // The rest of the dialog: a page higher than it scrolls
    let content = new Panel(BackColor = pageColor (), Padding = Padding(12), AutoScroll = true,
                            Dock = DockStyle.Fill)
    let navButtons = ResizeArray<RadioButton>()
    // The names of the pages as given to AddPage (SelectPage)
    let pageNames = ResizeArray<string>()
    let pages = ResizeArray<TableLayoutPanel>()
    let searchPages = ResizeArray<SearchPage>()
    // Shown instead of a page when the search finds nothing
    let nothingFound = new Label(AutoSize = true, Dock = DockStyle.Top, ForeColor = SystemColors.GrayText, Visible = false)
    // The page chosen in the list (or by SelectPage): shown again once the search finds it, or ends.
    // Another may be checked meanwhile by the search (searching).
    let mutable chosenPage = 0
    let mutable searching = false
    let mutable anyFound = true
    // What wraps the texts of each page at its width (SettingsPage: addFit), the width each page was
    // wrapped at (-1: not yet, or its texts may have changed), and the width of the pages
    let fits = ResizeArray<ResizeArray<int -> unit>>()
    let wrappedAt = ResizeArray<int>()
    let mutable wrapWidth = 0
    // The buttons on the left (AddBottomButton, e.g. Reset to defaults), the hint, and Close
    let bottom = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                      ColumnCount = 3, Anchor = (AnchorStyles.Left ||| AnchorStyles.Right))
    let bottomLeft = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                         WrapContents = false, Anchor = AnchorStyles.Left, Margin = Padding(0))
    let closeButton = new DialogButton(AutoSize = true, Anchor = AnchorStyles.Right)

    let register (b: Binding) = bindings.Add b

    // The short explanations of the settings, shown longer than the default (5 s) to be read
    let tips = new ToolTip(AutoPopDelay = 20000, InitialDelay = 500)
    // Also on the controls inside c: a NumericUpDown is covered by its text box and its buttons,
    // which have their own tooltips (and are found under the mouse when it is disabled). engText:
    // the explanation (None: shown in the card); key: the name of the setting in the properties
    // file, on a line of its own after it. tipTexts: the text of each, also while it has
    // none (showTipsOfDisabled).
    let tipTexts = Collections.Generic.Dictionary<Control, string>(HashIdentity.Reference)
    let tipText (c: Control) =
        match tipTexts.TryGetValue c with
        | true, text -> text
        | _ -> ""
    let setTip (c: Control) (engText: string option) (key: string option) =
        register {
            refresh = ignore
            retext = (fun () ->
                let text =
                    match engText, key with
                    | Some t, Some k -> sprintf "%s%s(%s)" (conv t) Environment.NewLine k
                    | Some t, None -> conv t
                    | None, Some k -> k
                    | None, None -> ""
                for c in c :: List.ofSeq (Seq.cast<Control> c.Controls) do
                    tipTexts.[c] <- text
                    tips.SetToolTip(c, text)) }

    // The tooltips of the grayed controls (e.g. Custom Table, the switch of VH Adjuster): a disabled control gets
    // no mouse messages (Windows sends them to its parent, the page), so the ToolTip never shows its
    // text. The page shows it while the mouse is on such a control (also a radio button in a
    // disabled panel). As the ToolTip does: after its delay (InitialDelay, not as soon as the mouse
    // crosses such a control), and not again on the same control after it has gone (AutoPopDelay).
    // Returns what watches a container of the page too (e.g. a card): Windows sends the messages of
    // its disabled controls to it, not to the page. The container has no tip of its own meanwhile: the
    // ToolTip showed it and hid it again and again after a click (the mouse messages are those of the
    // container, but it finds the disabled control under the mouse, not the one whose tip it shows).
    // endTips: what ends it on each page, called with whether always, or only if the control is not shown
    // or disabled any more (refreshed: the mouse may not move).
    let endTips = ResizeArray<bool -> unit>()
    let showTipsOfDisabled (page: Control) : Control -> unit =
        // The control whose tip is shown, or waits for the delay
        let mutable shownFor: Control = null
        let mutable at = Point.Empty
        // Its container, which has no tip meanwhile
        let mutable shownIn: Control = null
        let delay = new System.Windows.Forms.Timer(Interval = tips.InitialDelay)
        let hide () =
            if not (isNull shownFor) then
                delay.Stop()
                tips.Hide(page)
                shownFor <- null
                let source = shownIn
                shownIn <- null
                // Set already if the texts have been set again meanwhile (retext)
                if tips.GetToolTip(source) <> tipText source then tips.SetToolTip(source, tipText source)
        endTips.Add(fun always ->
            if always || (not (isNull shownFor) && (shownFor.Enabled || not shownFor.Visible)) then hide ())
        delay.Tick.Add(fun _ ->
            delay.Stop()
            if not (isNull shownFor) then
                tips.Show(tips.GetToolTip(shownFor), page, at, tips.AutoPopDelay))
        let move (source: Control) (e: MouseEventArgs) =
            // Where the mouse is on the page
            let pt = if obj.ReferenceEquals(source, page) then e.Location
                     else page.PointToClient(source.PointToScreen(e.Location))
            let rec under (c: Control) (pt: Point) =
                // Not a card hidden (by the search, or without a use): it stays where it was
                match c.GetChildAtPoint(pt, GetChildAtPointSkip.Invisible) with
                | null -> c
                | child -> under child (Point(pt.X - child.Left, pt.Y - child.Top))
            let c = under page pt
            // A NumericUpDown is covered by its text box and its buttons: the tip stays from one to
            // the other
            let c = match c.Parent with :? NumericUpDown as n -> n :> Control | _ -> c
            // The outermost disabled control with a tip, up to the page: the controls of a card not
            // active (Card.Active: e.g. a switch, the panel of the choices), else a control disabled
            // alone (e.g. a choice)
            let rec outermost (c: Control) (found: Control) =
                if isNull c || obj.ReferenceEquals(c, page) then found
                else outermost c.Parent (if not c.Enabled && tips.GetToolTip(c) <> "" then c else found)
            let target = outermost c null
            // Where the mouse is when it shows
            at <- Point(pt.X, pt.Y + page.LogicalToDeviceUnits(20))
            if isNull target then hide ()
            elif not (obj.ReferenceEquals(target, shownFor) && obj.ReferenceEquals(source, shownIn)) then
                hide ()
                shownFor <- target
                shownIn <- source
                if tips.GetToolTip(source) <> "" then tips.SetToolTip(source, null)
                delay.Start()
        let watch (source: Control) =
            source.MouseMove.Add(move source)
            // Not if the mouse is already on a control of another container: its leave may come after
            source.MouseLeave.Add(fun _ -> if obj.ReferenceEquals(source, shownIn) then hide ())
        watch page
        // Also when the mouse does not leave the page: another page shown (the arrow keys in the
        // list), the dialog closed (Esc) or another window activated (Alt+Tab). Else the tip stayed
        // on the screen until its AutoPopDelay, and was not shown again on the same control. The
        // dialog hidden does not raise VisibleChanged of its pages (nor Deactivate if it was not
        // active).
        page.VisibleChanged.Add(fun _ -> if not page.Visible then hide ())
        form.VisibleChanged.Add(fun _ -> if not form.Visible then hide ())
        form.Deactivate.Add(fun _ -> hide ())
        // The search may hide the control, its page still shown
        searchBox.TextChanged.Add(fun _ -> hide ())
        page.Disposed.Add(fun _ -> delay.Dispose())
        watch

    // The controls set from the settings do not change them (see SettingsPage.onChange)
    // Also inside another (e.g. an item of a list selected while the dialog is refreshed): refreshing
    // until the outer one ends.
    let withRefreshing f =
        let outer = refreshing
        refreshing <- true
        try f () finally refreshing <- outer

    // The texts of page i wrapped at the width of the pages, if not yet
    let wrapPage (i: int) =
        if wrappedAt.[i] <> wrapWidth then
            for fit in fits.[i] do fit wrapWidth
            wrappedAt.[i] <- wrapWidth

    // The texts of the pages wrapped at the width of the area of the pages (width), with the place
    // of the scroll bar (the same width with it or without it: wrapped, a page may become higher
    // and show it). Their width returned. all: every page (e.g. to measure them), else the page
    // chosen in the list, the others when they are shown (each text wrapped is measured several
    // times: slow for all the pages at each size while the user sizes the dialog). Not by Visible,
    // false for all the pages while the dialog is hidden: its texts are set again before it is shown
    // again (Show), and the page chosen is not chosen again then. changed: the texts may have
    // changed (e.g. another language, the state of the custom table), wrapped again at any width.
    let wrapPages (width: int) (all: bool) (changed: bool) =
        let pageWidth =
            width - content.Padding.Horizontal - SystemInformation.GetVerticalScrollBarWidthForDpi(content.DeviceDpi)
        wrapWidth <- pageWidth
        if changed then
            for i in 0 .. wrappedAt.Count - 1 do wrappedAt.[i] <- -1
        // The pages laid out once at the end, not at each text wrapped (as when a page is shown)
        content.SuspendLayout()
        for page in pages do page.SuspendLayout()
        try
            for i in 0 .. pages.Count - 1 do
                if all || navButtons.[i].Checked then wrapPage i
        finally
            pages |> Seq.iteri (fun i page -> page.ResumeLayout(navButtons.[i].Checked))
            content.ResumeLayout(true)
        pageWidth

    // The page checked in the list shown (none if the search finds nothing), from its top (another
    // page may have been scrolled). The pages laid out once: each card shown (with its page) laid the
    // page out again, all its cards measured each time (slow, more for the larger pages).
    let showCheckedPage () =
        let index = navButtons |> Seq.findIndex (fun b -> b.Checked)
        content.SuspendLayout()
        for page in pages do page.SuspendLayout()
        try
            // Wrapped at the width of the pages if it was not (the dialog sized meanwhile)
            if wrapWidth > 0 then wrapPage index
            pages |> Seq.iteri (fun i page -> page.Visible <- (i = index && anyFound))
            nothingFound.Visible <- not anyFound
        finally
            for page in pages do page.ResumeLayout(false)
            pages.[index].PerformLayout()
            content.ResumeLayout(true)
        content.AutoScrollPosition <- Point.Empty

    // The settings found by the text of the search box (searchMatches), and the pages that have some
    // in the list; all of them if it is empty (those that have a use: SearchEntry). A page found by its
    // name is shown as without a search (e.g. Real Wheel Mode: the name of its switch is only Enabled),
    // a setting found also if it has no use now (disabled). The page chosen shown if it is found, else
    // the first found. Only when the text changes: a setting found stays shown while it is changed
    // (e.g. the language). The entries of a page not found are left as they are: it is not shown.
    let search () =
        let query = searchBox.Text.Trim()
        let matches (engText: string) = searchMatches query (conv engText)
        middle.SuspendLayout()
        nav.SuspendLayout()
        content.SuspendLayout()
        for page in pages do page.SuspendLayout()
        searching <- true
        try
            let found =
                [| for i in 0 .. pages.Count - 1 do
                    let page = searchPages.[i]
                    let whole = query = "" || matches pageNames.[i]
                    let found =
                        [ for e in page.Entries ->
                            query <> "" && (Seq.exists matches e.Words || Seq.exists (searchMatches query) e.Keys) ]
                    let any = whole || List.contains true found
                    if any then
                        Seq.iter2 (fun (e: SearchEntry) b ->
                            e.Found <- b
                            e.Listed <- whole || b) page.Entries found
                        page.ShowUsed()
                    navButtons.[i].Visible <- any
                    yield any |]
            anyFound <- Array.contains true found
            if anyFound then
                let index = if found.[chosenPage] then chosenPage else Array.findIndex id found
                navButtons.[index].Checked <- true
            showCheckedPage ()
        finally
            searching <- false
            // The page shown laid out here: not by content if its size has not changed (e.g. a card
            // shown instead of another as high)
            pages |> Seq.iteri (fun i page -> page.ResumeLayout(navButtons.[i].Checked))
            content.ResumeLayout(true)
            nav.ResumeLayout(true)
            middle.ResumeLayout(true)

    // All the settings shown again (nothing if there is no search)
    let endSearch () = searchBox.Clear()

    // The size of the dialog around the area of the pages: its frame (border, title), its padding,
    // the rows above and below, and the list (navSize). From the preferred sizes: retext measures
    // with the layout of the dialog suspended.
    let around (navSize: Size) =
        let frame = form.Size - form.ClientSize
        let rowHeight (row: Control) = row.GetPreferredSize(Size.Empty).Height + row.Margin.Vertical
        Size(frame.Width + root.Padding.Horizontal + middle.Margin.Horizontal + navSize.Width + nav.Margin.Horizontal
             + content.Margin.Horizontal,
             frame.Height + root.Padding.Vertical + rowHeight top + rowHeight bottom + middle.Margin.Vertical
             + content.Margin.Vertical)

    // Once the dialog has its handle (its frame): its least size, and its size when it is first
    // shown. Then the user sizes it (not changed again, but to its least size: e.g. a longer
    // language), the texts of the pages wrapped at its width.
    let fitPages () =
        // Laid out once at the end: each minimum size set laid out the list, and the dialog with
        // it, again (twice for each item)
        middle.SuspendLayout()
        nav.SuspendLayout()
        try
            // The items of the list are as wide as the widest
            for b in navButtons do b.MinimumSize <- Size.Empty
            let navW = navButtons |> Seq.map (fun b -> b.GetPreferredSize(Size.Empty).Width) |> Seq.fold max 0
            for b in navButtons do b.MinimumSize <- Size(navW, 0)
            searchBox.Width <- navW
        finally
            nav.ResumeLayout(true)
            middle.ResumeLayout(true)

        // Of all the pages, also while the search hides some: the least size of the dialog does not
        // follow the search. The search box above the list is in its height.
        let navSize =
            let sizes = navButtons |> Seq.map (fun b -> b.GetPreferredSize(Size.Empty) + b.Margin.Size) |> Array.ofSeq
            Size(sizes |> Seq.map (fun s -> s.Width) |> Seq.fold max 0,
                 (sizes |> Seq.sumBy (fun s -> s.Height)) + searchBox.Height + searchBox.Margin.Vertical)
        let rowWidth (row: Control) = row.GetPreferredSize(Size.Empty).Width + row.Margin.Horizontal
        // The area of the pages at least as wide as the rows above and below, and as high as the list
        let besideNav =
            max (rowWidth top) (rowWidth bottom) - (navSize.Width + nav.Margin.Horizontal) - content.Margin.Horizontal
        let around = around navSize
        // As wide as the cards need for their texts beside their controls (the place of the scroll
        // bar too, as wrapPages)
        let forCards =
            let textWidth = content.LogicalToDeviceUnits(MIN_TEXT_WIDTH)
            // Also those in a page inside another (ListDetails)
            let rec cardsIn (page: Control): Card seq =
                page.Controls |> Seq.cast<Control>
                |> Seq.collect (function
                    | :? Card as c -> Seq.singleton c
                    | :? TableLayoutPanel as inner -> cardsIn inner
                    | _ -> Seq.empty)
            pages |> Seq.collect cardsIn
            |> Seq.map (fun c -> c.LeastWidth textWidth)
            |> Seq.fold max 0
            |> fun w -> w + content.Padding.Horizontal + SystemInformation.GetVerticalScrollBarWidthForDpi(content.DeviceDpi)
        let least = max (content.LogicalToDeviceUnits(MIN_PAGE_WIDTH)) forCards
        form.MinimumSize <- Size(max least besideNav + around.Width, navSize.Height + around.Height)
        // First shown: the area of the pages as wide as PAGE_WIDTH (each sentence of the Japanese
        // explanations on a line), as high as the highest page (it does not change with the page),
        // but not wider (down to its least width) or higher than the working area of its display
        // allows (a higher page scrolls)
        let first = not sized
        if first then
            sized <- true
            let area = Screen.FromControl(form).WorkingArea.Size - around
            let width = max (max (min (content.LogicalToDeviceUnits(PAGE_WIDTH)) area.Width) least) besideNav
            // Measured with all their settings, also those not used now: a page that shows more of
            // them when one is turned on does not scroll
            for page in pages do page.SuspendLayout()
            for page in searchPages do page.ShowAll()
            let pageWidth = wrapPages width true true
            let h = pages |> Seq.map (fun page -> page.GetPreferredSize(Size(pageWidth, 0)).Height) |> Seq.fold max 0
            for page in searchPages do page.ShowUsed()
            pages |> Seq.iteri (fun i page -> page.ResumeLayout(navButtons.[i].Checked))
            let height = max navSize.Height (min (h + content.Padding.Vertical) area.Height)
            form.Size <- Size(width + around.Width, height + around.Height)
        // At the width of the dialog (content may not be laid out yet): the texts may have changed
        // since they were wrapped, unless they have just been (first shown)
        wrapPages (form.Width - around.Width) false (not first) |> ignore

    // The controls set from the settings, then those that have a use now shown, the others not
    // (SearchPage.ShowUsed). The page shown laid out once, not at each text set (the notes, also those
    // of the other pages: slow), the others when they are shown.
    let refreshControls () =
        content.SuspendLayout()
        for page in pages do page.SuspendLayout()
        try
            for b in bindings do b.refresh()
            for page in searchPages do page.ShowUsed()
        finally
            pages |> Seq.iteri (fun i page -> page.ResumeLayout(navButtons.[i].Checked))
            content.ResumeLayout(true)

    // The pages fitted again after all the controls have been refreshed: a text that follows the
    // settings may have become wider or narrower (e.g. the state of the custom table after Reload).
    // The list of the properties fits them when it is read again, but before the controls after it
    // have been refreshed. Not while a change of the language waits (RetextLater): all is refreshed
    // with its texts, not twice (but if the lists are to be read again).
    let refresh () =
        if readLists || not retextWaiting then
            keepingOnScreen form (fun () ->
                withRefreshing refreshControls
                for f in endTips do f false
                if form.IsHandleCreated then fitPages())

    // The containers under c (c too), from the outermost: their layouts suspended while the texts
    // are set (each text laid out its row, its page and the containers up to the dialog again, all
    // auto sized: hundreds of times for a switch of the language, slow, more on the screen), and
    // resumed from the innermost, each laid out once
    let rec containersIn (c: Control) =
        seq {
            if c.Controls.Count > 0 then yield c
            for child in c.Controls do yield! containersIn child }

    let retext () =
        // Before the texts are set: the tooltip shown would be left in the language before
        for f in endTips do f true
        // Kept on the screen: the dialog may have grown (e.g. another language)
        keepingOnScreen form (fun () ->
            // The containers of the dialog and of the area of the pages, resumed last; the others
            // (the rows, the list, the pages) first
            let outer: Control[] = [| form; root; middle; content |]
            let inner =
                containersIn form |> Seq.filter (fun c -> not (Array.exists (fun o -> obj.ReferenceEquals(o, c)) outer))
                |> Array.ofSeq
            for c in outer do c.SuspendLayout()
            try
                for c in inner do c.SuspendLayout()
                try
                    withRefreshing (fun () ->
                        fonts.Update()
                        form.Text <- sprintf "%s - %s" AppDef.PROGRAM_NAME_NET (conv "Settings")
                        for b in bindings do b.retext()
                        refreshControls ())
                finally
                    for c in Array.rev inner do c.ResumeLayout(true)
                // The sizes of the texts: after the first show (Load), when the handles have been
                // created. The rows and the pages laid out (measured before, a page kept the size it
                // had if only a row inside a row of it had changed), not yet the dialog: it is laid
                // out and resized once, at its new size.
                if form.IsHandleCreated then fitPages()
            finally
                for c in Array.rev outer do c.ResumeLayout(true))

    // A change by the user stored (changed) once the dialog shows it: the write of the file waits for
    // the disk (some milliseconds, at times a hundred or more, e.g. while it is busy or the file is
    // scanned), and the dialog looked slow. Refreshed again only if what is told of the store changed
    // (status, e.g. a read-only file).
    let storeChanged () =
        if unstored then
            unstored <- false
            let before = status ()
            changed ()
            if status () <> before then refresh ()

    let rec paint (c: Control) =
        if c.Visible && c.IsHandleCreated then
            c.Update()
            for child in c.Controls do paint child

    // After a change by the user: with a change of the language, stored after its texts are shown
    // (retextNow)
    let applyChanged () =
        unstored <- true
        refresh ()
        if not retextWaiting then
            paint form
            storeChanged ()

    let retextNow () =
        retextWaiting <- false
        if not form.IsDisposed then
            retext ()
            paint form
            storeChanged ()

    // A change of a number is shown and stored 300 ms after the last one (changedLater), not each
    // time while a button of its box is held. What is not stored yet is stored at once (flushChanged)
    // before the dialog is closed and before the buttons and the switch of the properties act on it.
    do changedTimer.Tick.Add(fun _ ->
        changedTimer.Stop()
        applyChanged ())

    let changedLater () =
        changedTimer.Stop()
        changedTimer.Start()

    let flushChanged () =
        if changedTimer.Enabled then
            changedTimer.Stop()
            applyChanged ()
        storeChanged ()

    do
        form.SuspendLayout()
        // Built at 96 DPI: scaled to the DPI of the display when the layout resumes (Show), and when
        // it moves to another display (Program.main: PerMonitorV2)
        form.AutoScaleDimensions <- SizeF(96.0f, 96.0f)
        form.AutoScaleMode <- AutoScaleMode.Dpi
        // Sized by the user (also maximized): the area of the pages takes the change
        form.FormBorderStyle <- FormBorderStyle.Sizable
        form.MaximizeBox <- true
        form.MinimizeBox <- false
        form.StartPosition <- FormStartPosition.CenterScreen
        if showHiddenForTests then
            form.Opacity <- 0.0
            form.ShowInTaskbar <- false
        try
            form.Icon <- Icon.ExtractAssociatedIcon(Application.ExecutablePath)
        with
            | _ -> ()

        let hint, hintBinding, _ =
            noteRow fonts.SetSmall (fun () ->
                match status () with
                | Some note -> Some note
                | None -> Some(NoteKind.Plain, conv "Changes are applied and saved at once"))
        register hintBinding
        // At each retext, as the colors of the cards on it: high contrast may have been turned on or off
        register { refresh = ignore; retext = (fun () -> content.BackColor <- pageColor ()) }
        register { refresh = ignore; retext = (fun () -> closeButton.Text <- conv "Close") }
        closeButton.Click.Add(fun _ -> form.Close())
        // Esc closes it. Not Enter (AcceptButton): it ends the input of a number.
        form.CancelButton <- closeButton

        bottom.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        bottom.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        bottom.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        bottom.Controls.Add(bottomLeft, 0, 0)
        bottom.Controls.Add(hint, 1, 0)
        bottom.Controls.Add(closeButton, 2, 0)

        middle.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        middle.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        middle.RowStyles.Add(RowStyle(SizeType.AutoSize)) |> ignore
        middle.RowStyles.Add(RowStyle(SizeType.Percent, 100.0f)) |> ignore
        middle.Controls.Add(searchBox, 0, 0)
        middle.Controls.Add(nav, 0, 1)
        middle.Controls.Add(content, 1, 0)
        middle.SetRowSpan(content, 2)
        content.Controls.Add(nothingFound)
        searchBox.TextChanged.Add(fun _ -> search ())
        // Esc ends the search, also from a setting found; with no search it closes the dialog
        // (CancelButton). A number being typed is set first, as when the dialog is closed, and the
        // focus goes to the search box: the control that has it may be hidden (the page chosen before
        // the search shown again).
        form.EscapePressed <- (fun () ->
            let ended = searchBox.TextLength > 0
            if ended then
                commitNumbers form
                form.ActiveControl <- searchBox
                endSearch ()
            ended)
        // Enter does nothing (the settings are found as it is typed): without the beep of a key that
        // a box of one line does not take
        searchBox.KeyDown.Add(fun e -> if e.KeyData = Keys.Enter then e.SuppressKeyPress <- true)
        // Ctrl+F from any control: the text of the last search selected, to be typed over
        form.KeyPreview <- true
        form.KeyDown.Add(fun e ->
            if e.KeyData = (Keys.Control ||| Keys.F) then
                form.ActiveControl <- searchBox
                searchBox.SelectAll()
                e.SuppressKeyPress <- true)
        register {
            refresh = ignore
            retext = (fun () ->
                searchBox.Hint <- conv "Find a setting"
                searchBox.AccessibleName <- conv "Find a setting"
                nothingFound.Text <- conv "No settings found") }
        // The texts wrapped again when the user sizes the dialog
        content.Resize.Add(fun _ -> if sized then wrapPages content.Width false false |> ignore)

        root.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        root.RowStyles.Add(RowStyle(SizeType.AutoSize)) |> ignore
        root.RowStyles.Add(RowStyle(SizeType.Percent, 100.0f)) |> ignore
        root.RowStyles.Add(RowStyle(SizeType.AutoSize)) |> ignore
        root.Controls.Add(top, 0, 0)
        root.Controls.Add(middle, 0, 1)
        root.Controls.Add(bottom, 0, 2)
        form.Controls.Add(root)

        form.Load.Add(fun _ ->
            // The texts measured again with the handle of the dialog (fitComboBox), and the pages
            // fitted
            retext ()
            // Placed again at its fitted size: CenterScreen placed it at its size before
            form.PerformLayout()
            putAt form place)
        // After the controls have been scaled to the new DPI: the texts are measured again
        // (not if the dialog has been disposed meanwhile, as the posts below)
        form.DpiChanged.Add(fun _ -> form.BeginInvoke(Action(fun () -> if not form.IsDisposed then retext ())) |> ignore)

        form.FormClosing.Add(fun e ->
            // A number being typed is set (as leaving its box would), however the dialog is closed
            // (Esc, the close box, the exit of W10Wheel): the changes are not canceled
            commitNumbers form
            flushChanged ()
            closed ()
            if e.CloseReason = CloseReason.UserClosing then
                e.Cancel <- true
                form.Hide()
                // Opened again with all the settings
                endSearch ())

        // The components that are not controls of the form are not disposed with it
        form.Disposed.Add(fun _ ->
            changedTimer.Dispose()
            tips.Dispose())

        form.Activated.Add(fun _ -> activated ())

    // Called to store after a setting has been changed in the dialog (not after a properties switch),
    // once the dialog has been refreshed and painted
    member _.Changed with set (f: unit -> unit) = changed <- f

    // Why the changes are not stored (its kind and its text, converted), None if they are: shown at
    // the bottom when the dialog is refreshed
    member _.Status with set (f: unit -> (NoteKind * string) option) = status <- f

    // Called when the dialog is activated (shown, or back from another window or a message box):
    // to read again what may have changed outside W10Wheel (e.g. the task of the auto start)
    member _.OnActivated with set (f: unit -> unit) = activated <- f

    // Called when the dialog is closed (hidden, or at the exit of W10Wheel): to end what was only for
    // the time it was open (e.g. the check for updates)
    member _.OnClosed with set (f: unit -> unit) = closed <- f

    member _.AddPage (engText: string) =
        let index = pages.Count
        // Top, not Fill: the rows would be spread over the height of the largest page. As wide as
        // the area of the pages (its rows across it), as high as its rows.
        let table = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                         ColumnCount = 1, Dock = DockStyle.Top, Visible = false)
        table.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        // Laid out once at the first Show (as the dialog), not at each row added: each laid the page
        // out again, all its rows measured each time (seconds for a page of many settings)
        if not laidOut then table.SuspendLayout()
        content.Controls.Add(table)
        pages.Add(table)
        fits.Add(ResizeArray())
        wrappedAt.Add(-1)
        searchPages.Add(SearchPage())
        let watchTips = showTipsOfDisabled table

        // A radio button drawn as a flat button: one is checked, and the arrow keys move in the list
        let item = new RadioButton(Appearance = Appearance.Button, AutoSize = true,
                                   TextAlign = ContentAlignment.MiddleLeft,
                                   Padding = Padding(6, 3, 12, 3), Margin = Padding(0, 0, 0, 2))
        // In high contrast, the standard pressed button shows the page (no colors of their own)
        if not SystemInformation.HighContrast then
            item.FlatStyle <- FlatStyle.Flat
            item.FlatAppearance.BorderSize <- 0
            // The tints computed again at each Show (retext): the colors of the theme may have
            // changed since (light or dark)
            register {
                refresh = ignore
                retext = (fun () ->
                    item.FlatAppearance.CheckedBackColor <- highlightTint 0.2
                    item.FlatAppearance.MouseOverBackColor <- highlightTint 0.1
                    item.FlatAppearance.MouseDownBackColor <- highlightTint 0.3) }
        item.CheckedChanged.Add(fun _ ->
            if item.Checked && not searching then
                chosenPage <- index
                showCheckedPage ())
        // Also the one already checked by the search
        item.Click.Add(fun _ -> chosenPage <- index)
        register { refresh = ignore; retext = (fun () -> item.Text <- conv engText) }
        navButtons.Add(item)
        pageNames.Add(engText)
        nav.Controls.Add(item)
        if index = 0 then item.Checked <- true

        SettingsPage(conv, table, register, (fun () -> refreshing), applyChanged, changedLater,
                     flushChanged, setTip, (fun () -> readLists), watchTips, fits.[index].Add,
                     searchPages.[index], fonts.SetSmall, withRefreshing)

    member _.AddPropertiesLabel (engText: string) =
        let l = new Label(AutoSize = true, Anchor = AnchorStyles.Left)
        register { refresh = ignore; retext = (fun () -> l.Text <- conv engText) }
        top.Controls.Add(l)

    // getItems: the names of the properties and their texts, read again when the list opens (the
    // files may have been added or deleted); switchTo: switch to the name. Not Changed: no setting
    // has been changed by the user.
    member _.AddPropertiesComboBox (getItems: unit -> (string * string) list, isCurrent: string -> bool,
                                    switchTo: string -> unit) =
        let cb = new ComboBox(DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left)
        let mutable ids: string[] = [||]

        let selectCurrent () =
            cb.SelectedIndex <- Array.tryFindIndex isCurrent ids |> Option.defaultValue -1

        // fit: the area of the pages fitted to the row of the properties again (not when the dialog
        // is refreshed or retexted: fitted after all the controls)
        let reload (fit: bool) =
            let items = getItems()
            ids <- items |> List.map fst |> Array.ofList
            cb.Items.Clear()
            items |> List.iter (fun (_, text) -> cb.Items.Add(text) |> ignore)
            fitComboBox cb
            // The names are the user's: a long one would widen the dialog without a limit. The box
            // is at most 240 wide (at 96 DPI), its list as wide as the longest name.
            cb.DropDownWidth <- cb.Width
            cb.Width <- min cb.Width (cb.LogicalToDeviceUnits(240))
            selectCurrent ()
            if fit && form.IsHandleCreated then fitPages()

        // Also kept on the screen: a longer name added outside W10Wheel may widen the dialog
        cb.DropDown.Add(fun _ -> keepingOnScreen form (fun () -> withRefreshing (fun () -> reload true)))
        cb.SelectedIndexChanged.Add(fun _ ->
            if not refreshing && cb.SelectedIndex >= 0 then
                // Taken first: storing a number waiting (flushChanged) refreshes the dialog, which
                // selects the current properties again
                let id = ids.[cb.SelectedIndex]
                flushChanged ()
                switchTo id)
        register {
            // Read again after a load, Add, Delete or Reload (RefreshAll): a deleted name left in
            // the list could be chosen with the keys or the wheel, and its file written again.
            // After a change of a setting, only for a name not in the list.
            refresh = (fun () ->
                if readLists || not (Array.exists isCurrent ids) then reload false else selectCurrent ())
            retext = (fun () -> reload false) }
        top.Controls.Add(cb)

    // dropPending: the change waiting to be stored is not stored (Reload: storing would write the
    // settings over the file edited outside W10Wheel, which is about to be read); onClick makes it
    // wait again if nothing could be read (RestorePending)
    member _.AddPropertiesButton (engText: string, onClick: unit -> unit, ?enabled: unit -> bool, ?dropPending: bool) =
        let b = new DialogButton(AutoSize = true, Anchor = AnchorStyles.Left)
        b.Click.Add(fun _ ->
            if defaultArg dropPending false then
                dropped <- changedTimer.Enabled
                changedTimer.Stop()
            else
                flushChanged ()
            try onClick () finally dropped <- false)
        register {
            refresh = (fun () -> enabled |> Option.iter (fun f -> b.Enabled <- f()))
            retext = (fun () -> b.Text <- conv engText) }
        top.Controls.Add(b)

    // A button at the bottom left, for the whole dialog (e.g. Reset to defaults)
    member _.AddBottomButton (engText: string, onClick: unit -> unit) =
        let b = new DialogButton(AutoSize = true, Anchor = AnchorStyles.Left)
        b.Click.Add(fun _ ->
            flushChanged ()
            onClick ())
        register { refresh = ignore; retext = (fun () -> b.Text <- conv engText) }
        bottomLeft.Controls.Add(b)

    // The owner of the dialogs opened from it (askText, the confirmations): they are modal to it
    // and centered on it
    member _.Owner = form :> IWin32Window

    // The same if the dialog is shown, else null: for what is not opened from it (e.g. a switch of
    // the properties from the tray menu)
    member _.OwnerIfShown = if form.Visible then form :> IWin32Window else null

    // A number being typed set and the changes waiting stored, as when the dialog is closed: before
    // the properties are switched
    member _.CommitChanges () =
        if form.IsHandleCreated then
            commitNumbers form
            flushChanged ()

    // Whether another window is open over the dialog (a question, an error, the choice of a file...:
    // Windows disables the dialog then, which Enabled does not tell), or a mouse button is held in it
    // (e.g. the drag of a slider, a button of a number): what is being done would go on with other
    // properties if they were switched meanwhile
    member _.IsBusy =
        form.IsHandleCreated
        && (not (WinAPI.IsWindowEnabled(form.Handle))
            || (let captured = WinAPI.GetCapture()
                captured <> IntPtr.Zero && WinAPI.GetAncestor(captured, 2u) = form.Handle)) // GA_ROOT

    // The page of engText (as given to AddPage) chosen, e.g. About from the tray menu: before Show,
    // also the first time (Show puts the focus on the item chosen). If the dialog is shown, its
    // item is its active control: focused when Show activates it (the dialog is not active while
    // the tray menu is: Focus would not move the focus). The search ended: it may not find the page.
    member _.SelectPage (engText: string) =
        let i = pageNames.IndexOf(engText)
        if i >= 0 then
            endSearch ()
            navButtons.[i].Checked <- true
            if form.Visible then form.ActiveControl <- navButtons.[i]

    // Where the dialog was left (None: never shown) and its page, for the one made in its place, given
    // there before its first Show (StartAt)
    member _.Left = placeOf form, pageNames.[chosenPage]

    member this.StartAt (left: Place option, page: string) =
        place <- left
        left |> Option.iter (startAt form)
        this.SelectPage page

    // The dialog itself, and the tooltip that a control has now, for the tests
    member internal _.Form = form :> Form
    member internal _.TipOf (c: Control) = tips.GetToolTip(c)

    // Shows the settings again after a change in the dialog
    member _.RefreshValues () =
        refresh ()

    // Shows the settings and the list of the properties again (after a load, Add, Delete...).
    // Later, from the message loop: a switch is made by the ComboBox of the properties in its
    // handler. Not made yet (no handle): Show refreshes it. after: run once it is refreshed (at once
    // if there is nothing to refresh).
    // A number being typed is dropped now, not by the refresh: what comes before it would set the
    // number and store it over the file just read (a switch taken with a Reload: CommitChanges; the
    // dialog closed). Its box takes it (while refreshing: not set), and shows the setting once
    // refreshed. A change waiting to be stored is not stored either (it is not the setting any more).
    member _.RefreshAllLater (after: unit -> unit) =
        if form.IsHandleCreated then
            withRefreshing (fun () -> commitNumbers form)
            changedTimer.Stop()
            unstored <- false
            form.BeginInvoke(Action(fun () ->
                try
                    if not form.IsDisposed then
                        readLists <- true
                        try refresh () finally readLists <- false
                finally
                    after ())) |> ignore
        else
            after ()

    // From the onClick of a button that drops the change waiting to be stored (dropPending): it
    // waits again, stored as it would have been (nothing if there was none)
    member _.RestorePending () =
        if dropped then
            dropped <- false
            changedLater ()

    // Shows the settings again later (as RefreshAllLater), without reading the list of the
    // properties again, nor dropping a number being typed: e.g. after a Reload that could not read
    // the file (nothing has been loaded)
    member _.RefreshLater () =
        if form.IsHandleCreated then form.BeginInvoke(Action(fun () -> if not form.IsDisposed then refresh ())) |> ignore

    // The language has changed. Later: maybe called from the handler of a control that retext
    // changes (the language ComboBox)
    member _.RetextLater () =
        if form.IsHandleCreated then
            retextWaiting <- true
            form.BeginInvoke(Action(retextNow)) |> ignore

    member _.Show () =
        // The controls are scaled from 96 DPI when the layout resumes: after all the pages have
        // been added (resumed in the constructor, those added after would not be scaled), and
        // before retext measures the texts in the units of the display
        if not laidOut then
            form.ResumeLayout(false)
            for page in pages do page.ResumeLayout(false)
            laidOut <- true

        if not form.Visible then
            // The settings may have been changed (e.g. Reload) or the language since it was shown.
            // Not before the first show: Load sets the texts (measured with the handle of the dialog).
            if form.IsHandleCreated then retext ()
            // The focus on the list of the pages, not on the properties (the first control): its
            // text would be shown selected, as if it were to be changed
            navButtons |> Seq.tryFind (fun b -> b.Checked) |> Option.iter (fun b -> form.ActiveControl <- b)
            // Shown again where it was closed: not if that display is gone (e.g. disconnected),
            // then on the display of the cursor. Else in the working area of its display: it may
            // have grown while it was hidden (e.g. a longer state of the custom table after
            // --sendReloadProp), or been left partly out of it. Not if it is maximized (the settings
            // dialog can be): it is shown maximized where it was (Windows moves it if its display is
            // gone).
            if form.IsHandleCreated && form.WindowState = FormWindowState.Normal then
                if not (Screen.AllScreens |> Array.exists (fun s -> s.WorkingArea.IntersectsWith(form.Bounds))) then
                    centerOn form (Screen.FromPoint(Cursor.Position))
                else
                    moveIntoWorkingArea form
            // The pages laid out once when the dialog is shown, as when a page is shown: each card
            // made visible laid the area of the pages out again, with all the cards of the page
            // (seconds for a page of many settings)
            content.SuspendLayout()
            for page in pages do page.SuspendLayout()
            try
                form.Show()
            finally
                for page in pages do page.ResumeLayout(page.Visible)
                content.ResumeLayout(true)

        if not showHiddenForTests then form.Activate()

    member _.Dispose () = form.Dispose()
