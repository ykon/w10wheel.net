module DeviceNames

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The names of the products of the devices (Devices.list), for the dialogs that show them: on the UI
// thread. Looked up on another thread, by hardware ID, and kept, also of a device removed meanwhile.

open System
open System.Collections.Generic

let private names = Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
let private asked = HashSet<string>(StringComparer.OrdinalIgnoreCase)

// The name of a device, None if it has none, or is not known yet: the dialogs are told when it is
// (Devices.setChanged)
let find (d: Devices.Info): string option =
    d.path |> Option.iter (fun path ->
        if asked.Add d.id then
            Host.runApart (fun () ->
                Host.productName path |> Option.iter (fun name ->
                    InputThread.postUI (fun () ->
                        names.[d.id] <- name
                        Devices.tellChanged ()))))
    match names.TryGetValue d.id with
    | true, name -> Some name
    | _ -> None

// A dialog is shown: a name that could not be read is asked again
let askAgain (): unit = asked.IntersectWith names.Keys

// For the tests (W10Wheel.Tests)
module internal ForTests =
    let reset () =
        names.Clear()
        asked.Clear()
