module SwitchBox

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *
 * The drawing of the switch follows AnimatedToggleSwitchRenderer and ToggleSwitchMetrics of
 * Windows Forms (dotnet/winforms, release/11.0), Copyright (c) .NET Foundation and Contributors,
 * licensed under the MIT License.
 *)

// TEMPORARY: a switch drawn by W10Wheel, until the .NET runtime it is built with draws the switch
// of Windows Forms as Windows 11 does. Windows Forms 11.0.1 draws the thumb of a switch turned on
// in black or white, whichever reads better on the accent color: black on the blue of Windows in
// the light mode too (Windows: white), and touching the border on the right; the track turned off
// in the same gray in both modes. Fixed by dotnet/winforms#15270, in release/11.0 after 11.0.1
// (expected in 11.0.2). Drawn here as that fix draws it: the colors of the modes, the accent
// color of Windows (kept readable with the thumb), a gap between the thumb and the border, the
// thumb a little larger under the mouse, the moves animated.
// To go back once the runtime is fixed: remove this file, and make the switches a CheckBox with
// Appearance.ToggleSwitch again (SettingsForm.makeCheckBox). SliderBox takes its color from here
// (onTrackColor): kept there then.

open System
open System.Diagnostics
open System.Drawing
open System.Drawing.Drawing2D
open System.Windows.Forms

// The color math of Windows Forms (PopupButtonColorMath, AnimatedControlRenderer)

let private blend (a: Color) (b: Color) (amount: float32) =
    let amount = Math.Clamp(amount, 0f, 1f)
    let ch (x: byte) (y: byte) = int (MathF.Round(float32 x + (float32 y - float32 x) * amount))
    Color.FromArgb(ch a.A b.A, ch a.R b.R, ch a.G b.G, ch a.B b.B)

let private luminance (c: Color) = (0.299f * float32 c.R + 0.587f * float32 c.G + 0.114f * float32 c.B) / 255f

// WCAG
let private relativeLuminance (c: Color) =
    let linear (ch: byte) =
        let v = float32 ch / 255f
        if v <= 0.04045f then v / 12.92f else MathF.Pow((v + 0.055f) / 1.055f, 2.4f)
    0.2126f * linear c.R + 0.7152f * linear c.G + 0.0722f * linear c.B

let internal contrastRatio (a: Color) (b: Color) =
    let la, lb = relativeLuminance a, relativeLuminance b
    (max la lb + 0.05f) / (min la lb + 0.05f)

// The shade of the focus: towards black for a light color, towards white for a dark one
let private shade (c: Color) (amount: float32) =
    let toward = blend c (if luminance c > 0.5f then Color.Black else Color.White) 0.08f
    blend c toward amount

let private darkModeOffThumb = Color.FromArgb(0xCF, 0xCE, 0xCD)
let private darkModeOffBorder = Color.FromArgb(0x9E, 0x9E, 0x9E)
let private lightModeOffBorder = Color.FromArgb(0x89, 0x89, 0x89)
let private lightModeOffThumb = Color.FromArgb(0x5D, 0x5D, 0x5D)
let private lightModeOffTrack = Color.WhiteSmoke

// The thumb turned on: white in the light mode, black in the dark one (as Windows)
let internal onThumbColor (darkMode: bool) = if darkMode then Color.Black else Color.White

let internal thumbColor (darkMode: bool) (onAmount: float32) (focus: float32) =
    let off = if darkMode then darkModeOffThumb else lightModeOffThumb
    blend (shade off focus) (onThumbColor darkMode) onAmount

let private readableOn (track: Color) (thumb: Color) =
    contrastRatio thumb track >= 3f && contrastRatio thumb (shade track 1f) >= 3f

// The track turned on: the accent color, else as little towards white (dark mode) or black (light
// mode) as gives a contrast of 3 with the thumb
let internal onTrackColor (accent: Color) (darkMode: bool) =
    let thumb = onThumbColor darkMode
    if readableOn accent thumb then accent
    else
        let pole = if darkMode then Color.White else Color.Black
        let mutable result = pole
        let mutable low = 0f
        let mutable high = 1f
        for _ in 1 .. 10 do
            let amount = (low + high) / 2f
            let candidate = blend accent pole amount
            if readableOn candidate thumb then
                result <- candidate
                high <- amount
            else low <- amount
        result

// The sizes of the switch for its font (ToggleSwitchMetrics): twice as wide as high
type private Metrics =
    { Width: int; Height: int; Thumb: int; HoverThumb: int; Border: int; TextGap: int }

