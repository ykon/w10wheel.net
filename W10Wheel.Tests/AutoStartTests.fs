module AutoStartTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The auto start (AutoStart): the commands of the other auto starts, and the definition of the
// task. Nothing is registered nor deleted (that needs W10Wheel running as administrator and
// changes Task Scheduler): checked by hand.

open System
open System.IO
open System.Xml.Linq
open Xunit

[<Theory>]
[<InlineData(@"C:\Tools\W10Wheel.exe")>]
[<InlineData(@"""C:\Program Files\W10Wheel\W10Wheel.exe""")>]
[<InlineData(@"C:\Tools\w10wheel.EXE")>]
[<InlineData(@"W10Wheel.exe")>]
[<InlineData(@"C:/Tools/W10Wheel.exe")>]
let ``a program of a W10Wheel.exe is found`` (program: string) =
    Assert.True(AutoStart.isW10WheelProgram program)

[<Theory>]
[<InlineData(@"C:\Tools\MyW10Wheel.exe")>]
[<InlineData(@"C:\Tools\W10Wheel.exe.bak")>]
[<InlineData(@"C:\Tools\W10Wheel.jar")>]
[<InlineData(@"C:\W10Wheel.exe\other.exe")>]
[<InlineData("")>]
[<InlineData(null)>]
let ``another program is not`` (program: string) =
    Assert.False(AutoStart.isW10WheelProgram program)

let private isW10WheelCommand (command: string) =
    AutoStart.commandProgram command |> Option.exists AutoStart.isW10WheelProgram

