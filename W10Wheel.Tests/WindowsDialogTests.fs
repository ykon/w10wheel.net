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

// The dialog with the windows listed, shown hidden
let private withDialog (windows: Apps.OpenWindow list) (test: SettingsForm.WindowsDialog -> unit) =
    runOnSta (fun () ->
        let d = SettingsForm.windowsDialog id "Test" (fun () -> windows) true
        try
            d.form.Show()
            // Listed on a thread of its own
            let until = DateTime.UtcNow.AddSeconds(10.0)
            while d.list.Items.Count < windows.Length && DateTime.UtcNow < until do
                pump ()
            Assert.Equal(windows.Length, d.list.Items.Count)
            test d
        finally
            d.form.Dispose())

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
