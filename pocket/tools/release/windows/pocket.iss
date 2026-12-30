; Savefile Pocket's Windows installer (Inno Setup 6), built by .github/workflows/pocket.yml:
;   ISCC /DAppVersion=0.1.0-test.30 /DSourceDir=<SavefilePocket folder> /DOutputDir=<dir> pocket.iss
;
; Always for the current user, so no administrator is needed and the app can update itself in place.
; The AppId must never change: updates and ServiceLink.Desktop.cs (the version shown in Windows'
; list of apps) find the install by it.
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef NumVersion
  #define NumVersion "0.0.0"
#endif

[Setup]
AppId={{3C0F6B52-8A17-4D0E-B7C4-91E5A2D6F038}
AppName=Savefile Pocket
AppVersion={#AppVersion}
AppVerName=Savefile Pocket {#AppVersion}
AppPublisher=TheRoben
AppPublisherURL=https://github.com/TheRoben-Dev/Cnema
VersionInfoVersion={#NumVersion}
VersionInfoProductName=Savefile Pocket
VersionInfoDescription=Savefile Pocket installer
DefaultDirName={localappdata}\Programs\SavefilePocket
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=SavefilePocket-windows-x64-setup
SetupIconFile=..\..\..\src\Pocket.App\icon.ico
UninstallDisplayIcon={app}\SavefilePocket.exe
UninstallDisplayName=Savefile Pocket
; Outside the app folder: an update in the app swaps every file in there, and would take the uninstaller along.
UninstallFilesDir={localappdata}\Programs\SavefilePocket.uninstall
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
#if FileExists(AddBackslash(CompilerPath) + "Languages\Swedish.isl")
Name: "swedish"; MessagesFile: "compiler:Languages\Swedish.isl"
#endif

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; The app's own folders, cleared so that an older version leaves nothing behind.
Type: filesandordirs; Name: "{app}\data_*"
Type: filesandordirs; Name: "{app}\tools"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Savefile Pocket"; Filename: "{app}\SavefilePocket.exe"; Comment: "Some saves you never overwrite."
Name: "{autodesktop}\Savefile Pocket"; Filename: "{app}\SavefilePocket.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\SavefilePocket.exe"; Description: "{cm:LaunchProgram,Savefile Pocket}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Desktop Savefile lets go of Pocket's buttons and shortcuts.
Filename: "{app}\SavefilePocket.exe"; Parameters: "--headless -- --forget"; Flags: runhidden; RunOnceId: "Forget"

[UninstallDelete]
; Files that an update in the app brought are not in the installer's own list. Clips, screenshots and
; settings are elsewhere and stay.
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{app}.previous"
