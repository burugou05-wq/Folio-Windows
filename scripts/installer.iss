#ifndef MyAppVersion
  #define MyAppVersion "1.0.2"
#endif

[Setup]
AppId={{8F93A6D2-5B2F-4F92-9A0A-8F6D7249B112}
AppName=Folio
AppVersion={#MyAppVersion}
AppPublisher=Folio Contributors
AppPublisherURL=https://github.com/burugou05-wq/Folio-Windows
DefaultDirName={localappdata}\Programs\Folio
DefaultGroupName=Folio
AllowNoIcons=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=Folio-v{#MyAppVersion}-win-x64-setup
SetupIconFile=..\src\Folio.Windows\Assets\Folio.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\Folio.Windows.exe

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\dist\Folio-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Folio"; Filename: "{app}\Folio.Windows.exe"
Name: "{autodesktop}\Folio"; Filename: "{app}\Folio.Windows.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Folio.Windows.exe"; Description: "{cm:LaunchProgram,Folio}"; Flags: nowait postinstall skipifsilent
