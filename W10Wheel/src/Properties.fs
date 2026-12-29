module Properties

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.IO
open Microsoft.Win32.SafeHandles
open System.Collections.Generic
open System.ComponentModel
open System.Diagnostics
open System.Globalization
open System.Runtime.InteropServices
open System.Text
open System.Text.RegularExpressions
open System.Threading

// key=value: the value can have spaces (e.g. "1, 2, 3" of the custom table), the key cannot
// be empty or have "="
let private propLineRegex = new Regex("^\s*[^\s=]+\s*=\s*\S.*$")

// The file of path written with lines (UTF-8 without a BOM, CRLF: as File.WriteAllLines) through a
// temporary file in its folder, flushed to the disk, which then replaces it: a write that fails
// (e.g. a full disk, W10Wheel or Windows ended meanwhile) leaves the file as it was, not half
// written or empty. File.Replace keeps the attributes of the file (e.g. hidden, which the direct
// write cannot open) and its permissions; if it cannot merge them (e.g. a file system without them,
// a network share), the file is still replaced: not written directly at each change for this.
// Written directly as before:
// - a read-only file: not opened, the error says so with its path (nothing written), as before
// - a symbolic link (a reparse point): it stays a link, its target is written
// - a folder of its name: the same error as before
// - the replacement failed (e.g. the file open in another program that does not share its
//   deletion, the temporary file being scanned): tried 3 times first, 10 ms apart (about 16 ms
//   each with the timer of Windows: about 31 ms in all), for a file open for a moment: one that stays
//   open would not be freed by a longer wait. Written directly, it only needs the other program to
//   share its writing. The temporary file has been written, so the disk had room, which its deletion
//   gives back first (the new lines may need more than the old).
let private writeLines (path: string) (lines: string[]): unit =
    // Read once (None if not found): not an error if the file is deleted meanwhile
    let attrs =
        try Some(File.GetAttributes(path))
        with :? FileNotFoundException | :? DirectoryNotFoundException -> None
    let direct () = File.WriteAllLines(path, lines)
    match attrs with
    | Some a when a.HasFlag(FileAttributes.ReadOnly) || a.HasFlag(FileAttributes.ReparsePoint)
                  || a.HasFlag(FileAttributes.Directory) ->
        direct ()
    | _ ->
        // A name of its own (as the Java version, which shares the file): not another's being written.
        // At most 255 characters as any file name: the name of the file cut if it is too long (it can
        // be, the names of properties have no limit).
        let dir = Path.GetDirectoryName(Path.GetFullPath(path))
        let suffix = sprintf "-%s.tmp" (Guid.NewGuid().ToString("N").Substring(0, 8))
        let name = Path.GetFileName(path)
        let tmp = Path.Combine(dir, name.Substring(0, min name.Length (255 - suffix.Length)) + suffix)
        let replaced =
            try
                do
                    use fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                    use w = new StreamWriter(fs, UTF8Encoding(false))
                    lines |> Array.iter w.WriteLine
                    w.Flush()
                    fs.Flush(true)
                let replace () =
                    if attrs.IsSome then File.Replace(tmp, path, null, true) else File.Move(tmp, path)
                let rec tryReplace n =
                    try
                        replace ()
                        true
                    with
                        | :? IOException | :? UnauthorizedAccessException when n > 1 ->
                            Thread.Sleep(10)
                            tryReplace (n - 1)
                        | :? IOException | :? UnauthorizedAccessException -> false
                tryReplace 3
            finally
                // Not over the error of the write
                try File.Delete(tmp) with _ -> ()
        if not replaced then
            Debug.WriteLine("writeLines: not replaced, written directly: " + path)
            direct ()

