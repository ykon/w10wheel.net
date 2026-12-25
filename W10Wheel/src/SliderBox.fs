module SliderBox

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The slider of a number of a few steps, drawn as those of Windows 11: Windows Forms (11.0.1) draws
// its TrackBar in the old way in its modern styles too. A TrackBar still: its keys and what it is to
// the accessibility are those of Windows, only its drawing, its mouse and its wheel are its own.

open System
open System.Drawing
open System.Drawing.Drawing2D
open System.Windows.Forms

// At 96 DPI
let private THUMB_RADIUS = 10
let private RAIL_HEIGHT = 4

let private WM_MOUSEMOVE = 0x0200
let private WM_LBUTTONDOWN = 0x0201
let private WM_LBUTTONUP = 0x0202
let private WM_LBUTTONDBLCLK = 0x0203
let private WM_MOUSEWHEEL = 0x020A
let private WM_CAPTURECHANGED = 0x0215

// The up arrow and Page Up go to the right, as in Windows 11 (without it, to the left)
let private TBS_DOWNISLEFT = 0x0400

// The middle of the thumb at both ends, in from the edges
let private inset (c: Control) = c.LogicalToDeviceUnits(THUMB_RADIUS) + 1

// From low to up, by step (1 if none): the keys and the wheel move it by a step, the mouse to the
// steps from low. A value between them (e.g. set in the file) is shown as it is. Its size is that
// at 96 DPI, scaled with the dialog. Without "as this": its
// CreateParams is asked for by the constructor of its base.
type SliderBox(low: int, up: int, ?step: int) =
    inherit TrackBar(AutoSize = false, TickStyle = TickStyle.None, Minimum = low, Maximum = up,
                     // Page Up and Page Down: a tenth of the steps, not less than 2
                     SmallChange = defaultArg step 1,
                     LargeChange = defaultArg step 1 * max 2 (((up - low) / defaultArg step 1 + 1) / 10),
                     Size = Size(200, 24))

    let step = defaultArg step 1

    // The value drawn. Not Value, which must not be read while painting: a key moves the control,
    // which paints before it tells its new value, and once read it is not told (no ValueChanged).
    // First 0 or the nearest one, as the control.
    let mutable shown = Math.Clamp(0, low, up)
    let mutable hovered = false
    let mutable dragging = false
    // Where on the thumb it is held: from its middle
    let mutable held = 0
    // Pressed on the thumb at this place, the mouse not moved from there yet
    let mutable still: int option = None
    let dragEnded = Event<unit>()
    // The wheel turned since the last step (less than a notch)
    let mutable turned = 0

    // The middle of the thumb at a value, to the nearest pixel: valueAt gives the value back
    let xOf (c: Control) (value: int) =
        let range = max 1 (up - low)
        inset c + (2 * (c.ClientSize.Width - 2 * inset c) * (value - low) + range) / (2 * range)

    // The nearest step to the place of the mouse
    let valueAt (c: Control) (x: int) =
        let way = max 1 (c.ClientSize.Width - 2 * inset c)
        let steps = (up - low) / step
        low + step * Math.Clamp((2 * (x - inset c) * steps + way) / (2 * way), 0, steps)

    // Pressed by the mouse, until DragEnded: released (also where it was pressed), or the mouse taken
    // by another window
    member _.Dragging = dragging
    member _.DragEnded = dragEnded.Publish

    override _.CreateParams =
        let cp = base.CreateParams
        cp.Style <- cp.Style ||| TBS_DOWNISLEFT
        cp

    override this.OnHandleCreated(e) =
        this.SetStyle(ControlStyles.UserPaint ||| ControlStyles.AllPaintingInWmPaint
                      ||| ControlStyles.OptimizedDoubleBuffer, true)
        base.OnHandleCreated(e)

    override this.OnValueChanged(e) =
        shown <- this.Value
        this.Invalidate()
        base.OnValueChanged(e)

    override this.OnMouseEnter(e) =
        base.OnMouseEnter(e)
        hovered <- true
        this.Invalidate()

    override this.OnMouseLeave(e) =
        base.OnMouseLeave(e)
        hovered <- false
        this.Invalidate()

    override this.OnGotFocus(e) =
        base.OnGotFocus(e)
        turned <- 0
        this.Invalidate()

    override this.OnLostFocus(e) =
        base.OnLostFocus(e)
        this.Invalidate()

    override this.OnChangeUICues(e) =
        base.OnChangeUICues(e)
        this.Invalidate()

    override this.OnEnabledChanged(e) =
        base.OnEnabledChanged(e)
        this.Invalidate()

    override this.OnVisibleChanged(e) =
        base.OnVisibleChanged(e)
        // No MouseLeave comes to a control hidden under the mouse
        if not this.Visible then hovered <- false

    // The thumb goes to the mouse at once, as in Windows 11 (the control's own goes a page toward it);
    // pressed on it, it is held there: a click on it does not change the value, nor does a move at the
    // same place (e.g. up or down), or a value between the steps would go to one.
    // The wheel only with the focus, a step a notch (the control's own: the lines of a notch): without
    // it, the page is scrolled as anywhere else on it, and the setting is not changed in passing.
    override this.WndProc(m: Message byref) =
        let x = int (int16 (m.LParam.ToInt64() &&& 0xFFFFL))
        if m.Msg = WM_LBUTTONDOWN || m.Msg = WM_LBUTTONDBLCLK then
            this.Focus() |> ignore
            dragging <- true
            this.Capture <- true
            let from = x - xOf this shown
            if abs from <= this.LogicalToDeviceUnits(THUMB_RADIUS) then
                held <- from
                still <- Some x
            else
                held <- 0
                still <- None
                this.Value <- valueAt this x
            this.Invalidate()
        elif m.Msg = WM_MOUSEMOVE && dragging then
            if still <> Some x then
                still <- None
                this.Value <- valueAt this (x - held)
        elif m.Msg = WM_LBUTTONUP && dragging then
            // WM_CAPTURECHANGED ends the drag
            this.Capture <- false
        elif m.Msg = WM_CAPTURECHANGED then
            base.WndProc(&m)
            if dragging then
                dragging <- false
                this.Invalidate()
                dragEnded.Trigger()
        elif m.Msg = WM_MOUSEWHEEL then
            if this.Focused then
                turned <- turned + int (int16 ((m.WParam.ToInt64() >>> 16) &&& 0xFFFFL))
                let steps = turned / WinAPI.WHEEL_DELTA
                turned <- turned - steps * WinAPI.WHEEL_DELTA
                this.Value <- Math.Clamp(this.Value + steps * step, low, up)
            elif not (isNull this.Parent) then
                m.Result <- WinAPI.SendMessage(this.Parent.Handle, uint32 m.Msg, m.WParam, m.LParam)
        else
            base.WndProc(&m)

    override this.OnPaint(e: PaintEventArgs) =
        let g = e.Graphics
        g.Clear(this.BackColor)
        let u (n: float32) = n * float32 this.DeviceDpi / 96f
        let dark = Application.IsDarkModeEnabled
        let gray light = if dark then Color.FromArgb(0x5A, 0x5A, 0x5A) else light
        // The rail up to the thumb and its dot, the rail after it, the thumb and its ring
        let accent, rail, thumb, ring =
            if SystemInformation.HighContrast then
                let fore = if this.Enabled then SystemColors.WindowText else SystemColors.GrayText
                (if this.Enabled then SystemColors.Highlight else fore), fore, SystemColors.Window, fore
            else
                let ring = gray (Color.FromArgb(0xC4, 0xC4, 0xC4))
                let thumb = if dark then Color.FromArgb(0x45, 0x45, 0x45) else Color.White
                if this.Enabled then
                    // As the switches (SwitchBox)
                    SwitchBox.onTrackColor Application.SystemVisualSettings.AccentColor dark,
                    (if dark then Color.FromArgb(0x9E, 0x9E, 0x9E) else Color.FromArgb(0x89, 0x89, 0x89)), thumb, ring
                else
                    SystemColors.GrayText, ring, thumb, ring
        let cx = float32 (xOf this shown)
        let cy = float32 this.ClientSize.Height / 2f
        let state = g.Save()
        g.SmoothingMode <- SmoothingMode.AntiAlias
        // The coordinates from the edge of the pixels, not from their middle: both ends alike
        g.PixelOffsetMode <- PixelOffsetMode.Half
        try
            let h = u (float32 RAIL_HEIGHT)
            let line (x1: float32) (x2: float32) (color: Color) =
                use pen = new Pen(color, h, StartCap = LineCap.Round, EndCap = LineCap.Round)
                g.DrawLine(pen, x1, cy, x2, cy)
            let left = h / 2f + 1f
            line left (float32 this.ClientSize.Width - left) rail
            line left cx accent
            let circle (radius: float32) (color: Color) =
                use brush = new SolidBrush(color)
                g.FillEllipse(brush, cx - radius, cy - radius, 2f * radius, 2f * radius)
            let r = u (float32 THUMB_RADIUS)
            circle r ring
            circle (r - u 1f) thumb
            circle (u (if dragging then 4.5f elif hovered && this.Enabled then 6.5f else 5.5f)) accent
        finally
            g.Restore(state)
        if this.Focused && this.ShowFocusCues then
            ControlPaint.DrawFocusRectangle(g, this.ClientRectangle, this.ForeColor, this.BackColor)
