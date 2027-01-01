module DeviceSettings

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The settings of the devices (mice, trackballs...), common to all the profiles: which ones are turned
// off, W10Wheel not used with them (neither their triggers nor their mappings work), and their mappings
// (Remap). Those in use, made of the settings file (Settings.getDevices: only the devices with some settings
// are in it).

open System
open System.Collections.Generic
open System.Text.Json.Nodes
open System.Threading

// remap: the texts of its mapping (Settings.DEVICE_REMAP_KEYS), only those that are set
type Device = { id: string; isScroll: bool; remap: (string * string) list }

let private idComparer = StringComparer.OrdinalIgnoreCase

let sameId (a: string) (b: string) = idComparer.Equals(a, b)

// Those of the document (Settings), on the UI thread
let read (root: JsonObject): Device[] =
    Settings.getDevices root |> Array.map (fun (id, d) ->
        { id = id
          isScroll = Settings.isScroll d
          remap = Settings.DEVICE_REMAP_KEYS |> List.choose (fun key -> Settings.getDeviceText d key |> Option.map (fun text -> key, text)) })

// The settings in use: replaced whole, on the input thread (InputThread), which reads them for each
// event; the UI thread reads them too. The IDs of the devices that W10Wheel is not used
// with, kept with them.
let private current = ref ([||]: Device[])
let private excluded = ref (HashSet<string>(idComparer))

let apply (devices: Device[]): unit =
    InputThread.assertInputThread "DeviceSettings.apply"
    let ids = devices |> Array.filter (fun d -> not d.isScroll) |> Array.map (fun d -> d.id)
    Volatile.Write(excluded, HashSet<string>(ids, idComparer))
    Volatile.Write(current, devices)

let getDevices (): Device[] = Volatile.Read(&current.contents)

// Whether there is a device that W10Wheel is not used with, and whether that of an ID is one
let hasExcluded (): bool = Volatile.Read(&excluded.contents).Count > 0
let isExcluded (id: string): bool = Volatile.Read(&excluded.contents).Contains id
