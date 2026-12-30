module ColorModeTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// A change of the mode of Windows (dark or light) followed while W10Wheel runs (Ctx.followColorMode):
// the mode of Windows is set by the tests, the dialogs are shown hidden (showHiddenForTests)

open System
open System.Drawing
open System.Runtime.ExceptionServices
open System.Threading
open System.Windows.Forms
open Xunit

let private LIGHT = SystemColorMode.Classic
let private DARK = SystemColorMode.Dark

let private pump () =
    for _ in 1 .. 5 do
        Application.DoEvents()
        Thread.Sleep(10)

// The dialogs of the menu made anew by test, in light at first; light again after it, none left
let private inLight (test: unit -> unit) =
    Harness.reset DataID.Middle DataID.None
    SettingsForm.showHiddenForTests <- true
    DeviceForm.showHiddenForTests <- true
    let disposeDialogs () =
        if fst (Ctx.ForTests.dialogsMade ()) then Ctx.ForTests.settingsDialog().Dispose()
        if snd (Ctx.ForTests.dialogsMade ()) then (Ctx.ForTests.deviceDialog () :> IDisposable).Dispose()
        Ctx.ForTests.forgetDialogs ()
    let mutable err: exn option = None
    let t = new Thread(fun () ->
        try
            try
                disposeDialogs ()
                test ()
            finally
                disposeDialogs ()
                Ctx.ForTests.setWindowsColorMode LIGHT
                Application.SetColorMode LIGHT
        with e -> err <- Some e)
    t.SetApartmentState(ApartmentState.STA)
    t.Start()
    t.Join()
    DeviceForm.showHiddenForTests <- false
    err |> Option.iter (fun e -> ExceptionDispatchInfo.Capture(e).Throw())

let private openSettings () =
    Ctx.showSettingsDialog ()
    pump ()
    Ctx.ForTests.settingsDialog ()

let private openMenu () =
    use menu = Ctx.ForTests.newTrayMenu ()
    try
        typeof<ToolStripDropDown>.GetMethod("OnOpening", Reflection.BindingFlags.Instance ||| Reflection.BindingFlags.NonPublic)
            .Invoke(menu, [| ComponentModel.CancelEventArgs() |]) |> ignore
    finally
        Ctx.ForTests.removeTrayMenu ()

[<Fact>]
let ``the settings dialog is made again in the new mode, where it was left`` () =
    inLight (fun () ->
        let light = openSettings ()
        light.SelectPage "Scroll"
        let form = light.Form
        form.Size <- form.Size + Size(40, -30)
        form.Location <- form.Location + Size(-25, 15)
        pump ()
        let bounds = form.Bounds

        // Not while it is shown, also if it is asked again
        Ctx.ForTests.setWindowsColorMode DARK
        Assert.Same(light, openSettings ())
        openMenu ()
        Assert.Equal(LIGHT, Application.ColorMode)
        Assert.False(form.IsDisposed)

        form.Close()
        Assert.False(form.Visible)
        let dark = openSettings ()
        Assert.NotSame(light, dark)
        Assert.True(form.IsDisposed)
        Assert.Equal(DARK, Application.ColorMode)
        Assert.True(dark.Form.Visible)
        Assert.Equal(bounds, dark.Form.Bounds)
        Assert.Equal("Scroll", snd dark.Left)

        // Kept while the mode does not change
        dark.Form.Close()
        Assert.Same(dark, openSettings ()))

[<Fact>]
let ``the dialog of the devices is made again in the new mode, where it was left`` () =
    inLight (fun () ->
        let openDevices () =
            Ctx.showDeviceDialog ()
            pump ()
            let dialog = Ctx.ForTests.deviceDialog ()
            dialog, Application.OpenForms |> Seq.cast<Form> |> Seq.find (fun f -> f.Visible)
        let light, form = openDevices ()
        form.Location <- form.Location + Size(30, -20)
        let bounds = form.Bounds
        light.SelectTab DeviceForm.Tab.Remapping
        form.Close()
        Ctx.ForTests.setWindowsColorMode DARK
        let dark, darkForm = openDevices ()
        Assert.Equal(DeviceForm.Tab.Remapping, dark.SelectedTab)
        Assert.NotSame(light, dark)
        Assert.True(form.IsDisposed)
        Assert.Equal(DARK, Application.ColorMode)
        Assert.Equal(bounds, darkForm.Bounds))

[<Fact>]
let ``the mode is followed once all the dialogs are closed`` () =
    inLight (fun () ->
        let settings = openSettings ()
        Ctx.showDeviceDialog ()
        pump ()
        let remap =
            Application.OpenForms |> Seq.cast<Form>
            |> Seq.find (fun f -> f.Visible && not (obj.ReferenceEquals(f, settings.Form)))
        Ctx.ForTests.setWindowsColorMode DARK

        // The remap dialog still open: the settings dialog in the same mode as it
        settings.Form.Close()
        Assert.Same(settings, openSettings ())
        Assert.Equal(LIGHT, Application.ColorMode)

        settings.Form.Close()
        remap.Close()
        Assert.NotSame(settings, openSettings ())
        Assert.Equal(DARK, Application.ColorMode))

[<Fact>]
let ``the menu follows the mode, the dialogs made again when they are opened`` () =
    inLight (fun () ->
        (openSettings ()).Form.Close()
        openMenu ()
        Assert.True(fst (Ctx.ForTests.dialogsMade ()))

        Ctx.ForTests.setWindowsColorMode DARK
        // Not while UAC is answered (nor during a switch of the properties)
        Ctx.ForTests.setRestarting true
        try openMenu () finally Ctx.ForTests.setRestarting false
        Assert.Equal(LIGHT, Application.ColorMode)

        openMenu ()
        Assert.Equal(DARK, Application.ColorMode)
        Assert.Equal((false, false), Ctx.ForTests.dialogsMade ())
        (openSettings ()).Form.Close()

        // And back
        Ctx.ForTests.setWindowsColorMode LIGHT
        openMenu ()
        Assert.Equal(LIGHT, Application.ColorMode))
