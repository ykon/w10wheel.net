module DeviceList

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The devices in the dialog of the devices (DeviceForm), a card for each with the switch of whether it
// is used for scrolling, as the cards of the settings dialog

open System
open System.Collections.Generic
open System.Drawing
open System.Windows.Forms

open DialogParts

// A row, known by its id: its texts shown as they are (already converted). detail: under its name;
// state: before its switch ("": none); removeText: that of the button that removes it ("": none)
type Row = { id: string; name: string; detail: string; state: string; isOn: bool; removeText: string }

// The controls of a row: what shows it, sets its colors and fonts, fits its texts in a width, and clears
// its tooltips before it is disposed (its labels would be kept by the ToolTip)
type private RowCard =
    { card: SettingsForm.Card; show: Row -> unit; retext: unit -> unit; fit: int -> unit; clearTips: unit -> unit }

// set: the id of a row and its switch, as the user sets it; remove: the id of a row whose button is pressed;
// setSmall: the font of the small texts; cardColor: that of the cards now
type DeviceList(set: string -> bool -> unit, remove: string -> unit, setSmall: Control -> unit, cardColor: unit -> Color) =
    let panel = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
                                     Anchor = (AnchorStyles.Left ||| AnchorStyles.Right), Margin = Padding.Empty)
    do panel.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
    // The texts shortened, whole
    let tips = new ToolTip(AutoPopDelay = 20000, InitialDelay = 500)
    do panel.Disposed.Add(fun _ -> tips.Dispose())
    let cards = Dictionary<string, RowCard>(StringComparer.OrdinalIgnoreCase)
    let mutable width = 0
    let mutable refreshing = false

    // As large as the switches of Windows (as those of the settings dialog, SettingsForm)
    let makeSwitch () =
        let switch = if isModernStyles () then new SwitchBox.SwitchBox() :> CheckBox else new CheckBox()
        switch.AutoSize <- true
        switch.Anchor <- AnchorStyles.Left
        // One replaced is still used by the control: disposed with it
        let fonts = List<Font>()
        switch.Disposed.Add(fun _ -> for f in fonts do f.Dispose())
        let setFont () =
            let font = panel.Font
            let size = font.Size * 1.2f
            if isModernStyles () && (fonts.Count = 0 || fonts.[fonts.Count - 1].Size <> size) then
                fonts.Add(new Font(font.FontFamily, size, font.Style, font.Unit))
                switch.Font <- fonts.[fonts.Count - 1]
        switch, setFont

    // Made once the dialog is scaled (its handle created, see Show): at its DPI
    let makeCard (first: Row) =
        let scaled (l, t, r, b) =
            let f = panel.FindForm().LogicalToDeviceUnits: int -> int
            Padding(f l, f t, f r, f b)
        let mutable row = first
        let textLabel margin = new Label(AutoSize = true, UseMnemonic = false, Anchor = AnchorStyles.Left, Margin = scaled margin)
        let name = textLabel (3, 0, 3, 0)
        let detail = textLabel (3, 2, 3, 0)
        let state = textLabel (3, 0, 9, 0)
        let removeButton = new DialogButton(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left,
                                            Margin = scaled (0, 0, 9, 0), Padding = scaled (4, 0, 4, 0))
        removeButton.Click.Add(fun _ -> remove row.id)
        let switch, setSwitchFont = makeSwitch ()
        switch.Margin <- scaled (3, 3, 3, 3)
        switch.CheckedChanged.Add(fun _ -> if not refreshing then set row.id switch.Checked)
        let flow direction =
            new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = direction,
                                WrapContents = false, Margin = Padding.Empty)
        let left = flow FlowDirection.TopDown
        left.Anchor <- AnchorStyles.Left
        left.Controls.Add(name)
        left.Controls.Add(detail)
        let right = flow FlowDirection.LeftToRight
        right.Anchor <- AnchorStyles.Right
        right.Controls.Add(state)
        right.Controls.Add(removeButton)
        right.Controls.Add(switch)
        let c = new SettingsForm.Card(ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                      Anchor = (AnchorStyles.Left ||| AnchorStyles.Right),
                                      Padding = scaled (9, 8, 12, 8), Margin = scaled (0, 0, 0, 4),
                                      Names = [ name ], Grays = [ detail; state ], Inputs = [ removeButton; switch ])
        c.Right <- Some(right :> Control)
        c.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        c.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        c.Controls.Add(left, 0, 0)
        c.Controls.Add(right, 1, 0)
        let fit (width: int) =
            let w = width - c.Margin.Horizontal - c.Padding.Horizontal - right.GetPreferredSize(Size.Empty).Width
                    - right.Margin.Horizontal
            for l, text in [ name, row.name; detail, row.detail ] do
                let w = w - l.Margin.Horizontal
                let short = shortenMiddle l w text
                // On several lines on a row to be removed: maybe all that tells it from another
                let isWrapped = short <> text && l = detail && row.removeText <> ""
                l.MaximumSize <- (if isWrapped then Size(max w 1, 0) else Size.Empty)
                let shown = if isWrapped then text else short
                if l.Text <> shown then l.Text <- shown
                let tip = if shown = text then "" else text
                if tips.GetToolTip(l) <> tip then tips.SetToolTip(l, tip)
        { card = c
          show = (fun r ->
              row <- r
              detail.Visible <- r.detail <> ""
              state.Visible <- r.state <> ""
              state.Text <- r.state
              removeButton.Visible <- r.removeText <> ""
              removeButton.Text <- r.removeText
              switch.Checked <- r.isOn
              let whole = if r.detail = "" then r.name else r.name + ", " + r.detail
              switch.AccessibleName <- whole
              removeButton.AccessibleName <- r.removeText + ", " + whole)
          retext = (fun () ->
              c.BackColor <- cardColor ()
              setSmall detail
              setSmall state
              setSmall removeButton
              removeButton.BackColor <- SettingsForm.Card.ButtonColor
              setSwitchFont ())
          fit = fit
          clearTips = (fun () -> for l in [ name; detail ] do tips.SetToolTip(l, "")) }

    let layingOut (f: unit -> unit) =
        panel.SuspendLayout()
        refreshing <- true
        try
            f ()
        finally
            refreshing <- false
            panel.ResumeLayout(true)

    member _.Panel = panel

    // The cards kept for the rows still there (their focus): the others removed, the new ones added.
    // enabled: whether the switches can be changed.
    member _.Show (rows: Row[], enabled: bool) =
        let form = panel.FindForm()
        if not (isNull form) && form.IsHandleCreated then
            layingOut (fun () ->
                let ids = HashSet<string>(rows |> Array.map (fun r -> r.id), cards.Comparer)
                for id in Array.ofSeq cards.Keys do
                    if not (ids.Contains id) then
                        let c = cards.[id].card
                        cards.[id].clearTips ()
                        cards.Remove(id) |> ignore
                        panel.Controls.Remove(c)
                        // Later: it may be its switch that is being handled
                        form.BeginInvoke(Action(c.Dispose)) |> ignore
                rows |> Array.iteri (fun i row ->
                    if not (cards.ContainsKey row.id) then
                        let c = makeCard row
                        cards.[row.id] <- c
                        panel.Controls.Add(c.card)
                        c.retext ()
                    let c = cards.[row.id]
                    if panel.Controls.GetChildIndex(c.card) <> i then panel.Controls.SetChildIndex(c.card, i)
                    c.card.TabIndex <- i
                    c.card.Active <- enabled
                    c.show row
                    if width > 0 then c.fit width))

    // The width that the dialog leaves to the list
    member _.Fit (w: int) =
        if w <> width then
            width <- w
            layingOut (fun () -> for c in cards.Values do c.fit width)

    // The colors and the fonts of the dialog may have changed
    member _.Retext () =
        layingOut (fun () ->
            for c in cards.Values do
                c.retext ()
                if width > 0 then c.fit width)
