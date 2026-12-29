module SettingsListTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The list of a page of the settings (SettingsPage.AddList, e.g. the excluded programs), in a form
// shown hidden and never activated (as WindowsDialogTests): its keys sent to the list as messages

open System
open System.Drawing
open System.Runtime.ExceptionServices
open System.Runtime.InteropServices
open System.Threading
open System.Windows.Forms
open Xunit

let private runOnSta (action: unit -> unit) =
    let mutable err: exn option = None
    let t = new Thread(fun () ->
        try
            // As the app (Program.main): with the visual styles, Windows Forms fits the column of a
            // list in two steps (its text, then a padding)
            Application.EnableVisualStyles()
            action ()
        with e -> err <- Some e)
    t.SetApartmentState(ApartmentState.STA)
    t.Start()
    t.Join()
    match err with
    | Some e -> ExceptionDispatchInfo.Capture(e).Throw()
    | None -> ()

let private pump () =
    for _ in 1 .. 5 do
        Application.DoEvents()
        Thread.Sleep(10)

// Fails once 10 seconds have passed with test still false
let private until (test: unit -> bool) =
    let limit = DateTime.UtcNow.AddSeconds(10.0)
    while not (test ()) && DateTime.UtcNow < limit do
        pump ()
    Assert.True(test (), "Timed out")

// Runs test in the message loop of form, as the settings dialog is: the results looked up posted
// to it as in the app (a loop of DoEvents alone, ended, leaves the thread without the WinForms
// synchronization context); the first exception thrown, also from a message, thrown here
let private runIn (form: Form) (test: unit -> unit) =
    let mutable err: exn option = None
    let fail e =
        if err.IsNone then err <- Some e
        form.Close()
    let handler = ThreadExceptionEventHandler(fun _ e -> fail e.Exception)
    Application.ThreadException.AddHandler handler
    form.Shown.Add(fun _ ->
        try test () with e -> fail e
        form.Close())
    try Application.Run(form)
    finally Application.ThreadException.RemoveHandler handler
    err |> Option.iter (fun e -> ExceptionDispatchInfo.Capture(e).Throw())

// A page with a list of items (described by describe), with the settings of an item under it
// (details), in a form shown hidden; the list and the items as they are set
let private withListOf (details: SettingsForm.ListDetails option) (items: string[]) (describe: string -> string * bool)
                       (test: ListView -> (unit -> string[]) -> unit) =
    runOnSta (fun () ->
        use form = new DialogParts.DialogForm(true, ShowInTaskbar = false, Opacity = 0.0, AutoSize = true,
                                              StartPosition = FormStartPosition.Manual, Location = Point(-32000, -32000))
        let table = new TableLayoutPanel(AutoSize = true, ColumnCount = 3)
        form.Controls.Add(table)
        let bindings = ResizeArray<SettingsForm.Binding>()
        let mutable current = items
        let refreshing = ref false
        let withRefreshing (f: unit -> unit) =
            refreshing.Value <- true
            try f () finally refreshing.Value <- false
        let refresh () = withRefreshing (fun () -> for b in bindings do b.refresh ())
        let page = SettingsForm.SettingsPage(id, table, bindings.Add, (fun () -> refreshing.Value), refresh, ignore,
                                             ignore, (fun _ _ _ -> ()), (fun () -> false), ignore, ignore,
                                             SettingsForm.SearchPage(), ignore, withRefreshing)
        page.AddList((fun () -> current), (fun i -> current <- i), [], "Remove", describe, ?details = details)
        let list = table.Controls |> Seq.cast<Control> |> Seq.pick (function :? ListView as l -> Some l | _ -> None)
        // Filled before it is shown, as the settings dialog does (its handles made after)
        for b in bindings do b.retext ()
        refresh ()
        runIn form (fun () -> test list (fun () -> current)))

let private withList = withListOf None

let private texts (list: ListView) = list.Items |> Seq.cast<ListViewItem> |> Seq.map (fun i -> i.Text) |> List.ofSeq
let private selected (list: ListView) = list.SelectedItems |> Seq.cast<ListViewItem> |> Seq.map (fun i -> i.Text) |> List.ofSeq

// The warning icons in the list (with none, its image list has no image, 1 pixel wide)
let private hasIcons (list: ListView) = not (isNull list.SmallImageList) && list.SmallImageList.ImageSize.Width > 1

