module DeviceForm

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.Collections.Generic
open System.Drawing
open System.Windows.Forms

open DialogParts

// The error of a file not written (the tests answer it)
let mutable internal showErrorPage: Form -> TaskDialogPage -> unit =
    fun form page -> TaskDialog.ShowDialog(form, page, TaskDialogStartupLocation.CenterOwner) |> ignore

// The dialog of what belongs to the devices, common to all the properties, apart from SettingsDialog:
// a tab for which of them scroll (set and stored at once), and one for the remapping of their buttons
// (at Apply). Built at 96 DPI and scaled by WinForms PerMonitorV2, following SettingsForm / MessageForm.

let private makeChoices (physButton: int): Remap.Target[] =
    let others =
        [ 0 .. Remap.BUTTON_COUNT - 1 ]
        |> List.filter ((<>) physButton)
        |> List.map Remap.Target.Button
    (Remap.Target.NoChange :: others) @ [ Remap.Target.Disabled ]
    |> Array.ofList

// The mapping of a device as edited in the dialog: its own is kept while another choice is selected
type private Draft = { choice: Remap.Choice; own: Remap.Target[] option }

// An item of the list of the devices: the common mapping (None), or a device
type private DeviceItem = { id: string option; name: string }

let private mappingChoices =
    [| Remap.Choice.Common, "Common mapping"; Remap.Choice.Own, "Own mapping"; Remap.Choice.Off, "No remapping" |]
let private noTargets = Array.create Remap.BUTTON_COUNT Remap.Target.NoChange

// For the tests (W10Wheel.Tests): the dialog shown with nothing seen on the desktop (fully transparent,
// clicked through, not in the taskbar) and never activated, so that the user's work goes on. It is
// shown still: its layout is that of a dialog shown (its handles, the DPI of its display).
let mutable internal showHiddenForTests = false

// The tabs of Windows Forms are of about the same color, selected or not: drawn as a text with a line in
// the accent color under the one selected, the others in gray. All of the control is drawn: in the dark
// mode, the rest is light once the tabs only are drawn by their owner (DrawItem).
type private Tabs() as this =
    inherit TabControl()
    let mutable hovered = -1
    do this.SetStyle(ControlStyles.UserPaint ||| ControlStyles.AllPaintingInWmPaint ||| ControlStyles.OptimizedDoubleBuffer
                     ||| ControlStyles.ResizeRedraw, true)

    // The tabs as large as the longest text needs: a control drawn so does not tell Windows its font
    member this.FitTabs () =
        let sizes = [ for p in this.TabPages -> measuring this TextFormatFlags.NoPrefix (fun measure -> measure p.Text) ]
        let size = Size((sizes |> List.map (fun s -> s.Width) |> List.max) + this.LogicalToDeviceUnits(16),
                        (sizes |> List.map (fun s -> s.Height) |> List.max) + this.LogicalToDeviceUnits(12))
        if this.ItemSize <> size then this.ItemSize <- size

    member private this.Hover (index: int) =
        if index <> hovered then
            hovered <- index
            this.Invalidate()

    override this.OnPaint (e: PaintEventArgs) =
        let g = e.Graphics
        g.Clear(if isNull this.Parent then SystemColors.Control else this.Parent.BackColor)
        if this.TabCount > 0 then
            let highContrast = SystemInformation.HighContrast
            let bottom = this.GetTabRect(0).Bottom
            use border = new SolidBrush(SettingsForm.Card.FrameColor)
            g.FillRectangle(border, 0, bottom - 1, this.Width, 1)
            for i in 0 .. this.TabCount - 1 do
                let r = this.GetTabRect(i)
                let selected = i = this.SelectedIndex
                let color = if selected || i = hovered || highContrast then SystemColors.ControlText else SystemColors.GrayText
                TextRenderer.DrawText(g, this.TabPages.[i].Text, this.Font, r, color,
                                      TextFormatFlags.HorizontalCenter ||| TextFormatFlags.VerticalCenter ||| TextFormatFlags.NoPrefix)
                if selected then
                    // As the switches
                    let accent =
                        if highContrast then SystemColors.Highlight
                        else SwitchBox.onTrackColor Application.SystemVisualSettings.AccentColor Application.IsDarkModeEnabled
                    use line = new SolidBrush(accent)
                    let height = this.LogicalToDeviceUnits(3)
                    g.FillRectangle(line, r.X, bottom - height, r.Width, height)
                    if this.Focused && this.ShowFocusCues then
                        ControlPaint.DrawFocusRectangle(g, Rectangle(r.X + 1, r.Y + 1, r.Width - 2, bottom - height - r.Y - 2))

    // Windows draws again only the tabs it has changed
    override this.OnSelectedIndexChanged (e: EventArgs) =
        base.OnSelectedIndexChanged(e)
        this.Invalidate()

    override this.OnGotFocus (e: EventArgs) =
        base.OnGotFocus(e)
        this.Invalidate()

    override this.OnLostFocus (e: EventArgs) =
        base.OnLostFocus(e)
        this.Invalidate()

    override this.OnMouseMove (e: MouseEventArgs) =
        base.OnMouseMove(e)
        this.Hover(seq { 0 .. this.TabCount - 1 } |> Seq.tryFind (fun i -> this.GetTabRect(i).Contains(e.Location)) |> Option.defaultValue -1)

    override this.OnMouseLeave (e: EventArgs) =
        base.OnMouseLeave(e)
        this.Hover -1

// The tabs, in their order
[<RequireQualifiedAccess>]
type Tab = Devices = 0 | Remapping = 1

