module AutoStart

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The auto start at sign-in as administrator: a task of Task Scheduler, registered and deleted from
// the settings dialog (General page). A shortcut in the Startup folder or a Run value, even set to
// run as administrator, is not started at sign-in: Windows skips the items that need elevation.
// The task runs with the highest privileges of the user (no UAC prompt). The other auto starts of a
// W10Wheel.exe (tasks, shortcuts in the Startup folders, Run values) are found, to be deleted: with
// two, W10Wheel would be started twice (the second exits as a double launch).

open System
open System.Globalization
open System.IO
open System.Reflection
open System.Runtime.ExceptionServices
open System.Security.AccessControl
open System.Security.Principal
open System.Xml.Linq
open Microsoft.Win32

// Task Scheduler 2.0 (Schedule.Service) and WScript.Shell by late binding (IDispatch): no interop
// assembly nor package. InvokeMember wraps the errors (COMException) in TargetInvocationException:
// unwrapped, for their messages.
let private call (f: unit -> obj) =
    try f ()
    with :? TargetInvocationException as e when not (isNull e.InnerException) ->
        ExceptionDispatchInfo.Capture(e.InnerException).Throw()
        null

let private invoke (o: obj) (name: string) (args: obj[]) =
    call (fun () -> o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args))

let private prop (o: obj) (name: string) =
    call (fun () -> o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null))

// The items of a collection of Task Scheduler (indexed from 1)
let private items (collection: obj) =
    let count = prop collection "Count" :?> int
    [ for i in 1 .. count ->
        call (fun () -> collection.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, collection, [| box i |])) ]

let private TASK_ENUM_HIDDEN = 1
let private TASK_CREATE_OR_UPDATE = 6
let private TASK_LOGON_INTERACTIVE_TOKEN = 3
let private TASK_ACTION_EXEC = 0
let private TASK_TRIGGER_LOGON = 9
let private TASK_RUNLEVEL_HIGHEST = 1
// The task (or its folder) does not exist
let private isNotFound (e: exn) =
    e.HResult = 0x80070002 || e.HResult = 0x80070003

let private connect () =
    let service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true))
    invoke service "Connect" [||] |> ignore
    service

let private rootFolder () =
    invoke (connect ()) "GetFolder" [| box "\\" |]

