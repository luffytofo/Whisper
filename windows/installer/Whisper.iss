#ifndef MyAppVersion
  #define MyAppVersion "2.0.0"
#endif

[Setup]
AppId={{8C6B4E21-7D1F-4B48-9B3C-2E5493A7D201}
AppName=Whisper
AppVersion={#MyAppVersion}
AppVerName=Whisper {#MyAppVersion}
AppPublisher=Whisper
AppPublisherURL=https://github.com/luffytofo/Whisper
AppSupportURL=https://github.com/luffytofo/Whisper/issues
DefaultDirName={localappdata}\Programs\Whisper
DefaultGroupName=Whisper
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=yes
OutputDir=..\..\dist
OutputBaseFilename=Whisper-Windows-x64-Setup
SetupIconFile=..\Whisper.App\Assets\Whisper.ico
UninstallDisplayIcon={app}\Whisper.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Languages]
#ifdef HasChineseSimplified
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
#endif
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\..\dist\win-x64\Whisper.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Whisper"; Filename: "{app}\Whisper.exe"
Name: "{autodesktop}\Whisper"; Filename: "{app}\Whisper.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Whisper.exe"; Description: "{cm:LaunchProgram,Whisper}"; Flags: nowait postinstall skipifsilent