[<DllImport("user32.dll")>]
extern int private GetScrollPos(nativeint hWnd, int nBar)

[<DllImport("user32.dll")>]
extern int private GetWindowLong(nativeint hWnd, int nIndex)

// Whether the list shows its scroll bars (GWL_STYLE: WS_HSCROLL, WS_VSCROLL)
let private hasHScroll (list: ListView) = GetWindowLong(list.Handle, -16) &&& 0x00100000 <> 0
let private hasVScroll (list: ListView) = GetWindowLong(list.Handle, -16) &&& 0x00200000 <> 0

// The horizontal scroll of the list (SB_HORZ), in pixels
let private scrollX (list: ListView) = GetScrollPos(list.Handle, 0)

let private describe (item: string) =
    match item with
    | "app!1" -> "Zebra", true
    | "gone.exe" -> "gone.exe", false
    | other -> other, true

[<Fact>]
let ``the items are shown as looked up, those not found in gray after the warning icon`` () =
    withList [| "a.exe"; "app!1"; "gone.exe" |] describe (fun list _ ->
        until (fun () -> texts list = [ "a.exe"; "Zebra"; "gone.exe" ])
        Assert.Equal<string list>([ "a.exe"; "Zebra"; "gone.exe" ], texts list)
        let gone = list.Items.[2]
        Assert.Equal(SystemColors.GrayText, gone.ForeColor)
        Assert.Equal(0, gone.ImageIndex)
        Assert.Equal(-1, list.Items.[0].ImageIndex)
        Assert.True(hasIcons list)
        // The selection across the list
        Assert.True(list.Columns.[0].Width >= list.ClientSize.Width))

[<Fact>]
let ``with all the items found, the list has no icons`` () =
    withList [| "a.exe"; "b.exe" |] describe (fun list _ ->
        pump ()
        Assert.False(hasIcons list))

// COMBOBOXINFO, with its two rectangles as numbers
[<Struct; StructLayout(LayoutKind.Sequential, Pack = 4)>]
type private COMBOBOXINFO =
    val mutable cbSize: int
    val mutable item0: int64
    val mutable item1: int64
    val mutable button0: int64
    val mutable button1: int64
    val mutable state: int
    val mutable hwndCombo: nativeint
    val mutable hwndItem: nativeint
    val mutable hwndList: nativeint

[<DllImport("user32.dll")>]
extern bool private GetComboBoxInfo(nativeint hWnd, COMBOBOXINFO& info)

let private LB_SETCURSEL, LB_GETCURSEL = 0x186u, 0x188u

[<Fact>]
let ``the title follows the name looked up, a choice open keeps the item highlighted`` () =
    let titleOf (_: string) (text: string) = "Title " + text
    let details: SettingsForm.ListDetails =
        { title = titleOf; hint = "Hint"
          add = (fun page _ ->
            page.AddChoice("Choice", [ for id in [ "a"; "b"; "c" ] -> id, (fun () -> id) ], (fun () -> []),
                           (fun id -> id = "a"), ignore)) }
    use lookup = new ManualResetEventSlim(false)
    withListOf (Some details) [| "app!1"; "a.exe" |] (fun item -> lookup.Wait(); describe item) (fun list _ ->
        try
            list.Items.[0].Selected <- true
            pump ()
            let panel = list.Parent.Controls |> Seq.cast<Control> |> Seq.pick (function :? TableLayoutPanel as p -> Some p | _ -> None)
            let rec all (c: Control): Control seq = seq { yield c; for child in c.Controls do yield! all child }
            let hasTitle (text: string) = all panel |> Seq.exists (fun c -> c :? Label && c.Visible && c.Text = text)
            Assert.True(hasTitle "Title app!1")
            // As the mouse on the last item of the open list (not opened: it would be shown)
            let choice = all panel |> Seq.pick (function :? ComboBox as c -> Some c | _ -> None)
            let mutable info = COMBOBOXINFO(cbSize = Marshal.SizeOf<COMBOBOXINFO>())
            Assert.True(GetComboBoxInfo(choice.Handle, &info))
            let highlighted () = int (WinAPI.SendMessage(info.hwndList, LB_GETCURSEL, 0n, 0n))
            Assert.Equal(0, highlighted ())
            WinAPI.SendMessage(info.hwndList, LB_SETCURSEL, 2n, 0n) |> ignore
            lookup.Set()
            until (fun () -> hasTitle "Title Zebra")
            Assert.Equal(2, highlighted ())
        finally
            lookup.Set())

