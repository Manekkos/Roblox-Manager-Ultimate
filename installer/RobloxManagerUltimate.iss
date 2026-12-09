; Inno Setup 6 script for Roblox Manager Ultimate.
; Built by build.ps1:  ISCC /DAppVersion=1.0.0 /DPublishDir=<publish folder> /O<output folder> RobloxManagerUltimate.iss

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif

#define AppName "Roblox Manager Ultimate"
#define AppExe "RobloxManagerUltimate.exe"

[Setup]
AppId={{6F3C2B7E-8D41-4E5A-9C0B-5A1D2E7F4B90}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Roblox Manager Ultimate
DefaultDirName={autopf}\Roblox Manager Ultimate
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Per-user install by default (no administrator rights needed); the user may choose "all users".
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputBaseFilename=RobloxManagerUltimate-Setup-{#AppVersion}
SetupIconFile=..\src\RobloxManager.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
; Always ask for the language; the choice also becomes the app language (see [Registry]).
ShowLanguageDialog=yes

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Registry]
; The app reads this value at start-up (Settings > Language changes it later). Not overwritten on updates.
Root: HKCU; Subkey: "Software\RobloxManagerUltimate"; ValueType: string; ValueName: "Language"; ValueData: "es"; Languages: spanish; Flags: createvalueifdoesntexist uninsdeletevalue uninsdeletekeyifempty
Root: HKCU; Subkey: "Software\RobloxManagerUltimate"; ValueType: string; ValueName: "Language"; ValueData: "en"; Languages: english; Flags: createvalueifdoesntexist uninsdeletevalue uninsdeletekeyifempty

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; In-app update: the app runs this installer with /SILENT /RELAUNCH=1 and closes; reopen the new version afterwards.
; --restart makes the new copy wait for the old one to finish closing.
Filename: "{app}\{#AppExe}"; Parameters: "--restart"; Flags: nowait runasoriginaluser; Check: RelaunchRequested

[Code]
function RelaunchRequested: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;

// "Abrir con Windows" (Settings) adds a per-user Run value; remove it so Windows does not try to start a deleted exe.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'RobloxManagerUltimate');
end;

// User data (%LOCALAPPDATA%\RobloxManagerUltimate: database, logs, avatars) is intentionally kept on uninstall.
