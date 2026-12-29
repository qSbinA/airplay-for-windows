; SPDX-License-Identifier: GPL-3.0-or-later
; AirPlay for Windows: the installer (Setup.exe), built with Inno Setup 6.3 or later.
; Build it with:   .\tools\build-release.ps1      (self-contained publish + this script)
;            or:   ISCC.exe /DSourceDir=<publish folder> installer\AirPlayForWindows.iss
; Output:          dist\AirPlayForWindows-Setup-<version>.exe
;
; Per-user install, no admin prompt: %LOCALAPPDATA%\Programs\AirPlay for Windows, a Start menu
; shortcut, an optional "start when I sign in" entry, and an uninstaller in Settings > Apps.
; The app is self-contained (.NET 8 is inside), so there is nothing else to install.
; Running a newer Setup over an older version upgrades in place; settings, logs and pairing
; data live outside the install folder and are kept.

#define AppName      "AirPlay for Windows"
#define AppExe       "WinPlay.App.exe"
#define AppPublisher "qSbinA"
#define AppURL       "https://github.com/qSbinA/airplay-for-windows"
; The app's own Run-key value name (src\WinPlay.App\Services\StartupManager.cs). Setup writes
; the same value the app's "Start with Windows" switch writes, so the switch shows it as on.
#define RunValue     "WinPlay"
#define RunKey       "Software\Microsoft\Windows\CurrentVersion\Run"
; Never change the AppId: upgrades and the uninstaller find the install through it.
#define AppIdGuid    "4784FCF1-7C01-4A8D-B0CC-802325D10E2B"

#ifndef SourceDir
  #define SourceDir SourcePath + "..\artifacts\publish"
#endif
#if !FileExists(SourceDir + "\" + AppExe)
  #error "No published app found. Run tools\build-release.ps1 (or pass /DSourceDir=<publish folder>)."
#endif
; Version comes from the published exe (WinPlay.App.csproj FileVersion 1.0.0.0 -> 1.0.0)
#define AppVersion   RemoveFileExt(GetVersionNumbersString(SourceDir + "\" + AppExe))