type Properties() =
    // By ordinal: by default, the culture is used (its order in a new file, and the chars it ignores,
    // e.g. a soft hyphen in a key)
    let sdict = SortedDictionary<string, string>(StringComparer.Ordinal)
    let trims (ss:string[]) = ss |> Array.map (fun s -> s.Trim())

    let removeComment (l:string) =
        match l.IndexOf('#') with
        | -1 -> l
        | n -> l.Substring(0, n)

    let isPropLine l = propLineRegex.Match(l).Success

    let getKeyValue (l:string) =
        // At the first "=": the value can have "=" (a line with spaces is read too)
        match l.Split([|'='|], 2) |> trims with
        | [|k; v|] -> (k, v)
        | _ -> invalidArg "l" "Invalid property line"

    let setDict (k, v) =
        Debug.WriteLine(sprintf "Load property: %s = %s" k v)
        sdict.[k] <- v

    member self.Clear (): unit =
        sdict.Clear()

    member self.Load (path:string, update:bool): unit =
        if update || sdict.Count = 0 then
            File.ReadAllLines(path) |>
            Array.map removeComment |> trims |>
            Array.filter isPropLine |> Array.map getKeyValue |>
            Array.iter setDict

    // The properties read from lines (as Load reads them from a file)
    member self.LoadLines (lines:string[]): unit =
        lines |>
        Array.map removeComment |> trims |>
        Array.filter isPropLine |> Array.map getKeyValue |>
        Array.iter setDict

    // The lines of a file of these properties alone (all the keys, in order)
    member self.StoreLines (): string[] =
        let makePropLine k = (sprintf "%s=%s" k sdict.[k])
        Seq.map makePropLine sdict.Keys |> Array.ofSeq

    member self.Store (path:string): unit =
        writeLines path (self.StoreLines())

    // The lines of a file (lines) with the values of keys: the lines of these keys get their values
    // (a comment after a value is kept), the other lines stay as they are (the other keys, the
    // comments, the empty lines, their order), and the keys not in it are added at the end
    member self.UpdatedLines (lines:string[], keys:string list): string[] =
        let toWrite = HashSet<string>(keys)
        let written = HashSet<string>()
        let keyOf (l:string) =
            let p = (removeComment l).Trim()
            if isPropLine p then Some(fst (getKeyValue p)) else None
        let updated =
            lines |> Array.map (fun l ->
                match keyOf l with
                | Some k when toWrite.Contains k ->
                    written.Add k |> ignore
                    let comment =
                        match l.IndexOf('#') with
                        | -1 -> ""
                        | n -> " " + l.Substring(n)
                    sprintf "%s=%s%s" k sdict.[k] comment
                | _ -> l)
        let added =
            keys |> List.filter (fun k -> not (written.Contains k)) |>
            List.map (fun k -> sprintf "%s=%s" k sdict.[k])
        Array.append updated (Array.ofList added)

    // Writes the values of keys to the file (path) as it is now (see UpdatedLines)
    member self.Update (path:string, keys:string list): unit =
        writeLines path (self.UpdatedLines(File.ReadAllLines(path), keys))

    member self.Keys: string list =
        List.ofSeq sdict.Keys

    // The keys and the values of p instead of these
    member self.CopyFrom (p:Properties): unit =
        sdict.Clear()
        for k in p.Keys do sdict.[k] <- p.[k]

    member self.GetProperty (key:string): string =
        try
            sdict.[key]
        with
            | :? KeyNotFoundException as e -> raise (KeyNotFoundException(key))

    member self.GetPropertyOption (key:string): string option =
        match sdict.TryGetValue key with
        | true, value -> Some(value)
        | _ -> None

    member self.SetProperty (key:string, value:string): unit =
        sdict.[key] <- value

    member self.Item
        with get key = self.GetProperty key
        and set key value = self.SetProperty(key, value)

    member self.GetString (key:string): string =
        self.GetProperty(key)

    member self.GetInt (key:string): int =
        Int32.Parse(self.GetString(key), CultureInfo.InvariantCulture)

    member self.GetDouble (key:string): double =
        Double.Parse(self.GetString(key), CultureInfo.InvariantCulture)

    member self.GetBool (key:string): bool =
        Boolean.Parse(self.GetString(key))

    member self.GetArray (key:string): string[] =
        self.GetString(key).Split(',') |> trims |>
        Array.filter (fun s -> s <> "")

    member self.GetIntArray (key:string): int[] =
        self.GetArray(key) |> Array.map (fun s -> Int32.Parse(s, CultureInfo.InvariantCulture))

    member self.GetDoubleArray (key:string): double[] =
        self.GetArray(key) |> Array.map (fun s -> Double.Parse(s, CultureInfo.InvariantCulture))

    member self.SetInt (key:string, n:int): unit =
        self.SetProperty(key, n.ToString(CultureInfo.InvariantCulture))

    member self.SetDouble (key:string, d:double): unit =
        self.SetProperty(key, d.ToString("F", CultureInfo.InvariantCulture))

    member self.SetBool (key:string, b:bool): unit =
        self.SetProperty(key, b.ToString())

        
// The folder of the properties files: the user's profile (mutable: the tests use a folder of their own)
let mutable USER_DIR = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
let PROGRAM_NAME = AppDef.PROGRAM_NAME
let PROP_NAME = (sprintf ".%s" PROGRAM_NAME)
let PROP_EXT = "properties"
let DEFAULT_PROP_NAME = (sprintf "%s.%s" PROP_NAME PROP_EXT)
let DEFAULT_DEF = "Default"

let private BAD_DEFAULT_NAME = (sprintf "%s.%s.%s" PROP_NAME DEFAULT_DEF PROP_EXT)

let private userDefRegex = new Regex(sprintf "^\.%s\.(?!--)(.+)\.%s$" PROGRAM_NAME PROP_EXT)

