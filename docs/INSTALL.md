# Install, update, uninstall and build

How to install AirPlay for Windows with Setup, how to update and remove it, and how to build the
app and its installer from source.

## Install with Setup

You need Windows 11 22H2 or later on an x64 PC.

1. Download **[AirPlayForWindows-Setup.exe](https://github.com/qSbinA/airplay-for-windows/releases/latest/download/AirPlayForWindows-Setup.exe)**
   (about 55 MB). Older versions are on the
   [Releases page](https://github.com/qSbinA/airplay-for-windows/releases).
2. Double-click it. Setup installs for your user only, so it does not ask for an administrator
   password. It is self-contained: you do not need to install .NET or anything else first.
3. Accept the licence (GPL-3.0-or-later) and keep or change the folder. On a new install Setup
   asks two things, both ticked by default:
   - **Start AirPlay for Windows when I sign in.** Untick it if you prefer to start the app
     yourself. You can change it later in Settings > General > Start with Windows.
   - **Match HDR colours on the TV (recommended).** Setup checks your display once and sets
     Settings > Screen mirroring > Match HDR colours to **Auto**: when Windows HDR is on, the
     picture is converted so the TV shows the colours and contrast you see. Unticked, the setting
     is **Off**. You can change it later in Settings.

   The next page, **Default settings**, lists every setting the app starts with (60 fps, Auto
   quality, sound on, starting volume 25%, and so on). Nothing to choose there: it is for your
   information, and on an upgrade it notes that your saved settings are kept.
4. Leave **Open AirPlay for Windows now** ticked and click **Finish**. The AirPlay icon appears
   next to the clock (you may need to open the `^` arrow first). Click it, or press Ctrl+Alt+A, to
   open the panel.

The app follows your Setup choice for starting at sign-in; it does not turn it back on by itself.

| What Setup does | Where |
|---|---|
| App files | `%LOCALAPPDATA%\Programs\AirPlay for Windows` (or the folder you chose) |
| Start menu shortcut | **AirPlay for Windows** |
| Start when you sign in (optional) | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `WinPlay`. The same switch as Settings > General > Start with Windows, so you can change it there later. |
| Uninstaller | Settings > Apps > Installed apps > **AirPlay for Windows** |

Your settings and logs are in `%LOCALAPPDATA%\AirPlayWindows`. Your pairings are in
`%APPDATA%\WinPlay\credentials.dat`, encrypted for your Windows user.

On the first stream Windows may ask to let the app through the firewall. Allow it on
**private** networks (see [Firewall and network](#firewall-and-network)).

### "Windows protected your PC"

Setup and the app are not code-signed yet, so Microsoft Defender SmartScreen may show a blue box
when you open the Setup file. Click **More info**, then **Run anyway**. See
[Troubleshooting](TROUBLESHOOTING.md#windows-protected-your-pc).

## Upgrade

Run the Setup of the newer version. It closes the running app first (casting stops and your
speakers are restored, as with Quit in the tray menu), replaces the files in the same folder and
keeps your settings, logs and paired devices. It does not ask about starting at sign-in or HDR
colours again: your choices in the app stay as they are.

## Uninstall

Settings > Apps > Installed apps > **AirPlay for Windows** > **...** > **Uninstall**. The
uninstaller closes the app, removes its files and shortcut, and removes the start-at-sign-in entry
if it starts this copy. Then it asks two questions, both **No** by default:

- **Also delete your settings and logs?** Yes deletes `%LOCALAPPDATA%\AirPlayWindows`.
- **Also forget your paired TVs and speakers?** Yes deletes `%APPDATA%\WinPlay\credentials.dat`;
  every TV then asks for a new PIN. Other WinPlay-based apps on the PC use the same file.

## Silent install (for scripts)

| Task | Command |
|---|---|
| Install, no windows | `AirPlayForWindows-Setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART` |
| Install without starting at sign-in | add `/MERGETASKS="!startup"` |
| Install without HDR colour matching (Off) | add `/MERGETASKS="!hdrmatch"` (both: `/MERGETASKS="!startup,!hdrmatch"`) |
| Install to another folder | add `/DIR="C:\path\to\folder"` |
| Write a log | add `/LOG="C:\path\to\setup.log"` |
| Uninstall, no windows | `"%LOCALAPPDATA%\Programs\AirPlay for Windows\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART` |

A silent install does not open the app afterwards, and a silent uninstall keeps your settings,
logs and pairings (it asks no questions).

## Command line

| Command | What it does |
|---|---|
| `WinPlay.App.exe --background` | Starts the app in the tray without opening the panel (used for the start at sign-in). |
| `WinPlay.App.exe --quit` | Closes the copy of the app that runs from that same file, the way Quit in the tray menu does, waiting up to 5 seconds. Exit code 0 means it has closed (or was not running); 1 means it was still running after 5 seconds. Setup and the uninstaller use it. A copy installed in another folder is not affected. |
| `WinPlay.App.exe --hdr-match [auto\|on\|off] [--out <file>]` | Checks the display once (HDR on or off, colour space, SDR content brightness, whether the HDR capture works) and saves the result to settings.json, plus the Match HDR colours choice when you give one (without it the saved choice is kept). It opens no window and does not touch a running copy, so run it while the app is closed. `--out` writes the result as `name=value` lines. Setup runs it with `auto` (box ticked) or `off` (unticked). |

Exit codes of `--hdr-match`:

| Code | Meaning |
|---|---|
| 0 | HDR is on and matched. |
| 1 | HDR is off (a standard display, nothing to match now). |
| 2 | HDR is on, but Windows does not report the SDR content brightness (240 nits is assumed). |
| 3 | HDR is on, but the HDR (FP16) capture is not available, so the TV may look washed out. Turn HDR off in Windows display settings while you mirror. |
| 4 | The check failed. |
| 5 | Bad arguments (nothing is saved). |

## Requirements

| What | Version | Why |
|---|---|---|
| Windows | 11 22H2 (build 22621) or later, x64. Setup requires it. | The panel's acrylic backdrop needs build 22621; the app is tested on Windows 11. |
| .NET | Nothing to install for the Setup version (self-contained). A build from source needs the .NET 8 SDK. | All projects target .NET 8. |
| GPU (mirroring) | Any Direct3D 11 GPU with a video processor; a hardware H.264 encoder is preferred | Capture, colour conversion and encoding run on the GPU (software encoder as fallback). |
| Network | The PC and the receivers on the same network, with multicast allowed | mDNS discovery |

No Bonjour, no iTunes, no Windows App SDK, no administrator rights.

## Firewall and network

| Traffic | Protocol and port |
|---|---|
| Discovery | UDP 5353 multicast (224.0.0.251), shared with the Windows mDNS responder |
| Control | TCP 7000 to the receiver (RTSP/HTTP, from its SRV record) |
| Mirroring data, event channel | TCP ports the receiver gives in SETUP |
| Audio, control, timing | UDP ports negotiated in SETUP |
| PTP clock (HomePods, groups) | UDP 319 and 320 (this PC is the grandmaster) |

On the first stream Windows may ask to allow the app through the firewall. Allow it for
**private** networks.

## Build from source

You need Windows 11, the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and Git.

```powershell
git clone https://github.com/qSbinA/airplay-for-windows.git
cd airplay-for-windows
dotnet build WinPlay.sln -c Release -p:Platform=x64
dotnet test tests\WinPlay.Core.Tests -c Release
```

Use `WinPlay.sln`, not `WinPlay.slnx`: many .NET 8 SDKs cannot read `.slnx`. The build should
finish with 0 warnings and every test should pass.

Single projects:

```powershell
dotnet build src\WinPlay.App\WinPlay.App.csproj -c Release -p:Platform=x64
#   -> src\WinPlay.App\bin\x64\Release\net8.0-windows10.0.22621.0\win-x64\WinPlay.App.exe
dotnet build tools\WinPlay.DiscoveryCli\WinPlay.DiscoveryCli.csproj -c Release
#   -> tools\WinPlay.DiscoveryCli\bin\Release\net8.0-windows10.0.22621.0\winplay.exe
dotnet build tools\FreezeTest\WinPlay.FreezeTest.csproj -c Release -p:Platform=x64
```

There are no native build steps. Everything is managed .NET; Direct3D 11, DXGI and Media
Foundation are reached through Vortice and a few raw COM calls. The first restore needs internet
for the NuGet packages.

A build from source runs on the .NET 8 Desktop Runtime (x64). To run it without Setup, start
`WinPlay.App.exe` from the build folder; quit any installed copy first (tray > Quit), since only one
copy runs at a time.

### Remove a copy not installed with Setup

1. Turn off Start with Windows (Settings > General, or the tray menu).
2. Tray > **Quit**.
3. Delete the folder (and any shortcut you made).
4. Optional: delete `%LOCALAPPDATA%\AirPlayWindows` (settings and logs) and
   `%APPDATA%\WinPlay\credentials.dat` (forgets every paired TV).

## Build the installer

```powershell
.\tools\build-release.ps1
```

It needs the .NET 8 SDK and [Inno Setup 6.3 or later](https://jrsoftware.org/isdl.php). It:

1. publishes `src\WinPlay.App` self-contained for win-x64 into a clean `artifacts\publish`
   (so people do not need .NET);
2. compiles `installer\AirPlayForWindows.iss` with Inno Setup;
3. writes `dist\AirPlayForWindows-Setup-<version>.exe` and the same file as
   `dist\AirPlayForWindows-Setup.exe`, and prints the size and SHA256 of both.

The version is set in `Directory.Build.props` and `src\WinPlay.App\WinPlay.App.csproj`
(`Version`, `AssemblyVersion`, `FileVersion`): bump all three in both for a release. Setup reads it from the published exe. Never change the `AppId` in
the `.iss`; upgrades and the uninstaller find the install through it. Neither the app nor Setup is
code-signed, so SmartScreen shows its warning on the first run of each download.