// The identity of this process (its user), disposed once read: it holds a token
let private ofIdentity (f: WindowsIdentity -> 'a) =
    use identity = WindowsIdentity.GetCurrent()
    f identity

// The user who signs in: with the domain (or the computer), as Task Scheduler takes it
let userName () = ofIdentity (fun i -> i.Name)

// Without the domain (or the computer, maybe long): as shown to the user
let shortUserName () =
    let name = userName ()
    name.Substring(name.LastIndexOf('\\') + 1)

// The SID of the user (e.g. "S-1-5-21-..."): the user of the task, as the name may not be resolved
// (e.g. an account of Microsoft Entra ID: 0x80070534) and changes with a rename
let internal userSid () = ofIdentity (fun i -> i.User.Value)

// The task of W10Wheel in the root folder: one per user (each user of the computer can have one),
// named W10Wheel, not W10Wheel.NET: the auto start of W10Wheel, whatever its version. With the SID
// of the account, as other programs name their tasks of a user (e.g. "OneDrive Startup
// Task-S-1-5-21-..."): two accounts can have the same name (e.g. a local and a domain account).
let taskName () =
    sprintf "%s-%s" AppDef.PROGRAM_NAME (userSid ())

// Whether a program (a task's program, a shortcut's target) is a W10Wheel.exe: its file name, in
// any case, quoted or not (e.g. the Java or the Rust version too, or a copy in another folder)
let internal isW10WheelProgram (program: string) =
    not (String.IsNullOrWhiteSpace(program)) &&
    String.Equals(Path.GetFileName(program.Trim().Trim('"')), "W10Wheel.exe", StringComparison.OrdinalIgnoreCase)

// The program of a command line (a Run value), not its arguments: a W10Wheel.exe given to another
// program is not an auto start of W10Wheel. Quoted; or else, as Windows reads an unquoted path with
// spaces, the shortest part up to a space or the end that is a file (e.g. cmd in "cmd /c ...").
// None if no file is found (e.g. moved: it starts nothing, and what it would run cannot be told).
// Without an extension, ".exe" is added, as Windows does (quoted too: "C:\Tools\W10Wheel" runs
// C:\Tools\W10Wheel.exe).
// With its arguments: the rest of the command line, trimmed.
let internal commandParts (command: string) =
    let c = command.Trim()
    if c.StartsWith("\"") then
        let i = c.IndexOf('"', 1)
        let program = if i < 0 then c.Substring(1) else c.Substring(1, i - 1)
        let args = if i < 0 then "" else c.Substring(i + 1).Trim()
        Some((if program <> "" && Path.GetExtension(program) = "" then program + ".exe" else program), args)
    else
        let ends = [ for i in 0 .. c.Length - 1 do if Char.IsWhiteSpace(c.[i]) then yield i
                     yield c.Length ]
        // The file of a part, as CreateProcess searches it: ".exe" added if it has no extension; a
        // name alone in the folders of Windows and of PATH (e.g. cmd)
        let findFile (part: string) =
            let path = Environment.ExpandEnvironmentVariables(part)
            let names = if Path.GetExtension(path) = "" then [path + ".exe"; path] else [path]
            let dirs =
                if path.IndexOfAny([| '\\'; '/'; ':' |]) >= 0 then [""]
                else
                    Environment.SystemDirectory :: Environment.GetFolderPath(Environment.SpecialFolder.Windows) ::
                    List.ofArray ((Environment.GetEnvironmentVariable("PATH") |> Option.ofObj |> Option.defaultValue "").Split(';'))
                    |> List.filter (fun d -> d.Trim() <> "")
            [ for d in dirs do for n in names -> if d = "" then n else Path.Combine(d.Trim(), n) ]
            |> List.tryFind (fun p -> try File.Exists(p) with _ -> false)
        ends |> List.filter (fun i -> i > 0)
        |> List.tryPick (fun i -> findFile (c.Substring(0, i)) |> Option.map (fun p -> p, c.Substring(i).Trim()))

let internal commandProgram (command: string) =
    commandParts command |> Option.map fst

// Arguments that make W10Wheel exit at once, without starting: a command (e.g. --sendPause true, to
// the W10Wheel running), or an unknown one (an error). Not an auto start: it does not start W10Wheel
// twice. Their first argument (quoted or not, as the program reads it) starts with --, but the
// argument of a restart as administrator (--restartAdmin: W10Wheel starts, as Program reads it).
let internal isCommandArguments (args: string) =
    let a = if isNull args then "" else args.TrimStart()
    let first =
        if a.StartsWith("\"") then
            let i = a.IndexOf('"', 1)
            if i < 0 then a.Substring(1) else a.Substring(1, i - 1)
        else
            let i = a.IndexOfAny([| ' '; '\t' |])
            if i < 0 then a else a.Substring(0, i)
    first.StartsWith("--") && first <> AppDef.RESTART_ADMIN_ARG

// The program of a task's action as a full path (quoted or not, maybe with environment variables)
let internal programPath (command: string) =
    let path = Environment.ExpandEnvironmentVariables(command.Trim().Trim('"'))
    try Path.GetFullPath(path) with _ -> path

let internal isSameProgram (command: string) (exePath: string) =
    String.Equals(programPath command, programPath exePath, StringComparison.OrdinalIgnoreCase)

// The definition of the task (the XML of Task Scheduler). Not as the defaults of Task Scheduler:
// started on battery too (DisallowStartIfOnBatteries is true by default), never stopped (the
// default ExecutionTimeLimit of 72 hours would end W10Wheel), at the normal priority (7 by default:
// a lower I/O and memory priority; W10Wheel sets its CPU priority itself), and not started again if
// it is running. No arguments: the Default properties, as W10Wheel started by hand. Started 10
// seconds after sign-in (about when Windows starts the Startup and Run items): its hooks installed
// after those of the programs started at sign-in, they are called first (the last installed low
// level hook is called first), and the taskbar is ready for the tray icon. user: the SID of the user
// (userSid), for the trigger and the principal.
let internal taskXml (user: string) (exePath: string) =
    let ns = XNamespace.Get("http://schemas.microsoft.com/windows/2004/02/mit/task")
    let e (name: string) (content: obj list) = XElement(ns.GetName(name), Array.ofList content)
    let v (name: string) (value: string) = XElement(ns.GetName(name), value)
    let task =
        XElement(ns.GetName("Task"), XAttribute(XName.Get("version"), "1.2"),
            e "RegistrationInfo" [
                v "Author" AppDef.PROGRAM_NAME_NET
                v "Description" "Starts W10Wheel.NET as administrator at sign-in (registered from its settings dialog)" ],
            e "Triggers" [
                e "LogonTrigger" [ v "Enabled" "true"; v "UserId" user; v "Delay" "PT10S" ] ],
            e "Principals" [
                XElement(ns.GetName("Principal"), XAttribute(XName.Get("id"), "Author"),
                    v "UserId" user, v "LogonType" "InteractiveToken", v "RunLevel" "HighestAvailable") ],
            e "Settings" [
                v "MultipleInstancesPolicy" "IgnoreNew"
                v "DisallowStartIfOnBatteries" "false"
                v "StopIfGoingOnBatteries" "false"
                v "AllowHardTerminate" "true"
                v "StartWhenAvailable" "false"
                v "RunOnlyIfNetworkAvailable" "false"
                e "IdleSettings" [ v "StopOnIdleEnd" "false"; v "RestartOnIdle" "false" ]
                v "AllowStartOnDemand" "true"
                v "Enabled" "true"
                v "Hidden" "false"
                v "RunOnlyIfIdle" "false"
                v "WakeToRun" "false"
                v "ExecutionTimeLimit" "PT0S"
                v "Priority" "4" ],
            XElement(ns.GetName("Actions"), XAttribute(XName.Get("Context"), "Author"),
                e "Exec" [
                    // Quoted: a path with spaces
                    v "Command" ("\"" + exePath + "\"")
                    v "WorkingDirectory" (Path.GetDirectoryName(exePath)) ]))
    task.ToString()

// The actions of a task: the program of each and its arguments ("" if none), None for one that runs
// none (e.g. a message) (definition: of the task)
let private actionPrograms (definition: obj) =
    items (prop definition "Actions")
    |> List.map (fun a ->
        if (prop a "Type" :?> int) = TASK_ACTION_EXEC then
            Some(prop a "Path" :?> string, prop a "Arguments" |> Option.ofObj |> Option.map string |> Option.defaultValue "")
        else None)

// The actions of a task (actionPrograms) run W10Wheel.exe only, and one starts it (not only commands
// to the W10Wheel running, e.g. --sendPause true: they do not start it twice)
let internal startsW10WheelOnly (actions: (string * string) option list) =
    not actions.IsEmpty
    && actions |> List.forall (Option.exists (fst >> isW10WheelProgram))
    && actions |> List.exists (Option.exists (snd >> isCommandArguments >> not))

// A program and its arguments as shown to the user (arguments of spaces only: none)
let private commandLine (program: string, args: string) =
    let a = args.Trim()
    if a = "" then program else program + " " + a

// Whether a user of Task Scheduler (a name, with the domain or not, or a SID) is the user who runs
// W10Wheel. Compared by SID: the same name can be of another account (e.g. a local and a domain
// account); by name if it cannot be resolved. None (e.g. a principal that is a group): not.
let private isCurrentUser (userId: string) =
    if String.IsNullOrWhiteSpace(userId) then false
    else
        let current = ofIdentity (fun i -> i.User)
        try
            let sid =
                if userId.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) then SecurityIdentifier(userId)
                else NTAccount(userId).Translate(typeof<SecurityIdentifier>) :?> SecurityIdentifier
            sid = current
        with _ ->
            String.Equals(userId, userName (), StringComparison.OrdinalIgnoreCase)