let private isPropFile (path:String): bool =
    let name = Path.GetFileName(path)
    // Not the file of Default whatever its case: Default cannot be a name of properties (Ctx)
    not (name.Equals(BAD_DEFAULT_NAME, StringComparison.OrdinalIgnoreCase)) && userDefRegex.Match(name).Success

let getUserDefName (path:String): string =
    let name = Path.GetFileName(path)
    userDefRegex.Match(name).Groups.[1].Value

// In the order of their names without case, as the Java and Rust versions: the order of the file
// system is so on NTFS, not on all
let getPropFiles (): string[] =
    Directory.GetFiles(USER_DIR) |> Array.filter isPropFile
    |> Array.sortWith (fun a b -> Apps.entryOrder (getUserDefName a) (getUserDefName b))

let getDefaultPath (): string =
    Path.Combine(USER_DIR, DEFAULT_PROP_NAME)

let getPath (name:string): string =
    if name = "Default" then
        getDefaultPath()
    else
        Path.Combine(USER_DIR, (sprintf "%s.%s.%s" PROP_NAME name PROP_EXT))

let exists (name:string): bool =
    File.Exists(getPath name)

// Default, whatever its case: no other properties can have this name (isPropFile, Ctx)
let private isDefaultName (name: string) =
    String.Equals(name, DEFAULT_DEF, StringComparison.OrdinalIgnoreCase)

// The one of names that is name: as it is, else as Windows compares the names of files (its case)
let private pickName (names: string[]) (name: string): string option =
    names |> Array.tryFind (fun n -> n = name)
    |> Option.orElseWith (fun () -> names |> Array.tryFind (fun n -> Apps.entryComparer.Equals(n, name)))

// The name of properties as in the list of their files (None if it is not in it): for a name got
// from another program (--sendLoadProp), which may be less trusted than W10Wheel run as
// administrator. No path is made of it: one with ..\ in it would be that of a file elsewhere.
// Default always exists (as findName).
let findListed (name:string): string option =
    if isDefaultName name then
        Some DEFAULT_DEF
    elif String.IsNullOrWhiteSpace(name) then
        None
    else
        let names = try getPropFiles() |> Array.map getUserDefName with _ -> [||]
        pickName names name

// The name of existing properties as in their file name (None if they do not exist, as the file
// system tells): name may differ in case (e.g. typed as an argument), which Windows ignores, but
// not the list of the settings dialog, which compares the names (the selected properties would not
// be shown). The same name if it is listed (only a folder made case-sensitive can have both cases).
// Default always exists (its file is not written until a setting is changed), and is found in any case
// too: never a file of that name (.W10Wheel.default.properties), which is not listed (isPropFile).
let findName (name:string): string option =
    if isDefaultName name then
        Some DEFAULT_DEF
    elif not (exists name) then
        None
    else
        let names = try getPropFiles() |> Array.map getUserDefName with _ -> [||]
        pickName names name |> Option.defaultValue name |> Some

let delete (name:string): unit =
    File.Delete(getPath name)

// The file of path exists already (NewFile.Create): made by another program since its name was checked
exception FileExists of string

