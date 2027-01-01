#define MyAppName "VisorTray"
#ifndef MyAppVersion
  #define MyAppVersion "0.3.0"
#endif
#define MyAppPublisher "Brackley Dev"
#define MyAppURL "https://github.com/nova-jb-dev/VisorTray"
#define MyAppExeName "VisorTray.exe"

[Setup]
AppId={{6E4C9A1D-2B7F-4D8A-9E3B-81C4A5F2D90E}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}.0
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\publish\installer
OutputBaseFilename=VisorTray-Setup
SetupIconFile=..\src\VisorTray\Assets\VisorTray.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
AppMutex=VisorTray_SingleInstance_Mutex
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startup"; Description: "Launch {#MyAppName} automatically on Windows startup"; GroupDescription: "Startup:"

[InstallDelete]
; Remove old program binaries before installing the new version without touching user files or data directories
Type: files; Name: "{app}\{#MyAppExeName}"
Type: files; Name: "{app}\*.pdb"

[Files]
Source: "..\publish\win-x64\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "VisorTray"; ValueData: """{app}\{#MyAppExeName}"" --startup"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#MyAppExeName}"; Flags: nowait; Check: IsAutoUpdateMode

[Code]
function IsAutoUpdateMode(): Boolean;
begin
  Result := ExpandConstant('{param:VISORTRAY_AUTOUPDATE|0}') = '1';
end;

function InitializeSetup(): Boolean;
var
  WaitedMs: Integer;
begin
  Result := True;
  if not IsAutoUpdateMode() then
    Exit;

  { Wait up to 30 seconds for VisorTray to finish closing cleanly. Never force it closed. }
  WaitedMs := 0;
  while CheckForMutexes('VisorTray_SingleInstance_Mutex') and (WaitedMs < 30000) do
  begin
    Sleep(250);
    WaitedMs := WaitedMs + 250;
  end;

  { If still open after 30 seconds, abort cleanly without modifying anything }
  if CheckForMutexes('VisorTray_SingleInstance_Mutex') then
    Result := False;
end;