// LVFINDINFOW
[<Struct; StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)>]
type private LVFINDINFO =
    val mutable flags: uint32
    val mutable psz: string
    val mutable lParam: nativeint
    val mutable pt: WinAPI.POINT
    val mutable vkDirection: uint32

[<DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)>]
extern nativeint private SendFindItem(nativeint hWnd, uint32 msg, nativeint wParam, LVFINDINFO& lParam)

// The index of the item found by the list from a prefix (LVM_FINDITEMW with LVFI_STRING and
// LVFI_PARTIAL, as its search of a key typed does: with the focus, which the hidden form never gets)
let private findPrefix (list: ListView) (prefix: string) =
    let mutable info = LVFINDINFO(flags = (0x2u ||| 0x8u), psz = prefix)
    int (SendFindItem(list.Handle, 0x1053u, -1n, &info))

[<Fact>]
let ``the list searches the items by their texts looked up`` () =
    withList [| "a.exe"; "app!1"; "b.exe" |] describe (fun list _ ->
        until (fun () -> texts list = [ "a.exe"; "Zebra"; "b.exe" ])
        Assert.Equal(1, findPrefix list "z")
        Assert.Equal(-1, findPrefix list "app"))

[<Fact>]
let ``Delete removes the items selected and selects the next one`` () =
    withList [| "a.exe"; "b.exe"; "c.exe" |] describe (fun list current ->
        pump ()
        list.Items.[1].Selected <- true
        // WM_KEYDOWN of Delete
        WinAPI.SendMessage(list.Handle, 0x100u, nativeint (int Keys.Delete), 1n) |> ignore
        pump ()
        Assert.Equal<string[]>([| "a.exe"; "c.exe" |], current ())
        Assert.Equal<string list>([ "a.exe"; "c.exe" ], texts list)
        Assert.Equal<string list>([ "c.exe" ], selected list)
        Assert.True(list.Items.[1].Focused))

// The left of the text of an item in the list
let private textLeft (list: ListView) (index: int) = list.Items.[index].GetBounds(ItemBoundsPortion.Label).X

let private longPath (name: string) = @"C:\" + String.replicate 5 (String('d', 40) + @"\") + name

[<Fact>]
let ``a long item scrolls the list horizontally from the start`` () =
    withList [| "a.exe"; longPath "b.exe" |] describe (fun list _ ->
        pump ()
        Assert.True(list.Columns.[0].Width > list.ClientSize.Width, sprintf "%d <= %d" list.Columns.[0].Width list.ClientSize.Width))

// E.g. the list of the pages wider in another language: the lists narrower, with a column wider than
// them and a scroll bar for nothing. Also with as many items as the list can show: the horizontal
// scroll bar, shown for a moment, must not leave the vertical one.
[<Fact>]
let ``the column follows the width of the list`` () =
    for full in [ false; true ] do
        withList [| "a.exe" |] describe (fun list _ ->
            pump ()
            if full then
                let row = list.GetItemRect(0).Height
                list.Height <- row * 6 + (list.Height - list.ClientSize.Height) + list.GetItemRect(0).Top + 1
                for i in 2 .. 6 do list.Items.Add(sprintf "%d.exe" i) |> ignore
            for width in [ 500; 480; 300; 600; 599 ] do
                list.Width <- width
                pump ()
                Assert.Equal(width, list.Width)
                Assert.Equal(list.ClientSize.Width, list.Columns.[0].Width)
                Assert.False(hasHScroll list, sprintf "horizontal at %d" width)
                Assert.False(hasVScroll list, sprintf "vertical at %d" width))

[<Fact>]
let ``the column stays as wide as a long item when the list changes its width`` () =
    withList [| longPath "b.exe" |] describe (fun list _ ->
        pump ()
        let before = list.Columns.[0].Width
        for width in [ 500; 300 ] do
            list.Width <- width
            pump ()
            Assert.Equal(before, list.Columns.[0].Width)
            Assert.True(hasHScroll list))