// A logon trigger for this user or any user (no user)
let private isSignInTrigger (trigger: obj) =
    (prop trigger "Type" :?> int) = TASK_TRIGGER_LOGON &&
    (let userId = prop trigger "UserId" :?> string
     String.IsNullOrWhiteSpace(userId) || isCurrentUser userId)

// Run as this user, in the session where the user signs in (InteractiveToken: not as another user,
// nor whether the user is signed in or not, without a desktop), with the highest privileges (as
// administrator) (definition: of the task)
let private runsAsAdminOfThisUser (definition: obj) =
    let principal = prop definition "Principal"
    isCurrentUser (prop principal "UserId" :?> string) &&
    (prop principal "LogonType" :?> int) = TASK_LOGON_INTERACTIVE_TOKEN &&
    (prop principal "RunLevel" :?> int) = TASK_RUNLEVEL_HIGHEST

// A boundary of a trigger (StartBoundary, EndBoundary, as Task Scheduler writes it): with its offset
// (or Z), else in the local time. None if none, or if it cannot be read (not told as passed).
let private boundary (text: string) =
    if String.IsNullOrWhiteSpace(text) then None
    else
        match DateTimeOffset.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal) with
        | true, time -> Some time
        | _ -> None

// A trigger that can start the task now: its start reached, its end not
let internal isActiveBetween (start: string) (``end``: string) (now: DateTimeOffset) =
    boundary start |> Option.forall (fun s -> s <= now) &&
    boundary ``end`` |> Option.forall (fun e -> e > now)

