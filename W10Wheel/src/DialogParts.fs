module DialogParts

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The parts shared by the dialogs (MessageForm, SettingsForm, DeviceForm) and the menu (MenuStyle)

open System.Drawing
open System.Windows.Forms

// The controls of the visual styles of .NET 11 (Program.main: Net11) have more padding than the
// classic ones (Classic: Application.EnableVisualStyles only)
let isModernStyles () =
    Application.DefaultVisualStylesMode <> VisualStylesMode.Classic &&
    Application.DefaultVisualStylesMode <> VisualStylesMode.Disabled

let private relativeLuminance (c: Color) =
    let linear (ch: byte) =
        let v = float32 ch / 255f
        if v <= 0.04045f then v / 12.92f else System.MathF.Pow((v + 0.055f) / 1.055f, 2.4f)
    0.2126f * linear c.R + 0.7152f * linear c.G + 0.0722f * linear c.B

// The contrast of two colors (1 - 21), as WCAG (Windows Forms picks a readable text by it too)
let contrastRatio (a: Color) (b: Color) =
    let la, lb = relativeLuminance a, relativeLuminance b
    (max la lb + 0.05f) / (min la lb + 0.05f)

// The mode of the apps of Windows now, dark or light (Classic). Always light before Windows 11 and with
// a high contrast theme (Application.SystemColorMode). Set by Program.main, and followed when a dialog
// or the menu is opened (Ctx.followColorMode). Not SystemColorMode.System: WinForms does not follow a
// change with it (SystemColors keep the colors of the mode it was set in), but IsDarkModeEnabled reads
// the mode of Windows each time, so the controls drawn after a change (buttons, check boxes, some
// number boxes) took the new mode on the background of the old one.
let windowsColorMode () =
    if Application.SystemColorMode = SystemColorMode.Dark then SystemColorMode.Dark else SystemColorMode.Classic

// The text of the default button (the focused one, else the AcceptButton). In the visual styles of
// .NET 11 (Program.main) it is drawn in the accent color of Windows, with the text, black or white,
// of the higher contrast: black on the default blue (#0078D4: 4.64, white 4.53), hard to read. White
// then where it is readable (WCAG: 4.5; a little less, as another blue of Windows, #0078D7, has
// 4.499), else left to .NET (Empty: black). Also left in high contrast, where the buttons are drawn
// in the classic style, not in the accent color (white would be lost on a light theme).
let defaultButtonText (accent: Color) (modern: bool) (highContrast: bool) =
    if modern && not highContrast && contrastRatio Color.White accent >= 4.4f then Color.White else Color.Empty

// The text on the highlight color of Windows (e.g. a selected cell): black in the dark mode of WinForms
// (HighlightText), hard to read on its blue. White where it is readable, as defaultButtonText.
let selectionText (highlight: Color) (highContrast: bool) =
    if not highContrast && contrastRatio Color.White highlight >= 4.4f then Color.White else SystemColors.HighlightText

// A button of the dialogs: its text as defaultButtonText while it is the default one, else in the
// color of the dialog (Empty: not set), also when disabled (not drawn in the accent color then)
type DialogButton() =
    inherit Button()

    member private this.SetTextColor () =
        let settings = Application.SystemVisualSettings
        this.ForeColor <-
            if this.IsDefault && this.Enabled then
                defaultButtonText settings.AccentColor (isModernStyles ()) settings.HighContrastEnabled
            else Color.Empty

    override this.NotifyDefault (value: bool) =
        base.NotifyDefault(value)
        this.SetTextColor()

    override this.OnEnabledChanged (e: System.EventArgs) =
        this.SetTextColor()
        base.OnEnabledChanged(e)

    // The accent color or high contrast changed while the dialog is open. Not OnSystemColorsChanged:
    // SystemVisualSettings still has the accent color of before the change then.
    override this.OnSystemVisualSettingsChanged (e: SystemVisualSettingsChangedEventArgs) =
        this.SetTextColor()
        base.OnSystemVisualSettingsChanged(e)

