; The installer of W10Wheel.NET (Inno Setup 6), built by build/package.ps1:
;   ISCC.exe /DAppVersion=<version> /DSourceDir=<folder> /DOutputDir=<folder> build\W10Wheel.iss
; SourceDir: the folder packaged into the self-contained zip (W10Wheel.exe with the documents), so
; that the installer and the zip hold the same files.
; Writes W10Wheel.NET-<version>-setup.exe to OutputDir.
;
; - Installed for all users in Program Files: an auto start as administrator (General page of the
;   settings dialog) is safe only from a folder users cannot change (AutoStart.isInProgramFiles).
; - The settings files (.W10Wheel.* in the user's profile) are neither installed nor removed: the
;   zip and the installed W10Wheel share them, and they stay after an uninstall.
; - An update installs over the same folder: a running W10Wheel is closed by the Restart Manager
;   (W10Wheel exits on WM_ENDSESSION with ENDSESSION_CLOSEAPP, see SessionEvents).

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

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\W10Wheel.NET"; Filename: "{app}\W10Wheel.exe"
Name: "{autodesktop}\W10Wheel.NET"; Filename: "{app}\W10Wheel.exe"; Tasks: desktopicon

[Run]
; postinstall: run as the user who started the setup, not as administrator
Filename: "{app}\W10Wheel.exe"; Description: "{cm:LaunchProgram,W10Wheel.NET}"; Flags: nowait postinstall skipifsilent

[Code]
// A running W10Wheel holds W10Wheel.exe, which the uninstaller could then delete only at the next
// restart: asked to exit first, as "W10Wheel.exe --sendExit" does (W10Message; the exit code is 0
// if a W10Wheel took it). The Restart Manager closes it for an update, but not for an uninstall.
procedure ExitW10Wheel();
var
  ExitCode: Integer;
begin
  if Exec(ExpandConstant('{app}\W10Wheel.exe'), '--sendExit', '', SW_HIDE, ewWaitUntilTerminated, ExitCode) then
    if ExitCode = 0 then
      // Taken: W10Wheel exits on its UI thread (the hooks removed first), not at once
      Sleep(2000);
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
      Path := RemoveQuotes(Actions.Item(I).Path);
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
procedure DeleteAutoStartTasks();
var
  Service, Folder, Tasks: Variant;
  Names: TArrayOfString;
  Name, ExePath: String;
  I, N: Integer;
begin
  ExePath := ExpandConstant('{app}\W10Wheel.exe');
  try
    Service := CreateOleObject('Schedule.Service');
    Service.Connect();
    Folder := Service.GetFolder('\');
    // TASK_ENUM_HIDDEN: hidden tasks too
    Tasks := Folder.GetTasks(1);
    N := 0;
    // Collected first: deleting while going through the collection would change it
    for I := 1 to Tasks.Count do
    begin
      Name := Tasks.Item(I).Name;
      if Pos('W10Wheel-', Name) = 1 then
        if RunsExe(Tasks.Item(I), ExePath) then
        begin
          SetArrayLength(Names, N + 1);
          Names[N] := Name;
          N := N + 1;
        end;
    end;
    for I := 0 to N - 1 do
    begin
      Log('Deleting the auto start task ' + Names[I]);
      Folder.DeleteTask(Names[I], 0);
    end;
  except
    // Not a reason to stop the uninstall: the user can delete it in Task Scheduler
    Log('The auto start tasks were not deleted: ' + GetExceptionMessage);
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
