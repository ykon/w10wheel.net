module WindowsDialogTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The dialog of the open windows (SettingsForm.windowsDialog), shown hidden and never activated:
// its keys sent to the list as messages, with the state of Shift and Ctrl of this thread only
// (SetKeyboardState), so nothing is typed on the desktop

open System
open System.Runtime.ExceptionServices
open System.Runtime.InteropServices
open System.Threading
open System.Windows.Forms
open Xunit

[<DllImport("user32.dll")>]
extern bool SetKeyboardState(byte[] lpKeyState)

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

let private window (title: string): Apps.OpenWindow =
    let name = title.Replace(" ", "")
    { title = title; entry = @"C:\W10WheelTests\" + name + ".exe"; program = name + ".exe" }

// The messages of the dialog handled (e.g. its listing, the updates it posts)
let private pump () =
    for _ in 1 .. 5 do
        Application.DoEvents()
        Thread.Sleep(10)

// Until the list has count items (listed on a thread of its own)
let private waitListed (d: SettingsForm.WindowsDialog) (count: int) =
    let until = DateTime.UtcNow.AddSeconds(10.0)
    while d.list.Items.Count <> count && DateTime.UtcNow < until do
        pump ()
    Assert.Equal(count, d.list.Items.Count)

// The dialog shown hidden, its windows given by listWindows (first: count). An exception of an
// event of the dialog fails the test (not shown in the dialog of WinForms).
let private withListing (listWindows: unit -> Apps.OpenWindow list) (count: int) (test: SettingsForm.WindowsDialog -> unit) =
    runOnSta (fun () ->
        let mutable error: exn option = None
        let onError = ThreadExceptionEventHandler(fun _ e -> if error.IsNone then error <- Some e.Exception)
        Application.add_ThreadException onError
        let d = SettingsForm.windowsDialog id "Test" listWindows (fun _ -> None) true
        try
            d.form.Show()
            // The exception of the dialog first: a check failing after it is its consequence
            let failed = try waitListed d count; test d; None with e -> Some e
            match error, failed with
            | Some e, _ | None, Some e -> ExceptionDispatchInfo.Capture(e).Throw()
            | None, None -> ()
        finally
            d.form.Dispose()
            Application.remove_ThreadException onError)

// The dialog with the windows listed, shown hidden
let private withDialog (windows: Apps.OpenWindow list) (test: SettingsForm.WindowsDialog -> unit) =
    withListing (fun () -> windows) windows.Length test

// A key pressed in the list, with Shift and Ctrl as given (released after)
let private press (d: SettingsForm.WindowsDialog) (key: Keys) (shift: bool) (ctrl: bool) =
    let state = Array.zeroCreate<byte> 256
    if shift then state.[int Keys.ShiftKey] <- 0x80uy
    if ctrl then state.[int Keys.ControlKey] <- 0x80uy
    SetKeyboardState(state) |> ignore
    try
        WinAPI.SendMessage(d.list.Handle, 0x100u, nativeint (int key), 1n) |> ignore
        WinAPI.SendMessage(d.list.Handle, 0x101u, nativeint (int key), nativeint 0xC0000001L) |> ignore
    finally
        SetKeyboardState(Array.zeroCreate<byte> 256) |> ignore
    pump ()

let private selectedTitles (d: SettingsForm.WindowsDialog) =
    d.list.SelectedItems |> Seq.cast<ListViewItem> |> Seq.map (fun i -> i.Text) |> List.ofSeq

[<Fact>]
let ``a Shift selection goes on from its start after the filter changes`` () =
    let windows = [ window "keep a"; window "keep b"; window "keep c"; window "drop x"; window "keep d" ]
    withDialog windows (fun d ->
        press d Keys.Home false false
        press d Keys.Down true false
        press d Keys.Down true false
        Assert.Equal<string list>([ "keep a"; "keep b"; "keep c" ], selectedTitles d)

        // The windows selected all kept
        d.filter.Text <- "keep"
        pump ()
        Assert.Equal<string list>([ "keep a"; "keep b"; "keep c" ], selectedTitles d)

        press d Keys.Down true false
        Assert.Equal<string list>([ "keep a"; "keep b"; "keep c"; "keep d" ], selectedTitles d))

[<Fact>]
let ``the window with the focus stays in view after the filter changes`` () =
    // More windows than the list shows, every other one kept by the filter
    let windows = [ for i in 1 .. 95 -> window (sprintf "%s %02d" (if i % 2 = 1 then "keep" else "drop") i) ]
    withDialog windows (fun d ->
        let inView (item: ListViewItem) = d.list.ClientRectangle.IntersectsWith(item.Bounds)
        press d Keys.End false false
        let last = d.list.FocusedItem
        Assert.Equal("keep 95", last.Text)
        Assert.True(inView last)

        d.filter.Text <- "keep"
        pump ()
        Assert.Equal<string list>([ "keep 95" ], selectedTitles d)
        Assert.Equal("keep 95", d.list.FocusedItem.Text)
        Assert.True(inView d.list.FocusedItem))

[<Fact>]
let ``the focus goes to the window selected when its own window is filtered out`` () =
    let windows = [ for i in 1 .. 95 -> window (sprintf "%s %02d" (if i % 2 = 1 then "keep" else "drop") i) ]
    withDialog windows (fun d ->
        press d Keys.End false false
        // The focus alone moved to a window the filter drops
        press d Keys.Up false true
        Assert.Equal("drop 94", d.list.FocusedItem.Text)
        Assert.Equal<string list>([ "keep 95" ], selectedTitles d)

        d.filter.Text <- "keep"
        pump ()
        Assert.Equal("keep 95", d.list.FocusedItem.Text)
        Assert.True(d.list.ClientRectangle.IntersectsWith(d.list.FocusedItem.Bounds))

        // Shift goes on from the window selected (the last): nothing more selected
        press d Keys.Down true false
        Assert.Equal<string list>([ "keep 95" ], selectedTitles d))

[<Fact>]
let ``the entry shown is of the window the focus has moved to`` () =
    let windows = [ window "first"; window "second"; window "third" ]
    withDialog windows (fun d ->
        press d Keys.Home false false
        Assert.Equal(windows.[0].entry, d.entry.Text)

        // The selection grown by Shift: the window the focus went to
        press d Keys.Down true false
        Assert.Equal<string list>([ "first"; "second" ], selectedTitles d)
        Assert.Equal(windows.[1].entry, d.entry.Text)

        // The focus moved by Ctrl, the selection kept: the selected window with the focus
        press d Keys.Up false true
        Assert.Equal<string list>([ "first"; "second" ], selectedTitles d)
        Assert.Equal(windows.[0].entry, d.entry.Text)

        // The focus on a window not selected: the first selected
        press d Keys.End false true
        Assert.Equal<string list>([ "first"; "second" ], selectedTitles d)
        Assert.Equal(windows.[0].entry, d.entry.Text))

[<Fact>]
let ``the focus goes to the start of the selection when its own window is filtered out`` () =
    let windows = [ for i in 1 .. 95 -> window (sprintf "%s %02d" (if i % 2 = 1 then "keep" else "drop") i) ]
    withDialog windows (fun d ->
        // The first and the last selected, the last added (Ctrl+Space): the selection starts from it
        press d Keys.Home false false
        press d Keys.End false true
        press d Keys.Space false true
        Assert.Equal<string list>([ "keep 01"; "keep 95" ], selectedTitles d)
        // The focus alone moved to a window the filter drops
        press d Keys.Up false true
        Assert.Equal("drop 94", d.list.FocusedItem.Text)

        d.filter.Text <- "keep"
        pump ()
        Assert.Equal<string list>([ "keep 01"; "keep 95" ], selectedTitles d)
        Assert.Equal("keep 95", d.list.FocusedItem.Text)

        // Shift goes on from it: the window above it added, the others not selected any more
        press d Keys.Up true false
        Assert.Equal<string list>([ "keep 93"; "keep 95" ], selectedTitles d))

[<Fact>]
let ``Refresh with fewer windows than those selected before`` () =
    let first = [ for i in 1 .. 5 -> window (sprintf "first %d" i) ]
    let second = [ window "second 1"; window "second 2" ]
    let mutable listings = 0
    let listWindows () =
        listings <- listings + 1
        if listings = 1 then first else second
    withListing listWindows first.Length (fun d ->
        press d Keys.End false false
        press d Keys.Up true false
        Assert.Equal<string list>([ "first 4"; "first 5" ], selectedTitles d)

        let rec find (c: Control) =
            Seq.append [ c ] (c.Controls |> Seq.cast<Control> |> Seq.collect find)
        let refresh = find d.form |> Seq.pick (fun c -> match c with :? Button as b when b.Text = "Refresh" -> Some b | _ -> None)
        refresh.PerformClick()
        waitListed d second.Length
        pump ()
        Assert.Equal<string list>([], selectedTitles d)
        Assert.Equal("", d.entry.Text))

[<Fact>]
let ``the icons found are dropped when the dialog is closed before it is given them`` () =
    let release = new ManualResetEventSlim(false)
    let made = Collections.Concurrent.ConcurrentQueue<Drawing.Bitmap>()
    let entryIcon (_: string) =
        let icon = new Drawing.Bitmap(16, 16)
        made.Enqueue(icon)
        Some icon
    let isDisposed (icon: Drawing.Bitmap) =
        try icon.Width |> ignore; false with :? ArgumentException -> true
    runOnSta (fun () ->
        let d = SettingsForm.windowsDialog id "Test" (fun () -> release.Wait(); [ window "a"; window "b" ]) entryIcon true
        d.form.Show()
        // The windows found and posted to the dialog (BeginInvoke), the dialog closed before it runs
        // the post (no message handled)
        release.Set()
        let until = DateTime.UtcNow.AddSeconds(10.0)
        while made.Count < 2 && DateTime.UtcNow < until do
            Thread.Sleep(10)
        Thread.Sleep(200)
        d.form.Dispose())
    Assert.Equal(2, made.Count)
    // Dropped by the thread of the listing
    let until = DateTime.UtcNow.AddSeconds(10.0)
    while not (made |> Seq.forall isDisposed) && DateTime.UtcNow < until do
        Thread.Sleep(10)
    Assert.All(made, fun icon -> Assert.True(isDisposed icon))

// As in the settings dialog (DialogParts.DialogFonts)
[<Fact>]
let ``the list is in the larger font, the entry in the font of Windows`` () =
    withDialog [ window "a" ] (fun d ->
        let normal = Control.DefaultFont.Size
        for c in [ d.list :> Control; d.filter ] do Assert.Equal(normal * 10.5f / 9.0f, c.Font.Size, 3)
        Assert.Equal(normal, d.entry.Font.Size, 3)
        Assert.True(d.entry.Height >= d.entry.Font.Height))
