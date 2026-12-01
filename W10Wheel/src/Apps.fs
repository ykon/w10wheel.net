module Apps

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The excluded programs (Ctx.setExcludedPrograms) as the settings dialog shows and adds them: the
// full path of a program (.exe), or an app (UWP, or a packaged program such as the Notepad of
// Windows 11) by its AUMID, written "aumid:<AUMID>" (the path of a packaged program changes at each
// of its updates, and the window of a UWP app is often of ApplicationFrameHost.exe, the same for
// all of them). An older version keeps such a line as a path, which matches no program.

open System
open System.IO
open System.Drawing
open System.Runtime.InteropServices

let private APP_PREFIX = "aumid:"

let entryOfApp (appId: string) = APP_PREFIX + appId

// The AUMID of an entry of an app (its prefix in any case, the spaces after it ignored)
let appIdOfEntry (entry: string): string option =
    if entry.StartsWith(APP_PREFIX, StringComparison.OrdinalIgnoreCase) then
        let id = entry.Substring(APP_PREFIX.Length).Trim()
        if id = "" then None else Some(id)
    else
        None

// An entry as it is kept: an app's with the prefix as written by entryOfApp
let normalizeAppEntry (entry: string): string option =
    appIdOfEntry entry |> Option.map entryOfApp