let private isActive (trigger: obj) =
    isActiveBetween (prop trigger "StartBoundary" :?> string) (prop trigger "EndBoundary" :?> string) DateTimeOffset.Now

// Whether this user is in a group of Task Scheduler (a name or a SID), as the token of W10Wheel tells
// it (e.g. Users, or Administrators: W10Wheel is running as administrator then)
let private isInGroup (groupId: string) =
    not (String.IsNullOrWhiteSpace(groupId)) &&
    (try
        let sid =
            if groupId.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) then SecurityIdentifier(groupId)
            else NTAccount(groupId).Translate(typeof<SecurityIdentifier>) :?> SecurityIdentifier
        ofIdentity (fun i -> WindowsPrincipal(i).IsInRole(sid))
     with _ -> false)

// Whom a task started at sign-in is for
type internal SignInScope =
    // This user: run as this user
    | ThisUser
    // All the users: run as a group of this user (as the user who signs in), at the sign-in of any user
    | AllUsers

// Started at the sign-in of this user only (all its triggers are logon triggers of this user or of
// any user: deleting the task deletes them all, none to start it at other times nor at the sign-in
// of another user alone), and run as this user (ThisUser), or as a group of this user at the sign-in
// of any user (AllUsers: e.g. a task made for all the users, as the Startup folder of all users);
// None if not (e.g. run as another user, or as a group this user is not in). Enabled or
// not, the task and its triggers: a disabled one would start W10Wheel twice once enabled again.
// (Internal: the tests check definitions made in memory, not registered.)
let internal signInScope (definition: obj) =
    let triggers = items (prop definition "Triggers")
    let principal = prop definition "Principal"
    if triggers.IsEmpty || not (triggers |> List.forall isSignInTrigger) then None
    elif isCurrentUser (prop principal "UserId" :?> string) then Some ThisUser
    elif isInGroup (prop principal "GroupId" :?> string) then
        // As a group at the sign-in of this user alone: for this user only
        if triggers |> List.exists (fun t -> String.IsNullOrWhiteSpace(prop t "UserId" :?> string)) then Some AllUsers
        else Some ThisUser
    else None

// A definition of a task read from its XML, not registered (for the tests)
let internal definitionOfXml (xml: string) =
    let definition = invoke (connect ()) "NewTask" [| box 0 |]
    call (fun () -> definition.GetType().InvokeMember("XmlText", BindingFlags.SetProperty, null, definition, [| box xml |]))
    |> ignore
    definition

type Status =
    | NotRegistered
    | Registered
    // The task runs another W10Wheel.exe alone (e.g. the Java version, a copy in another folder, or
    // W10Wheel moved): its program. Registering replaces it.
    | OtherW10Wheel of string
    // For this program, but not started at sign-in: the task or its logon triggers disabled (e.g. in
    // Task Scheduler). Registering again repairs it.
    | Disabled
    // Changed so that it does not start W10Wheel as administrator when this user signs in (e.g. in
    // Task Scheduler): to run another program than W10Wheel.exe, none or more than one (who
    // registered it cannot be told: maybe this program), or, for this program, to a command (e.g.
    // --sendPause true), not with the highest privileges, as another user or whether the user is
    // signed in or not, no logon trigger of this user, or its logon triggers expired (or not active
    // yet). Registering again repairs it. Other changes (e.g. its delay, or not on battery) are left
    // as they are: it still does what it is for.
    | Changed

