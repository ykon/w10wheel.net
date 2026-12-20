module PreventMultiInstance

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.IO
open System.Diagnostics
open System.Threading

let LOCK_FILE_DIR = Path.GetTempPath()
let LOCK_FILE_NAME = AppDef.PROGRAM_NAME + ".lock"

let LOCK_FILE_PATH = Path.Combine(LOCK_FILE_DIR, LOCK_FILE_NAME)

let private lock: FileStream ref = ref null

let isLocked (): bool =
    Volatile.Read(&lock.contents) <> null

// The errors of a file opened by another instance: shared by none (ERROR_SHARING_VIOLATION, 32, and
// ERROR_LOCK_VIOLATION, 33, of the Java version), or denied (e.g. the file was created by an instance
// running as another user, or with other rights)
let internal isConflict (e: exn): bool =
    match e with
    | :? UnauthorizedAccessException -> true
    | :? IOException -> e.HResult = 0x80070020 || e.HResult = 0x80070021
    | _ -> false

// False if another instance has it. Another error (e.g. the temporary folder does not exist) is
// thrown: it is not that W10Wheel is already running.
let tryLock (): bool =
    if isLocked() then
        raise (InvalidOperationException())

    try
        Volatile.Write(lock, new FileStream(LOCK_FILE_PATH, FileMode.OpenOrCreate,
                                 FileAccess.ReadWrite, FileShare.None))
        true
    with
        | e when isConflict e -> false

let unlock () =
    // Once (isLocked is false after)
    let stream = Interlocked.Exchange(&lock.contents, null)
    if not (isNull stream) then
        stream.Close()
