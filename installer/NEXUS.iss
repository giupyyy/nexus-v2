; NEXUS installer (Inno Setup 6).
; Builds dist\NEXUS-Setup-<version>.exe from publish\NEXUS.
; Creates a Start Menu entry (default) and an optional desktop shortcut.
; User data in %LOCALAPPDATA%\NEXUS is never removed by the uninstaller.

#ifndef MyAppVersion
  #define MyAppVersion "0.2.0"
#endif

#define MyAppName "NEXUS"
#define MyAppPublisher "NEXUS"
#define MyAppExeName "NEXUS.exe"
#define MyAppURL "https://github.com/giupyyy/nexus-v2"

[Setup]
AppId={{8B6F3E2B-5E44-4D3A-9D2A-7E5B9C4F1A21}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\NEXUS
DefaultGroupName=NEXUS
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\dist
OutputBaseFilename=NEXUS-Setup-{#MyAppVersion}
SetupIconFile=..\src\Nexus.App\Assets\nexus.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
VersionInfoProductName={#MyAppName}
VersionInfoVersion={#MyAppVersion}.0.0

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startmenu"; Description: "Create a &Start Menu shortcut"; GroupDescription: "Start Menu:"; Flags: checkedonce
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "..\publish\NEXUS\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\NEXUS"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: startmenu
Name: "{group}\Uninstall NEXUS"; Filename: "{uninstallexe}"; Tasks: startmenu
Name: "{autodesktop}\NEXUS"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch NEXUS"; Flags: nowait postinstall skipifsilent
