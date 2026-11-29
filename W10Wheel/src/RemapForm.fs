module RemapForm

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.Drawing
open System.Windows.Forms

// The dedicated dialog for simple mouse button remapping, independent from SettingsDialog.
// Built at 96 DPI and scaled by WinForms PerMonitorV2, following SettingsForm / MessageForm.

let private isModernStyles () =
    Application.DefaultVisualStylesMode <> VisualStylesMode.Classic &&
    Application.DefaultVisualStylesMode <> VisualStylesMode.Disabled

let private stockIconSetter (owner: Control) (lineOf: Control) (get: unit -> Image) (set: Image -> unit) =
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

let private makeNoteRow () =
    let panel = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                    WrapContents = false, Anchor = AnchorStyles.Left,
                                    Margin = Padding(3, 0, 3, 0))
    let icon = new PictureBox(SizeMode = PictureBoxSizeMode.AutoSize, Anchor = AnchorStyles.Left,
                              Margin = Padding.Empty, Visible = false)
    let label = new Label(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(4, 0, 0, 0))
    panel.Controls.Add(icon)
    panel.Controls.Add(label)
    let setIcon = stockIconSetter icon label (fun () -> icon.Image) (fun i -> icon.Image <- i)
    panel, icon, label, setIcon

let private showNote (icon: PictureBox) (label: Label) (setIcon: StockIconId -> unit)
                     (kind: SettingsForm.NoteKind) (text: string) =
    label.Text <- text
    label.ForeColor <-
        match kind with
        | SettingsForm.NoteKind.Warning -> SystemColors.ControlText
        | _ -> SystemColors.GrayText
    match kind with
    | SettingsForm.NoteKind.Warning -> setIcon StockIconId.Warning; icon.Visible <- true
    | SettingsForm.NoteKind.Info -> setIcon StockIconId.Info; icon.Visible <- true
    | SettingsForm.NoteKind.Plain -> icon.Visible <- false

let private makeChoices (physButton: int): Remap.Target[] =
    let others =
        [ 0 .. Remap.BUTTON_COUNT - 1 ]
        |> List.filter ((<>) physButton)
        |> List.map Remap.Target.Button
    (Remap.Target.NoChange :: others) @ [ Remap.Target.Disabled ]
    |> Array.ofList

// For the tests (W10Wheel.Tests): the dialog shown with nothing seen on the desktop (fully transparent,
// clicked through, not in the taskbar) and never activated, so that the user's work goes on. It is
// shown still: its layout is that of a dialog shown (its handles, the DPI of its display).
let mutable internal showHiddenForTests = false

// A Form, shown without being activated in the tests (showHiddenForTests)
type private DialogForm() =
    inherit Form()

    override _.ShowWithoutActivation = showHiddenForTests

    override _.CreateParams =
        let cp = base.CreateParams
        // WS_EX_TRANSPARENT: the clicks go to the windows under it
        if showHiddenForTests then cp.ExStyle <- cp.ExStyle ||| 0x20
        cp

