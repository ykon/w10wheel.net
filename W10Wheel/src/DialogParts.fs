module DialogParts

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The parts shared by the dialogs (MessageForm, SettingsForm, RemapForm)

open System.Drawing
open System.Windows.Forms

// The controls of the visual styles of .NET 11 (Program.main: Net11) have more padding than the
// classic ones (Classic: Application.EnableVisualStyles only)
let isModernStyles () =
    Application.DefaultVisualStylesMode <> VisualStylesMode.Classic &&
    Application.DefaultVisualStylesMode <> VisualStylesMode.Disabled

// Sets a stock icon of Windows (e.g. the shield of UAC) as the image of owner (get, set), as high
// as a line of the text of lineOf: made again only when the icon or that height changes (another
// DPI), the image it replaces disposed (and the last one with owner)
let stockIconSetter (owner: Control) (lineOf: Control) (get: unit -> Image) (set: Image -> unit) =
    let mutable shown = None
    owner.Disposed.Add(fun _ -> let i = get() in if not (isNull i) then i.Dispose())
    fun (id: StockIconId) ->
        let size = lineOf.Font.Height
        if shown <> Some(id, size) then
            use ico = SystemIcons.GetStockIcon(id, size)
            let old = get()
            set (ico.ToBitmap())
            if not (isNull old) then old.Dispose()
            shown <- Some(id, size)

// A dialog that the tests show with nothing seen on the desktop (hidden: they make it fully
// transparent too, with its Opacity) and never activated, so that the user's work goes on: clicked
// through, the clicks going to the windows under it. Shown still: its layout is that of a dialog
// shown (its handles, the DPI of its display).
type DialogForm(hidden: bool) =
    inherit Form()

    override _.ShowWithoutActivation = hidden

    override _.CreateParams =
        let cp = base.CreateParams
        // WS_EX_TRANSPARENT: the clicks go to the windows under it
        if hidden then cp.ExStyle <- cp.ExStyle ||| 0x20
        cp

// The kind of a note (e.g. of a page of the settings: SettingsPage.AddNote, AddStatus): its icon (the
// stock icons of Windows) and its color. Warning: a setting does not work as it is set (e.g. no
// trigger), in the color of the texts; Info: an explanation (e.g. what a setting depends on), in
// gray; Plain: in gray without an icon, as the explanation of the setting above it (e.g. the state
// of the custom table): the text where the text of its check box starts, and the icons only on the
// notes.
[<RequireQualifiedAccess>]
type NoteKind = Info | Warning | Plain

// A note: the icon of its kind before its text (showNote). Its row, the icon, the label and the
// setter of the icon: as high as a line of the text, made again when the font changes (another DPI)
// or the kind.
let makeNoteRow () =
    // The margins of the label it replaces (Label: 3, 0, 3, 0)
    let panel = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                    WrapContents = false, Anchor = AnchorStyles.Left,
                                    Margin = Padding(3, 0, 3, 0))
    // Anchor Left (not Top): centered on the line of the text
    let icon = new PictureBox(SizeMode = PictureBoxSizeMode.AutoSize, Anchor = AnchorStyles.Left,
                              Margin = Padding.Empty, Visible = false)
    let label = new Label(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(4, 0, 0, 0))
    panel.Controls.Add(icon)
    panel.Controls.Add(label)
    let setIcon = stockIconSetter icon label (fun () -> icon.Image) (fun i -> icon.Image <- i)
    panel, icon, label, setIcon

// A note shown in its row (makeNoteRow)
let showNote (icon: PictureBox) (label: Label) (setIcon: StockIconId -> unit) (kind: NoteKind) (text: string) =
    label.Text <- text
    label.ForeColor <-
        match kind with
        | NoteKind.Warning -> SystemColors.ControlText
        | _ -> SystemColors.GrayText
    // Hidden: the text moves to its place
    match kind with
    | NoteKind.Warning -> setIcon StockIconId.Warning; icon.Visible <- true
    | NoteKind.Info -> setIcon StockIconId.Info; icon.Visible <- true
    | NoteKind.Plain -> icon.Visible <- false
