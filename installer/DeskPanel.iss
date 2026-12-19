#define MyAppName "DeskPanel"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "DeskPanel"
#define MyAppExeName "DeskPanel.Agent.exe"

[Setup]
AppId={{8F3C1A72-6B54-4E19-9C2A-7D5E8B1F4A60}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\DeskPanel
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=DeskPanel-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=DeskPanel.ico
CloseApplications=yes
RestartIfNeededByRun=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked
Name: "firewall"; Description: "Allow phones on private networks to connect (TCP port 8766)"; GroupDescription: "Network:"; Flags: checkedonce

[Files]
Source: "..\artifacts\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\android\app-release.apk"; DestDir: "{app}\android"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{group}\DeskPanel"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\DeskPanel Settings"; Filename: "http://127.0.0.1:8765/"
Name: "{group}\Uninstall DeskPanel"; Filename: "{uninstallexe}"
Name: "{autodesktop}\DeskPanel"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "netsh"; Parameters: "advfirewall firewall delete rule name=""DeskPanel LAN 8766"""; Flags: runhidden; Tasks: firewall
Filename: "netsh"; Parameters: "advfirewall firewall add rule name=""DeskPanel LAN 8766"" dir=in action=allow protocol=TCP localport=8766 profile=private program=""{app}\{#MyAppExeName}"""; Flags: runhidden; Tasks: firewall
Filename: "{app}\{#MyAppExeName}"; Description: "Launch DeskPanel"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "netsh"; Parameters: "advfirewall firewall delete rule name=""DeskPanel LAN 8766"""; Flags: runhidden; RunOnceId: "RemoveDeskPanelFirewall"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