// The state of a task of W10Wheel registered (enabled: the task; definition: its definition) for
// this program (exePath). (Internal: the tests check definitions made in memory, not registered.)
let internal statusOf (enabled: bool) (definition: obj) (exePath: string) =
    match actionPrograms definition with
    | [Some(program, args)] when isSameProgram program exePath ->
        // The logon triggers of this user or of any user
        let signIn = items (prop definition "Triggers") |> List.filter isSignInTrigger
        if isCommandArguments args || not (runsAsAdminOfThisUser definition) || signIn.IsEmpty then Changed
        else
            let on = signIn |> List.filter (fun t -> prop t "Enabled" :?> bool)
            if not enabled || on.IsEmpty then Disabled
            elif on |> List.exists isActive then Registered
            else Changed
    // Without quotes, as the program is shown (Program)
    | [Some(program, _)] when isW10WheelProgram program -> OtherW10Wheel (program.Trim().Trim('"'))
    | _ -> Changed

// The state of the task of W10Wheel for this program (exePath). Throws if Task Scheduler cannot be
// read (e.g. access denied).
let getStatus (exePath: string) =
    let task =
        try Some(invoke (rootFolder ()) "GetTask" [| box (taskName ()) |])
        with e when isNotFound e -> None
    match task with
    | None -> NotRegistered
    | Some t -> statusOf (prop t "Enabled" :?> bool) (prop t "Definition") exePath

// Registered for this user, or updated (e.g. for another path). Needs W10Wheel running as
// administrator (the highest privileges).
let register (exePath: string) =
    let xml = taskXml (userSid ()) exePath
    invoke (rootFolder ()) "RegisterTask"
        [| box (taskName ()); box xml; box TASK_CREATE_OR_UPDATE; null; null; box TASK_LOGON_INTERACTIVE_TOKEN; null |]
    |> ignore

// Nothing if it is not registered
let unregister () =
    try invoke (rootFolder ()) "DeleteTask" [| box (taskName ()); box 0 |] |> ignore
    with e when isNotFound e -> ()

// The access rights (of an access mask) that let one replace the program the task runs, or what it
// loads: write a file (FILE_WRITE_DATA, FILE_APPEND_DATA), add one to a folder (FILE_ADD_FILE,
// FILE_ADD_SUBDIRECTORY: e.g. a DLL next to the program), delete or rename it (DELETE, or
// FILE_DELETE_CHILD of its folder), change its permissions or its owner (WRITE_DAC, WRITE_OWNER),
// and the generic rights that hold them
let private FILE_WRITE_DATA = 0x2
let private FILE_APPEND_DATA = 0x4
let private FILE_DELETE_CHILD = 0x40
let private DELETE = 0x10000
let private WRITE_DAC = 0x40000
let private WRITE_OWNER = 0x80000
let private GENERIC_WRITE = 0x40000000
let private GENERIC_ALL = 0x10000000

// Of the program, and of its folder: written, or a file added
let private programRights =
    FILE_WRITE_DATA ||| FILE_APPEND_DATA ||| FILE_DELETE_CHILD ||| DELETE ||| WRITE_DAC ||| WRITE_OWNER
    ||| GENERIC_WRITE ||| GENERIC_ALL

// Of the folders above: one renamed (to put another in its place), not a file or a folder added
// (e.g. any user can add a folder to the root of the drive)
let private parentRights = FILE_DELETE_CHILD ||| DELETE ||| WRITE_DAC ||| WRITE_OWNER ||| GENERIC_ALL

// Administrators, SYSTEM and TrustedInstaller (the owner of the folders of Windows and Program Files)
let private adminSids =
    set [ "S-1-5-32-544"; "S-1-5-18"; "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464" ]