// A box of the dialogs to choose from a list. The one of Windows draws itself at once when its choice is
// set by the program, without WM_PAINT, which WinForms draws it in: a disabled one was left white in the
// dark mode. Not drawn then, but by WinForms after it. Not while hidden: WM_SETREDRAW would show it.
type DialogComboBox() =
    inherit ComboBox(DropDownStyle = ComboBoxStyle.DropDownList)

    override this.WndProc(m: Message byref) =
        if m.Msg = 0x014E && this.Visible then // CB_SETCURSEL
            let setRedraw (on: nativeint) = WinAPI.SendMessage(this.Handle, 0x000Bu, on, 0n) |> ignore
            setRedraw 0n
            base.WndProc(&m)
            setRedraw 1n
            this.Invalidate()
        else base.WndProc(&m)

// The fonts of a dialog, its texts as large as in the settings of Windows: those of the dialog (the names,
// the controls) larger than the font of the dialogs of Windows (at 96 DPI 14 pixels, not 12: 10.5
// points, not 9), the explanations and the notes (SetSmall) as large as it. The font of the dialogs
// follows the text size of Windows (Accessibility). Update: takes it if it has changed, and the small
// font at the DPI of the dialog (the sizes are in points of the DPI W10Wheel was started at: on another
// display, Windows Forms scales the font of the dialog); then SetSmall again. The fonts made are
// disposed with the dialog only: one replaced may still be used by a control. Made before the dialog
// has its handle.
type DialogFonts(form: Form) =
    let SCALE = 10.5f / 9.0f
    let fonts = ResizeArray<Font>()
    let makeFont (like: Font) (size: float32) =
        fonts.Add(new Font(like.FontFamily, size, like.Style, like.Unit))
        fonts.[fonts.Count - 1]
    let startDpi = form.DeviceDpi
    let mutable windowsFont: Font = null
    let mutable small: Font = null
    let update () =
        let font = Control.DefaultFont
        if not (font.Equals windowsFont) then
            windowsFont <- font
            form.Font <- makeFont font (font.Size * SCALE * float32 form.DeviceDpi / float32 startDpi)
        let size = form.Font.Size / SCALE
        if isNull small || small.Size <> size then small <- makeFont form.Font size
    do
        update ()
        form.Disposed.Add(fun _ -> for f in fonts do f.Dispose())

    member _.Update () = update ()
    member _.SetSmall (c: Control) = c.Font <- small

// The font of the icons of Windows drawn as text (e.g. the check mark of the menu): Segoe Fluent Icons
// (Windows 11), Segoe MDL2 Assets (Windows 10), or none
let glyphFont =
    lazy (["Segoe Fluent Icons"; "Segoe MDL2 Assets"]
          |> List.tryFind (fun name -> FontFamily.Families |> Array.exists (fun f -> f.Name = name)))

