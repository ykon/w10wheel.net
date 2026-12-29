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
open System.Collections.Generic
open System.IO
open System.Drawing
open System.Runtime.InteropServices

// The upper case of each char as Windows gives it, asked once (at the first comparison)
let private upcase =
    lazy (Array.init 65536 (fun c -> WinAPI.RtlUpcaseUnicodeChar(uint16 c)))

// The paths of the programs (and the AUMIDs) without case, char by char as Windows compares the names
// of files. Not StringComparer.OrdinalIgnoreCase, for which some names of different files are the
// same (e.g. U+00B5, the micro sign, and U+039C, the Greek capital mu).
let entryComparer: IEqualityComparer<string> =
    { new IEqualityComparer<string> with
        member _.Equals (a: string, b: string) =
            let table = upcase.Value
            let rec sameFrom i = i = a.Length || (table.[int a.[i]] = table.[int b.[i]] && sameFrom (i + 1))
            a.Length = b.Length && sameFrom 0
        member _.GetHashCode (s: string) =
            let table = upcase.Value
            let mutable h = 17
            for c in s do h <- h * 31 + int table.[int c]
            h }

// The order of names without case (as entryComparer), those only differing in case by ordinal
let entryOrder (a: string) (b: string): int =
    let table = upcase.Value
    let upper (s: string) = String.map (fun c -> char table.[int c]) s
    match String.CompareOrdinal(upper a, upper b) with
    | 0 -> String.CompareOrdinal(a, b)
    | n -> n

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

// An entry as the lists of programs keep it ("" if it is empty). A full path is written as Windows
// gives the path of a process (e.g. "/" as "\", "..", the spaces at its ends): a relative one (e.g.
// written in the file by hand) is kept as it is, it would be taken from the current folder. The
// quotes around a path are dropped (e.g. pasted from Copy as path of Explorer): no path can have one.
let normalizeEntry (entry: string): string =
    let p = entry.Trim().Trim('"').Trim()
    match normalizeAppEntry p with
    | Some(app) -> app
    | None -> if Path.IsPathFullyQualified(p) then (try Path.GetFullPath(p) with _ -> p) else p