// convTarget: the texts of the remap targets (Locale.convRemapTarget), apart from conv; setScroll:
// whether the device of an ID is used for scrolling, set by the user; onApplied: a remapping applied;
// removeDevice: the settings of a device not connected removed by the user, whether they were (asked
// first, over the dialog)
type DeviceDialog(conv: string -> string, convTarget: string -> string, isAdmin: unit -> bool,
                  restartAsAdmin: IWin32Window -> unit, isRestarting: unit -> bool,
                  ?setScroll: string -> bool -> unit, ?onApplied: unit -> unit,
                  ?removeDevice: IWin32Window -> string -> bool) =
    let setScroll = defaultArg setScroll (fun _ _ -> ())
    let removeDevice = defaultArg removeDevice (fun _ _ -> false)
    let onApplied = defaultArg onApplied ignore
    let form = new DialogForm(showHiddenForTests)
    let fonts = DialogFonts(form)
    let mutable laidOut = false
    // Where it is first shown (StartAt), None: centered
    let mutable place: Place option = None
    let mutable refreshing = false

    let root = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                    ColumnCount = 1, Padding = Padding(9))
    // Both tabs as large as the larger one needs (fitTabs): the dialog keeps its size
    let tabs = new Tabs(SizeMode = TabSizeMode.Fixed, Margin = Padding(3))
    let devicePage, remapPage = new TabPage(), new TabPage()
    let closeButton = new DialogButton(AutoSize = true, Anchor = AnchorStyles.Right, Margin = Padding(3, 6, 3, 3))

    // The first tab: the list of the devices, scrolled if there are many
    let deviceScroll = new Panel(Dock = DockStyle.Fill, AutoScroll = true, Padding = Padding(12))
    let deviceRoot = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                          ColumnCount = 1, Location = Point(12, 12))
    let headingLabel = new Label(AutoSize = true, Margin = Padding(3, 0, 3, 3))
    let smallLabel (margin: Padding) = new Label(AutoSize = true, Margin = margin, ForeColor = SystemColors.GrayText)
    let explanationLabel = smallLabel (Padding(3, 0, 3, 9))
    let sameLabel = smallLabel (Padding(3, 5, 3, 3))
    let listStatusPanel, listStatusIcon, listStatusLabel, setListStatusIcon = makeNoteRow ()

    // The second tab
    let remapRoot = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                         ColumnCount = 1, Location = Point(9, 9))

    let adminPanel, adminIcon, adminLabel, setAdminIcon = makeNoteRow ()
    let mutable restartButton: Button option = None

    let enabledCheck = new CheckBox(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(3, 4, 3, 8))

    // In the dark mode in the color of the cards of the settings dialog: the window color is lighter.
    // Else in the window color: that of its cards is about the color of this dialog in the light mode.
    // Set at each retext: high contrast may have been turned on or off.
    let cardColor () = if SettingsForm.darkCards () then SettingsForm.Card.Color else SystemColors.Window
    let card = new TableLayoutPanel(BackColor = cardColor (), Padding = Padding(16, 12, 16, 12),
                                    AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                    ColumnCount = 2, RowCount = Remap.BUTTON_COUNT,
                                    Anchor = (AnchorStyles.Left ||| AnchorStyles.Right))

    // The device whose mapping is shown, and which it uses: the second row only for a device
    let deviceCard = new TableLayoutPanel(BackColor = cardColor (), Padding = Padding(16, 12, 16, 12),
                                          AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                          ColumnCount = 2, RowCount = 3, Margin = Padding(3, 3, 3, 9),
                                          Anchor = (AnchorStyles.Left ||| AnchorStyles.Right))
    let fieldLabel () = new Label(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(3, 6, 16, 6))
    let deviceLabel, mappingLabel = fieldLabel (), fieldLabel ()
    // As wide as the card leaves, whatever the names: the dialog does not widen for them
    let fieldCombo () =
        new DialogComboBox(Width = 100, Margin = Padding(3, 3, 3, 3),
                     Anchor = (AnchorStyles.Left ||| AnchorStyles.Right))
    let deviceCombo, mappingCombo = fieldCombo (), fieldCombo ()
    // As wide as the card leaves too
    let lastUsedLabel = new Label(AutoSize = false, Width = 100, UseMnemonic = false,
                                  Anchor = (AnchorStyles.Left ||| AnchorStyles.Right),
                                  Margin = Padding(3, 0, 3, 6), ForeColor = SystemColors.GrayText)

    let choices = Array.init Remap.BUTTON_COUNT makeChoices
    let buttonLabels =
        Array.init Remap.BUTTON_COUNT (fun _ ->
            new Label(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(3, 6, 16, 6)))
    let combos =
        Array.init Remap.BUTTON_COUNT (fun _ ->
            new DialogComboBox(Anchor = AnchorStyles.Right,
                         Margin = Padding(3, 3, 3, 3)))

    let statusPanel, statusIcon, statusLabel, setStatusIcon = makeNoteRow ()

    let bottom = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                      ColumnCount = 2, Anchor = (AnchorStyles.Left ||| AnchorStyles.Right),
                                      Margin = Padding(0, 6, 0, 0))
    let clearButton = new DialogButton(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(0, 0, 12, 0))
    let applyButton = new DialogButton(AutoSize = true, Anchor = AnchorStyles.Right, Margin = Padding.Empty)

    let tips = new ToolTip(AutoPopDelay = 20000, InitialDelay = 500)

    let REMAP_NOT_SAVED = "The changes could not be saved to the remap file"
    let DEVICES_NOT_SAVED = "The changes could not be saved to the devices file"
    // What the last Apply could not write, while there are changes left for that file
    let mutable notSaved: string option = None
    // The writes of the file of the devices then (DeviceSettings.getWrites)
    let mutable writesThen = 0

    // A row of the list whose button was pressed (set below)
    let mutable removeRow: string -> unit = ignore
    let deviceList = DeviceList.DeviceList(setScroll, (fun id -> removeRow id), fonts.SetSmall, cardColor)

    let withRefreshing f =
        refreshing <- true
        try f () finally refreshing <- false

    let measureWidth (ctrl: Control) (text: string) =
        if form.IsHandleCreated then
            use g = form.CreateGraphics()
            TextRenderer.MeasureText(g, text, ctrl.Font).Width
        else
            TextRenderer.MeasureText(text, ctrl.Font).Width

    let fitComboBoxes () =
        let textWidth =
            combos
            |> Array.collect (fun cb ->
                cb.Items |> Seq.cast<obj> |> Seq.map (fun item -> measureWidth cb (string item)) |> Array.ofSeq)
            |> Array.fold max 0
        let sample = combos.[0]
        let scrollW = SystemInformation.GetVerticalScrollBarWidthForDpi(sample.DeviceDpi)
        let padding = if isModernStyles () then 20 else 10
        let width = max (textWidth + scrollW + sample.LogicalToDeviceUnits(padding)) (sample.LogicalToDeviceUnits(160))
        for cb in combos do
            cb.Width <- width
            cb.DropDownWidth <- width

    // The mappings as edited: the common one, and those of the devices touched
    let mutable common: Remap.Target[] = noTargets
    let drafts = Dictionary<string, Draft>(StringComparer.OrdinalIgnoreCase)
    // The devices listed, and the one shown
    let mutable items: DeviceItem[] = [| { id = None; name = "" } |]
    let mutable selected: string option = None
    // What the list shows, to be made again only if it changes
    let mutable listed: string[] = [||]

    // The tabs as large as the second one needs with all its rows, or grown for a longer text. The
    // first one has that place for its list.
    let mutable remapSize = Size.Empty
    let fitTabs () =
        let needed = remapRoot.GetPreferredSize(Size.Empty) + Size(remapRoot.Left * 2, remapRoot.Top * 2)
        remapSize <- Size(max remapSize.Width needed.Width, max remapSize.Height needed.Height)
        tabs.FitTabs ()
        let frame = tabs.Size - tabs.DisplayRectangle.Size
        let size = remapSize + frame
        if tabs.Size <> size then tabs.Size <- size
        // The list as wide as its tab, the bar of a long one left out
        let bar = SystemInformation.GetVerticalScrollBarWidthForDpi(form.DeviceDpi)
        let width = remapSize.Width - deviceScroll.Padding.Horizontal - bar
        if width > 0 then
            deviceRoot.MinimumSize <- Size(width, 0)
            for l in [ headingLabel; explanationLabel; sameLabel ] do l.MaximumSize <- Size(width - l.Margin.Horizontal, 0)
            listStatusLabel.MaximumSize <- Size(width - listStatusPanel.Margin.Horizontal - listStatusLabel.Font.Height - listStatusLabel.Margin.Horizontal, 0)
            deviceList.Fit width

    let appliedOf (id: string): Remap.DeviceMap option =
        Remap.getDevices () |> Array.tryFind (fun d -> DeviceSettings.sameId d.id id)

    let draftOf (id: string): Draft =
        match drafts.TryGetValue id with
        | true, draft -> draft
        | _ ->
            match appliedOf id with
            | Some d -> { choice = d.choice; own = (if d.choice = Remap.Choice.Own then Some d.targets else None) }
            | None -> { choice = Remap.Choice.Common; own = None }

    // Whether the mapping of a device is not as applied. One whose values in the file are not valid is
    // changed once a value is set or cleared, whatever is shown.
    let isChanged (id: string): bool =
        match drafts.TryGetValue id with
        | true, draft ->
            match appliedOf id with
            | Some d ->
                d.hasInvalidValue || draft.choice <> d.choice || (d.choice = Remap.Choice.Own && draft.own <> Some d.targets)
            | None -> draft.choice <> Remap.Choice.Common
        | _ -> false
    let changedDevices (): string list = drafts.Keys |> Seq.filter isChanged |> List.ofSeq

    let shownChoice () =
        match selected with
        | Some id -> (draftOf id).choice
        | None -> Remap.Choice.Common

    // What the rows of the buttons show
    let shownTargets (): Remap.Target[] =
        match selected with
        | None -> common
        | Some id ->
            match draftOf id with
            | { choice = Remap.Choice.Own; own = own } -> Option.defaultValue noTargets own
            | { choice = Remap.Choice.Off } -> noTargets
            | _ -> common

    let draftConfig (): Remap.Config =
        { enabled = enabledCheck.Checked
          targets = common }

    let draftChanges (): Remap.DeviceChange list =
        [ for id in changedDevices () ->
            let draft = drafts.[id]
            { id = id; choice = draft.choice; targets = Option.defaultValue noTargets draft.own } ]

    let isCommonDirty (): bool = common <> (Remap.getConfig ()).targets
    let isEnabledDirty (): bool = enabledCheck.Checked <> (Remap.getConfig ()).enabled
    let isDirty (): bool = isEnabledDirty () || isCommonDirty () || not (changedDevices ()).IsEmpty

    // Why the changes cannot be applied
    let draftErrors () = if isDirty () then Remap.validateChanges (draftConfig ()) (draftChanges ()) else []

    // A text in the width that a control leaves to it, whole in its tooltip
    let shortened (c: Control) (width: int) (text: string) = shortenMiddle c (max width (c.LogicalToDeviceUnits(40))) text
    let setTip (c: Control) (text: string) = if tips.GetToolTip(c) <> text then tips.SetToolTip(c, text)

    let nameOf (id: string option): string =
        match id with
        | None -> conv "Common mapping"
        | Some id ->
            items |> Array.tryFind (fun d -> d.id |> Option.exists (DeviceSettings.sameId id))
            |> Option.map (fun d -> d.name) |> Option.defaultValue id

    let updateAdminControl () =
        restartButton |> Option.iter (fun b -> b.Enabled <- not (isRestarting ()))

    // The state of the mapping shown, if it is as applied: why it does not work
    let stoppedText (): string option =
        if isEnabledDirty () then None
        else
            match selected with
            | Some id when shownChoice () <> Remap.Choice.Common ->
                if isChanged id then None
                else
                    appliedOf id |> Option.bind (fun d -> d.stopped) |> Option.map (function
                        | Remap.Stopped.ByTrigger b -> Remap.pausedMessage b
                        | Remap.Stopped.InvalidFile -> "The devices file contains invalid settings: this device is not remapped")
            | _ -> if isCommonDirty () then None else Remap.getPausedMessage ()

    // An error is that of the mapping shown first, else with the name of its device: as shown, and whole
    // for the tooltip ("" if it is shown so)
    let errorText (errors: (string option * string) list): (string * string) option =
        let isShown (id: string option, _) =
            match id, selected with
            | None, None -> true
            | Some a, Some b -> DeviceSettings.sameId a b
            | _ -> false
        match List.tryFind isShown errors, errors with
        | Some(_, msg), _ -> Some(conv msg, "")
        | None, (id, msg) :: _ ->
            let name = nameOf id
            let shown = shortened statusLabel (statusLabel.MaximumSize.Width * 2 / 3) name
            let withName (name: string) = sprintf "%s: %s" name (conv msg)
            Some(withName shown, (if shown = name then "" else withName name))
        | None, [] -> None

    let updateState () =
        let admin = isAdmin ()
        enabledCheck.Enabled <- admin
        let changeable = admin && enabledCheck.Checked
        // Also to look at the settings while they cannot be changed
        deviceCombo.Enabled <- DeviceSettings.isLoaded ()
        mappingCombo.Enabled <- changeable
        let editable = changeable && (selected.IsNone || shownChoice () = Remap.Choice.Own)
        for cb in combos do cb.Enabled <- editable
        clearButton.Enabled <- editable

        let errors = draftErrors ()

        // Nothing left to be saved in that file, or it has been written since (by the first tab)
        if notSaved = Some DEVICES_NOT_SAVED && ((changedDevices ()).IsEmpty || DeviceSettings.getWrites () <> writesThen)
           || notSaved = Some REMAP_NOT_SAVED && not (isEnabledDirty () || isCommonDirty ()) then
            notSaved <- None
        applyButton.Enabled <- admin && isDirty () && errors.IsEmpty
        updateAdminControl ()

        let warning =
            errorText errors
            |> Option.orElseWith (fun () -> stoppedText () |> Option.map (fun text -> conv text, ""))
            |> Option.orElseWith (fun () ->
                if notSaved.IsSome then notSaved
                elif not (DeviceSettings.isLoaded ()) then
                    Some "The devices file could not be read: only the common mapping can be changed"
                else
                    Remap.getLoadError () |> Option.map (function
                        | Remap.ReadError _ -> "The remap file could not be read: remapping is disabled"
                        | Remap.InvalidFile _ -> "The remap file contains invalid settings: remapping is disabled")
                |> Option.map (fun text -> conv text, ""))
        setTip statusLabel (warning |> Option.map snd |> Option.defaultValue "")
        keepingOnScreen form (fun () ->
            match warning with
            | Some(text, _) -> showNote statusIcon statusLabel setStatusIcon NoteKind.Warning text
            | None -> showNote statusIcon statusLabel setStatusIcon NoteKind.Plain (conv "Click Apply to save and activate changes")
            fitTabs ())

    // The state of the first tab: the changes of its switches are stored at once, and may stop a mapping
    let updateListState () =
        let warning =
            if not (DeviceSettings.isLoaded ()) then Some "The devices file could not be read: the devices cannot be changed"
            elif DeviceSettings.getStoreError().IsSome then Some DEVICES_NOT_SAVED
            // A device used for scrolling again: the trigger takes a button of its mapping
            elif isAdmin () then Remap.getDevicePausedMessage ()
            else None
        match warning with
        | Some text -> showNote listStatusIcon listStatusLabel setListStatusIcon NoteKind.Warning (conv text)
        | None -> showNote listStatusIcon listStatusLabel setListStatusIcon NoteKind.Plain (conv "Changes are applied and saved at once")

    // The mapping of the device selected, in the rows
    let showSelected () =
        keepingOnScreen form (fun () ->
            withRefreshing (fun () ->
                let choice = shownChoice ()
                mappingLabel.Visible <- selected.IsSome
                mappingCombo.Visible <- selected.IsSome
                if mappingCombo.Items.Count > 0 then
                    mappingCombo.SelectedIndex <- mappingChoices |> Array.findIndex (fst >> (=) choice)
                let targets = shownTargets ()
                for i in 0 .. Remap.BUTTON_COUNT - 1 do
                    let target = Remap.normalizeTarget i targets.[i]
                    let idx = choices.[i] |> Array.tryFindIndex ((=) target) |> Option.defaultValue 0
                    if idx < combos.[i].Items.Count then
                        combos.[i].SelectedIndex <- idx)
            updateState ())

    // The names in the width of the list, and the tooltip of the one selected
    let showNames () =
        let arrow = SystemInformation.GetVerticalScrollBarWidthForDpi(deviceCombo.DeviceDpi)
        let width = deviceCombo.Width - arrow - deviceCombo.LogicalToDeviceUnits(if isModernStyles () then 20 else 10)
        let names = items |> Array.map (fun d -> shortened deviceCombo width d.name)
        let index = items |> Array.tryFindIndex (fun d -> d.id = selected) |> Option.defaultValue 0
        withRefreshing (fun () ->
            if names <> listed || deviceCombo.Items.Count <> names.Length then
                listed <- names
                deviceCombo.BeginUpdate()
                deviceCombo.Items.Clear()
                for name in names do deviceCombo.Items.Add(name) |> ignore
                deviceCombo.EndUpdate()
            if deviceCombo.SelectedIndex <> index then deviceCombo.SelectedIndex <- index)
        setTip deviceCombo (if names.[index] = items.[index].name then "" else items.[index].name)

    let showLastUsed (name: string option) =
        let format = conv "Last used device: {0}"
        let whole = String.Format(format, Option.defaultValue "-" name)
        // The name shortened, not the words before it
        let before = measureWidth lastUsedLabel (String.Format(format, ""))
        let text =
            String.Format(format, name |> Option.map (shortened lastUsedLabel (lastUsedLabel.Width - before)) |> Option.defaultValue "-")
        if lastUsedLabel.Text <> text then lastUsedLabel.Text <- text
        setTip lastUsedLabel (if text = whole then "" else whole)

    let mutable lastUsed: string option = None

    // What has changed is shown a little later, once for several changes: two devices moved together
    // would show it again without end
    let later = new Timer(Interval = 100)

    // From the start of Show until the dialog is closed: the devices are known only then (Devices.setShown)
    let mutable isOpen = false

    // The devices connected or set, and those edited, also removed meanwhile. Not while the list is
    // open: when it is closed. Nor while the dialog is closed: the device selected and the cards are
    // those of the next time.
    let refreshDevices () =
        if isOpen && not form.IsDisposed && not deviceCombo.DroppedDown then
            let devices = Devices.list ()
            let isListed (id: string) = devices |> Array.exists (fun d -> DeviceSettings.sameId d.id id)
            let removed: Devices.Info[] =
                [| for id in changedDevices () do
                    if not (isListed id) then yield { id = id; path = None; isLastUsed = false } |]
            let named = Array.append devices removed |> Array.map (fun d -> d, DeviceNames.find d)
            let count (name: string) = named |> Array.filter (fun (_, n) -> n = Some name) |> Array.length
            let nameOf (d: Devices.Info, name: string option) =
                match name with
                | Some name when count name > 1 -> sprintf "%s - %s" name d.id
                | Some name -> name
                | None -> d.id
            items <-
                [| yield { id = None; name = conv "Common mapping" }
                   if DeviceSettings.isLoaded () then
                       for (d, name) in named do
                           let name = nameOf (d, name)
                           yield { id = Some d.id
                                   name = (if d.path.IsSome then name else sprintf "%s (%s)" name (conv "Not connected")) } |]
            // Its ID as it is listed now (another case); the common mapping if it is not any more
            selected <-
                selected |> Option.bind (fun id ->
                    items |> Array.tryPick (fun d -> d.id |> Option.filter (DeviceSettings.sameId id)))
            lastUsed <- named |> Array.tryFind (fun (d, _) -> d.isLastUsed) |> Option.map nameOf
            let rows: DeviceList.Row[] =
                [| for d in devices do
                    let name = DeviceNames.find d
                    // One not connected is told on the line of its name: its ID, maybe all that tells it
                    // from another, has the width beside its button
                    let name, detail =
                        match name with
                        | Some name when d.path.IsNone -> sprintf "%s (%s)" name (conv "Not connected"), d.id
                        | Some name -> name, d.id
                        | None when d.path.IsNone -> conv "Not connected", d.id
                        | None -> d.id, ""
                    { id = d.id
                      name = name
                      detail = detail
                      state = (if d.isLastUsed then conv "In use" else "")
                      isOn = not (DeviceSettings.isExcluded d.id)
                      removeText = (if d.path.IsNone then conv "Delete" else "") } |]
            deviceList.Show(rows, DeviceSettings.isLoaded ())
            updateListState ()
            showNames ()
            showLastUsed lastUsed
            showSelected ()

    do removeRow <- (fun id ->
        if removeDevice (form :> IWin32Window) id then
            // With what was not applied: it would be listed still on the second tab
            drafts.Remove id |> ignore
        // Also if it was connected meanwhile
        refreshDevices ())

    // The rows changed by the user: the mapping shown is edited
    let targetsEdited () =
        let targets =
            Array.init Remap.BUTTON_COUNT (fun i ->
                let idx = combos.[i].SelectedIndex
                if idx >= 0 && idx < choices.[i].Length then choices.[i].[idx] else Remap.Target.NoChange)
        match selected with
        | None -> common <- targets
        | Some id -> drafts.[id] <- { draftOf id with own = Some targets }
        updateState ()

    let mappingEdited () =
        match selected with
        | Some id when mappingCombo.SelectedIndex >= 0 ->
            let choice = fst mappingChoices.[mappingCombo.SelectedIndex]
            let draft = draftOf id
            if choice <> draft.choice then
                // Its own starts as the common one is now
                let own = if choice = Remap.Choice.Own then Some(Option.defaultValue common draft.own) else draft.own
                drafts.[id] <- { choice = choice; own = own }
                showSelected ()
        | _ -> ()

    let deviceSelected () =
        let index = deviceCombo.SelectedIndex
        if index >= 0 && index < items.Length then
            selected <- items.[index].id
            showNames ()
            showSelected ()

    // Shown by refreshDevices after
    let loadFromApplied () =
        withRefreshing (fun () ->
            let cfg = Remap.getConfig ()
            enabledCheck.Checked <- cfg.enabled
            common <- cfg.targets
            drafts.Clear())

    // The devices are read, and their changes told, while the dialog is open
    let setOpen (b: bool) =
        isOpen <- b
        if b then
            DeviceNames.askAgain ()
            Devices.setChanged (Some(fun () ->
                InputThread.postUI (fun () -> if not form.IsDisposed && form.Visible && not later.Enabled then later.Start())))
        else
            Devices.setChanged None
        Devices.setShown b

    let mutable setRestartText: unit -> unit = ignore

    let fitDialogWidth () =
        let statusTexts =
            Array.append
                [| "Click Apply to save and activate changes"
                   "No Left or Right button"
                   "No Left button"
                   "No Right button"
                   REMAP_NOT_SAVED
                   "The remap file could not be read: remapping is disabled"
                   "The remap file contains invalid settings: remapping is disabled" |]
                (Remap.triggerButtons |> Array.collect (fun b -> [| Remap.conflictMessage b; Remap.pausedMessage b |]))
        // The width the status row takes with each text and its icon, as laid out (the text and the
        // icon are set again by updateState after): the dialog does not widen when one is shown. The
        // admin note has the same icon and label. Wide enough for the ID of most of the devices (the
        // first tab).
        statusIcon.Visible <- true
        setStatusIcon StockIconId.Warning
        // Not wrapped in the width of the texts before (another language)
        statusLabel.MaximumSize <- Size.Empty
        let rowWidth (text: string) =
            statusLabel.Text <- text
            statusPanel.GetPreferredSize(Size.Empty).Width
        let maxRowW =
            statusTexts
            |> Array.map (fun s -> rowWidth (conv s))
            |> Array.fold max (rowWidth (conv "Available only as administrator"))
        let panelMarginH = max statusPanel.Margin.Horizontal adminPanel.Margin.Horizontal
        let neededForStatus = maxRowW + panelMarginH - card.Margin.Horizontal
        let minWidth = max (form.LogicalToDeviceUnits(450)) neededForStatus
        card.MinimumSize <- Size(minWidth, 0)
        // The longer texts (those of the devices) are wrapped in that width
        let width = max minWidth (card.GetPreferredSize(Size.Empty).Width) + card.Margin.Horizontal - panelMarginH
        statusLabel.MaximumSize <- Size(width - (statusPanel.GetPreferredSize(Size.Empty).Width - statusLabel.GetPreferredSize(Size.Empty).Width), 0)

    let retext () =
        keepingOnScreen form (fun () ->
            let containers: Control[] = [| form; root; deviceRoot; remapRoot; deviceCard; card |]
            for c in containers do c.SuspendLayout()
            try
                withRefreshing (fun () ->
                    fonts.Update()
                    fonts.SetSmall adminLabel
                    fonts.SetSmall statusLabel
                    fonts.SetSmall lastUsedLabel
                    for l in [ explanationLabel; sameLabel; listStatusLabel ] do fonts.SetSmall l
                    devicePage.Text <- conv "Target Devices"
                    remapPage.Text <- conv "Remapping"
                    headingLabel.Text <- conv "Devices Used for Scrolling"
                    explanationLabel.Text <- conv "Mice, trackballs and other pointing devices\nThe buttons of a device turned off are not triggers"
                    sameLabel.Text <- conv "Devices of the same model are shown as one"
                    let savedIndices = combos |> Array.map (fun cb -> cb.SelectedIndex)
                    form.Text <- sprintf "%s - %s" AppDef.PROGRAM_NAME_NET (conv "Device Settings")
                    setRestartText ()
                    card.BackColor <- cardColor ()
                    deviceCard.BackColor <- cardColor ()
                    enabledCheck.Text <- conv "Enable button remapping"
                    deviceLabel.Text <- conv "Device"
                    mappingLabel.Text <- conv "Remapping"
                    let savedMapping = mappingCombo.SelectedIndex
                    mappingCombo.Items.Clear()
                    for _, text in mappingChoices do mappingCombo.Items.Add(conv text) |> ignore
                    mappingCombo.SelectedIndex <- savedMapping
                    for i in 0 .. Remap.BUTTON_COUNT - 1 do
                        buttonLabels.[i].Text <- conv (Remap.buttonLabel i)
                        let cb = combos.[i]
                        cb.Items.Clear()
                        for t in choices.[i] do
                            cb.Items.Add(convTarget (Remap.targetLabel t)) |> ignore
                        cb.SelectedIndex <- savedIndices.[i]
                    fitComboBoxes ()
                    clearButton.Text <- conv "Clear"
                    applyButton.Text <- conv "Apply"
                    closeButton.Text <- conv "Close"
                    let buttons = [| clearButton; applyButton; closeButton |]
                    for b in buttons do b.MinimumSize <- Size.Empty
                    let maxBtnW =
                        buttons
                        |> Array.map (fun b -> b.PreferredSize.Width)
                        |> Array.fold max (form.LogicalToDeviceUnits(80))
                    let maxBtnH =
                        buttons
                        |> Array.map (fun b -> b.PreferredSize.Height)
                        |> Array.fold max 0
                    for b in buttons do b.MinimumSize <- Size(maxBtnW, maxBtnH)
                    statusLabel.MinimumSize <- Size(0, statusLabel.Font.Height)
                    lastUsedLabel.Height <- lastUsedLabel.PreferredHeight
                    fitDialogWidth ()
                    // With the row that is hidden for the common mapping
                    mappingLabel.Visible <- true
                    mappingCombo.Visible <- true
                    remapSize <- Size.Empty
                    updateState ()
                    deviceList.Retext())
            finally
                for c in Array.rev containers do c.ResumeLayout(true)
            // In the width of the card, laid out now
            refreshDevices ())

    let showSaveError (heading: string) (text: string) =
        let page = TaskDialogPage(Caption = AppDef.PROGRAM_NAME_NET, Icon = TaskDialogIcon.Error,
                                  Heading = conv heading, Text = text)
        page.Buttons.Add(TaskDialogButton.OK)
        showErrorPage form page

    let tryApply (): bool =
        match Remap.apply (draftConfig ()) (draftChanges ()) with
        | Ok () ->
            loadFromApplied ()
            refreshDevices ()
            onApplied ()
            true
        | Error e ->
            match e with
            | Remap.ApplyError.Refused _ -> updateState ()
            | Remap.ApplyError.DevicesNotStored e ->
                notSaved <- Some DEVICES_NOT_SAVED
                writesThen <- DeviceSettings.getWrites ()
                updateState ()
                showSaveError DEVICES_NOT_SAVED (e.Message + "\n" + conv "Nothing was applied.")
            | Remap.ApplyError.CommonNotStored(e, hasAppliedDevices) ->
                notSaved <- Some REMAP_NOT_SAVED
                // Those of the devices are done: what is left is the common mapping, and the switch
                if hasAppliedDevices then drafts.Clear()
                refreshDevices ()
                let what =
                    if hasAppliedDevices then
                        "The mappings of the devices were saved and applied, but not the common mapping nor whether remapping is enabled."
                    else
                        "Nothing was applied."
                showSaveError REMAP_NOT_SAVED (e.Message + "\n" + conv what)
                if hasAppliedDevices then onApplied ()
            false

    let clearSelections () =
        withRefreshing (fun () ->
            for cb in combos do
                cb.SelectedIndex <- -1)
        targetsEdited ()

    let confirmAndClose () =
        // What is asked about
        tabs.SelectedTab <- remapPage
        match draftErrors () with
        | [] ->
            // The buttons say what they do, as the other confirmations (Ctx.confirm); Cancel (or
            // Esc) keeps the dialog open
            let page = TaskDialogPage(Caption = AppDef.PROGRAM_NAME_NET, Icon = TaskDialogIcon.Warning,
                                      Heading = conv "Do you want to save your changes?",
                                      AllowCancel = true)
            let applyBtn = TaskDialogButton(conv "Apply and Close")
            let discardBtn = TaskDialogButton(conv "Discard and Close")
            let cancelBtn = TaskDialogButton(conv "Cancel")
            page.Buttons.Add(applyBtn)
            page.Buttons.Add(discardBtn)
            page.Buttons.Add(cancelBtn)
            page.DefaultButton <- applyBtn
            let res = TaskDialog.ShowDialog(form, page, TaskDialogStartupLocation.CenterOwner)
            if res = applyBtn then
                if tryApply () then
                    form.Hide()
            elif res = discardBtn then
                loadFromApplied ()
                form.Hide()
        | _ ->
            let page = TaskDialogPage(Caption = AppDef.PROGRAM_NAME_NET, Icon = TaskDialogIcon.Warning,
                                      Heading = conv "Discard changes and close?",
                                      Text = conv "This configuration cannot be saved. Your changes will be lost.",
                                      AllowCancel = true)
            let discardBtn = TaskDialogButton(conv "Discard and Close")
            let cancelBtn = TaskDialogButton(conv "Cancel")
            page.Buttons.Add(discardBtn)
            page.Buttons.Add(cancelBtn)
            page.DefaultButton <- cancelBtn
            if TaskDialog.ShowDialog(form, page, TaskDialogStartupLocation.CenterOwner) = discardBtn then
                loadFromApplied ()
                form.Hide()

    do
        form.SuspendLayout()
        form.AutoScaleDimensions <- SizeF(96.0f, 96.0f)
        form.AutoScaleMode <- AutoScaleMode.Dpi
        form.FormBorderStyle <- FormBorderStyle.FixedDialog
        form.MaximizeBox <- false
        form.MinimizeBox <- false
        form.StartPosition <- FormStartPosition.CenterScreen
        if showHiddenForTests then
            form.Opacity <- 0.0
            form.ShowInTaskbar <- false
        form.AutoSize <- true
        form.AutoSizeMode <- AutoSizeMode.GrowAndShrink
        try
            form.Icon <- Icon.ExtractAssociatedIcon(Application.ExecutablePath)
        with _ -> ()

        if not (isAdmin ()) then
            adminPanel.Margin <- Padding(3, 0, 3, 6)
            remapRoot.Controls.Add(adminPanel)

            let b = new DialogButton(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left,
                                     TextImageRelation = TextImageRelation.ImageBeforeText, Padding = Padding(8, 2, 8, 2),
                                     Margin = Padding(3, 0, 3, 8))
            let setShield = stockIconSetter b b (fun () -> b.Image) (fun i -> b.Image <- i)
            b.Click.Add(fun _ -> restartAsAdmin (form :> IWin32Window))
            restartButton <- Some b
            remapRoot.Controls.Add(b)

            setRestartText <- (fun () ->
                showNote adminIcon adminLabel setAdminIcon NoteKind.Warning
                    (conv "Available only as administrator")
                b.Text <- conv "Restart as administrator"
                setShield StockIconId.Shield
                tips.SetToolTip(b, conv "Windows asks for permission (User Account Control)"))

        enabledCheck.CheckedChanged.Add(fun _ -> if not refreshing then updateState ())
        remapRoot.Controls.Add(enabledCheck)

        deviceCard.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        deviceCard.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        for _ in 0 .. 2 do deviceCard.RowStyles.Add(RowStyle(SizeType.AutoSize)) |> ignore
        deviceCard.Controls.Add(deviceLabel, 0, 0)
        deviceCard.Controls.Add(deviceCombo, 1, 0)
        deviceCard.Controls.Add(lastUsedLabel, 0, 1)
        deviceCard.SetColumnSpan(lastUsedLabel, 2)
        deviceCard.Controls.Add(mappingLabel, 0, 2)
        deviceCard.Controls.Add(mappingCombo, 1, 2)
        deviceCombo.SelectedIndexChanged.Add(fun _ -> if not refreshing then deviceSelected ())
        // What changed while the list was open: after its choice is handled
        deviceCombo.DropDownClosed.Add(fun _ -> form.BeginInvoke(Action(refreshDevices)) |> ignore)
        deviceCombo.SizeChanged.Add(fun _ -> if form.Visible && not refreshing then showNames ())
        mappingCombo.SelectedIndexChanged.Add(fun _ -> if not refreshing then mappingEdited ())
        remapRoot.Controls.Add(deviceCard)

        card.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        card.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        for i in 0 .. Remap.BUTTON_COUNT - 1 do
            card.RowStyles.Add(RowStyle(SizeType.AutoSize)) |> ignore
            card.Controls.Add(buttonLabels.[i], 0, i)
            let cb = combos.[i]
            cb.SelectedIndexChanged.Add(fun _ -> if not refreshing then targetsEdited ())
            card.Controls.Add(cb, 1, i)
        remapRoot.Controls.Add(card)

        // The names of the devices may have an &
        statusLabel.UseMnemonic <- false
        statusPanel.Margin <- Padding(3, 8, 3, 4)
        remapRoot.Controls.Add(statusPanel)

        clearButton.Click.Add(fun _ -> clearSelections ())
        applyButton.Click.Add(fun _ -> tryApply () |> ignore)
        closeButton.Click.Add(fun _ -> form.Close())

        bottom.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        bottom.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        bottom.Controls.Add(clearButton, 0, 0)
        bottom.Controls.Add(applyButton, 1, 0)
        remapRoot.Controls.Add(bottom)

        let rows: Control list = [ headingLabel; explanationLabel; deviceList.Panel; sameLabel; listStatusPanel ]
        for c in rows do deviceRoot.Controls.Add(c)
        listStatusPanel.Margin <- Padding(0, 5, 3, 0)
        deviceScroll.Controls.Add(deviceRoot)
        devicePage.Controls.Add(deviceScroll)
        remapPage.Controls.Add(remapRoot)
        tabs.TabPages.Add(devicePage)
        tabs.TabPages.Add(remapPage)
        root.Controls.Add(tabs)
        root.Controls.Add(closeButton)

        form.Controls.Add(root)
        form.CancelButton <- closeButton

        form.Load.Add(fun _ ->
            retext ()
            form.PerformLayout()
            putAt form place)
        form.DpiChanged.Add(fun _ ->
            form.BeginInvoke(Action(fun () -> if not form.IsDisposed then retext ())) |> ignore)
        form.FormClosing.Add(fun e ->
            if e.CloseReason = CloseReason.UserClosing then
                e.Cancel <- true
                if isAdmin () && isDirty () then
                    confirmAndClose ()
                else
                    form.Hide())
        form.VisibleChanged.Add(fun _ -> if form.Visible then refreshDevices () else setOpen false)
        later.Tick.Add(fun _ ->
            later.Stop()
            if form.Visible then refreshDevices ())
        form.Disposed.Add(fun _ ->
            if isOpen then setOpen false
            later.Dispose()
            tips.Dispose())

    // On a tab, if it is given, else on the last one shown
    member _.Show (?tab: Tab) =
        tab |> Option.iter (fun t -> tabs.SelectedIndex <- int t)
        if not laidOut then
            form.ResumeLayout(false)
            laidOut <- true

        if not form.Visible then
            // First: with the devices as they are now
            setOpen true
            loadFromApplied ()
            retext ()
            if form.IsHandleCreated then
                if not (Screen.AllScreens |> Array.exists (fun s -> s.WorkingArea.IntersectsWith(form.Bounds))) then
                    centerOn form (Screen.FromPoint(Cursor.Position))
                else
                    moveIntoWorkingArea form
            form.Show()

        if not showHiddenForTests then form.Activate()

    // Where the dialog was left, and its tab, for the one made in its place, given there before its
    // first Show (as SettingsDialog)
    member _.Left = placeOf form, enum<Tab> tabs.SelectedIndex

    member _.StartAt (left: Place option, tab: Tab) =
        place <- left
        tabs.SelectedIndex <- int tab
        left |> Option.iter (startAt form)

    member _.RetextLater () =
        if form.IsHandleCreated then form.BeginInvoke(Action(retext)) |> ignore

    member _.RefreshAdminState () =
        if not form.IsDisposed then
            if form.IsHandleCreated && form.InvokeRequired then
                form.BeginInvoke(Action(updateAdminControl)) |> ignore
            else
                updateAdminControl ()

    member _.RefreshState () =
        if not form.IsDisposed then
            if form.IsHandleCreated && form.InvokeRequired then
                form.BeginInvoke(Action(refreshDevices)) |> ignore
            else
                refreshDevices ()

    member internal _.ComboBoxBoundsAndTexts () =
        Array.init Remap.BUTTON_COUNT (fun i ->
            let lbl = buttonLabels.[i]
            let cb = combos.[i]
            let cbTopLeftScreen = cb.PointToScreen(Point.Empty)
            let cbInCard = card.PointToClient(cbTopLeftScreen)
            let cbInForm = form.PointToClient(cbTopLeftScreen)
            let lblInCard = card.PointToClient(lbl.PointToScreen(Point.Empty))
            let fitsCard = cbInCard.X >= 0 && (cbInCard.X + cb.Width) <= card.ClientSize.Width
            let fitsForm = cbInForm.X >= 0 && (cbInForm.X + cb.Width) <= form.ClientSize.Width
            let noOverlap = cbInCard.X >= (lblInCard.X + lbl.Width)
            let rightGap = card.ClientSize.Width - (cbInCard.X + cb.Width)
            let expectedRightGap = card.Padding.Right + cb.Margin.Right
            let flushRight = Math.Abs(rightGap - expectedRightGap) <= 2
            cb.Text, fitsCard, fitsForm, noOverlap, flushRight)

    member internal _.SelectDisable (physButton: int) =
        combos.[physButton].SelectedIndex <- (choices.[physButton] |> Array.findIndex ((=) Remap.Target.Disabled))

    member internal _.SelectTarget (physButton: int) (target: Remap.Target) =
        combos.[physButton].SelectedIndex <- (choices.[physButton] |> Array.findIndex ((=) target))

    member internal _.ApplyEnabled () = applyButton.Enabled
    member internal _.Form: Form = form
    member internal _.SelectTab (tab: Tab) = tabs.SelectedIndex <- int tab
    member internal _.SelectedTab = enum<Tab> tabs.SelectedIndex
    member internal _.ListPanel = deviceList.Panel
    member internal _.ListStatusText () = listStatusLabel.Text
    // Whether a change is still to be shown (later)
    member internal _.IsRefreshPending = later.Enabled
    member internal _.DeviceCombo = deviceCombo
    member internal _.MappingCombo = mappingCombo
    member internal _.Combos = combos
    member internal _.EnabledCheck = enabledCheck
    member internal _.LastUsedText () = lastUsedLabel.Text
    member internal _.ClearButton: Button = clearButton
    member internal _.TryApply () = tryApply ()
    member internal _.IsDirty () = isDirty ()

    member internal _.DialogWidth () = form.Width
    member internal _.StatusText () = statusLabel.Text
    member internal _.StatusTip () = tips.GetToolTip(statusLabel)

    interface IDisposable with
        member _.Dispose () =
            form.Dispose()
