module CustomTableDialogTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The dialog of the custom accel table (SettingsForm.customTableDialog), shown hidden and never
// activated (DialogForm): its cells set and its buttons clicked in code

open System
open System.Runtime.ExceptionServices
open System.Threading
open System.Drawing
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

let private M5 = "M5 (1.0 ... 4.8)", [| 1; 2; 3 |], [| 1.0; 1.3; 1.7 |]

// As Ctx checks the numbers (Settings.checkCustomTable)
let private validate (t: int[]) (m: double[]) =
    match Settings.checkCustomTable t m with
    | Some Settings.ThresholdsInvalid -> Some "thresholds"
    | Some Settings.MultipliersInvalid -> Some "multipliers"
    | Some e -> Some(sprintf "%A" e)
    | None -> None

// The dialog shown hidden, started from initial. An exception of an event of the dialog fails the
// test (not shown in the dialog of WinForms).
let private withDialog (initial: string[] * string[]) (test: SettingsForm.CustomTableDialog -> unit) =
    runOnSta (fun () ->
        let mutable error: exn option = None
        let onError = ThreadExceptionEventHandler(fun _ e -> if error.IsNone then error <- Some e.Exception)
        Application.add_ThreadException onError
        let d = SettingsForm.customTableDialog id "Test" initial [ M5 ] validate true
        try
            d.form.Show()
            Assert.Null(Form.ActiveForm)
            test d
        finally
            d.form.Dispose()
            Application.remove_ThreadException onError
        error |> Option.iter raise)

let private setCell (d: SettingsForm.CustomTableDialog) (row: int) (col: int) (text: string) =
    d.grid.Rows.[row].Cells.[col].Value <- text

// The rows of the grid (not the row of a new one)
let private rowCount (d: SettingsForm.CustomTableDialog) =
    d.grid.Rows.Count - (if d.grid.AllowUserToAddRows then 1 else 0)

[<Fact>]
let ``the table is read from the rows, an empty row skipped`` () =
    withDialog ([| "1"; "10"; "" |], [| "1.0"; "2.5"; "" |]) (fun d ->
        Assert.Equal(3, rowCount d)
        Assert.Equal("", d.error.Text)
        Assert.Equal(Some([| 1; 10 |], [| 1.0; 2.5 |]), d.table ()))

[<Fact>]
let ``the numbers of an invalid table are shown, with why`` () =
    // As read from a file: more thresholds than multipliers, not ascending
    withDialog ([| "5"; "1"; "x" |], [| "1.0"; "2.0" |]) (fun d ->
        Assert.Equal(3, rowCount d)
        Assert.Equal("The thresholds must be whole numbers", d.error.Text)
        Assert.Equal("The thresholds must be whole numbers", d.grid.Rows.[2].Cells.[0].ErrorText)
        Assert.Equal("The multipliers must be numbers", d.grid.Rows.[2].Cells.[1].ErrorText)
        Assert.Equal(None, d.table ())

        // The row fixed: the thresholds are not ascending
        setCell d 2 0 "10"
        setCell d 2 1 "3.0"
        Assert.Equal("", d.grid.Rows.[2].Cells.[0].ErrorText)
        Assert.Equal("thresholds", d.error.Text)
        setCell d 0 0 "0"
        Assert.Equal("", d.error.Text)
        Assert.Equal(Some([| 0; 1; 10 |], [| 1.0; 2.0; 3.0 |]), d.table ()))

[<Fact>]
let ``Copy replaces the rows, Insert Row and Delete Row change them`` () =
    withDialog ([||], [||]) (fun d ->
        Assert.Equal(0, rowCount d)
        Assert.Equal("Enter at least one row", d.error.Text)

        d.copy.PerformClick()
        Assert.Equal(Some([| 1; 2; 3 |], [| 1.0; 1.3; 1.7 |]), d.table ())
        Assert.Equal("1.0", string d.grid.Rows.[0].Cells.[1].Value)

        // Inserted before the current row (the second), empty: not a step yet
        d.grid.CurrentCell <- d.grid.Rows.[1].Cells.[0]
        d.insert.PerformClick()
        Assert.Equal(4, rowCount d)
        Assert.Equal(Some([| 1; 2; 3 |], [| 1.0; 1.3; 1.7 |]), d.table ())

        // The rows of the selected cells deleted
        d.grid.ClearSelection()
        d.grid.Rows.[0].Cells.[1].Selected <- true
        d.grid.Rows.[3].Cells.[0].Selected <- true
        d.delete.PerformClick()
        Assert.Equal(2, rowCount d)
        Assert.Equal(Some([| 2 |], [| 1.3 |]), d.table ())

        // A negative multiplier (of the row of 2)
        setCell d 1 1 "-1"
        Assert.Equal("multipliers", d.error.Text)
        Assert.Equal(None, d.table ()))

// As in the settings dialog (DialogParts.DialogFonts): the rows as high as their larger font needs
[<Fact>]
let ``the table is in the larger font, its rows high enough, the reason in the font of Windows`` () =
    withDialog ([| "1"; "x" |], [| "1.0"; "2.0" |]) (fun d ->
        let normal = Control.DefaultFont.Size
        for c in [ d.grid :> Control; d.ok; d.tables ] do Assert.Equal(normal * 10.5f / 9.0f, c.Font.Size, 3)
        Assert.Equal(normal, d.error.Font.Size, 3)
        d.insert.PerformClick()
        for row in Seq.cast<DataGridViewRow> d.grid.Rows do Assert.True(row.Height > d.grid.Font.Height + 4, sprintf "Height %d" row.Height))

// In the dark mode of WinForms the text of a selection is black on blue
[<Fact>]
let ``the text of a selected cell is white on the blue of Windows, left to Windows else`` () =
    // The highlight colors of the dark and of the light mode
    for blue in [ Color.FromArgb(0x28, 0x64, 0xB4); Color.FromArgb(0x00, 0x78, 0xD7) ] do
        Assert.Equal(Color.White, DialogParts.selectionText blue false)
    Assert.Equal(SystemColors.HighlightText, DialogParts.selectionText Color.Yellow false)
    Assert.Equal(SystemColors.HighlightText, DialogParts.selectionText Color.Navy true)
    withDialog ([| "1" |], [| "1.0" |]) (fun d ->
        Assert.Equal(DialogParts.selectionText SystemColors.Highlight SystemInformation.HighContrast,
                     d.grid.Rows.[0].Cells.[0].InheritedStyle.SelectionForeColor))

// The dialog cannot be sized by the user: OK would be out of a small screen
[<Fact>]
let ``the grid is made lower for the dialog to fit in a small screen`` () =
    withDialog ([| "1" |], [| "1.0" |]) (fun d ->
        let bottomOfOk () = d.form.PointToClient(d.ok.PointToScreen(Point(0, d.ok.Height))).Y
        d.fitHeight 10000
        let size, grid = d.form.Size, d.grid.Height
        let small = size.Height - grid / 3
        d.fitHeight small
        Assert.Equal(small, d.form.Height)
        Assert.True(bottomOfOk () <= d.form.ClientSize.Height)
        // High enough again (e.g. another display)
        d.fitHeight 10000
        Assert.Equal(size, d.form.Size)
        Assert.Equal(grid, d.grid.Height)
        // Not without its rows, however small
        d.fitHeight 100
        Assert.True(d.grid.Height >= 3 * d.grid.Rows.[0].Height))