// Whether only the administrators can do any of these rights to a file or a folder (path): owned by
// them (an owner can change the permissions), and no access allowed to another user or group (e.g.
// Users, Authenticated Users, or this user). The ACEs that are only inherited by what the folder
// holds are left out (e.g. CREATOR OWNER); those that deny are too (not counted: the note is shown
// rather than not). Any other kind of ACE (not read here): not told as only for the administrators.
// None (e.g. FAT): anyone can.
let private onlyAdminsCan (rights: int) (path: string) =
    let security =
        let sections = AccessControlSections.Owner ||| AccessControlSections.Access
        if Directory.Exists(path) then DirectoryInfo(path).GetAccessControl(sections) :> FileSystemSecurity
        else FileInfo(path).GetAccessControl(sections) :> FileSystemSecurity
    let descriptor = RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0)
    not (isNull descriptor.Owner) && adminSids.Contains(descriptor.Owner.Value) &&
    not (isNull descriptor.DiscretionaryAcl) &&
    descriptor.DiscretionaryAcl |> Seq.cast<GenericAce> |> Seq.forall (fun ace ->
        match ace with
        | :? QualifiedAce as q when q.AceFlags.HasFlag(AceFlags.InheritOnly) -> true
        | :? QualifiedAce as q when q.AceQualifier = AceQualifier.AccessDenied -> true
        | :? QualifiedAce as q when q.AceQualifier = AceQualifier.AccessAllowed ->
            adminSids.Contains(q.SecurityIdentifier.Value) || (q.AccessMask &&& rights) = 0
        | _ -> false)

// Whether any of these files or folders (paths) is a junction, a symbolic link or a mount point (a
// reparse point): what it leads to has its own permissions, and its own folders above, not those of
// the path
let internal hasReparsePoint (paths: string list) =
    paths |> List.exists (fun p -> File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))

// Whether a drive (its root, e.g. "C:\") is a volume of its own: what it names is a device of the
// system (\Device\...), not a folder of another drive (subst: \??\C:\Folder), whose folders above
// would not be checked, and which a user can define again
let internal isVolumeDrive (root: string) =
    let buffer = Array.zeroCreate<char> 1024
    let length = WinAPI.QueryDosDevice(root.TrimEnd('\\'), buffer, uint32 buffer.Length)
    length > 0u && String(buffer, 0, int length).StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase)

// Whether the mount manager assigns this drive letter (its root, e.g. "C:\") to the volume it names:
// as it will be at sign-in. Not a letter defined for a while (DefineDosDevice, e.g. for this session
// only, even to a volume), which may name another place or none when the task starts W10Wheel.
let internal isAssignedDrive (root: string) =
    let volume = Array.zeroCreate<char> 64
    WinAPI.GetVolumeNameForVolumeMountPoint(root, volume, uint32 volume.Length) &&
    (let name = String(volume).TrimEnd('\000')
     let paths = Array.zeroCreate<char> 4096
     let mutable length = 0u
     WinAPI.GetVolumePathNamesForVolumeName(name, paths, uint32 paths.Length, &length) &&
     String(paths, 0, int (min length (uint32 paths.Length))).Split('\000', StringSplitOptions.RemoveEmptyEntries)
     |> Array.exists (fun p -> String.Equals(p, root, StringComparison.OrdinalIgnoreCase)))

// Whether only the administrators can change this program (exePath) or put another in its place: as
// in Program Files, where the task can start it with the highest privileges without the confirmation
// of User Account Control safely. Its file, its folder and the folders above (to the root of the
// drive) are checked (some milliseconds). False if it cannot be told: not on a fixed drive (e.g. a
// network or a removable one, changed elsewhere), on a drive of subst or through a junction or a link
// (the folders it leads to are not checked), on a drive letter the mount manager does not assign (it
// may name another place at sign-in), or a permission that cannot be read.
let isAdminOnlyPath (exePath: string) =
    try
        let path = Path.GetFullPath(exePath)
        let folder = Path.GetDirectoryName(path)
        let parents =
            List.unfold (fun (d: string) ->
                match Path.GetDirectoryName(d) with
                | null -> None
                | parent -> Some(parent, parent)) folder
        not (path.StartsWith(@"\\")) &&
        DriveInfo(Path.GetPathRoot(path)).DriveType = DriveType.Fixed &&
        isVolumeDrive (Path.GetPathRoot(path)) &&
        isAssignedDrive (Path.GetPathRoot(path)) &&
        File.Exists(path) &&
        not (hasReparsePoint (path :: folder :: parents)) &&
        onlyAdminsCan programRights path &&
        onlyAdminsCan programRights folder &&
        parents |> List.forall (onlyAdminsCan parentRights)
    with _ -> false

