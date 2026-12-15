module SearchBox

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System.Drawing
open System.Windows.Forms

// The magnifying glass of the box (the glyph Search), drawn in a font of icons. A control of its own,
// in the left margin of the box: the box draws its text without painting over it.
type private SearchIcon(fontName: string) as this =
    inherit Control(Dock = DockStyle.Left, TabStop = false)
    // Never with the focus: Tab goes from the box to the next control
    do this.SetStyle(ControlStyles.Selectable, false)

    override this.OnPaint(e) =
        base.OnPaint(e)
        use font = new Font(fontName, float32 this.Font.Height * 0.75f, GraphicsUnit.Pixel)
        TextRenderer.DrawText(e.Graphics, "\uE721", font, this.ClientRectangle, SystemColors.GrayText,
                              TextFormatFlags.HorizontalCenter ||| TextFormatFlags.VerticalCenter ||| TextFormatFlags.NoPadding)

    // The mouse goes to the box under it (WM_NCHITTEST, HTTRANSPARENT): its cursor, its clicks
    override _.WndProc(m: Message byref) =
        if m.Msg = 0x0084 then m.Result <- -1n else base.WndProc(&m)

// A text box for a search: a magnifying glass on the left, and beside it a hint, shown while the box
// is empty without the focus. Without a font of icons, the hint alone.
type SearchBox() as this =
    inherit TextBox()

    let icon = DialogParts.glyphFont.Value |> Option.map (fun name -> new SearchIcon(name))
    let mutable hint = ""
    do icon |> Option.iter this.Controls.Add

    // The icon and the left margin of the text as wide as it, for the font (another DPI too)
    let fitIcon () =
        match icon with
        | Some icon ->
            icon.Width <- this.Font.Height * 11 / 10
            icon.Invalidate()
            if this.IsHandleCreated then
                // EM_SETMARGINS, EC_LEFTMARGIN
                WinAPI.SendMessage(this.Handle, 0x00D3u, 1n, nativeint icon.Width) |> ignore
        | None -> ()

    // Not PlaceholderText: Windows Forms draws it from the left of the box, not from the margin of
    // its text (the icon hid its start). Windows draws its own (EM_SETCUEBANNER) from the margin, but
    // too dark to read in the dark mode.
    member _.Hint
        with get () = hint
        and set (text: string) =
            hint <- text
            this.Invalidate()

    // The icon is sized for the font (fitIcon): scaled with the dialog too (its first layout at
    // another DPI than 96), it covered the start of the text
    override _.ScaleChildren = false

    override _.OnHandleCreated(e) =
        base.OnHandleCreated(e)
        fitIcon ()

    override _.OnFontChanged(e) =
        base.OnFontChanged(e)
        fitIcon ()

    override _.OnGotFocus(e) =
        base.OnGotFocus(e)
        this.Invalidate()

    override _.OnLostFocus(e) =
        base.OnLostFocus(e)
        this.Invalidate()

    // The hint, shown again or not any more without the focus too
    override _.OnTextChanged(e) =
        base.OnTextChanged(e)
        this.Invalidate()

    override _.WndProc(m: Message byref) =
        base.WndProc(&m)
        // WM_PAINT
        if m.Msg = 0x000F && this.TextLength = 0 && not this.Focused then
            use g = this.CreateGraphics()
            let left = match icon with Some icon -> icon.Width | None -> 0
            let r = this.ClientRectangle
            // On the color of the box: all of the hint is drawn also when only a part of the box is
            // painted again, and over itself its smoothed edges became thicker
            TextRenderer.DrawText(g, hint, this.Font, Rectangle(left, r.Top, r.Width - left, r.Height),
                                  SystemColors.GrayText, this.BackColor,
                                  TextFormatFlags.NoPadding ||| TextFormatFlags.NoPrefix ||| TextFormatFlags.EndEllipsis)
