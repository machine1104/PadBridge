; PadBridge installer (Inno Setup 6). Build with:  .\build-installer.ps1
; The version can be overridden from the command line: ISCC /DAppVersion=1.2.3 PadBridge.iss
#define AppName "PadBridge"
#ifndef AppVersion
  #define AppVersion "2.0.0"
#endif
#define AppExe "PadBridge.exe"

[Setup]
AppId={{6F0B2D7A-5C1E-4B8A-9E43-1A2B3C4D5E6F}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=PadBridge
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\src\PadBridge\Assets\padbridge.ico
OutputDir=..\dist
OutputBaseFilename=PadBridge-Setup
Compression=lzma2/max
SolidCompression=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
DisableProgramGroupPage=yes
AppMutex=PadBridge.Unified.Singleton
CloseApplications=yes
ShowLanguageDialog=no
LanguageDetectionMethod=none

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "role_sender"; Description: "Sender - the controller is plugged into this PC (e.g. an always-on mini PC)"; GroupDescription: "Role of this PC:"; Flags: exclusive
Name: "role_receiver"; Description: "Receiver - this is the PC I play on"; GroupDescription: "Role of this PC:"; Flags: exclusive unchecked
Name: "desktopicon"; Description: "Create a Desktop shortcut"; Flags: unchecked

[Files]
Source: "..\dist\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "setup-tasks.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\PadBridge"; Filename: "{app}\{#AppExe}"; Parameters: "--mode sender"; Tasks: role_sender
Name: "{autoprograms}\PadBridge"; Filename: "{app}\{#AppExe}"; Parameters: "--mode receiver"; Tasks: role_receiver
Name: "{autodesktop}\PadBridge"; Filename: "{app}\{#AppExe}"; Parameters: "--mode sender"; Tasks: desktopicon and role_sender
Name: "{autodesktop}\PadBridge"; Filename: "{app}\{#AppExe}"; Parameters: "--mode receiver"; Tasks: desktopicon and role_receiver

[Run]
; Firewall: allow inbound connections (Receiver: TCP 47801, UDP 47800; Sender: UDP discovery 47802)
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""PadBridge"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""PadBridge"" dir=in action=allow program=""{app}\{#AppExe}"" profile=private,domain enable=yes"; Flags: runhidden
; Scheduled task for the chosen role
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\setup-tasks.ps1"" -Role sender -Exe ""{app}\{#AppExe}"""; Flags: runhidden; Tasks: role_sender; StatusMsg: "Configuring Sender auto-start..."
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\setup-tasks.ps1"" -Role receiver -Exe ""{app}\{#AppExe}"" -User ""{computername}\{username}"""; Flags: runhidden; Tasks: role_receiver; StatusMsg: "Configuring Receiver auto-start..."
Filename: "{app}\{#AppExe}"; Parameters: "--mode sender"; Description: "Launch PadBridge"; Flags: nowait postinstall skipifsilent; Tasks: role_sender
Filename: "{app}\{#AppExe}"; Parameters: "--mode receiver"; Description: "Launch PadBridge"; Flags: nowait postinstall skipifsilent; Tasks: role_receiver

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\setup-tasks.ps1"" -Role remove"; Flags: runhidden; RunOnceId: "RemoveTasks"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""PadBridge"""; Flags: runhidden; RunOnceId: "RemoveFirewall"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#AppExe}"; Flags: runhidden; RunOnceId: "KillApp"

[Code]
// Before overwriting the exe, stop any running background Sender (SYSTEM scheduled task).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var R: Integer;
begin
  Exec(ExpandConstant('{sys}\schtasks.exe'), '/End /TN "PadBridge Sender"', '', SW_HIDE, ewWaitUntilTerminated, R);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, R);
  Result := '';
end;