// Another auto start of a W10Wheel.exe
type Found =
    // The path of the task (with its folders), its command, and whether it is for all the users
    | ScheduledTask of path: string * command: string * allUsers: bool
    // A shortcut in a Startup folder and its target (with its arguments)
    | Shortcut of file: string * target: string
    // A value of a Run key (its hive and view), its name and its command
    | RunValue of hive: RegistryHive * view: RegistryView * name: string * command: string

let private RUN_KEY = @"Software\Microsoft\Windows\CurrentVersion\Run"

// Where it is, as shown to the user (e.g. "HKLM\Software\WOW6432Node\...\Run\W10Wheel")
let location (found: Found) =
    match found with
    | ScheduledTask(path, _, _) -> path
    | Shortcut(file, _) -> file
    | RunValue(hive, view, name, _) ->
        let root = if hive = RegistryHive.CurrentUser then "HKCU" else "HKLM"
        let key = if view = RegistryView.Registry32 then RUN_KEY.Replace(@"Software\", @"Software\WOW6432Node\") else RUN_KEY
        sprintf @"%s\%s\%s" root key name

let command (found: Found) =
    match found with
    | ScheduledTask(_, c, _) | Shortcut(_, c) | RunValue(_, _, _, c) -> c

// For all the users of the computer (a task for all the users, the Startup folder of all users, a
// Run value of HKLM): deleting it changes their sign-in too
let isForAllUsers (found: Found) =
    match found with
    | ScheduledTask(_, _, allUsers) -> allUsers
    | Shortcut(file, _) ->
        String.Equals(Path.GetDirectoryName(file), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
                      StringComparison.OrdinalIgnoreCase)
    | RunValue(hive, _, _, _) -> hive = RegistryHive.LocalMachine

// The tasks in all the folders (the hidden ones too) but the task of W10Wheel that start a
// W10Wheel.exe at the sign-in of this user (enabled or not; not only a command: isCommandArguments),
// and run nothing else: deleting a task deletes all its actions and triggers (not a task run at
// other times, nor one of another user; one for all the users is, as a Run value of HKLM:
// signInScope). A task or a folder that cannot be read is skipped.
let private findTasks () =
    let own = "\\" + taskName ()
    let rec walk (folder: obj) =
        [ let tasks = try items (invoke folder "GetTasks" [| box TASK_ENUM_HIDDEN |]) with _ -> []
          for t in tasks do
              let found =
                  try
                      let path = prop t "Path" :?> string
                      let programs = actionPrograms (prop t "Definition")
                      if String.Equals(path, own, StringComparison.OrdinalIgnoreCase) then None
                      elif startsW10WheelOnly programs then
                          signInScope (prop t "Definition")
                          |> Option.map (fun scope ->
                              let commands = programs |> List.choose (Option.map commandLine)
                              ScheduledTask(path, String.Join(", ", commands), (scope = AllUsers)))
                      else None
                  with _ -> None
              yield! Option.toList found
          let folders = try items (invoke folder "GetFolders" [| box 0 |]) with _ -> []
          for f in folders do yield! walk f ]
    walk (rootFolder ())

// The shortcuts of the Startup folders (this user's and all users') that start W10Wheel (not a
// command: isCommandArguments)
let private findShortcuts () =
    let shell = lazy (Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)))
    [ for folder in [Environment.SpecialFolder.Startup; Environment.SpecialFolder.CommonStartup] do
        let dir = Environment.GetFolderPath(folder)
        let files = try (if dir <> "" then Directory.GetFiles(dir, "*.lnk") else [||]) with _ -> [||]
        for file in files do
            let target =
                try
                    let link = invoke shell.Value "CreateShortcut" [| box file |]
                    Some(prop link "TargetPath" :?> string, prop link "Arguments" |> Option.ofObj |> Option.map string |> Option.defaultValue "")
                with _ -> None
            match target with
            | Some(program, args) when isW10WheelProgram program && not (isCommandArguments args) ->
                yield Shortcut(file, commandLine (program, args))
            | _ -> () ]

