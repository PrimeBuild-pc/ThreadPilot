; ThreadPilot Installer Script for Inno Setup
; Copyright (C) 2025 Prime Build

#define MyAppName "ThreadPilot"
#define MyAppPublisher "Prime Build"
#define MyAppURL "https://github.com/PrimeBuild-pc/ThreadPilot"
#define MyAppExeName "ThreadPilot.exe"

#ifndef MyWizardStyle
	#define MyWizardStyle "modern dynamic windows11"
#endif

#ifndef MyAppVersion
	#define MyAppVersion "1.11.0"
#endif

#ifndef MyAppSourceDir
	#define MyAppSourceDir "..\\artifacts\\release\\singlefile"
#endif

[Setup]
AppId={{E8F7A3B2-5C4D-4E6F-8A9B-1C2D3E4F5A6B}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoProductTextVersion={#MyAppVersion}
AppVerName={#MyAppName}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=..\LICENSE
PrivilegesRequired=admin
OutputDir=..\artifacts\release\installer
OutputBaseFilename=ThreadPilot_v{#MyAppVersion}_Setup
SetupIconFile=..\assets\icons\ico.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle={#MyWizardStyle}
ArchitecturesInstallIn64BitMode=x64compatible
ArchitecturesAllowed=x64compatible
MinVersion=10.0.17763
UninstallDisplayIcon={app}\{#MyAppExeName}
; Replace the legacy uninstall log, which contained unconditional recursive AppData deletion.
UninstallLogMode=overwrite
DisableReadyPage=yes
; Always Program Files: ThreadPilot runs elevated, and only there can a non-admin program not replace it.
; Installs in another folder move here on upgrade (see MovePreviousInstall below).
DisableDirPage=yes
UsePreviousAppDir=no
; tp.exe on the PATH: running shells pick it up after a restart, new ones at once.
ChangesEnvironment=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
; New name: Inno reuses an old task choice on upgrade, and before 1.9.5 this task was unchecked by default.
Name: "desktopshortcut"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "addtopath"; Description: "Add the tp command to the PATH"; GroupDescription: "Command line:"

[Files]
Source: "{#MyAppSourceDir}\ThreadPilot.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#MyAppSourceDir}\tp.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#MyAppSourceDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#MyAppSourceDir}\*.pdb"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopshortcut

; Normal/package-manager installs stay unattended. In-app updates opt in through
; /THREADPILOTUPDATE=1 and relaunch ThreadPilot after the replacement completes.
[Run]
; Always, and before the app opens: the scheduled tasks of versions up to 1.11.0 are replaced without waiting for the
; user to open ThreadPilot. It does nothing when there are none.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--migrate-tasks"; Flags: runhidden waituntilterminated
Filename: "{app}\{#MyAppExeName}"; Flags: nowait; Check: IsThreadPilotUpdate
; First install by hand: open the window at the end (checked box on the last page). Silent installs are left alone.
; runascurrentuser: with the rights the user just gave Setup, so no second UAC prompt.
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent runascurrentuser; Check: not IsThreadPilotUpdate

; ThreadPilot registers its notification identity itself at runtime; uninstall only removes it.
[Registry]
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\PrimeBuild.ThreadPilot"; Flags: uninsdeletekey dontcreatekey
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Control\Session Manager\Environment"; ValueType: expandsz; ValueName: "Path"; ValueData: "{olddata};{app}"; Tasks: addtopath; Check: NeedsAddPath(ExpandConstant('{app}'))

[UninstallDelete]
Type: dirifempty; Name: "{app}"

[Code]
const
  LegacyBetaUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{A2A4C8B5-4A9A-4B1B-93F4-5F8B1C7E8C2A}_is1';
  LegacyBetaDisplayName = 'ThreadPilot 0.1.0-beta';
  CurrentUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{E8F7A3B2-5C4D-4E6F-8A9B-1C2D3E4F5A6B}_is1';

var
  PreviousInstallDir: string;

function IsLegacyThreadPilotInstallPath(InstallLocation: string): Boolean;
var
  NormalizedLocation: string;
  ExpectedInstallRoot: string;
begin
  NormalizedLocation := Lowercase(RemoveBackslashUnlessRoot(RemoveQuotes(InstallLocation)));
  ExpectedInstallRoot := Lowercase(RemoveBackslashUnlessRoot(ExpandConstant('{autopf}\ThreadPilot')));
  Result := (NormalizedLocation = ExpectedInstallRoot);
end;

procedure DeleteLegacyBetaUninstallEntry(RootKey: Integer);
var
  DisplayName: string;
  InstallLocation: string;
begin
  if RegQueryStringValue(RootKey, LegacyBetaUninstallKey, 'DisplayName', DisplayName) and
     RegQueryStringValue(RootKey, LegacyBetaUninstallKey, 'InstallLocation', InstallLocation) and
     (DisplayName = LegacyBetaDisplayName) and
     IsLegacyThreadPilotInstallPath(InstallLocation) then
  begin
    RegDeleteKeyIncludingSubkeys(RootKey, LegacyBetaUninstallKey);
  end;
end;

function InitializeSetup(): Boolean;
begin
  DeleteLegacyBetaUninstallEntry(HKLM);
  DeleteLegacyBetaUninstallEntry(HKCU);
  if not RegQueryStringValue(HKLM, CurrentUninstallKey, 'InstallLocation', PreviousInstallDir) then
    PreviousInstallDir := '';
  Result := True;
end;

function GetFileAttributes(lpFileName: string): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

// True when the folder or any folder above it is a junction/symlink (or unreadable).
function HasReparsePointOnPath(Dir: string): Boolean;
var
  Attributes: Cardinal;
  Parent: string;
begin
  Result := True;
  while True do
  begin
    Attributes := GetFileAttributes(Dir);
    if (Attributes = $FFFFFFFF) or ((Attributes and $400) <> 0) then
      exit;
    Parent := ExtractFileDir(Dir);
    if (Parent = '') or (Length(Parent) >= Length(Dir)) then
      break;
    Dir := Parent;
  end;
  Result := False;
end;

// An earlier install in another folder: remove only the program files ThreadPilot put there.
// The old uninstaller is not run because it also deletes the user's settings in AppData.
procedure MovePreviousInstall();
var
  OldDir: string;
begin
  OldDir := RemoveBackslashUnlessRoot(RemoveQuotes(PreviousInstallDir));
  if (OldDir = '') or (CompareText(OldDir, RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) = 0) or
     not FileExists(AddBackslash(OldDir) + '{#MyAppExeName}') then
    exit;

  // The old folder may be user-writable: if it was swapped for a junction, admin deletes would land elsewhere.
  if HasReparsePointOnPath(OldDir) then
    exit;

  // A copy that is still closing (in-app update) holds the exe for a moment.
  DelayDeleteFile(AddBackslash(OldDir) + '{#MyAppExeName}', 40);
  if FileExists(AddBackslash(OldDir) + '{#MyAppExeName}') then
    exit;

  DeleteFile(AddBackslash(OldDir) + 'ThreadPilot.pdb');
  DeleteFile(AddBackslash(OldDir) + 'D3DCompiler_47_cor3.dll');
  DeleteFile(AddBackslash(OldDir) + 'PenImc_cor3.dll');
  DeleteFile(AddBackslash(OldDir) + 'PresentationNative_cor3.dll');
  DeleteFile(AddBackslash(OldDir) + 'vcruntime140_cor3.dll');
  DeleteFile(AddBackslash(OldDir) + 'wpfgfx_cor3.dll');
  DeleteFile(AddBackslash(OldDir) + 'unins000.exe');
  DeleteFile(AddBackslash(OldDir) + 'unins000.dat');
  DeleteFile(AddBackslash(OldDir) + 'unins000.msg');
  RemoveDir(OldDir);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    MovePreviousInstall();
end;

const
  EnvironmentKey = 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment';

// The PATH entry is the install folder itself, matched whole and case-insensitively.
function NeedsAddPath(Dir: string): Boolean;
var
  Path: string;
begin
  if not RegQueryStringValue(HKEY_LOCAL_MACHINE, EnvironmentKey, 'Path', Path) then
  begin
    Result := True;
    exit;
  end;
  Result := Pos(';' + Uppercase(Dir) + ';', ';' + Uppercase(Path) + ';') = 0;
end;

procedure RemoveFromPath(Dir: string);
var
  Path: string;
  P: Integer;
begin
  if not RegQueryStringValue(HKEY_LOCAL_MACHINE, EnvironmentKey, 'Path', Path) then
    exit;
  Path := ';' + Path + ';';
  P := Pos(';' + Uppercase(Dir) + ';', Uppercase(Path));
  if P = 0 then
    exit;
  Delete(Path, P, Length(Dir) + 1);
  Path := Copy(Path, 2, Length(Path) - 2);
  RegWriteExpandStringValue(HKEY_LOCAL_MACHINE, EnvironmentKey, 'Path', Path);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Parameters: string;
  ExitCode: Integer;
begin
  if CurUninstallStep = usPostUninstall then
    RemoveFromPath(ExpandConstant('{app}'));

  if CurUninstallStep <> usUninstall then
    exit;

  Parameters := '--prepare-uninstall';
  if UninstallSilent then
  begin
    Parameters := Parameters + ' --silent';
    if ExpandConstant('{param:PURGEDATA|1}') = '0' then
      Parameters := Parameters + ' --keep-data';
    if ExpandConstant('{param:RESTOREWINDOWS|1}') = '0' then
      Parameters := Parameters + ' --keep-windows-changes';
  end;

  Log('ThreadPilot cleanup options: ' + Parameters);
  if not Exec(ExpandConstant('{app}\{#MyAppExeName}'), Parameters, ExpandConstant('{app}'),
      SW_SHOWNORMAL, ewWaitUntilTerminated, ExitCode) then
    RaiseException('Could not start ThreadPilot cleanup.');
  Log(Format('ThreadPilot cleanup exit code: %d. Silent residual reports are in Windows Temp\ThreadPilot-uninstall-*.', [ExitCode]));
  if (ExitCode <> 0) and (ExitCode <> 1) then
    Abort;
end;

function IsThreadPilotUpdate(): Boolean;
begin
  Result := CompareText(ExpandConstant('{param:THREADPILOTUPDATE|0}'), '1') = 0;
end;
