; Installer for WGA Raid Hub Sync (sync #27). Built by installer/build.ps1, in CI on every
; pull request and by the release job, which attaches WGA-Raid-Hub-Sync-Setup.exe.
;
; Per-user: no admin prompt, installs under %LocalAppData%\Programs. The settings, the
; device key and the other saved data live in %LocalAppData%\WGA Raid Hub Sync, which
; neither an upgrade nor an uninstall touches.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define AppName "WGA Raid Hub Sync"
#define AppExe "WGA Raid Hub Sync.exe"

[Setup]
; Never change: it is how a new version finds the old one and installs over it.
AppId={{CC221643-A316-47BC-ABEC-BDEF2FA8934C}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=We Go Again
AppPublisherURL=https://github.com/katogaming88/WGA-Raid-Hub-Sync
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Sync may still be running (in the tray too), so setup asks for it to be quit (the mutex is
; Program.cs's one-copy-at-a-time lock) instead of failing on a locked exe.
AppMutex=Local\WGA-Raid-Hub-Sync
CloseApplications=no
SetupIconFile=..\src\Sync\Sync.ico
UninstallDisplayIcon={app}\{#AppExe}
; The name never changes, so releases/latest/download/WGA-Raid-Hub-Sync-Setup.exe is always the newest.
OutputBaseFilename=WGA-Raid-Hub-Sync-Setup
OutputDir=..\installer-out
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "..\publish\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"

[Run]
Filename: "{app}\{#AppExe}"; Description: "Open {#AppName}"; Flags: nowait postinstall skipifsilent
; Sync's own Update now runs setup silently, so it reopens Sync without the finish page.
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: IsUpdate

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'WGA Raid Hub Sync';

function IsUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/UPDATE') = 0 then
      Result := True;
end;

// Update now starts setup and then quits Sync: give it time to go before the AppMutex check.
function InitializeSetup: Boolean;
var
  Tries: Integer;
begin
  Tries := 0;
  while IsUpdate and CheckForMutexes('Local\WGA-Raid-Hub-Sync') and (Tries < 150) do
  begin
    Sleep(200);
    Tries := Tries + 1;
  end;
  Result := True;
end;

// Start with Windows (Settings) saves the exe's path in the Run key. If it was turned on
// for an older copy kept somewhere else, point it at the installed one.
procedure CurStepChanged(CurStep: TSetupStep);
var
  Current: String;
begin
  if (CurStep = ssPostInstall) and RegQueryStringValue(HKCU, RunKey, RunValue, Current) then
    RegWriteStringValue(HKCU, RunKey, RunValue, '"' + ExpandConstant('{app}\{#AppExe}') + '"');
end;

// A removed Sync must not try to start with Windows.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RegDeleteValue(HKCU, RunKey, RunValue);
end;
