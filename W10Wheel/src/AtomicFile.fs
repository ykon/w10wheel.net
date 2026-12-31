module AtomicFile

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The settings file read and written whole. It is never written directly: it has all the settings, and
// a write that is interrupted would leave it empty or half written. A temporary file in its folder
// replaces it instead, and what it had before stays under one of two names, the file's or the backup's,
// whatever fails.

open System
open System.Diagnostics
open System.IO
open System.Text
open System.Threading

// The name of the file replaced until its replacement is done (ReplaceFile), after that of the file. Not
// that of a backup that the user could have made (.bak): it is overwritten and deleted.
let BACKUP_SUFFIX = ".replace-backup"

// The file that a path leads to: that of a symbolic link, which stays one (its file is replaced). By its
// target, not the attribute of a reparse point, which other files have too (e.g. those of OneDrive). The
// file may not exist.
let targetOf (path: string): string =
    let info = FileInfo(path)
    if isNull info.LinkTarget then
        info.FullName
    else
        match info.ResolveLinkTarget true with
        // Not a link any more: replaced meanwhile
        | null -> info.FullName
        | target -> target.FullName

let backupOf (path: string): string = targetOf path + BACKUP_SUFFIX

let private ifFound (f: unit -> 'a): 'a option =
    try Some(f ())
    with :? FileNotFoundException | :? DirectoryNotFoundException -> None

// What the file has, or its backup if only that is there (nothing renamed): None if neither is
let read (path: string): byte[] option =
    let target = targetOf path
    ifFound (fun () -> File.ReadAllBytes target)
    |> Option.orElseWith (fun () -> ifFound (fun () -> File.ReadAllBytes(target + BACKUP_SUFFIX)))

// The backup gets the name of the file back if only the backup is there (W10Wheel or Windows ended
// between the two renames of a replacement). An error if it cannot.
let recover (path: string): unit =
    let target = targetOf path
    if not (File.Exists target) then
        ifFound (fun () -> File.Move(target + BACKUP_SUFFIX, target)) |> ignore

// Once the file is there, whole: a backup left would come back after the file is deleted (recover). Not
// an error if it cannot be: tried again at the next load or store. Never the only one of the two.
let deleteBackup (path: string): unit =
    try if File.Exists(targetOf path) then File.Delete(backupOf path)
    with e -> Debug.WriteLine("AtomicFile.deleteBackup: " + e.Message)

// File.Replace, for the tests
let mutable internal replaceFile: string -> string -> string -> unit =
    fun source target backup -> File.Replace(source, target, backup, true)

// ReplaceFile failed with the file under the name of its backup. Its other errors leave it as it was, if
// it is given a backup.
let private ERROR_UNABLE_TO_MOVE_REPLACEMENT_2 = 1177

let private TRIES = 3
let private RETRY_MS = 10

// The whole contents written: an error leaves what the file had. The attributes and the permissions of
// the file are kept (File.Replace), and a read-only file is not replaced. Tried 3 times, for a file open
// for a moment in another program (e.g. scanned).
let write (path: string) (contents: byte[]): unit =
    let target = targetOf path
    let backup = target + BACKUP_SUFFIX
    match ifFound (fun () -> File.GetAttributes target) with
    | Some attrs when attrs.HasFlag FileAttributes.ReadOnly ->
        raise (UnauthorizedAccessException(sprintf "The file is read-only: %s" target))
    | _ -> ()
    // At most 255 characters, as any file name
    let suffix = sprintf "-%s.tmp" (Guid.NewGuid().ToString("N").Substring(0, 8))
    let name = Path.GetFileName target
    let tmp = Path.Combine(Path.GetDirectoryName target, name.Substring(0, min name.Length (255 - suffix.Length)) + suffix)
    let rec replace (n: int): unit =
        try
            // Not there: a backup left is not the file (it may be older), and is deleted below
            if File.Exists target then replaceFile tmp target backup else File.Move(tmp, target)
        with
            | :? IOException | :? UnauthorizedAccessException as e ->
                Debug.WriteLine("AtomicFile.write: " + e.Message)
                // An error here ends the write: recover does it at the next load
                if e.HResult &&& 0xFFFF = ERROR_UNABLE_TO_MOVE_REPLACEMENT_2 then File.Move(backup, target)
                if n = 1 then reraise ()
                Thread.Sleep RETRY_MS
                replace (n - 1)
    try
        do
            use fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)
            fs.Write(contents, 0, contents.Length)
            fs.Flush(true)
        replace TRIES
    finally
        // Not over the error of the write
        try File.Delete tmp with _ -> ()
    deleteBackup path

// By their BOMs: that of UTF-32 (little endian) starts with that of UTF-16. A byte not valid is an error,
// not replaced: the next store would lose what it was.
let private encodings: Encoding list =
    [ UTF8Encoding(true, true)
      UTF32Encoding(false, true, true)
      UTF32Encoding(true, true, true)
      UnicodeEncoding(false, true, true)
      UnicodeEncoding(true, true, true) ]

// The text of a file, without its BOM: UTF-8 if it has none. Not File.ReadAllText, which replaces the
// bytes not valid if there is a BOM, whatever the encoding it is given.
let decode (contents: byte[]): string =
    let bom = encodings |> List.tryFind (fun e -> contents.AsSpan().StartsWith(ReadOnlySpan(e.GetPreamble())))
    match bom with
    | Some e ->
        let length = e.GetPreamble().Length
        e.GetString(contents, length, contents.Length - length)
    | None -> encodings.Head.GetString contents
