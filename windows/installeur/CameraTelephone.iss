#ifndef Version
  #define Version "1.0.0"
#endif

[Setup]
AppId={{C2A5E0D1-6B7F-4C39-9E84-1F0D7A35B6E2}
AppName=Caméra Téléphone
AppVersion={#Version}
AppPublisher=sergi242
DefaultDirName={autopf}\Camera Telephone
DisableProgramGroupPage=yes
; La webcam virtuelle doit être enregistrée pour toutes les applis : droits administrateur.
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\build
OutputBaseFilename=CameraTelephone-Setup
SetupIconFile=..\CameraTelephone\app.ico
UninstallDisplayIcon={app}\CameraTelephone.exe
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=yes

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "bureau"; Description: "{cm:CreateDesktopIcon}"

[Files]
Source: "..\build\app\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "..\build\softcam\x64\softcam.dll"; DestDir: "{app}"; Flags: ignoreversion regserver 64bit restartreplace uninsrestartdelete
Source: "..\build\softcam\x86\softcam.dll"; DestDir: "{app}\x86"; Flags: ignoreversion regserver 32bit restartreplace uninsrestartdelete
Source: "..\build\softcam\LICENCE-softcam.txt"; DestDir: "{app}"

[Icons]
Name: "{autoprograms}\Caméra Téléphone"; Filename: "{app}\CameraTelephone.exe"
Name: "{autodesktop}\Caméra Téléphone"; Filename: "{app}\CameraTelephone.exe"; Tasks: bureau

[Run]
Filename: "{app}\CameraTelephone.exe"; Description: "{cm:LaunchProgram,Caméra Téléphone}"; Flags: nowait postinstall skipifsilent