// The Run values of this user and of all users (also those of the 32-bit programs) that start
// W10Wheel (not a command: isCommandArguments)
let private findRunValues () =
    [ for hive, view in [RegistryHive.CurrentUser, RegistryView.Default
                         RegistryHive.LocalMachine, RegistryView.Registry64
                         RegistryHive.LocalMachine, RegistryView.Registry32] do
        let values =
            try
                use baseKey = RegistryKey.OpenBaseKey(hive, view)
                use key = baseKey.OpenSubKey(RUN_KEY)
                if isNull key then []
                else
                    [ for name in key.GetValueNames() do
                        match key.GetValue(name) with
                        | :? string as c when commandParts c |> Option.exists (fun (program, args) ->
                                                  isW10WheelProgram program && not (isCommandArguments args)) ->
                            yield RunValue(hive, view, name, c)
                        | _ -> () ]
            with _ -> []
        yield! values ]

// The other auto starts of a W10Wheel.exe (the task of W10Wheel left out: it is replaced). Each
// place that cannot be read is skipped. Reading all the tasks takes a second or so.
let findOthers () =
    (try findTasks () with _ -> []) @ findShortcuts () @ findRunValues ()

// The message of an error of SHFileOperation (its code shown too). Some codes are its own, not Win32
// errors (the DE_ codes of the old shell, 0x71 to 0x88, 0xB7 and 0x402): read as Win32 errors, they
// would tell another error (e.g. 0x78, DE_ACCESSDENIEDSRC, is ERROR_CALL_NOT_IMPLEMENTED). Those
// that can be of a deletion are told as their Win32 errors; the others by their code only.
let internal shellErrorMessage (code: int) =
    let win32 =
        match code with
        | 0x78 -> Some 5                    // DE_ACCESSDENIEDSRC: ERROR_ACCESS_DENIED
        | 0x79 | 0x81 | 0xB7 -> Some 206    // DE_PATHTOODEEP, DE_FILENAMETOOLONG, DE_ERROR_MAX: ERROR_FILENAME_EXCED_RANGE
        | 0x7C -> Some 2                    // DE_INVALIDFILES: ERROR_FILE_NOT_FOUND
        | 0x75 -> Some 1223                 // DE_OPCANCELLED: ERROR_CANCELLED
        | c when (c >= 0x71 && c <= 0x88) || c = 0x402 -> None
        | c -> Some c
    match win32 with
    | Some w -> sprintf "%s (0x%X)" (ComponentModel.Win32Exception(w).Message) code
    | None -> sprintf "SHFileOperation (0x%X)" code

// A shortcut is moved to the Recycle Bin (it can be put back); a task or a Run value is deleted.
// Nothing if it is already gone (e.g. deleted by hand after it was found), as a Run value.
let delete (found: Found) =
    match found with
    | ScheduledTask(path, _, _) ->
        let i = path.LastIndexOf('\\')
        try
            let folder = invoke (connect ()) "GetFolder" [| box (if i <= 0 then "\\" else path.Substring(0, i)) |]
            invoke folder "DeleteTask" [| box (path.Substring(i + 1)); box 0 |] |> ignore
        with e when isNotFound e -> ()
    | Shortcut(file, _) when not (File.Exists(file)) -> ()
    | Shortcut(file, _) ->
        // Without the dialogs of the shell, its error dialog too: the error is told by W10Wheel
        // (else told twice)
        let mutable op = WinAPI.SHFILEOPSTRUCT()
        op.wFunc <- WinAPI.FO_DELETE
        op.pFrom <- Path.GetFullPath(file) + "\000"
        op.fFlags <- WinAPI.FOF_ALLOWUNDO ||| WinAPI.FOF_NOCONFIRMATION ||| WinAPI.FOF_NOERRORUI ||| WinAPI.FOF_SILENT
        let result = WinAPI.SHFileOperation(&op)
        if result <> 0 then
            raise (IOException(shellErrorMessage result))
        // Aborted, it may return 0: the shortcut left, W10Wheel would be started twice. Its flag as
        // the 64-bit layout reads it (see SHFILEOPSTRUCT); and the file still there, in any case.
        elif (Environment.Is64BitProcess && op.fAnyOperationsAborted <> 0) || File.Exists(file) then
            raise (IOException(sprintf "%s (SHFileOperation)" (ComponentModel.Win32Exception(1223).Message)))
    | RunValue(hive, view, name, _) ->
        use baseKey = RegistryKey.OpenBaseKey(hive, view)
        use key = baseKey.OpenSubKey(RUN_KEY, true)
        if not (isNull key) then key.DeleteValue(name, false)
