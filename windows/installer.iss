; Nebula for Windows: per-user installer, no admin rights needed.
#define AppVersion GetEnv("NEBULA_VERSION")
#if AppVersion == ""
  #define AppVersion "1.0"
#endif

[Setup]
AppId={{6C1B1E2A-4E42-4C55-9A1E-4E6562756C61}
AppName=Nebula
AppVersion={#AppVersion}
AppPublisher=Alfonso Verde
DefaultDirName={localappdata}\Programs\Nebula
DefaultGroupName=Nebula
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
OutputDir=..\build
OutputBaseFilename=NebulaSetup
SetupIconFile=Nebula\nebula.ico
UninstallDisplayIcon={app}\Nebula.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=force

[Languages]
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "pt"; MessagesFile: "compiler:Languages\Portuguese.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"

[Files]
Source: "..\build\win\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Nebula"; Filename: "{app}\Nebula.exe"

[Run]
Filename: "{app}\Nebula.exe"; Flags: nowait postinstall

[UninstallRun]
Filename: "{cmd}"; Parameters: "/c taskkill /im Nebula.exe /f"; Flags: runhidden; RunOnceId: "KillNebula"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "Nebula"; Flags: uninsdeletevalue dontcreatekey
Root: HKCU; Subkey: "Software\Classes\*\shell\Nebula"; Flags: uninsdeletekey dontcreatekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Nebula"; Flags: uninsdeletekey dontcreatekey