// The properties file of new properties (Ctx.addProperties), held open from its creation until the
// Add is done. Created only if there is none (CREATE_NEW): a file made there by another program
// since the name was checked is not replaced (FileExists). Written whole at once with its final
// lines (UTF-8 without a BOM, CRLF: as writeLines), through this handle, which shares nothing: while
// it is held, no other program can open the file at all, so none can write, replace, rename or
// delete it, and the file written, and the one deleted if the Add fails (Discard), is always this
// one. Not even reading is shared (nothing needs it: the Add loads what it wrote from memory): a
// program reading it could map it into memory, and Windows does not delete a file mapped so, which
// would leave the file of a failed Add behind, its name taken.
// The handle is kept as CreateFile gave it: FileStream.SafeFileHandle flushes the stream first,
// which throws again after a write that failed (e.g. a full disk), so the file would not be deleted
// nor released. The stream has no buffer of its own (bufferSize 0, the StreamWriter has one): its
// Dispose has nothing left to write either.
type NewFile private (handle: SafeFileHandle, fs: FileStream) =
    static member Create (path:string, lines:string[]): NewFile =
        let handle = WinAPI.CreateFile(NewFile.ExtendedPath path, WinAPI.GENERIC_WRITE ||| WinAPI.DELETE, 0u, IntPtr.Zero,
                                       WinAPI.CREATE_NEW, WinAPI.FILE_ATTRIBUTE_NORMAL, IntPtr.Zero)
        if handle.IsInvalid then
            let err = Marshal.GetLastWin32Error()
            handle.Dispose()
            if err = WinAPI.ERROR_FILE_EXISTS || err = WinAPI.ERROR_ALREADY_EXISTS then
                raise (FileExists path)
            else
                raise (IOException(sprintf "%s: %s" (Win32Exception(err).Message) path))
        let file =
            try
                new NewFile(handle, new FileStream(handle, FileAccess.Write, 0))
            with
                | _ ->
                    // Not made a stream (not expected): deleted and released all the same
                    NewFile.DeleteOnClose handle
                    handle.Dispose()
                    reraise ()
        try
            use w = new StreamWriter(file.Stream, UTF8Encoding(false), -1, true)
            lines |> Array.iter w.WriteLine
            w.Flush()
            file.Stream.Flush(true)
        with
            | _ ->
                file.Discard()
                reraise ()
        file

    member private self.Stream: FileStream = fs

    // The path given to CreateFile: W10Wheel is not long path aware (no longPathAware in a
    // manifest), so a full path of MAX_PATH (260) characters or more fails there, which .NET opens
    // (it adds the prefix of an extended-length path itself). The same prefix here: \\?\ (\\?\UNC\
    // for a network path), on the full path (an extended-length path is not normalized).
    static member private ExtendedPath (path: string): string =
        let full = Path.GetFullPath(path)
        if full.Length < 260 || full.StartsWith(@"\\?\") || full.StartsWith(@"\\.\") then full
        elif full.StartsWith(@"\\") then @"\\?\UNC\" + full.Substring(2)
        else @"\\?\" + full

    static member private DeleteOnClose (handle: SafeFileHandle) =
        let mutable delete = 1uy
        if not (WinAPI.SetFileInformationByHandle(handle, WinAPI.FILE_DISPOSITION_INFO_CLASS, &delete, 1u)) then
            Debug.WriteLine(sprintf "NewFile.Discard: %s" (Win32Exception(Marshal.GetLastWin32Error()).Message))

    // The Add failed: this file (not whatever is at its path) is deleted when the handle closes,
    // which it is now (also if the stream throws: the handle is closed then too). An error is not
    // thrown (over the error of the Add): there is none to expect, nothing else can have the file
    // open.
    member self.Discard (): unit =
        NewFile.DeleteOnClose handle
        try fs.Dispose() with e -> Debug.WriteLine("NewFile.Discard: " + e.Message)
        handle.Dispose()

    // The Add is done: the file is released
    member self.Dispose () = fs.Dispose()

// The lists of programs of the properties of name (the excluded programs, those sent the
// horizontal scroll as WM_HSCROLL, and those with settings of their own) are in files of their own, beside theirs, one of each extension:
// .W10Wheel.<ext> (Default), .W10Wheel.<name>.<ext>. Not keys of the properties: a path can have
// "#", which starts a comment there. Not .txt files, which could be edited by mistake.
let EXCLUSIONS_EXT = "exclusions"
let HSCROLL_EXT = "hscroll"
let PROGRAMS_EXT = "programs"

let getListPath (ext:string) (name:string): string =
    if name = DEFAULT_DEF then
        Path.Combine(USER_DIR, (sprintf "%s.%s" PROP_NAME ext))
    else
        Path.Combine(USER_DIR, (sprintf "%s.%s.%s" PROP_NAME name ext))

let getExclusionsPath (name:string): string = getListPath EXCLUSIONS_EXT name

// The same entries as the defaults (a path without case, as the lists look them up)
let private isDefaultList (defaults:string[]) (entries:string[]) =
    entries.Length = defaults.Length
    && Array.forall2 (fun (e:string) d -> Apps.entryComparer.Equals(e, d)) entries defaults

// A path on each line (no comments; the settings of the programs: see ProgramSettings.parse), the spaces at the ends and the empty lines ignored. Not found:
// the defaults of the list (an empty file: none). Another error (e.g. locked) is thrown.
let readList (path:string) (defaults:string[]): string[] =
    try
        File.ReadAllLines(path) |> Array.map (fun l -> l.Trim()) |> Array.filter (fun l -> l <> "")
    with
        | :? FileNotFoundException -> defaults

// Written whole (as writeLines writes the properties: a write that fails leaves the file as it
// was), or deleted when they are the defaults of the list (not found: the defaults; none for the
// excluded programs). A symbolic link (a reparse point) is written instead: it stays a link, as
// writeLines keeps it.
let writeList (path:string) (defaults:string[]) (paths:string[]): unit =
    let isLink () =
        try File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
        with :? FileNotFoundException | :? DirectoryNotFoundException -> false
    if isDefaultList defaults paths && not (isLink ()) then
        File.Delete(path)
    else
        writeLines path paths

let writeExclusions (path:string) (paths:string[]): unit = writeList path [||] paths

