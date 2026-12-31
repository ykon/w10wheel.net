module DeviceSettingsTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The settings of the devices in use (DeviceSettings), made of the document of the settings file. How they
// are read and changed in it: SettingsSampleTests.

open System.Text.Json.Nodes
open Xunit
open Harness

let private A = @"HID\VID_260D&PID_1001&REV_0200&MI_01&Col01"
let private B = @"HID\VID_046D&PID_C52B&REV_1201"

let private read (devices: string) =
    DeviceSettings.read (JsonNode.Parse(sprintf """{ "version": 1, "devices": %s }""" devices).AsObject())

[<Fact>]
let ``a device is used for scrolling unless its scroll is false`` () =
    let isScroll (value: string) = (Assert.Single(read (sprintf """[ { "id": "A", "scroll": %s } ]""" value))).isScroll
    Assert.False(isScroll "false")
    for value in [ "true"; "null"; "0"; "\"false\""; "[]" ] do Assert.True(isScroll value, value)

[<Fact>]
let ``only the texts of the mapping that are set are kept, any value as a text`` () =
    let devices = read """[ { "id": "A", "remap": "own", "new": 1, "right": "Midle", "x1": 5 }, { "id": "B", "new": 1 }, { "id": "C", "scroll": false } ]"""
    let expected: DeviceSettings.Device[] =
        [| { id = "A"; isScroll = true; remap = [ "remap", "own"; "right", "Midle"; "x1", "5" ] }
           { id = "C"; isScroll = false; remap = [] } |]
    Assert.Equal<DeviceSettings.Device[]>(expected, devices)

[<Fact>]
let ``the devices not used for scrolling are found by their ID in any case`` () =
    reset DataID.Middle DataID.None
    Assert.False(DeviceSettings.hasExcluded ())
    setDevices [ "[" + A + "]"; "scroll=false"; "[" + B + "]"; "remap=none" ]
    Assert.True(DeviceSettings.hasExcluded ())
    Assert.True(DeviceSettings.isExcluded (A.ToUpperInvariant()))
    Assert.False(DeviceSettings.isExcluded B)
    Ctx.ForTests.setDeviceScroll (A.ToLowerInvariant()) true
    Ctx.ForTests.setDeviceScroll B false
    Assert.False(DeviceSettings.isExcluded A)
    Assert.True(DeviceSettings.isExcluded B)
    reset DataID.Middle DataID.None
    Assert.False(DeviceSettings.hasExcluded ())
    Assert.Empty(DeviceSettings.getDevices ())