[Setup]
AppId={{{#AppIdGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppCopyright=Copyright (c) 2026 qSbinA; based on WinPlay by Dinesh Dhotrad (GPL-3.0-or-later)
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup
; Per-user: no UAC prompt, nothing outside the user's profile.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=
DefaultDirName={userpf}\{#AppName}
UsePreviousAppDir=yes
DisableDirPage=auto
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Windows 11 22H2 or later: the panel's acrylic backdrop (DWMWA_SYSTEMBACKDROP_TYPE) needs
; build 22621, and Windows 11 is the only system the app is tested on.
MinVersion=10.0.22621
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=AirPlayForWindows-Setup-{#AppVersion}
SetupIconFile=..\src\WinPlay.App\Assets\winplay.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/ultra
SolidCompression=yes
LicenseFile=..\LICENSE
; The app is a tray app with no window, so Restart Manager cannot ask it to close. [Code]
; below closes it with "--quit" instead.
CloseApplications=no
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
; Offered on a fresh install only: an upgrade keeps whatever the user chose with the app's switch.
Name: "startup"; Description: "Start {#AppName} when I sign in"; GroupDescription: "Options:"; Check: IsFreshInstall
Name: "hdrmatch"; Description: "Match HDR colours on the TV (recommended). Keeps colours and contrast right when your screen uses HDR"; GroupDescription: "Options:"; Check: IsFreshInstall

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Comment: "Mirror your screen and play audio on AirPlay TVs and speakers"

[Registry]
; Same value and command the app's "Start with Windows" switch writes. No uninsdeletevalue:
; the uninstaller removes it only when it still points into this install (see [Code]).
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "{#RunValue}"; ValueData: """{app}\{#AppExe}"" --background"; Tasks: startup

[Run]
Filename: "{app}\{#AppExe}"; Description: "Open {#AppName} now"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\installed-by-setup.txt"
Type: dirifempty; Name: "{app}"

[Code]
var
  WasFresh: Boolean; // decided in InitializeSetup, before files or the uninstall entry exist

// True when AirPlay for Windows is not installed yet (no uninstall entry for this AppId).
function IsFreshInstall(): Boolean;
begin
  Result := not RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppIdGuid}}_is1');
end;

// Close the copy of the app that runs from Dir, and only that copy.
// 1. "WinPlay.App.exe --quit" asks it to quit like the tray's Quit (speakers restored, streams
//    stopped, tray icon removed) and waits up to 5 s. It reaches only the app running from
//    this same exe path, never a copy installed elsewhere.
// 2. If it is still running, force-close it: processes in this Windows session whose path is
//    exactly Dir\WinPlay.App.exe.
procedure StopApp(Dir: String);
var
  Exe, PsPath: String;
  Code: Integer;
begin
  Exe := AddBackslash(Dir) + '{#AppExe}';
  if not FileExists(Exe) then
    exit;
  if Exec(Exe, '--quit', Dir, SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
  begin
    Log('AirPlay for Windows closed with --quit (or was not running).');
    exit;
  end;
  Log('--quit did not finish (exit code ' + IntToStr(Code) + '); force-closing ' + Exe);
  PsPath := Exe;
  StringChangeEx(PsPath, '''', '''''', True);
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "' +
    '$s = (Get-Process -Id $PID).SessionId; ' +
    'Get-Process -Name ''WinPlay.App'' -ErrorAction SilentlyContinue | ' +
    'Where-Object { $_.SessionId -eq $s -and $_.Path -eq ''' + PsPath + ''' } | ' +
    'Stop-Process -Force"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(300);
end;

function InitializeSetup(): Boolean;
begin
  WasFresh := IsFreshInstall();
  Result := True;
end;

// A read-only page after the options: the settings the app starts with.
procedure InitializeWizard();
var
  Page: TOutputMsgMemoWizardPage;
  Intro, S: String;
begin
  if WasFresh then
    Intro := 'AirPlay for Windows starts with these settings. You can change any of them later in AirPlay for Windows > Settings.'
  else
    Intro := 'You are updating AirPlay for Windows. Your saved settings are kept. For reference, these are the settings a new install starts with.';
  S :=
    'GENERAL' + #13#10 +
    '  Start when I sign in: your choice on the previous page' + #13#10 +
    '  Keyboard shortcut Ctrl+Alt+A opens the panel: On' + #13#10 +
    '  Appearance: follows Windows (light or dark)' + #13#10 + #13#10 +
    'SCREEN MIRRORING' + #13#10 +
    '  Frame rate: 60 fps' + #13#10 +
    '  Quality: Auto (adapts to your Wi-Fi, 6 to 25 Mbps)' + #13#10 +
    '  Ultra quality (25 Mbps and up): Off' + #13#10 +
    '  Include sound: On' + #13#10 +
    '  Match HDR colours: Auto (or Off, if you cleared the box on the previous page)' + #13#10 + #13#10 +
    'AUDIO' + #13#10 +
    '  Laptop volume keys control AirPlay: On' + #13#10 +
    '  Mute this PC while casting: On' + #13#10 +
    '  Starting volume: 25%' + #13#10 +
    '  Show what''s playing on the TV: On' + #13#10 + #13#10 +
    'ADVANCED' + #13#10 +
    '  Log level: Info' + #13#10 +
    '  Save log to file: On (up to 5 files of 1 MB)';
  Page := CreateOutputMsgMemoPage(wpSelectTasks, 'Default settings',
    'What AirPlay for Windows starts with', Intro, S);
end;
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  // {app} is the folder being installed to: on an upgrade, the existing install.
  StopApp(ExpandConstant('{app}'));
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  HdrMode: String;
  HdrCode: Integer;
begin
  if CurStep = ssPostInstall then
    // Tells the app that Setup already asked about "start when I sign in", so its first run
    // does not turn that on by itself (App.FirstRunSetup).
    SaveStringToFile(ExpandConstant('{app}\installed-by-setup.txt'),
      'Installed by AirPlay for Windows Setup {#AppVersion}. Setup asked about starting at sign-in.' + #13#10, False);

  // HDR match: check the display once and save the choice to settings.json
  // ("WinPlay.App.exe --hdr-match auto|off": no window, does not touch a running copy).
  // Exit codes are informational only (0 matched, 1 SDR display, 2 SDR white unknown, ...).
  if (CurStep = ssPostInstall) and WasFresh then
  begin
    if WizardIsTaskSelected('hdrmatch') then HdrMode := 'auto' else HdrMode := 'off';
    if Exec(ExpandConstant('{app}\WinPlay.App.exe'), '--hdr-match ' + HdrMode, '', SW_HIDE,
            ewWaitUntilTerminated, HdrCode) then
      Log(Format('HDR match (%s): exit code %d.', [HdrMode, HdrCode]))
    else
      Log('HDR match could not run; the app checks the display itself at the next cast.');
  end;end;

// True when the startup command points at the exe in this install folder.
function RunValueIsOurs(): Boolean;
var
  Cmd, Prefix: String;
begin
  Result := False;
  if not RegQueryStringValue(HKCU, '{#RunKey}', '{#RunValue}', Cmd) then
    exit;
  Prefix := Lowercase(AddBackslash(ExpandConstant('{app}')));
  Cmd := Lowercase(Trim(Cmd));
  if (Length(Cmd) > 0) and (Cmd[1] = '"') then
    Delete(Cmd, 1, 1);
  Result := Pos(Prefix, Cmd) = 1;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data, Creds: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    // Only once the user has confirmed the uninstall.
    StopApp(ExpandConstant('{app}'));
    // The startup entry shares its name with any other copy of the app on this PC: remove it
    // only when it starts this install.
    if RunValueIsOurs() then
    begin
      RegDeleteValue(HKCU, '{#RunKey}', '{#RunValue}');
      Log('Removed the sign-in startup entry.');
    end
    else
      Log('Sign-in startup entry absent or points elsewhere; left as it is.');
  end;

  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) then
  begin
    Data := ExpandConstant('{localappdata}\AirPlayWindows');
    Creds := ExpandConstant('{userappdata}\WinPlay\credentials.dat');
    if DirExists(Data) and (SuppressibleMsgBox(
         'Also delete your settings and logs?' + #13#10#13#10 +
         'They are in ' + Data + '.' + #13#10 +
         'Choose No to keep them for a later reinstall.' + #13#10#13#10 +
         'Your paired TVs and speakers (' + Creds + ') are kept either way; you are asked about them next.',
         mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
      DelTree(Data, True, True, True);
    if FileExists(Creds) and (SuppressibleMsgBox(
         'Also forget your paired TVs and speakers?' + #13#10#13#10 +
         'This deletes ' + Creds + '. Any other WinPlay-based app on this PC uses the same file, ' +
         'and every TV would ask for a new PIN.' + #13#10#13#10 +
         'Choose No to keep the pairings.',
         mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
    begin
      DeleteFile(Creds);
      RemoveDir(ExtractFileDir(Creds)); // only if now empty
    end;
  end;
end;
