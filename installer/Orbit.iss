; Orbit installer (Inno Setup 6). Build it with build-installer.ps1, which publishes the app first and passes
; AppVersion and PublishDir. The result, OrbitSetup.exe, needs nothing else on the PC: .NET is included.
;
; Installs for the current user only (no admin), to the same folder install.ps1 uses, so either can update the other.
; Tags and settings in %LOCALAPPDATA%\Orbit are never touched, not even by uninstalling.
;
; Command line extras besides Inno's own (/SILENT, /DIR=, /TASKS=, ...):
;   /NoLaunch=1   don't start Orbit after installing (for testing a copy in another folder)

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #error Run build-installer.ps1 (it passes /DPublishDir=...)
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{6F1C2B9A-3E4D-4C8B-9A51-0B7E2D4F6A13}
AppName=Orbit
AppVersion={#AppVersion}
AppVerName=Orbit {#AppVersion}
AppPublisher=Orbit
AppPublisherURL=https://github.com/RoveP/Orbit
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\Orbit
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
ChangesEnvironment=yes
CloseApplications=yes
RestartApplications=no
SetupIconFile=..\src\Orbit\app.ico
UninstallDisplayIcon={app}\Orbit.exe
UninstallDisplayName=Orbit
OutputDir={#OutputDir}
OutputBaseFilename=OrbitSetup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UsedUserAreasWarning=no

[Tasks]
Name: everything; Description: "Install &Everything, for searching this PC (installed with winget)"; Check: not EverythingInstalled
Name: explorer; Description: "Open &folders in Orbit instead of Windows Explorer (you can switch back in the ... menu in Orbit)"; Flags: unchecked
Name: startup; Description: "Start Orbit when I &sign in, so the first folder opens instantly"; Flags: unchecked
Name: path; Description: "Add the orbitx command to &PATH, for AI agents and scripts"
Name: skill; Description: "Install the orbitx skill for &Claude Code"; Check: ClaudeCodeFound

[InstallDelete]
; orbitx used to be called tagx
Type: files; Name: "{app}\tagx.*"
Type: filesandordirs; Name: "{%USERPROFILE}\.claude\skills\tagx"; Tasks: skill

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\skills\orbitx\SKILL.md"; DestDir: "{%USERPROFILE}\.claude\skills\orbitx"; Flags: ignoreversion; Tasks: skill

[UninstallDelete]
Type: dirifempty; Name: "{%USERPROFILE}\.claude\skills\orbitx"

[Icons]
Name: "{userprograms}\Orbit"; Filename: "{app}\Orbit.exe"; WorkingDir: "{app}"; Comment: "Orbit - file explorer with tags"

[Registry]
Root: HKCU; Subkey: "Environment"; ValueType: expandsz; ValueName: "Path"; ValueData: "{olddata};{app}"; Tasks: path; Check: NotOnPath
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Orbit"; ValueData: """{app}\Orbit.exe"" --background"; Tasks: startup

[Run]
; After an update: if folders were set to open in Orbit, keep that pointing here. Only for the normal install folder, so a
; test copy elsewhere never takes over.
Filename: "{app}\Orbit.exe"; Parameters: "--relink-default-explorer"; Flags: runhidden waituntilterminated; Check: IsDefaultDir
Filename: "{app}\Orbit.exe"; Parameters: "--make-default-explorer"; Flags: runhidden waituntilterminated; Tasks: explorer
Filename: "{app}\Orbit.exe"; Description: "Open Orbit"; Flags: postinstall nowait skipifsilent; Check: MayLaunch
; A silent update: start it again in the background (tray icon), as install.ps1 does.
Filename: "{app}\Orbit.exe"; Parameters: "--background"; Flags: nowait skipifnotsilent; Check: MayLaunch

[UninstallRun]
Filename: "{app}\Orbit.exe"; Parameters: "--restore-default-explorer"; Flags: runhidden waituntilterminated; RunOnceId: "RestoreExplorer"

[Messages]
FinishedLabel=Orbit is installed. It keeps running in the tray after you close its windows, like Windows Explorer.%n%nYour tags are kept in AppData\Local\Orbit.

[Code]
function IsDefaultDir: Boolean;
begin
  Result := CompareText(RemoveBackslashUnlessRoot(ExpandConstant('{app}')),
    ExpandConstant('{localappdata}\Programs\Orbit')) = 0;
end;

function MayLaunch: Boolean;
begin
  Result := ExpandConstant('{param:NoLaunch|0}') = '0';
end;

function ClaudeCodeFound: Boolean;
begin
  Result := DirExists(ExpandConstant('{%USERPROFILE}\.claude'));
end;

function EverythingInstalled: Boolean;
begin
  Result := FileExists(ExpandConstant('{commonpf64}\Everything\Everything.exe'))
    or FileExists(ExpandConstant('{commonpf32}\Everything\Everything.exe'))
    or FileExists(ExpandConstant('{localappdata}\Programs\Everything\Everything.exe'))
    or FileExists(ExpandConstant('{commonpf64}\Everything 1.5a\Everything64.exe'))
    or RegKeyExists(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\Everything')
    or RegKeyExists(HKLM32, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\Everything')
    or RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\Everything');
end;

{ ---- PATH ---- }

function PathHas(Path, Dir: string): Boolean;
begin
  Result := Pos(';' + Uppercase(Dir) + ';', ';' + Uppercase(Path) + ';') > 0;
end;

function NotOnPath: Boolean;
var
  Path: string;
begin
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Path) then Path := '';
  Result := not PathHas(Path, ExpandConstant('{app}')) and not PathHas(Path, ExpandConstant('{app}') + '\');
end;

procedure RemoveFromPath(Dir: string);
var
  Path, Part, Kept: string;
  P: Integer;
begin
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Path) then exit;
  Kept := '';
  Path := Path + ';';
  repeat
    P := Pos(';', Path);
    Part := Copy(Path, 1, P - 1);
    Delete(Path, 1, P);
    if (Part <> '') and (CompareText(RemoveBackslashUnlessRoot(Part), Dir) <> 0) then
    begin
      if Kept <> '' then Kept := Kept + ';';
      Kept := Kept + Part;
    end;
  until Path = '';
  RegWriteExpandStringValue(HKCU, 'Environment', 'Path', Kept);
end;

{ ---- closing a running Orbit ---- }

function OrbitRunningHere: Boolean;
var
  Wmi, Procs, Proc: Variant;
  I: Integer;
  Prefix, ExePath: string;
begin
  Result := False;
  Prefix := Uppercase(AddBackslash(ExpandConstant('{app}')));
  try
    Wmi := CreateOleObject('WbemScripting.SWbemLocator');
    Procs := Wmi.ConnectServer('.', 'root\CIMV2').ExecQuery(
      'SELECT ExecutablePath FROM Win32_Process WHERE Name = ''Orbit.exe'' OR Name = ''orbitx.exe''');
    for I := 0 to Procs.Count - 1 do
    begin
      Proc := Procs.ItemIndex(I);
      if not VarIsNull(Proc.ExecutablePath) then
      begin
        ExePath := Proc.ExecutablePath;
        if Pos(Prefix, Uppercase(ExePath)) = 1 then Result := True;
      end;
    end;
  except
  end;
end;

{ Asks the Orbit in the install folder to close its windows (saving open tabs) and exit, and waits up to 15 seconds. }
procedure QuitOrbit;
var
  Code, Waited: Integer;
begin
  if not FileExists(ExpandConstant('{app}\Orbit.exe')) then exit;
  if not OrbitRunningHere then exit;
  Exec(ExpandConstant('{app}\Orbit.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Waited := 0;
  while OrbitRunningHere and (Waited < 15000) do
  begin
    Sleep(300);
    Waited := Waited + 300;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  QuitOrbit;
  if OrbitRunningHere then
    Result := 'Orbit is still running. Quit it (right-click its tray icon > Quit Orbit), then click Next.'
  else
    Result := '';
end;

{ ---- Everything ---- }

procedure InstallEverything;
var
  Code: Integer;
  ErrorCode: Integer;
begin
  WizardForm.StatusLabel.Caption := 'Installing Everything with winget ...';
  if not Exec(ExpandConstant('{cmd}'),
      '/c winget install --id voidtools.Everything -e --silent --accept-package-agreements --accept-source-agreements',
      '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
  begin
    if SuppressibleMsgBox('Everything could not be installed automatically. Orbit works without it, but searching this PC needs it.'
        + #13#10#13#10 + 'Open the Everything download page?', mbConfirmation, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', 'https://www.voidtools.com/downloads/', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('everything') then InstallEverything;
end;

{ ---- uninstall ---- }

function InitializeUninstall: Boolean;
begin
  QuitOrbit;
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Run: string;
begin
  if CurUninstallStep = usUninstall then
  begin
    { "Start Orbit when I sign in", if it starts this copy }
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Orbit', Run) then
      if Pos(Uppercase(ExpandConstant('{app}\Orbit.exe')), Uppercase(Run)) > 0 then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Orbit');
  end;
  if CurUninstallStep = usPostUninstall then
    RemoveFromPath(RemoveBackslashUnlessRoot(ExpandConstant('{app}')));
end;