// As many items as the list can show without a vertical scroll bar, the longest about as wide as the
// list: the column fitted shows and hides the scroll bars, and with them changes the width inside the
// list. Fitted again for that, it went on without end (the dialog did not respond). room: the height
// left under the items, none or that of the horizontal scroll bar (then shown without the vertical one).
[<Fact>]
let ``the column is not fitted over and over with the scroll bars about to show`` () =
  for room in [ 1; SystemInformation.HorizontalScrollBarHeight + 1 ] do
    withList [| yield String('w', 40) + ".exe"
                for i in 2 .. 10 -> sprintf "%d.exe" i |] describe (fun list _ ->
        pump ()
        // Wide: measured with no scroll bar
        list.Width <- 1000
        pump ()
        Assert.False(hasHScroll list || hasVScroll list)
        let item = list.GetItemRect(0)
        list.Height <- list.Height - list.ClientSize.Height + item.Top + 10 * item.Height + room
        list.AutoResizeColumn(0, ColumnHeaderAutoResizeStyle.ColumnContent)
        let content = list.Columns.[0].Width
        let mutable changes = 0
        let endless = ResizeArray<int>()
        list.ClientSizeChanged.Add(fun _ ->
            changes <- changes + 1
            // Out of it (DoEvents would not return): to a width far from this one
            if changes = 100 then
                endless.Add(list.Width - content)
                list.Width <- content + 1000)
        for width in content + 40 .. -2 .. content - 40 do
            changes <- 0
            list.Width <- width
            pump ()
        Assert.Empty(endless))

[<Fact>]
let ``the end of an item longer than the list shows is shown`` () =
    let a = longPath (String('x', 60) + @"\a.exe")
    let b = longPath (String('x', 60) + @"\b.exe")
    withList [| a; b |] describe (fun list _ ->
        pump ()
        // The list view shows 259 characters of a text
        for i, name in [ 0, @"\a.exe"; 1, @"\b.exe" ] do
            let text = list.Items.[i].Text
            Assert.True(text.Length <= 259 && text.EndsWith(name), text))

[<Fact>]
let ``the texts start at the left again once no item is missing`` () =
    let mutable left = 0
    withList [| "a.exe"; "b.exe" |] describe (fun list _ ->
        pump ()
        left <- textLeft list 0)
    withList [| "gone.exe"; "a.exe" |] describe (fun list _ ->
        until (fun () -> hasIcons list)
        Assert.True(textLeft list 1 > left)
        list.Items.[0].Selected <- true
        // WM_KEYDOWN of Delete
        WinAPI.SendMessage(list.Handle, 0x100u, nativeint (int Keys.Delete), 1n) |> ignore
        pump ()
        Assert.Equal<string list>([ "a.exe" ], texts list)
        Assert.False(hasIcons list)
        Assert.Equal(left, textLeft list 0)
        // The item after the removed one still selected
        Assert.Equal<string list>([ "a.exe" ], selected list)
        Assert.True(list.Items.[0].Focused))

[<Fact>]
let ``the list keeps its scroll, its focus and the start of a Shift selection when the last missing item is found`` () =
    let found = ref false
    let items = Array.append [| for i in 1 .. 40 -> sprintf "%02d.exe" i |] [| longPath "gone.exe" |]
    let describe (item: string) =
        if item.EndsWith("gone.exe") then item, Volatile.Read(&found.contents) else item, true
    withList items describe (fun list _ ->
        until (fun () -> hasIcons list)
        // Scrolled down and right, the focus on an item, a Shift selection from another
        // (LVM_SETSELECTIONMARK, LVM_SCROLL)
        list.TopItem <- list.Items.[20]
        list.Items.[25].Selected <- true
        list.Items.[25].Focused <- true
        WinAPI.SendMessage(list.Handle, 0x1043u, 0n, 23n) |> ignore
        WinAPI.SendMessage(list.Handle, 0x1014u, 40n, 0n) |> ignore
        pump ()
        let top = list.TopItem.Index
        let x = scrollX list
        Assert.True(top > 0 && x > 0)
        // Looked up again when the list is shown again, the result posted to this thread
        Assert.IsType<WindowsFormsSynchronizationContext>(SynchronizationContext.Current) |> ignore
        Volatile.Write(&found.contents, true)
        list.Visible <- false
        list.Visible <- true
        until (fun () -> not (hasIcons list))
        pump ()
        Assert.Equal(top, list.TopItem.Index)
        Assert.Equal(25, list.FocusedItem.Index)
        // LVM_GETSELECTIONMARK
        Assert.Equal(23n, WinAPI.SendMessage(list.Handle, 0x1042u, 0n, 0n))
        Assert.Equal(x, scrollX list)
        Assert.Equal<string list>([ "26.exe" ], selected list))
