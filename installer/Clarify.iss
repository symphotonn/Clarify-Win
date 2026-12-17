; Inno Setup script for Clarify (Windows).
; Per-user install (no admin / no UAC): installs to %LocalAppData%\Programs\Clarify,
; registers a proper Add/Remove Programs entry, and on uninstall also clears the
; auto-start registry value the app creates when "Start with Windows" is enabled.
;
; Build:  iscc /DMyAppVersion=1.0.0 installer\Clarify.iss
; (or run installer\build.ps1, which publishes the app first and passes the version).

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish\v" + MyAppVersion
#endif
#ifndef OutputDir
  #define OutputDir "..\publish"
#endif

#define MyAppName "Clarify"
#define MyAppPublisher "symphotonn"
#define MyAppExeName "Clarify.exe"
#define MyAppURL "https://github.com/symphotonn/Clarify-Win"

[Setup]
; Stable AppId — keep constant across versions so upgrades replace in place.
AppId={{B7F4C2E1-9A3D-4E6B-8C12-5D7A0F3B19C4}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
VersionInfoVersion={#MyAppVersion}
WizardStyle=modern
; The app icon on the installer and in Settings > Apps.
SetupIconFile=..\Clarify\Assets\clarify.ico
UninstallDisplayIcon={app}\{#MyAppExeName}

; Per-user install: no admin rights, no UAC prompt.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={localappdata}\Programs\{#MyAppName}
DisableProgramGroupPage=yes
DefaultGroupName={#MyAppName}

; Close a running instance during install/uninstall so files aren't locked.
CloseApplications=yes
RestartApplications=no

OutputDir={#OutputDir}
OutputBaseFilename=Clarify-Windows-{#MyAppVersion}-Setup
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; The entire self-contained publish folder (exe + runtime + fr/ja/zh-Hans satellites).
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; The app writes this Run value itself when the user enables "Start with Windows".
; Don't create it here (dontcreatekey); just remove it on uninstall so nothing dangles.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "{#MyAppName}"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Wipe all user data (including the stored API key) on uninstall so a later reinstall
; starts clean with nothing persisted. {localappdata}\Clarify holds settings, history, and logs.
Type: filesandordirs; Name: "{localappdata}\{#MyAppName}"
; Best-effort cleanup of transient temp artifacts (the app deletes its own playback files,
; but mop up anything left by a crash plus the empty voice-preview folder).
Type: files; Name: "{localappdata}\Temp\clarify-tts-*.mp3"
Type: filesandordirs; Name: "{localappdata}\Temp\clarify-voice-preview"
