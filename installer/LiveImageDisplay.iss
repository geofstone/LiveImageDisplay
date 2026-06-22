; Inno Setup script for Live Image Display
; ---------------------------------------------------------------------------
; Packages the self-contained, single-file published EXE (no .NET required on
; the target PC). Build the payload first:
;
;   dotnet publish -c Release -r win-x64 --self-contained true ^
;     -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
;     -p:EnableCompressionInSingleFile=true
;
; then compile this script with Inno Setup 6:
;
;   "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\LiveImageDisplay.iss
;
; Output: installer\Output\LiveImageDisplay-Setup-<version>.exe
; ---------------------------------------------------------------------------

#define MyAppName "Live Image Display"
#define MyAppVersion "1.1.0"
#define MyAppPublisher "Live Image Display"
#define MyAppExeName "LiveImageDisplay.exe"
; Path to the published single-file EXE, relative to this script.
#define MyAppSource "..\bin\Release\net8.0-windows\win-x64\publish"

[Setup]
; A stable, unique ID for this product (do not reuse for other apps).
AppId={{B7E3F2A1-9C4D-4E6F-8A1B-2D3C4E5F6A7B}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion={#MyAppVersion}

DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#MyAppExeName}

; Self-contained build is x64; install into the 64-bit Program Files.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

; Installing into Program Files and adding a firewall rule both need admin.
PrivilegesRequired=admin

OutputDir=Output
OutputBaseFilename=LiveImageDisplay-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; Icon for Setup.exe itself (shortcuts use the app EXE's embedded icon).
SetupIconFile=..\icon.ico

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "firewall"; Description: "Allow camera connections through Windows Firewall (recommended)"; GroupDescription: "Network:"

[Files]
Source: "{#MyAppSource}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; Program-scoped inbound firewall rule: covers the FTP control port AND the
; passive data ports without having to enumerate them. Private/Domain only.
Filename: "{sys}\netsh.exe"; \
    Parameters: "advfirewall firewall add rule name=""{#MyAppName}"" dir=in action=allow program=""{app}\{#MyAppExeName}"" enable=yes profile=private,domain"; \
    Flags: runhidden; Tasks: firewall; StatusMsg: "Adding Windows Firewall rule..."
; Offer to launch after install.
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Remove the firewall rule on uninstall (harmless if it wasn't added).
Filename: "{sys}\netsh.exe"; \
    Parameters: "advfirewall firewall delete rule name=""{#MyAppName}"""; \
    Flags: runhidden; RunOnceId: "DelFirewallRule"

; Note: user settings and received photos live under %APPDATA%\LiveImageDisplay
; and the chosen base folder respectively; they are intentionally left in place
; on uninstall.