// The shell item of an app (shell:AppsFolder\<AUMID>, as the Start menu lists them): None if it
// is not installed (for this user)
let private withAppItem (appId: string) (f: nativeint -> 'a option): 'a option =
    let mutable pidl = IntPtr.Zero
    if WinAPI.SHParseDisplayName(@"shell:AppsFolder\" + appId, IntPtr.Zero, &pidl, 0u, IntPtr.Zero) <> 0
       || pidl = IntPtr.Zero then
        None
    else
        try f pidl finally Marshal.FreeCoTaskMem(pidl)

let private fileInfoSize = uint32 (Marshal.SizeOf<WinAPI.SHFILEINFO>())

// The name of an installed app (e.g. Calculator, in the language of Windows): None if it is not
// installed (e.g. uninstalled)
let appName (appId: string): string option =
    withAppItem appId (fun pidl ->
        let mutable info = WinAPI.SHFILEINFO()
        if WinAPI.SHGetFileInfoPidl(pidl, 0u, &info, fileInfoSize, WinAPI.SHGFI_PIDL ||| WinAPI.SHGFI_DISPLAYNAME) = IntPtr.Zero
           || String.IsNullOrEmpty(info.szDisplayName) then None
        else Some(info.szDisplayName))

// A small icon got by SHGetFileInfo, as a bitmap (the icon destroyed)
let private bitmapOfIcon (hIcon: nativeint): Bitmap option =
    if hIcon = IntPtr.Zero then
        None
    else
        try
            use icon = Icon.FromHandle(hIcon)
            Some(icon.ToBitmap())
        finally
            WinAPI.DestroyIcon(hIcon) |> ignore

let private iconFlags = WinAPI.SHGFI_ICON ||| WinAPI.SHGFI_SMALLICON

// The small icon of an entry: None if it is not found
let entryIcon (entry: string): Bitmap option =
    match appIdOfEntry entry with
    | Some(id) ->
        withAppItem id (fun pidl ->
            let mutable info = WinAPI.SHFILEINFO()
            if WinAPI.SHGetFileInfoPidl(pidl, 0u, &info, fileInfoSize, WinAPI.SHGFI_PIDL ||| iconFlags) = IntPtr.Zero then None
            else bitmapOfIcon info.hIcon)
    | None ->
        let mutable info = WinAPI.SHFILEINFO()
        if WinAPI.SHGetFileInfoPath(entry, 0u, &info, fileInfoSize, iconFlags) = IntPtr.Zero then None
        else bitmapOfIcon info.hIcon

// The full names of the packages of a family installed (for this user)
let private packagesOfFamily (family: string): string list =
    let mutable count = 0u
    let mutable length = 0u
    // ERROR_INSUFFICIENT_BUFFER (122) with the sizes, as no buffer is given
    if WinAPI.GetPackagesByPackageFamily(family, &count, IntPtr.Zero, &length, IntPtr.Zero) <> 122 || count = 0u || length = 0u then
        []
    else
        // Unmanaged: the names point into the buffer
        let names = Marshal.AllocHGlobal(int count * IntPtr.Size)
        let buffer = Marshal.AllocHGlobal(int length * 2)
        try
            if WinAPI.GetPackagesByPackageFamily(family, &count, names, &length, buffer) <> 0 then []
            else [ for i in 0 .. int count - 1 -> Marshal.PtrToStringUni(Marshal.ReadIntPtr(names, i * IntPtr.Size)) ]
        finally
            Marshal.FreeHGlobal(names)
            Marshal.FreeHGlobal(buffer)

// The IDs of the apps of a package (its manifest: the Id of each Application)
let private appsOfPackage (fullName: string): string list =
    let mutable length = 0u
    // ERROR_INSUFFICIENT_BUFFER (122) with the length, as no buffer is given: else no path
    if WinAPI.GetPackagePathByFullName(fullName, &length, null) <> 122 || length = 0u then
        []
    else
        let path = Text.StringBuilder(int length + 1)
        length <- uint32 path.Capacity
        if WinAPI.GetPackagePathByFullName(fullName, &length, path) <> 0 then
            []
        else
            try
                Xml.Linq.XDocument.Load(Path.Combine(path.ToString(), "AppxManifest.xml")).Descendants()
                |> Seq.filter (fun e -> e.Name.LocalName = "Application")
                |> Seq.choose (fun e -> e.Attribute(Xml.Linq.XName.Get "Id") |> Option.ofObj |> Option.map (fun a -> a.Value))
                |> List.ofSeq
            with e ->
                Diagnostics.Debug.WriteLine("appsOfPackage: " + e.Message)
                []

// An app installed (for this user): a package of its family (the AUMID before "!") has it (the ID
// after "!", as the AUMID is matched whole). For an app not in shell:AppsFolder (an app hidden
// from the Start menu, e.g. AppListEntry="none" in its manifest), found then, by its AUMID only.
let private isAppInstalled (appId: string): bool =
    let i = appId.IndexOf('!')
    // Not an AUMID (no family, or no app after "!", e.g. written by hand): not found
    if i <= 0 || i = appId.Length - 1 then
        false
    else
        let app = appId.Substring(i + 1)
        packagesOfFamily (appId.Substring(0, i))
        |> List.exists (fun p -> appsOfPackage p |> List.exists (fun a -> String.Equals(a, app, StringComparison.OrdinalIgnoreCase)))

// An entry as the settings dialog shows it: an app by its name and AUMID, a program by its path;
// and whether it is found (an app installed, a program's file there: else e.g. uninstalled, or
// the path of an older version of a packaged program). A path that is not full (e.g. written in
// the file by hand) is never matched, as not found.
let describeEntry (entry: string): string * bool =
    match appIdOfEntry entry with
    | Some(id) ->
        match appName id with
        | Some(name) -> sprintf "%s (%s)" name id, true
        | None -> id, isAppInstalled id
    | None ->
        let found = try Path.IsPathFullyQualified(entry) && File.Exists(entry) with _ -> false
        entry, found

// The short name of an entry, from its text as describeEntry gives it: the name of an app (its AUMID if
// it has none), the file name of a program
let shortName (entry: string) (described: string): string =
    match appIdOfEntry entry with
    | Some(id) ->
        let idPart = sprintf " (%s)" id
        if described.EndsWith(idPart, StringComparison.Ordinal) then described.Substring(0, described.Length - idPart.Length)
        else id
    | None ->
        match Path.GetFileName(entry) with
        | "" -> entry
        | name -> name

// The entry that excludes the program of a top-level window, as the hooks match it
// (Windows.isExcludedWindowAt): the app of a frame of a UWP app, else the app of its process (a
// packaged program), else the full path of its program. None if it is not known (e.g. the process
// of an administrator, or a frame whose app is not found: excluding ApplicationFrameHost.exe would
// exclude all the UWP apps).
let entryOfWindow (hWnd: nativeint): string option =
    match Host.appIdOfFrame hWnd with
    | Some(id) -> Some(entryOfApp id)
    | None when Host.isAppFrame hWnd -> None
    | None ->
        let processId = Host.processIdOfWindow hWnd
        if processId = 0u then
            None
        else
            match Host.appIdOfProcess processId with
            | Some(id) -> Some(entryOfApp id)
            | None -> Host.fullPathOfProcess processId

// A window in the list to exclude from (the settings dialog): its title, the entry that excludes
// its program, and what the entry is (an app's name, or the program's file name)
type OpenWindow = { title: string; entry: string; program: string }

let private windowTitle (hWnd: nativeint) =
    let length = WinAPI.GetWindowTextLength(hWnd)
    if length <= 0 then
        ""
    else
        let buffer = Text.StringBuilder(length + 1)
        WinAPI.GetWindowText(hWnd, buffer, buffer.Capacity) |> ignore
        buffer.ToString()

// As the windows of the taskbar and Alt+Tab: visible, not cloaked (e.g. a suspended UWP app, or on
// another virtual desktop), shown in the taskbar (WS_EX_APPWINDOW, also with an owner: e.g. the
// main window of an app owned by a hidden window), or with no owner (not a dialog) and not a tool
// window. Not the desktop (the shell window, Program Manager of explorer.exe: excluding it would
// exclude Explorer), with a title.
let private isListedWindow (hWnd: nativeint) =
    let isCloaked () =
        let mutable cloaked = 0u
        WinAPI.DwmGetWindowAttribute(hWnd, 14u, &cloaked, 4u) = 0 && cloaked <> 0u
    let exStyle = int64 (WinAPI.GetWindowLongPtr(hWnd, -20))
    WinAPI.IsWindowVisible(hWnd)
    && hWnd <> WinAPI.GetShellWindow()
    && (exStyle &&& WinAPI.WS_EX_APPWINDOW <> 0L
        || (WinAPI.GetWindow(hWnd, 4u) = IntPtr.Zero && exStyle &&& WinAPI.WS_EX_TOOLWINDOW = 0L))
    && not (isCloaked ())

// The open windows (as Alt+Tab lists them, from the front), not those of W10Wheel; only those
// whose program is known (entryOfWindow). The windows are looked at once all are enumerated, not in
// the callback of Windows, which an exception must not leave.
let openWindows (): OpenWindow list =
    let own = uint32 Environment.ProcessId
    let windows = List<nativeint>()
    let proc = WinAPI.EnumWindowsProc(fun hWnd _ ->
        windows.Add(hWnd)
        true)
    WinAPI.EnumWindows(proc, IntPtr.Zero) |> ignore
    GC.KeepAlive(proc)
    let describe (hWnd: nativeint) =
        if isListedWindow hWnd && Host.processIdOfWindow hWnd <> own then
            match windowTitle hWnd with
            | "" -> None
            | title ->
                entryOfWindow hWnd |> Option.map (fun entry ->
                    let program =
                        match appIdOfEntry entry with
                        | Some(id) -> appName id |> Option.defaultValue id
                        | None -> Path.GetFileName(entry)
                    { title = title; entry = entry; program = program })
        else
            None
    windows |> Seq.choose describe |> List.ofSeq
