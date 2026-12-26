module SwitchTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The properties switched while W10Wheel runs (the settings dialog, the tray menu, --sendLoadProp),
// and the errors of a load. In the folder of the tests (Harness.reset sets it), with the errors and
// the questions not shown (Harness). No command is sent: it would reach the W10Wheel running.

open System
open System.IO
open System.Runtime.ExceptionServices
open System.Threading
open System.Windows.Forms
open Xunit
open Harness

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

let private pumpFor (ms: int) =
    let until = DateTime.UtcNow.AddMilliseconds(float ms)
    Application.DoEvents()
    while DateTime.UtcNow < until do
        Thread.Sleep(5)
        Application.DoEvents()

let private pump () = pumpFor 50

let rec private all (c: Control) : Control seq =
    seq {
        yield c
        for child in c.Controls do yield! all child }

let private fileOf (name: string) = Properties.getPath name
let private write (name: string) (lines: string list) = File.WriteAllLines(fileOf name, lines)
let private read (name: string) = File.ReadAllText(fileOf name)

let private deleteFiles () =
    for f in Directory.GetFiles(Properties.USER_DIR) do
        File.SetAttributes(f, FileAttributes.Normal)
        File.Delete(f)

// The properties files (name, lines), those of the first selected and loaded; none left after test
let private withFiles (files: (string * string list) list) (test: unit -> unit) =
    reset DataID.RightDrag DataID.None
    let language = Ctx.getUILanguage ()
    deleteFiles ()
    try
        for name, lines in files do write name lines
        Ctx.setSelectedProperties (fst files.Head)
        Ctx.loadProperties ()
        test ()
    finally
        deleteFiles ()
        write Properties.DEFAULT_DEF [ "uiLanguage=" + language ]
        Ctx.setSelectedProperties Properties.DEFAULT_DEF
        Ctx.loadProperties ()
        deleteFiles ()
        reset DataID.RightDrag DataID.None

// The settings dialog of W10Wheel, shown hidden
let private withDialog (test: SettingsForm.SettingsDialog -> unit) =
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = Ctx.ForTests.newSettingsDialog ()
        d.Show()
        try
            pump ()
            test d
        finally
            d.Form.Dispose())

let private numbers (d: SettingsForm.SettingsDialog) =
    all d.Form |> Seq.choose (function :? NumericUpDown as n -> Some n | _ -> None) |> List.ofSeq
// The box of pollTimeout: the only one from 50
let private timeoutBox (d: SettingsForm.SettingsDialog) = numbers d |> List.find (fun n -> n.Minimum = 50M)
let private typeIn (n: NumericUpDown) (text: string) =
    (n.Controls |> Seq.cast<Control> |> Seq.pick (function :? TextBox as t -> Some t | _ -> None)).Text <- text

// A message box takes the focus from the dialog: the number being typed is set (its value read)
let private loseFocus (d: SettingsForm.SettingsDialog) =
    for n in numbers d do n.Value |> ignore

let private HOOK_ERROR = "Failed keyboard hook install"
let private KEYBOARD_ON = [ "uiLanguage=en"; "keyboardHook=True"; "targetVKCode=VK_PAUSE"; "pollTimeout=400" ]

[<Fact>]
let ``the error of the keyboard hook of a reload is shown once all is applied and the dialog refreshed`` () =
    withFiles [ Properties.DEFAULT_DEF, [ "uiLanguage=en"; "keyboardHook=False"; "pollTimeout=250" ] ] (fun () ->
        withDialog (fun d ->
            write Properties.DEFAULT_DEF KEYBOARD_ON
            keyboardHookFails <- true
            // Being typed when the file is read again: dropped, not stored in it
            typeIn (timeoutBox d) "123"
            let mutable seen = None
            whileErrorShown <- (fun () ->
                loseFocus d
                seen <- Some(Ctx.getPollTimeout (), timeoutBox d |> fun n -> n.Value))
            Ctx.reloadProperties ()
            // Not in the middle of the load, nor before the dialog is refreshed
            Assert.Equal(None, seen)
            pumpFor 500
            Assert.Equal(Some(400, 400M), seen)
            let shown = Assert.Single(takeErrorsShown ())
            Assert.StartsWith(HOOK_ERROR, shown)
            Assert.False(Ctx.isKeyboardHook ())
            Assert.Equal<string list>(KEYBOARD_ON, File.ReadAllLines(fileOf Properties.DEFAULT_DEF) |> List.ofArray)))

[<Fact>]
let ``the error of the keyboard hook of a load is shown without the settings dialog too`` () =
    withFiles [ Properties.DEFAULT_DEF, [ "uiLanguage=en" ] ] (fun () ->
        write Properties.DEFAULT_DEF KEYBOARD_ON
        keyboardHookFails <- true
        Ctx.reloadProperties ()
        Assert.StartsWith(HOOK_ERROR, Assert.Single(takeErrorsShown ()))
        Assert.Equal(400, Ctx.getPollTimeout ())

        // At startup: kept until the message loop runs
        Ctx.loadProperties ()
        Assert.Empty(takeErrorsShown ())
        Ctx.showStartupLoadError ()
        Assert.StartsWith(HOOK_ERROR, Assert.Single(takeErrorsShown ()))
        // Once
        Ctx.showStartupLoadError ()
        Assert.Empty(takeErrorsShown ()))

[<Fact>]
let ``Reset to defaults removes the keyboard hook, with no error`` () =
    withFiles [ Properties.DEFAULT_DEF, KEYBOARD_ON ] (fun () ->
        Assert.True(keyboardHooked)
        keyboardHookFails <- true
        Ctx.ForTests.resetToDefaults ()
        Assert.False(keyboardHooked)
        Assert.False(Ctx.isKeyboardHook ())
        Assert.Empty(takeErrorsShown ()))