// A quoted program is read without the file
[<Theory>]
[<InlineData(@"""C:\Program Files\W10Wheel\W10Wheel.exe""")>]
[<InlineData(@"""C:\Program Files\W10Wheel\W10Wheel.exe"" Left")>]
// ".exe" added, as Windows does
[<InlineData(@"""C:\Program Files\W10Wheel\W10Wheel"" Left")>]
let ``a quoted command line that runs a W10Wheel.exe is found`` (command: string) =
    Assert.True(isW10WheelCommand command)

// An unquoted program is the file found as Windows finds it (a path with spaces may be unquoted)
[<Fact>]
let ``an unquoted command line that runs a W10Wheel.exe is found`` () =
    let dir = IO.Path.Combine(IO.Path.GetTempPath(), "W10Wheel Tests " + Guid.NewGuid().ToString("N"))
    IO.Directory.CreateDirectory(dir) |> ignore
    try
        let exe = IO.Path.Combine(dir, "W10Wheel.exe")
        IO.File.WriteAllBytes(exe, [||])
        Assert.Equal(Some exe, AutoStart.commandProgram exe)
        Assert.Equal(Some exe, AutoStart.commandProgram (exe + " --sendExit"))
        Assert.Equal(Some exe, AutoStart.commandProgram (IO.Path.Combine(dir, "W10Wheel") + " Left"))
        Assert.True(isW10WheelCommand (exe + " Left"))
    finally
        IO.Directory.Delete(dir, true)

// Given to another program: not an auto start of W10Wheel
[<Theory>]
[<InlineData(@"notepad.exe ""C:\Tools\W10Wheel.exe""")>]
[<InlineData(@"notepad C:\Tools\W10Wheel.exe")>]
[<InlineData(@"""C:\Tools\notepad.exe"" C:\Tools\W10Wheel.exe")>]
[<InlineData(@"cmd /c echo C:\Tools\W10Wheel.exe")>]
let ``a W10Wheel.exe in the arguments is not`` (command: string) =
    Assert.False(isW10WheelCommand command)

// A command to the W10Wheel running (or an unknown one): W10Wheel exits at once, not started twice
[<Theory>]
[<InlineData("--sendPause true")>]
[<InlineData("--sendExit")>]
[<InlineData("  --sendReloadProp")>]
[<InlineData(@"""--sendInitState""")>]
[<InlineData("--unknown")>]
let ``arguments that make W10Wheel exit at once are a command`` (args: string) =
    Assert.True(AutoStart.isCommandArguments args)

[<Theory>]
[<InlineData("")>]
[<InlineData("Left")>]
[<InlineData(@"""My Properties""")>]
[<InlineData(null)>]
// Restarted as administrator: W10Wheel starts (as Program reads it)
[<InlineData("--restartAdmin")>]
[<InlineData("--restartAdmin --openSettings Left")>]
[<InlineData(@"""--restartAdmin"" Left")>]
let ``no arguments, properties or a restart as administrator start W10Wheel`` (args: string) =
    Assert.False(AutoStart.isCommandArguments args)

[<Fact>]
let ``the arguments of a command line are read after its program`` () =
    Assert.Equal(Some(@"C:\Program Files\W10Wheel\W10Wheel.exe", "--sendPause true"),
                 AutoStart.commandParts @"""C:\Program Files\W10Wheel\W10Wheel.exe""  --sendPause true")
    Assert.Equal(Some(@"C:\Tools\W10Wheel.exe", ""), AutoStart.commandParts @"""C:\Tools\W10Wheel.exe""")
    let cmd = IO.Path.Combine(Environment.SystemDirectory, "cmd.exe")
    Assert.Equal(Some(cmd, "/c echo"), AutoStart.commandParts "cmd /c echo")

[<Fact>]
let ``a task that only sends commands to W10Wheel is not offered`` () =
    let exe = @"C:\Tools\W10Wheel.exe"
    Assert.True(AutoStart.startsW10WheelOnly [Some(exe, "")])
    Assert.True(AutoStart.startsW10WheelOnly [Some(exe, "Left")])
    Assert.False(AutoStart.startsW10WheelOnly [Some(exe, "--sendPause true")])
    Assert.False(AutoStart.startsW10WheelOnly [Some(exe, "--sendPause true"); Some(exe, "--sendExit")])
    // One starts it: started twice
    Assert.True(AutoStart.startsW10WheelOnly [Some(exe, "--sendExit"); Some(exe, "")])
    // Another program or an action that runs none (e.g. a message): not deleted with the task
    Assert.False(AutoStart.startsW10WheelOnly [Some(exe, ""); Some(@"C:\Tools\notepad.exe", "")])
    Assert.False(AutoStart.startsW10WheelOnly [Some(exe, ""); None])
    Assert.False(AutoStart.startsW10WheelOnly [])

[<Fact>]
let ``a name alone is found in the folders of Windows, as Windows finds it`` () =
    let cmd = IO.Path.Combine(Environment.SystemDirectory, "cmd.exe")
    Assert.Equal(Some cmd, AutoStart.commandProgram @"cmd /c echo C:\Tools\W10Wheel.exe")

// What it would run cannot be told (e.g. W10Wheel moved): it starts nothing, nothing is offered
[<Fact>]
let ``an unquoted program not found is none`` () =
    Assert.Equal(None, AutoStart.commandProgram @"C:\No Such Folder\W10Wheel.exe Left")

[<Fact>]
let ``the program of a task is compared as a full path, quoted or not, in any case`` () =
    let exe = @"C:\Program Files\W10Wheel\W10Wheel.exe"
    Assert.True(AutoStart.isSameProgram @"""C:\Program Files\W10Wheel\W10Wheel.exe""" exe)
    Assert.True(AutoStart.isSameProgram @"c:\program files\w10wheel\w10wheel.exe" exe)
    Assert.True(AutoStart.isSameProgram @"C:\Program Files\W10Wheel\..\W10Wheel\W10Wheel.exe" exe)
    Assert.False(AutoStart.isSameProgram @"C:\Tools\W10Wheel.exe" exe)

[<Fact>]
let ``the program of a task can have environment variables`` () =
    let exe = Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\W10Wheel\W10Wheel.exe")
    Assert.True(AutoStart.isSameProgram @"%LOCALAPPDATA%\W10Wheel\W10Wheel.exe" exe)

[<Fact>]
let ``the task runs the program as administrator at sign-in, unlike the defaults of Task Scheduler`` () =
    let exe = @"C:\Program Files\W10Wheel\W10Wheel.exe"
    // The user as a SID (userSid)
    let sid = "S-1-5-21-1-2-3-1001"
    let doc = XDocument.Parse(AutoStart.taskXml sid exe)
    let ns = XNamespace.Get("http://schemas.microsoft.com/windows/2004/02/mit/task")
    let value (path: string list) =
        let element = path |> List.fold (fun (e: XElement) name -> e.Element(ns.GetName(name))) doc.Root
        element.Value
    Assert.Equal(sid, value ["Triggers"; "LogonTrigger"; "UserId"])
    Assert.Equal("PT10S", value ["Triggers"; "LogonTrigger"; "Delay"])
    Assert.Equal(sid, value ["Principals"; "Principal"; "UserId"])
    Assert.Equal("HighestAvailable", value ["Principals"; "Principal"; "RunLevel"])
    Assert.Equal("InteractiveToken", value ["Principals"; "Principal"; "LogonType"])
    Assert.Equal("false", value ["Settings"; "DisallowStartIfOnBatteries"])
    Assert.Equal("false", value ["Settings"; "StopIfGoingOnBatteries"])
    Assert.Equal("PT0S", value ["Settings"; "ExecutionTimeLimit"])
    Assert.Equal("4", value ["Settings"; "Priority"])
    Assert.Equal("IgnoreNew", value ["Settings"; "MultipleInstancesPolicy"])
    Assert.Equal("\"" + exe + "\"", value ["Actions"; "Exec"; "Command"])
    Assert.Equal(@"C:\Program Files\W10Wheel", value ["Actions"; "Exec"; "WorkingDirectory"])
    // No arguments: the Default properties
    Assert.Null(doc.Root.Element(ns.GetName("Actions")).Element(ns.GetName("Exec")).Element(ns.GetName("Arguments")))

[<Fact>]
let ``the task is named with the SID of the account`` () =
    let sid = Security.Principal.WindowsIdentity.GetCurrent().User.Value
    Assert.Equal(sid, AutoStart.userSid ())
    Assert.Equal("W10Wheel-" + sid, AutoStart.taskName ())

[<Fact>]
let ``the locations of the Run values are shown as in the Registry Editor`` () =
    let found = AutoStart.RunValue(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32,
                                   "W10Wheel", "W10Wheel.exe")
    Assert.Equal(@"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run\W10Wheel", AutoStart.location found)

// Deleting them changes the sign-in of the other users too: told in the confirmation
[<Fact>]
let ``the auto starts of all users are told apart`` () =
    let run hive = AutoStart.RunValue(hive, Microsoft.Win32.RegistryView.Default, "W10Wheel", "W10Wheel.exe")
    let shortcut folder =
        AutoStart.Shortcut(IO.Path.Combine(Environment.GetFolderPath(folder), "W10Wheel.lnk"), "W10Wheel.exe")
    Assert.True(AutoStart.isForAllUsers (run Microsoft.Win32.RegistryHive.LocalMachine))
    Assert.False(AutoStart.isForAllUsers (run Microsoft.Win32.RegistryHive.CurrentUser))
    Assert.True(AutoStart.isForAllUsers (shortcut Environment.SpecialFolder.CommonStartup))
    Assert.False(AutoStart.isForAllUsers (shortcut Environment.SpecialFolder.Startup))
    Assert.False(AutoStart.isForAllUsers (AutoStart.ScheduledTask(@"\W10Wheel", "W10Wheel.exe", false)))
    Assert.True(AutoStart.isForAllUsers (AutoStart.ScheduledTask(@"\W10Wheel", "W10Wheel.exe", true)))

// Gone after it was found (e.g. deleted by hand while the confirmation was shown): nothing to do
[<Fact>]
let ``an auto start already gone is deleted without an error`` () =
    let folder = "W10Wheel Tests " + Guid.NewGuid().ToString("N")
    AutoStart.delete (AutoStart.ScheduledTask(@"\" + folder + @"\W10Wheel", "W10Wheel.exe", false))
    AutoStart.delete (AutoStart.Shortcut(IO.Path.Combine(IO.Path.GetTempPath(), folder, "W10Wheel.lnk"), "W10Wheel.exe"))

// A shortcut is moved to the Recycle Bin by SHFileOperation (not called here: it would change the
// Recycle Bin, or show nothing to check): its structure as the 64-bit shellapi.h lays it out
[<Fact>]
let ``the structure of a file operation of the shell is laid out as Windows reads it`` () =
    if Environment.Is64BitProcess then
        let offset name = Runtime.InteropServices.Marshal.OffsetOf<WinAPI.SHFILEOPSTRUCT>(name).ToInt32()
        Assert.Equal(8, offset "wFunc")
        Assert.Equal(16, offset "pFrom")
        Assert.Equal(24, offset "pTo")
        Assert.Equal(32, offset "fFlags")
        Assert.Equal(36, offset "fAnyOperationsAborted")
        Assert.Equal(40, offset "hNameMappings")
        Assert.Equal(48, offset "lpszProgressTitle")
        Assert.Equal(56, Runtime.InteropServices.Marshal.SizeOf<WinAPI.SHFILEOPSTRUCT>())

// The own codes of SHFileOperation are not read as the Win32 errors of the same numbers
[<Fact>]
let ``an error of the shell is told as what it is, with its code`` () =
    let win32 (code: int) = ComponentModel.Win32Exception(code).Message
    // DE_ACCESSDENIEDSRC: access denied, not ERROR_CALL_NOT_IMPLEMENTED (0x78)
    Assert.Equal(sprintf "%s (0x78)" (win32 5), AutoStart.shellErrorMessage 0x78)
    Assert.Equal(sprintf "%s (0x81)" (win32 206), AutoStart.shellErrorMessage 0x81)
    // An own code that is not of a deletion: by its code only
    Assert.Equal("SHFileOperation (0x7A)", AutoStart.shellErrorMessage 0x7A)
    Assert.Equal("SHFileOperation (0x402)", AutoStart.shellErrorMessage 0x402)
    // A Win32 error (e.g. ERROR_SHARING_VIOLATION)
    Assert.Equal(sprintf "%s (0x20)" (win32 32), AutoStart.shellErrorMessage 32)

// The other tasks offered to be deleted: definitions made in memory (not registered), from the
// definition of the task of W10Wheel changed
let private taskNs = XNamespace.Get("http://schemas.microsoft.com/windows/2004/02/mit/task")

let private scopeOf (change: XElement -> unit) =
    let doc = XDocument.Parse(AutoStart.taskXml (AutoStart.userSid ()) @"C:\Tools\W10Wheel.exe")
    change doc.Root
    AutoStart.signInScope (AutoStart.definitionOfXml (doc.ToString()))

let private child (path: string list) (root: XElement) =
    path |> List.fold (fun (e: XElement) name -> e.Element(taskNs.GetName(name))) root

[<Fact>]
let ``a task started at the sign-in of this user as this user is offered`` () =
    Assert.Equal(Some AutoStart.ThisUser, scopeOf ignore)

[<Fact>]
let ``a task started at the sign-in of any user as this user is offered`` () =
    Assert.Equal(Some AutoStart.ThisUser, scopeOf (fun root -> (child ["Triggers"; "LogonTrigger"; "UserId"] root).Remove()))

[<Fact>]
let ``a task also started at other times is not`` () =
    Assert.Equal(None, scopeOf (fun root ->
        (child ["Triggers"] root).Add(
            XElement(taskNs.GetName("TimeTrigger"),
                     XElement(taskNs.GetName("StartBoundary"), "2026-01-01T00:00:00"),
                     XElement(taskNs.GetName("Enabled"), "true")))))

[<Fact>]
let ``a task started at the sign-in of another user is not`` () =
    Assert.Equal(None, scopeOf (fun root -> (child ["Triggers"; "LogonTrigger"; "UserId"] root).Value <- "S-1-5-18"))

[<Fact>]
let ``a task run as another user is not`` () =
    Assert.Equal(None, scopeOf (fun root -> (child ["Principals"; "Principal"; "UserId"] root).Value <- "S-1-5-18"))

// Run as a group (as the user who signs in) instead of this user
let private asGroup (group: string) (root: XElement) =
    let principal = child ["Principals"; "Principal"] root
    principal.Element(taskNs.GetName("UserId")).Remove()
    principal.Element(taskNs.GetName("LogonType")).Remove()
    principal.AddFirst(XElement(taskNs.GetName("GroupId"), group))

// Users (S-1-5-32-545): this user is in it
[<Fact>]
let ``a task started at the sign-in of any user as a group of this user is offered, for all users`` () =
    Assert.Equal(Some AutoStart.AllUsers, scopeOf (fun root ->
        asGroup "S-1-5-32-545" root
        (child ["Triggers"; "LogonTrigger"; "UserId"] root).Remove()))

[<Fact>]
let ``a task started at the sign-in of this user as a group of this user is offered, for this user`` () =
    Assert.Equal(Some AutoStart.ThisUser, scopeOf (asGroup "S-1-5-32-545"))

// A group of another domain: this user is not in it
[<Fact>]
let ``a task run as a group without this user is not`` () =
    Assert.Equal(None, scopeOf (fun root ->
        asGroup "S-1-5-21-1-2-3-513" root
        (child ["Triggers"; "LogonTrigger"; "UserId"] root).Remove()))

// The state of the task of W10Wheel: its definition made in memory (not registered)
let private statusOf (exe: string) (change: XElement -> unit) =
    let doc = XDocument.Parse(AutoStart.taskXml (AutoStart.userSid ()) @"C:\Tools\W10Wheel.exe")
    change doc.Root
    AutoStart.statusOf true (AutoStart.definitionOfXml (doc.ToString())) exe

// After Command, as the schema orders them (Command, Arguments, WorkingDirectory)
let private withArguments (args: string) (root: XElement) =
    (child ["Actions"; "Exec"; "Command"] root).AddAfterSelf(XElement(taskNs.GetName("Arguments"), args))

[<Fact>]
let ``the task of W10Wheel is registered for this program`` () =
    Assert.Equal(AutoStart.Registered, statusOf @"C:\Tools\W10Wheel.exe" ignore)
    Assert.Equal(AutoStart.Registered, statusOf @"C:\Tools\W10Wheel.exe" (withArguments "Left"))
    Assert.Equal(AutoStart.Disabled, statusOf @"C:\Tools\W10Wheel.exe" (fun root ->
        (child ["Triggers"; "LogonTrigger"; "Enabled"] root).Value <- "false"))
    Assert.Equal(AutoStart.OtherW10Wheel @"C:\Tools\W10Wheel.exe", statusOf @"C:\Other\W10Wheel.exe" ignore)

// Registered for another W10Wheel.exe (e.g. the Java version): replaced by Register. Changed to run
// another program, none or more than one (e.g. in Task Scheduler): repaired by Register, not said to be
// of another W10Wheel.exe (who registered it cannot be told)
[<Fact>]
let ``only a task running another W10Wheel.exe alone is for another W10Wheel`` () =
    let exe = @"C:\Tools\W10Wheel.exe"
    let command (path: string) (root: XElement) = (child ["Actions"; "Exec"; "Command"] root).Value <- path
    Assert.Equal(AutoStart.OtherW10Wheel @"C:\Other\W10Wheel.exe", statusOf exe (command "\"C:\\Other\\W10Wheel.exe\""))
    Assert.Equal(AutoStart.OtherW10Wheel @"C:\Other\W10Wheel.exe", statusOf exe (fun root ->
        command @"C:\Other\W10Wheel.exe" root
        withArguments "--sendPause true" root))
    Assert.Equal(AutoStart.Changed, statusOf exe (command @"C:\Windows\notepad.exe"))
    // No program: a message instead (a task cannot be without an action)
    Assert.Equal(AutoStart.Changed, statusOf exe (fun root ->
        (child ["Actions"; "Exec"] root).ReplaceWith(
            XElement(taskNs.GetName("ShowMessage"),
                     XElement(taskNs.GetName("Title"), "W10Wheel"), XElement(taskNs.GetName("Body"), "Hello")))))
    let twice (path: string) (root: XElement) =
        let exec = child ["Actions"; "Exec"] root
        exec.AddAfterSelf(XElement(taskNs.GetName("Exec"), XElement(taskNs.GetName("Command"), path)))
    Assert.Equal(AutoStart.Changed, statusOf exe (twice @"C:\Windows\notepad.exe"))
    Assert.Equal(AutoStart.Changed, statusOf exe (twice @"C:\Other\W10Wheel.exe"))

// Changed to a command (e.g. in Task Scheduler): W10Wheel is not started, Register repairs it
[<Fact>]
let ``the task of W10Wheel changed to a command is not registered`` () =
    Assert.Equal(AutoStart.Changed, statusOf @"C:\Tools\W10Wheel.exe" (withArguments "--sendPause true"))
    Assert.Equal(AutoStart.Registered, statusOf @"C:\Tools\W10Wheel.exe" (withArguments "--restartAdmin"))

// Before Enabled, as the schema orders them (StartBoundary, EndBoundary, Enabled)
let private withBoundary (name: string) (value: string) (root: XElement) =
    (child ["Triggers"; "LogonTrigger"; "Enabled"] root).AddBeforeSelf(XElement(taskNs.GetName(name), value))

let private principal (name: string) (value: string) (root: XElement) =
    (child ["Principals"; "Principal"; name] root).Value <- value

// Changed so that it does not start W10Wheel as administrator when this user signs in (e.g. in Task
// Scheduler): Register repairs it
[<Fact>]
let ``the task of W10Wheel changed in how it starts W10Wheel is not registered`` () =
    let exe = @"C:\Tools\W10Wheel.exe"
    // Not as administrator
    Assert.Equal(AutoStart.Changed, statusOf exe (principal "RunLevel" "LeastPrivilege"))
    // As another user, or without the desktop of the user (whether signed in or not)
    Assert.Equal(AutoStart.Changed, statusOf exe (principal "UserId" "S-1-5-18"))
    Assert.Equal(AutoStart.Changed, statusOf exe (principal "LogonType" "S4U"))
    // At the sign-in of another user only
    Assert.Equal(AutoStart.Changed, statusOf exe (fun root -> (child ["Triggers"; "LogonTrigger"; "UserId"] root).Value <- "S-1-5-18"))
    // Its trigger expired, or not active yet
    Assert.Equal(AutoStart.Changed, statusOf exe (withBoundary "EndBoundary" "2000-01-01T00:00:00"))
    Assert.Equal(AutoStart.Changed, statusOf exe (withBoundary "StartBoundary" "2999-01-01T00:00:00"))

// It still starts W10Wheel as administrator at sign-in: the user's choice, kept
[<Fact>]
let ``the task of W10Wheel changed otherwise is still registered`` () =
    let exe = @"C:\Tools\W10Wheel.exe"
    Assert.Equal(AutoStart.Registered, statusOf exe (withBoundary "EndBoundary" "2999-01-01T00:00:00"))
    Assert.Equal(AutoStart.Registered, statusOf exe (withBoundary "StartBoundary" "2000-01-01T00:00:00"))
    Assert.Equal(AutoStart.Registered, statusOf exe (fun root -> (child ["Triggers"; "LogonTrigger"; "Delay"] root).Value <- "PT1M"))
    Assert.Equal(AutoStart.Registered, statusOf exe (fun root -> (child ["Settings"; "DisallowStartIfOnBatteries"] root).Value <- "true"))

[<Fact>]
let ``the boundaries of a trigger are read with their offset, or in the local time`` () =
    let now = DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero)
    Assert.True(AutoStart.isActiveBetween "" "" now)
    Assert.True(AutoStart.isActiveBetween "2026-12-04T23:00:00Z" "2026-12-05T01:00:00Z" now)
    Assert.False(AutoStart.isActiveBetween "" "2026-12-05T09:00:00+09:00" now)
    Assert.True(AutoStart.isActiveBetween "" "2026-12-05T09:00:01+09:00" now)
    Assert.False(AutoStart.isActiveBetween "2026-12-05T00:00:01Z" "" now)
    let local = now.ToLocalTime().DateTime
    Assert.False(AutoStart.isActiveBetween "" (local.ToString("s")) now)
    Assert.True(AutoStart.isActiveBetween "" (local.AddSeconds(1.0).ToString("s")) now)
    // Not readable: not told as passed
    Assert.True(AutoStart.isActiveBetween "soon" "later" now)

// Disabled: it would start W10Wheel twice once enabled again
[<Fact>]
let ``a disabled task or logon trigger is offered too`` () =
    Assert.Equal(Some AutoStart.ThisUser, scopeOf (fun root -> (child ["Triggers"; "LogonTrigger"; "Enabled"] root).Value <- "false"))
    Assert.Equal(Some AutoStart.ThisUser, scopeOf (fun root -> (child ["Settings"; "Enabled"] root).Value <- "false"))

// Only read: the state of the task and the other auto starts of this computer, whatever they are.
// Not as administrator, the task of W10Wheel may not be readable (W10Wheel does not read it then).
[<Fact>]
let ``Task Scheduler and the other places can be read`` () =
    try AutoStart.getStatus @"C:\Tools\W10Wheel.exe" |> ignore
    with :? UnauthorizedAccessException -> ()
    AutoStart.findOthers () |> ignore

// Only read: the permissions of Windows (cmd.exe: only the administrators and TrustedInstaller can
// change it, as Program Files), and of a file of this user (in Temp)
[<Fact>]
let ``a program only administrators can change is told`` () =
    Assert.True(AutoStart.isAdminOnlyPath (Path.Combine(Environment.SystemDirectory, "cmd.exe")))
    let file = Path.GetTempFileName()
    try Assert.False(AutoStart.isAdminOnlyPath file)
    finally File.Delete(file)
    // Not found, or on a network: not told as safe
    Assert.False(AutoStart.isAdminOnlyPath (Path.Combine(Environment.SystemDirectory, "W10Wheel-none.exe")))
    Assert.False(AutoStart.isAdminOnlyPath @"\\localhost\C$\Windows\System32\cmd.exe")

// The drive of Windows is a volume; a letter no drive has is not (a drive of subst, a folder of
// another drive, is not made here: it would be seen in Explorer)
[<Fact>]
let ``a drive of a volume is told from others`` () =
    Assert.True(AutoStart.isVolumeDrive (Path.GetPathRoot(Environment.SystemDirectory)))
    Assert.True(AutoStart.isAssignedDrive (Path.GetPathRoot(Environment.SystemDirectory)))
    let used = DriveInfo.GetDrives() |> Array.map (fun d -> Char.ToUpperInvariant(d.Name.[0])) |> set
    match List.rev ['D' .. 'Z'] |> List.tryFind (used.Contains >> not) with
    | Some letter ->
        Assert.False(AutoStart.isVolumeDrive (string letter + @":\"))
        Assert.False(AutoStart.isAssignedDrive (string letter + @":\"))
    | None -> ()

// A junction made in Temp (no administrator needed), to a folder there: its own permissions are not
// those of where it leads (the folders above it either), not told as only for the administrators
[<Fact>]
let ``a path through a junction is not told as only for administrators`` () =
    let root = Path.Combine(Path.GetTempPath(), "W10Wheel-" + string (Guid.NewGuid()))
    let target = Path.Combine(root, "target")
    let link = Path.Combine(root, "link")
    Directory.CreateDirectory(target) |> ignore
    try
        let info = Diagnostics.ProcessStartInfo("cmd.exe", sprintf "/c mklink /J \"%s\" \"%s\"" link target,
                                                CreateNoWindow = true, UseShellExecute = false,
                                                RedirectStandardOutput = true)
        use p = Diagnostics.Process.Start(info)
        p.StandardOutput.ReadToEnd() |> ignore
        p.WaitForExit()
        Assert.Equal(0, p.ExitCode)
        File.WriteAllText(Path.Combine(target, "W10Wheel.exe"), "")
        Assert.True(AutoStart.hasReparsePoint [Path.Combine(link, "W10Wheel.exe"); link; root])
        Assert.False(AutoStart.hasReparsePoint [Path.Combine(target, "W10Wheel.exe"); target; root])
        Assert.False(AutoStart.isAdminOnlyPath (Path.Combine(link, "W10Wheel.exe")))
    finally
        // The junction deleted, not what it leads to (also in root)
        Directory.Delete(root, true)