// convTarget: the texts of the remap targets (Locale.convRemapTarget), apart from conv
type RemapDialog(conv: string -> string, convTarget: string -> string, isAdmin: unit -> bool,
                 restartAsAdmin: IWin32Window -> unit, isRestarting: unit -> bool,
                 ?onApplied: unit -> unit) =
    let onApplied = defaultArg onApplied ignore
    let form = new DialogForm()
    let mutable laidOut = false
    let mutable refreshing = false

    let root = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                    ColumnCount = 1, Padding = Padding(12))

    let adminPanel, adminIcon, adminLabel, setAdminIcon = makeNoteRow ()
    let mutable restartButton: Button option = None

    let enabledCheck = new CheckBox(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(3, 4, 3, 8))

    let card = new TableLayoutPanel(BackColor = SystemColors.Window, Padding = Padding(16, 12, 16, 12),
                                    AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                    ColumnCount = 2, RowCount = Remap.BUTTON_COUNT,
                                    Anchor = (AnchorStyles.Left ||| AnchorStyles.Right))
    let choices = Array.init Remap.BUTTON_COUNT makeChoices
    let buttonLabels =
        Array.init Remap.BUTTON_COUNT (fun _ ->
            new Label(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(3, 6, 16, 6)))
    let combos =
        Array.init Remap.BUTTON_COUNT (fun _ ->
            new ComboBox(DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Right,
                         Margin = Padding(3, 3, 3, 3)))

    let statusPanel, statusIcon, statusLabel, setStatusIcon = makeNoteRow ()

    let bottom = new TableLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                      ColumnCount = 2, Anchor = (AnchorStyles.Left ||| AnchorStyles.Right),
                                      Margin = Padding(0, 6, 0, 0))
    let clearButton = new Button(AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding(0, 0, 12, 0))
    let rightButtons = new FlowLayoutPanel(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                           WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty)
    let applyButton = new Button(AutoSize = true, Margin = Padding(0, 0, 6, 0))
    let closeButton = new Button(AutoSize = true, Margin = Padding.Empty)

    let tips = new ToolTip(AutoPopDelay = 20000, InitialDelay = 500)

    let withRefreshing f =
        refreshing <- true
        try f () finally refreshing <- false

    let moveIntoWorkingArea () =
        let wa = Screen.FromControl(form).WorkingArea
        let x = max wa.Left (min form.Left (wa.Right - form.Width))
        let y = max wa.Top (min form.Top (wa.Bottom - form.Height))
        if x <> form.Left || y <> form.Top then form.Location <- Point(x, y)

    let keepingOnScreen f =
        let size = form.Size
        f ()
        if form.Visible && form.Size <> size then moveIntoWorkingArea ()

    let centerOn (screen: Screen) =
        let wa = screen.WorkingArea
        form.Location <- Point(max wa.Left (wa.Left + (wa.Width - form.Width) / 2),
                               max wa.Top (wa.Top + (wa.Height - form.Height) / 2))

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

    let draftTargets (): Remap.Target[] =
        Array.init Remap.BUTTON_COUNT (fun i ->
            let idx = combos.[i].SelectedIndex
            if idx >= 0 && idx < choices.[i].Length then choices.[i].[idx] else Remap.Target.NoChange)

    let draftConfig (): Remap.Config =
        { enabled = enabledCheck.Checked
          targets = draftTargets () }

    let isDirty (): bool =
        let current = Remap.getConfig ()
        let draft = draftConfig ()
        draft.enabled <> current.enabled || draft.targets <> current.targets

    let updateAdminControl () =
        restartButton |> Option.iter (fun b -> b.Enabled <- not (isRestarting ()))

    let updateState () =
        let admin = isAdmin ()
        enabledCheck.Enabled <- admin
        let editable = admin && enabledCheck.Checked
        for cb in combos do cb.Enabled <- editable
        clearButton.Enabled <- editable

        let err = Remap.validateConfig (draftConfig ())
        applyButton.Enabled <- admin && isDirty () && err.IsNone
        updateAdminControl ()

        match (if isDirty () then None else Remap.getPausedMessage ()) with
        | Some paused ->
            showNote statusIcon statusLabel setStatusIcon SettingsForm.NoteKind.Warning (conv paused)
        | None ->
            match err with
            | Some msg ->
                showNote statusIcon statusLabel setStatusIcon SettingsForm.NoteKind.Warning (conv msg)
            | None ->
                if Remap.getStoreError().IsSome then
                    showNote statusIcon statusLabel setStatusIcon SettingsForm.NoteKind.Warning
                        (conv "The changes could not be saved to the remap file")
                else
                    match Remap.getLoadError () with
                    | Some(Remap.ReadError _) ->
                        showNote statusIcon statusLabel setStatusIcon SettingsForm.NoteKind.Warning
                            (conv "The remap file could not be read: remapping is disabled")
                    | Some(Remap.InvalidFile _) ->
                        showNote statusIcon statusLabel setStatusIcon SettingsForm.NoteKind.Warning
                            (conv "The remap file contains invalid settings: remapping is disabled")
                    | None ->
                        showNote statusIcon statusLabel setStatusIcon SettingsForm.NoteKind.Plain
                            (conv "Click Apply to save and activate changes")

    let loadFromApplied () =
        withRefreshing (fun () ->
            let cfg = Remap.getConfig ()
            enabledCheck.Checked <- cfg.enabled
            for i in 0 .. Remap.BUTTON_COUNT - 1 do
                let target = Remap.normalizeTarget i cfg.targets.[i]
                let idx = choices.[i] |> Array.tryFindIndex ((=) target) |> Option.defaultValue 0
                if idx < combos.[i].Items.Count then
                    combos.[i].SelectedIndex <- idx)
        updateState ()

    let mutable setRestartText: unit -> unit = ignore

    let fitDialogWidth () =
        let statusTexts =
            Array.append
                [| "Click Apply to save and activate changes"
                   "No Left or Right button"
                   "No Left button"
                   "No Right button"
                   "The changes could not be saved to the remap file"
                   "The remap file could not be read: remapping is disabled"
                   "The remap file contains invalid settings: remapping is disabled" |]
                (Remap.triggerButtons |> Array.collect (fun b -> [| Remap.conflictMessage b; Remap.pausedMessage b |]))
        // The width the status row takes with each text and its icon, as laid out (the text and the
        // icon are set again by updateState after): the dialog does not widen when one is shown. The
        // admin note has the same icon and label.
        statusIcon.Visible <- true
        setStatusIcon StockIconId.Warning
        let rowWidth (text: string) =
            statusLabel.Text <- text
            statusPanel.GetPreferredSize(Size.Empty).Width
        let maxRowW =
            statusTexts
            |> Array.map (fun s -> rowWidth (conv s))
            |> Array.fold max (rowWidth (conv "Available only as administrator"))
        let panelMarginH = max statusPanel.Margin.Horizontal adminPanel.Margin.Horizontal
        let neededForStatus = maxRowW + panelMarginH - card.Margin.Horizontal
        let minWidth = max (form.LogicalToDeviceUnits(360)) neededForStatus
        card.MinimumSize <- Size(minWidth, 0)

    let retext () =
        keepingOnScreen (fun () ->
            let containers: Control[] = [| form; root; card |]
            for c in containers do c.SuspendLayout()
            try
                withRefreshing (fun () ->
                    let savedIndices = combos |> Array.map (fun cb -> cb.SelectedIndex)
                    form.Text <- sprintf "%s - %s" AppDef.PROGRAM_NAME_NET (conv "Remap Settings")
                    setRestartText ()
                    enabledCheck.Text <- conv "Enable button remapping"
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
                    fitDialogWidth ()
                    updateState ())
            finally
                for c in Array.rev containers do c.ResumeLayout(true))

    let showSaveError (e: exn) =
        let page = TaskDialogPage(Caption = AppDef.PROGRAM_NAME_NET, Icon = TaskDialogIcon.Error,
                                  Heading = conv "The changes could not be saved to the remap file",
                                  Text = e.Message)
        page.Buttons.Add(TaskDialogButton.OK)
        TaskDialog.ShowDialog(form, page, TaskDialogStartupLocation.CenterOwner) |> ignore

    let tryApply (): bool =
        match Remap.applyAndSave (draftConfig ()) with
        | Ok () ->
            loadFromApplied ()
            onApplied ()
            true
        | Error e ->
            updateState ()
            showSaveError e
            false

    let clearSelections () =
        withRefreshing (fun () ->
            for cb in combos do
                cb.SelectedIndex <- -1)
        updateState ()

    let confirmAndClose () =
        let err = Remap.validateConfig (draftConfig ())
        match err with
        | None ->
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
        | Some _ ->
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
            root.Controls.Add(adminPanel)

            let b = new Button(AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left,
                               TextImageRelation = TextImageRelation.ImageBeforeText, Padding = Padding(8, 2, 8, 2),
                               Margin = Padding(3, 0, 3, 8))
            let setShield = stockIconSetter b b (fun () -> b.Image) (fun i -> b.Image <- i)
            b.Click.Add(fun _ -> restartAsAdmin (form :> IWin32Window))
            restartButton <- Some b
            root.Controls.Add(b)

            setRestartText <- (fun () ->
                showNote adminIcon adminLabel setAdminIcon SettingsForm.NoteKind.Warning
                    (conv "Available only as administrator")
                b.Text <- conv "Restart as administrator"
                setShield StockIconId.Shield
                tips.SetToolTip(b, conv "Windows asks for permission (User Account Control)"))

        enabledCheck.CheckedChanged.Add(fun _ -> if not refreshing then updateState ())
        root.Controls.Add(enabledCheck)

        card.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        card.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        for i in 0 .. Remap.BUTTON_COUNT - 1 do
            card.RowStyles.Add(RowStyle(SizeType.AutoSize)) |> ignore
            card.Controls.Add(buttonLabels.[i], 0, i)
            let cb = combos.[i]
            cb.SelectedIndexChanged.Add(fun _ -> if not refreshing then updateState ())
            card.Controls.Add(cb, 1, i)
        root.Controls.Add(card)

        statusPanel.Margin <- Padding(3, 8, 3, 4)
        root.Controls.Add(statusPanel)

        clearButton.Click.Add(fun _ -> clearSelections ())
        applyButton.Click.Add(fun _ -> tryApply () |> ignore)
        closeButton.Click.Add(fun _ -> form.Close())

        rightButtons.Controls.Add(applyButton)
        rightButtons.Controls.Add(closeButton)
        bottom.ColumnStyles.Add(ColumnStyle(SizeType.AutoSize)) |> ignore
        bottom.ColumnStyles.Add(ColumnStyle(SizeType.Percent, 100.0f)) |> ignore
        bottom.Controls.Add(clearButton, 0, 0)
        bottom.Controls.Add(rightButtons, 1, 0)
        root.Controls.Add(bottom)

        form.Controls.Add(root)
        form.CancelButton <- closeButton

        form.Load.Add(fun _ ->
            retext ()
            form.PerformLayout()
            centerOn (Screen.FromControl(form)))
        form.DpiChanged.Add(fun _ ->
            form.BeginInvoke(Action(fun () -> if not form.IsDisposed then retext ())) |> ignore)
        form.FormClosing.Add(fun e ->
            if e.CloseReason = CloseReason.UserClosing then
                e.Cancel <- true
                if isAdmin () && isDirty () then
                    confirmAndClose ()
                else
                    form.Hide())
        form.Disposed.Add(fun _ -> tips.Dispose())

    member _.Show () =
        if not laidOut then
            form.ResumeLayout(false)
            laidOut <- true

        if not form.Visible then
            retext ()
            loadFromApplied ()
            if form.IsHandleCreated then
                if not (Screen.AllScreens |> Array.exists (fun s -> s.WorkingArea.IntersectsWith(form.Bounds))) then
                    centerOn (Screen.FromPoint(Cursor.Position))
                else
                    moveIntoWorkingArea ()
            form.Show()

        if not showHiddenForTests then form.Activate()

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
                form.BeginInvoke(Action(updateState)) |> ignore
            else
                updateState ()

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

    member internal _.DialogWidth () = form.Width
    member internal _.StatusText () = statusLabel.Text

    interface IDisposable with
        member _.Dispose () =
            form.Dispose()