// The texts of c measured (f: with a measure of a text): with the device context of its dialog once
// it exists (not c's: the controls of the pages not shown yet have none): on a display of another
// DPI than the main one, the screen's would measure at the DPI of the main display
let measuring (c: Control) (flags: TextFormatFlags) (f: (string -> Size) -> 'a): 'a =
    let form = c.FindForm()
    if not (isNull form) && form.IsHandleCreated then
        use g = form.CreateGraphics()
        f (fun text -> TextRenderer.MeasureText(g, text, c.Font, Size.Empty, flags))
    else
        f (fun text -> TextRenderer.MeasureText(text, c.Font, Size.Empty, flags))

// A text on one line of width at most: its middle left out (…) if it is longer (e.g. a hardware ID, its
// last part tells the devices of a receiver apart)
let shortenMiddle (l: Control) (width: int) (text: string) =
    measuring l (TextFormatFlags.NoPrefix ||| TextFormatFlags.SingleLine) (fun measure ->
        let fits (s: string) = (measure s).Width + l.Padding.Horizontal <= width
        let kept (n: int) =
            let head = (n + 1) / 2
            let tail = text.Length - (n - head)
            // Not between the halves of a surrogate pair
            let head = if head > 0 && System.Char.IsHighSurrogate(text.[head - 1]) then head - 1 else head
            let tail = if tail < text.Length && System.Char.IsLowSurrogate(text.[tail]) then tail + 1 else tail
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

    // Esc pressed in the dialog, before its Close or Cancel button (CancelButton): whether it has been
    // used (then the button is not pressed). Not called for a control that uses Esc itself (e.g. the
    // open list of a ComboBox, closed by it).
    member val EscapePressed: unit -> bool = (fun () -> false) with get, set

    override this.ProcessDialogKey(keyData) =
        (keyData = Keys.Escape && this.EscapePressed()) || base.ProcessDialogKey(keyData)

    override _.ShowWithoutActivation = hidden

    override _.CreateParams =
        let cp = base.CreateParams
        // WS_EX_TRANSPARENT: the clicks go to the windows under it. WS_EX_NOACTIVATE: Windows does not
        // bring it to the foreground when the window there is closed.
        if hidden then cp.ExStyle <- cp.ExStyle ||| 0x20 ||| 0x08000000
        cp

// The dialog moved into the working area of its display (as far as it fits). Not if it is
// maximized: its frame is out of the working area (e.g. at -8, -8), and moved, the maximized window
// would be shifted.
let moveIntoWorkingArea (form: Form) =
    if form.WindowState = FormWindowState.Normal then
        let wa = Screen.FromControl(form).WorkingArea
        let x = max wa.Left (min form.Left (wa.Right - form.Width))
        let y = max wa.Top (min form.Top (wa.Bottom - form.Height))
        if x <> form.Left || y <> form.Top then form.Location <- Point(x, y)

// Runs f, which may resize the dialog, and moves it into the working area of its display if it has
// grown out of it (e.g. a longer state of the custom table after Reload, with the dialog at the
// right of the screen: Close went out of it). Not moved if its size has not changed: it can be left
// partly out of the screen (moved in when it is shown again).
let keepingOnScreen (form: Form) (f: unit -> unit) =
    let size = form.Size
    f ()
    if form.Visible && form.Size <> size then moveIntoWorkingArea form

// Whether another window is open over a dialog (a question, an error, the choice of a file...: Windows
// disables the dialog then, which Enabled does not tell), or a mouse button is held in it (e.g. the drag
// of a slider, a button of a number)
let isBusy (form: Form): bool =
    form.IsHandleCreated
    && (not (WinAPI.IsWindowEnabled(form.Handle))
        || (let captured = WinAPI.GetCapture()
            captured <> System.IntPtr.Zero && WinAPI.GetAncestor(captured, 2u) = form.Handle)) // GA_ROOT

// The dialog centered in the working area of screen (its top left in it if it is larger)
let centerOn (form: Form) (screen: Screen) =
    let wa = screen.WorkingArea
    form.Location <- Point(max wa.Left (wa.Left + (wa.Width - form.Width) / 2),
                           max wa.Top (wa.Top + (wa.Height - form.Height) / 2))

// Where a dialog was left, for the one made in its place (in another color mode: Ctx.followColorMode)
type Place =
    { bounds: Rectangle     // Not maximized
      maximized: bool
      dpi: int }

// None if it has never been shown
let placeOf (form: Form): Place option =
    if form.IsHandleCreated then
        let normal = form.WindowState = FormWindowState.Normal
        Some { bounds = (if normal then form.Bounds else form.RestoreBounds)
               maximized = (form.WindowState = FormWindowState.Maximized)
               dpi = form.DeviceDpi }
    else None

// Before the dialog is first shown: its window made on the display of place (at its DPI)
let startAt (form: Form) (place: Place) =
    form.StartPosition <- FormStartPosition.Manual
    form.Location <- place.bounds.Location

// When the dialog is first shown (Load), fitted: put where place tells, else centered (none, or its
// display is gone). Its size too if it is one that the user sizes (at the same DPI: in pixels).
let putAt (form: Form) (place: Place option) =
    match place with
    | Some p when Screen.AllScreens |> Array.exists (fun s -> s.WorkingArea.IntersectsWith(p.bounds)) ->
        form.Location <- p.bounds.Location
        if form.FormBorderStyle = FormBorderStyle.Sizable && p.dpi = form.DeviceDpi then form.Size <- p.bounds.Size
        moveIntoWorkingArea form
        if p.maximized then form.WindowState <- FormWindowState.Maximized
    | Some _ -> centerOn form (Screen.FromPoint(Cursor.Position))
    | None -> centerOn form (Screen.FromControl(form))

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
