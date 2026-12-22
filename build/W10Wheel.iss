; The installer of W10Wheel.NET (Inno Setup 6), built by build/package.ps1:
;   ISCC.exe /DAppVersion=<version> /DSourceDir=<folder> /DOutputDir=<folder> build\W10Wheel.iss
; SourceDir: the folder packaged into the self-contained zip (W10Wheel.exe with the licenses), so
; that the installer and the zip hold the same files.
; Writes W10Wheel.NET-<version>-setup.exe to OutputDir.
;
; - Installed for all users in Program Files: an auto start as administrator (General page of the
;   settings dialog) is safe only from a folder users cannot change (AutoStart.isInProgramFiles).
; - The settings files (.W10Wheel.* in the user's profile) are neither installed nor removed: the
;   zip and the installed W10Wheel share them, and they stay after an uninstall.
; - Every W10Wheel running in the session (the zip too, and the Java or the Rust version) is asked
;   to exit before an install or an uninstall (ExitW10Wheel): the one started by the last page would
;   find another running, and the uninstaller could not delete a W10Wheel.exe held. The Restart
;   Manager closes what is left of the installed one (W10Wheel exits on WM_ENDSESSION with
;   ENDSESSION_CLOSEAPP, see SessionEvents).

#ifndef AppVersion
  #error AppVersion is required (/DAppVersion=<version>)
#endif
#ifndef SourceDir
  #error SourceDir is required (/DSourceDir=<folder>)
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

[Setup]
; Never change AppId: an update finds the installed W10Wheel.NET by it
AppId={{F1260EE4-FF4C-4B52-90C8-0B4B3CF01695}
AppName=W10Wheel.NET
AppVersion={#AppVersion}
AppVerName=W10Wheel.NET {#AppVersion}
AppPublisher=Yuki Ono
AppPublisherURL=https://github.com/ykon/w10wheel.net
AppSupportURL=https://github.com/ykon/w10wheel.net/issues
AppUpdatesURL=https://github.com/ykon/w10wheel.net/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\W10Wheel.NET
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=W10Wheel.NET-{#AppVersion}-setup
SetupIconFile=..\W10Wheel\icon\AppIcon.ico
UninstallDisplayIcon={app}\W10Wheel.exe
UninstallDisplayName=W10Wheel.NET
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
; W10Wheel does not register itself for a restart: started again by the last page instead
RestartApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"

[CustomMessages]
en.RestartPending=A change to the files of W10Wheel.NET is waiting for Windows to restart (a file was in use). Please restart Windows, then run this again.
ja.RestartPending=W10Wheel.NET のファイルの変更が Windows の再起動待ちになっています (使用中のファイルがありました)。Windows を再起動してから、もう一度実行してください。

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; A W10Wheel.exe still held after ExitW10Wheel and the Restart Manager (e.g. running in another
; user's session, or not closed on the user's choice) is replaced, or deleted, at the next restart
; (restartreplace, uninsrestartdelete), as Setup then offers, instead of an error. Until then,
; Setup and the uninstaller ask for the restart first (IsRestartPending).
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete

[InstallDelete]
; The documents installed by the versions before the documentation was moved to GitHub
Type: files; Name: "{app}\Readme.ja.txt"
Type: files; Name: "{app}\AccelTable.txt"

[Icons]
Name: "{autoprograms}\W10Wheel.NET"; Filename: "{app}\W10Wheel.exe"
Name: "{autodesktop}\W10Wheel.NET"; Filename: "{app}\W10Wheel.exe"; Tasks: desktopicon

[Run]
; postinstall: run as the user who started the setup, not as administrator
Filename: "{app}\W10Wheel.exe"; Description: "{cm:LaunchProgram,W10Wheel.NET}"; Flags: nowait postinstall skipifsilent

[Code]
// The command EXIT of W10Message (see its protocol), sent here as "W10Wheel.exe --sendExit" does,
// not by running a W10Wheel.exe as administrator: the folder of the installed one may be one that
// users can change (the folder can be chosen), and on the first install there is none yet. Setup
// is a 32-bit program: the handles fit an Integer.
const
  HWND_MESSAGE = -3;
  SMTO_ABORTIFHUNG = $2;
  SMTO_ERRORONEXIT = $20;
  SYNCHRONIZE = $100000;
  WAIT_OBJECT_0 = 0;
  W10_MESSAGE_EXIT = $0FC8C5BC;
  SEND_TIMEOUT_MS = 5000;
  EXIT_WAIT_MS = 5000;

// WindowName: 0 (NULL), any title
function FindWindowEx(Parent, ChildAfter: Integer; ClassName: String; WindowName: Integer): Integer;
external 'FindWindowExW@user32.dll stdcall';
function RegisterWindowMessage(Name: String): Cardinal;
external 'RegisterWindowMessageW@user32.dll stdcall';
function SendMessageTimeout(Wnd: Integer; Msg: Cardinal; WParam, LParam: Integer; Flags, Timeout: Cardinal; var MsgResult: Cardinal): Integer;
external 'SendMessageTimeoutW@user32.dll stdcall';
function GetWindowThreadProcessId(Wnd: Integer; var ProcessId: Cardinal): Cardinal;
external 'GetWindowThreadProcessId@user32.dll stdcall';
function OpenProcess(Access: Cardinal; InheritHandle: Integer; ProcessId: Cardinal): Integer;
external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: Integer; Milliseconds: Cardinal): Cardinal;
external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: Integer): Integer;
external 'CloseHandle@kernel32.dll stdcall';

// Every W10Wheel running in this session (the zip too) is asked to exit, and waited for: one
// running holds its W10Wheel.exe, and the one started by the last page would find it running
procedure ExitW10Wheel();
var
  Msg, ProcessId, MsgResult: Cardinal;
  Windows: array of Integer;
  Wnd, Process, I, N: Integer;
begin
  Msg := RegisterWindowMessage('W10Wheel.Command');
  if Msg = 0 then
    Exit;
  // All found before any is sent to: a window destroyed by the command would end the search
  N := 0;
  Wnd := FindWindowEx(HWND_MESSAGE, 0, 'W10Wheel.Command', 0);
  while Wnd <> 0 do
  begin
    SetArrayLength(Windows, N + 1);
    Windows[N] := Wnd;
    N := N + 1;
    Wnd := FindWindowEx(HWND_MESSAGE, Wnd, 'W10Wheel.Command', 0);
  end;
  for I := 0 to N - 1 do
  begin
    // Its process opened before: not another one given its ID after it has ended
    Process := 0;
    if GetWindowThreadProcessId(Windows[I], ProcessId) <> 0 then
      Process := OpenProcess(SYNCHRONIZE, 0, ProcessId);
    MsgResult := 0;
    if (SendMessageTimeout(Windows[I], Msg, W10_MESSAGE_EXIT, 0, SMTO_ABORTIFHUNG or SMTO_ERRORONEXIT,
                           SEND_TIMEOUT_MS, MsgResult) <> 0) and (MsgResult = 1) then
    begin
      Log('A W10Wheel was asked to exit');
      // Taken: it exits on its UI thread (the hooks removed first), not at once
      if Process <> 0 then
      begin
        if WaitForSingleObject(Process, EXIT_WAIT_MS) <> WAIT_OBJECT_0 then
          Log('The W10Wheel asked to exit has not ended in time');
      end
      else
        Sleep(2000);
    end;
    if Process <> 0 then
      CloseHandle(Process);
  end;
end;

// Whether a file operation waiting for the restart of Windows is on a file of the folder Dir, in
// Operations: the value of PendingFileRenameOperations (from MoveFileEx: pairs of a source and a
// destination, separated by #0, the paths after "\??\", none for a deletion). Before "\??\", marks:
// "!" for a destination to replace, "*1" or "*2" (whether the file or the path exists, as Inno
// Setup reads them in EnumFileReplaceOperationsFilenames), both on a replaced W10Wheel.exe
// ("*1!\??\C:\...", seen in Windows Sandbox)
function TouchesDir(Operations, Dir: String): Boolean;
var
  Path, Prefix: String;
  P: Integer;
begin
  Result := False;
  Prefix := AddBackslash(Dir);
  Operations := Operations + #0;
  while Operations <> '' do
  begin
    P := Pos(#0, Operations);
    Path := Copy(Operations, 1, P - 1);
    Delete(Operations, 1, P);
    // The marks in any order and number
    while (Copy(Path, 1, 1) = '!') or (Copy(Path, 1, 2) = '*1') or (Copy(Path, 1, 2) = '*2') do
      if Copy(Path, 1, 1) = '!' then
        Delete(Path, 1, 1)
      else
        Delete(Path, 1, 2);
    if Copy(Path, 1, 4) = '\??\' then
      Delete(Path, 1, 4);
    if CompareText(Copy(Path, 1, Length(Prefix)), Prefix) = 0 then
    begin
      Log('Waiting for the restart of Windows: ' + Path);
      Result := True;
      Exit;
    end;
  end;
end;

// Whether a file of the installed folder waits for the restart of Windows: replaced
// (restartreplace: an update while W10Wheel.exe was held) or deleted (uninsrestartdelete).
// Uninstalling then would let the restart bring back W10Wheel.exe, its uninstaller gone; installing
// would let it put back the older file over the new one, or delete it. Windows also uses
// PendingFileRenameOperations2 (e.g. for its updates).
function IsRestartPending(): Boolean;
var
  Operations, Dir: String;
begin
  Result := False;
  Dir := ExpandConstant('{app}');
  if RegQueryMultiStringValue(HKLM, 'SYSTEM\CurrentControlSet\Control\Session Manager',
                              'PendingFileRenameOperations', Operations) then
    Result := TouchesDir(Operations, Dir);
  if not Result then
    if RegQueryMultiStringValue(HKLM, 'SYSTEM\CurrentControlSet\Control\Session Manager',
                                'PendingFileRenameOperations2', Operations) then
      Result := TouchesDir(Operations, Dir);
end;

// Stopped, with the restart offered on the page (NeedsRestart), if the restart is pending
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if IsRestartPending() then
  begin
    NeedsRestart := True;
    Result := CustomMessage('RestartPending');
    Exit;
  end;
  ExitW10Wheel();
  Result := '';
end;

// Not started if the restart is pending: asked first
function InitializeUninstall(): Boolean;
begin
  Result := not IsRestartPending();
  if not Result then
    SuppressibleMsgBox(CustomMessage('RestartPending'), mbError, MB_OK, IDOK);
end;

// Whether a task runs the W10Wheel.exe being uninstalled (one of its exec actions)
function RunsExe(Task: Variant; ExePath: String): Boolean;
var
  Actions: Variant;
  Path: String;
  I: Integer;
begin
  Result := False;
  Actions := Task.Definition.Actions;
  for I := 1 to Actions.Count do
  begin
    // Only an exec action has a Path (Type, a reserved word in Pascal, cannot be read)
    try
      Path := Actions.Item(I).Path;
      Path := RemoveQuotes(Trim(Path));
    except
      Path := '';
    end;
    if CompareText(Path, ExePath) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

// The auto starts registered by W10Wheel (AutoStart: the task "W10Wheel-<SID>" in the root folder
// of Task Scheduler, one per user) for the W10Wheel.exe being uninstalled: they would run nothing
// once it is gone. Those of every user: the uninstaller runs as administrator. Other tasks (made by
// hand, or for another W10Wheel.exe) are left as they are.
// None is a reason to stop the uninstall: the user can delete them in Task Scheduler. Each task is
// read and deleted on its own, as AutoStart.findTasks reads them: one that cannot be (e.g. broken,
// or another program's with restricted access) does not keep the others from being deleted.
procedure DeleteAutoStartTasks();
var
  Service, Folder, Tasks, Task: Variant;
  Names: TArrayOfString;
  Name, ExePath: String;
  Read: Boolean;
  I, Count, N: Integer;
begin
  // AddBackslash: {app} ends with one when installed in the root of a drive
  ExePath := AddBackslash(ExpandConstant('{app}')) + 'W10Wheel.exe';
  Read := False;
  try
    Service := CreateOleObject('Schedule.Service');
    Service.Connect();
    Folder := Service.GetFolder('\');
    // TASK_ENUM_HIDDEN: hidden tasks too
    Tasks := Folder.GetTasks(1);
    Count := Tasks.Count;
    Read := True;
  except
    Log('The tasks were not read: ' + GetExceptionMessage);
  end;
  if not Read then
    Exit;
  N := 0;
  // Collected first: deleting while going through the collection would change it
  for I := 1 to Count do
  begin
    try
      Task := Tasks.Item(I);
      Name := Task.Name;
      // In any case: Task Scheduler ignores the case of the names
      if CompareText(Copy(Name, 1, Length('W10Wheel-')), 'W10Wheel-') = 0 then
        if RunsExe(Task, ExePath) then
        begin
          SetArrayLength(Names, N + 1);
          Names[N] := Name;
          N := N + 1;
        end;
    except
      Log(Format('The task %d was not read: %s', [I, GetExceptionMessage]));
    end;
  end;
  for I := 0 to N - 1 do
  begin
    try
      Folder.DeleteTask(Names[I], 0);
      Log('Deleted the auto start task ' + Names[I]);
    except
      Log('The auto start task ' + Names[I] + ' was not deleted: ' + GetExceptionMessage);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    ExitW10Wheel();
    DeleteAutoStartTasks();
  end;
end;