let private metricsOf (c: Control) =
    let height = max (c.LogicalToDeviceUnits(13)) (int (float32 c.Font.Height * 0.9f))
    let least = max 1 (c.LogicalToDeviceUnits(1))
    let border = max least (height / 12)
    let largest = max 1 (height - 2 * border)
    let thumb = max 1 (min (height - 2 * (border + least)) (int (MathF.Floor(float32 largest / 1.1f))))
    { Width = 2 * height; Height = height; Thumb = thumb
      HoverThumb = min largest (max thumb (int (MathF.Ceiling(float32 thumb * 1.1f))))
      Border = border; TextGap = max (2 * least) (height / 3) }

let private ANIMATION_MS = 150.0

// Around the track: room for the half of its border out of its bounds and the antialiasing, and
// for the focus rectangle (1 pixel in from the edge) apart from it; the same on all sides (no gap
// for a text: the switch has none), so that it is aligned with the controls above and below it
let private marginOf (c: Control) (m: Metrics) = max 1 (m.Border / 2 + 1) + c.LogicalToDeviceUnits(2)

// A check box drawn as a switch with no text (its name is its AccessibleName, shown by its card):
// Appearance.ToggleSwitch kept for what it is to the accessibility, its drawing and size its own
type SwitchBox() as this =
    inherit CheckBox()

    // Drawn (animated): the place of the thumb and the color turned on (0 off, 1 on), the mouse
    // over it and the focus (0 - 1)
    let mutable initialized = false
    // Between MouseEnter and MouseLeave (not the cursor over it: a dialog over the switch takes the
    // mouse with the cursor still there)
    let mutable hovered = false
    let mutable position = 0f
    let mutable hover = 0f
    let mutable focus = 0f
    let mutable fromPosition = 0f
    let mutable fromHover = 0f
    let mutable fromFocus = 0f
    let mutable toPosition = 0f
    let mutable toHover = 0f
    let mutable toFocus = 0f
    let clock = Stopwatch()
    let timer = new Timer(Interval = 15)

    let settle () =
        timer.Stop()
        position <- toPosition
        hover <- toHover
        focus <- toFocus

    // From where it is drawn to the targets: at once if the animations of Windows are off, or the
    // switch is not shown (e.g. set by refresh before the dialog is shown)
    let animate () =
        if position = toPosition && hover = toHover && focus = toFocus then
            // Nothing to move (e.g. the focus taken by a click, with no focus cues)
            timer.Stop()
        elif not initialized || not this.IsHandleCreated || not this.Visible
           || not Application.SystemVisualSettings.ClientAreaAnimationEnabled then
            initialized <- true
            settle ()
            this.Invalidate()
        else
            fromPosition <- position
            fromHover <- hover
            fromFocus <- focus
            clock.Restart()
            timer.Start()
            this.Invalidate()

    let target () =
        toPosition <- (if this.Checked then 1f else 0f)
        toHover <- (if hovered && this.Enabled then 1f else 0f)
        toFocus <- (if this.Focused && this.ShowFocusCues then 1f else 0f)

    let retarget () =
        target ()
        animate ()

    do
        this.Appearance <- Appearance.ToggleSwitch
        this.DoubleBuffered <- true
        timer.Tick.Add(fun _ ->
            let progress = min 1.0 (clock.Elapsed.TotalMilliseconds / ANIMATION_MS)
            // Ease out
            let eased = float32 (1.0 - (1.0 - progress) * (1.0 - progress))
            let lerp a b = a + (b - a) * eased
            position <- lerp fromPosition toPosition
            hover <- lerp fromHover toHover
            focus <- lerp fromFocus toFocus
            if progress >= 1.0 then settle ()
            this.Invalidate())

    override this.GetPreferredSize(_: Size) =
        let m = metricsOf this
        let margin = marginOf this m
        Size(m.Width + 2 * margin + this.Padding.Horizontal, m.Height + 2 * margin + this.Padding.Vertical)

    override this.OnCheckedChanged(e) =
        base.OnCheckedChanged(e)
        retarget ()

    override this.OnMouseEnter(e) =
        base.OnMouseEnter(e)
        hovered <- true
        retarget ()

    override this.OnMouseLeave(e) =
        base.OnMouseLeave(e)
        hovered <- false
        retarget ()

    override this.OnGotFocus(e) =
        base.OnGotFocus(e)
        retarget ()

    override this.OnLostFocus(e) =
        base.OnLostFocus(e)
        retarget ()

    // The focus cues shown by a key after a focus taken by a click
    override this.OnChangeUICues(e) =
        base.OnChangeUICues(e)
        retarget ()

    override this.OnEnabledChanged(e) =
        base.OnEnabledChanged(e)
        retarget ()
        // Its colors changed with no move
        this.Invalidate()

    override this.OnVisibleChanged(e) =
        base.OnVisibleChanged(e)
        if not this.Visible then
            hovered <- false
            target ()
        // Shown where it is, not moving from where it was hidden
        settle ()

    // Not Windows Forms' drawing (base.OnPaint)
    override this.OnPaint(e: PaintEventArgs) =
        // Drawn where it is at first (in this paint, not asking for another)
        if not initialized then
            initialized <- true
            target ()
            settle ()
        let g = e.Graphics
        g.Clear(this.BackColor)
        let m = metricsOf this
        let content = Rectangle(this.Padding.Left, this.Padding.Top,
                                max 0 (this.ClientSize.Width - this.Padding.Horizontal),
                                max 0 (this.ClientSize.Height - this.Padding.Vertical))
        if content.Width > 0 && content.Height > 0 then
            // On the left of its place, in the middle of its height
            let margin = marginOf this m
            let x = max content.Left (min (max content.Left (content.Right - m.Width)) (content.Left + margin))
            let y = content.Top + max 0 ((content.Height - m.Height) / 2)
            let r = Rectangle(x, y, m.Width, m.Height)

            let highContrast = SystemInformation.HighContrast
            let darkMode = Application.IsDarkModeEnabled
            let enabled = this.Enabled
            let on = if highContrast then SystemColors.Highlight
                     else onTrackColor Application.SystemVisualSettings.AccentColor darkMode
            let off = if highContrast then SystemColors.Window
                      elif darkMode then SystemColors.ControlDark else lightModeOffTrack
            let highContrastFore = blend SystemColors.WindowText SystemColors.HighlightText position
            let focusAmount = if enabled && not highContrast then focus else 0f
            let track = if enabled then shade (blend off on position) focusAmount else SystemColors.Control
            let border =
                if not enabled then SystemColors.GrayText
                elif highContrast then highContrastFore
                else shade (blend (if darkMode then darkModeOffBorder else lightModeOffBorder) on position) focusAmount
            let thumb =
                if not enabled then SystemColors.GrayText
                elif highContrast then highContrastFore
                else thumbColor darkMode position focusAmount

            // The thumb with a gap to the border at both ends, larger under the mouse
            let d = m.Thumb |> float32 |> fun t -> t + (float32 m.HoverThumb - t) * (if enabled then hover else 0f)
            let thumbInset = float32 m.Border / 2f + float32 (this.LogicalToDeviceUnits(1))
            let travel = float32 r.Width - d - 2f * thumbInset
            let thumbBounds = RectangleF(float32 r.X + thumbInset + travel * position,
                                         float32 r.Y + (float32 r.Height - d) / 2f, d, d)

            let smoothing = g.SmoothingMode
            g.SmoothingMode <- SmoothingMode.AntiAlias
            try
                let radius = float32 (min r.Width r.Height) / 2f
                use path = new GraphicsPath()
                path.AddArc(float32 r.X, float32 r.Y, radius * 2f, radius * 2f, 180f, 90f)
                path.AddArc(float32 r.Right - radius * 2f, float32 r.Y, radius * 2f, radius * 2f, 270f, 90f)
                path.AddArc(float32 r.Right - radius * 2f, float32 r.Bottom - radius * 2f, radius * 2f, radius * 2f, 0f, 90f)
                path.AddArc(float32 r.X, float32 r.Bottom - radius * 2f, radius * 2f, radius * 2f, 90f, 90f)
                path.CloseFigure()
                use trackBrush = new SolidBrush(track)
                use borderPen = new Pen(border, float32 m.Border)
                use thumbBrush = new SolidBrush(thumb)
                g.FillPath(trackBrush, path)
                g.DrawPath(borderPen, path)
                g.FillEllipse(thumbBrush, thumbBounds)
            finally
                g.SmoothingMode <- smoothing
        if this.Focused && this.ShowFocusCues then
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(this.ClientRectangle, -1, -1),
                                            this.ForeColor, this.BackColor)

    override this.Dispose(disposing: bool) =
        if disposing then timer.Dispose()
        base.Dispose(disposing)
