<p align="center">
  <img src="docs/images/icon.png" width="112" alt="AirPlay for Windows icon">
</p>

<h1 align="center">AirPlay for Windows</h1>

<p align="center">
  Mirror your Windows screen to an AirPlay TV and play your PC's sound on HomePods and AirPlay speakers, from a small panel in the tray.
</p>

<p align="center">
  <a href="https://github.com/qSbinA/airplay-for-windows/releases/latest/download/AirPlayForWindows-Setup.exe"><b>&#11015;&#65039; Click here to install the latest version</b></a>
</p>

<p align="center">
  <a href="https://github.com/qSbinA/airplay-for-windows/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/qSbinA/airplay-for-windows?label=version"></a>
  <img alt="Windows 11" src="https://img.shields.io/badge/Windows-11-0A84FF">
  <a href="LICENSE"><img alt="License: GPL-3.0, free and open source" src="https://img.shields.io/badge/license-GPL--3.0-34C759"></a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/casting-dark.png">
    <img src="docs/images/casting-light.png" width="340" alt="The panel while it shows the PC's screen on a TV: the TV's row is switched on, with the picture size, frame rate and quality under it. The device names are made up.">
  </picture>
</p>

**Guides:** [Install](docs/INSTALL.md) · [Every feature](docs/FEATURES.md) · [When something doesn't work](docs/TROUBLESHOOTING.md)

## What it is

AirPlay is the way Apple devices send pictures and sound to a TV or speaker over Wi-Fi. This app lets a Windows PC do it too. The app sits next to the clock. Click its icon, or press **Ctrl+Alt+A**, and a small panel lists every AirPlay TV and speaker on your network. Click **Mirror Screen** for the picture, or click a speaker for the sound.

You need **Windows 11** and an AirPlay 2 TV, Apple TV, HomePod, AirPlay 2 speaker or Mac on the same network. There is no account, and the app sends nothing to the internet: it only talks to devices on your own network.

> [!IMPORTANT]
> **What was really tried.** The recorded tests used one Windows laptop (AMD graphics, HDR screen) and one Sony TV with AirPlay 2 built in, shortly before version 1.0.0. The TV accepted the picture, played a test tone and obeyed volume commands. There is no written note of how good the picture looked. A HomePod mini was used for sound tests, but no result is written down. There is no record yet of a test with an Apple TV, a Mac, a full-size HomePod, stereo pairs, several speakers at once, or Intel or NVIDIA graphics. If yours works, or doesn't, please [tell us](https://github.com/qSbinA/airplay-for-windows/issues).

## Features

Mirrors your screen to a TV with the sound in step, plays sound on speakers and speaker groups, matches HDR colours, sets the quality to suit your Wi-Fi, and lets your keyboard's volume keys control the TV.

It is light while it waits: Windows shows about 23 to 29 MB of memory in use and close to 0% CPU. (Windows also sets aside more for it: 70 to 145 MB before you cast, and 162 MB was measured after a cast. The app's own About page shows both numbers.)

<details>
<summary><b>All 22 features, with what each one does</b></summary>

| Feature | What it does |
|---|---|
| **Screen mirroring** | Shows your main screen, or another display you choose in Settings, on an Apple TV, a TV with AirPlay 2 built in, or a Mac. The sound goes with the picture and stays in sync. Click **Mirror Screen** again, or **Stop AirPlay**, to stop. |
| **Match HDR colours** | If Windows HDR is on, the picture is converted to normal (SDR) colours on your graphics card before it is sent (tone-mapped), so that the TV can show the colours and contrast you see instead of a washed-out picture. Settings > Screen mirroring > **Match HDR colours** controls this: **Auto** (recommended), **On** or **Off**. **Run HDR match** checks your display again and tells you what it found. Setup asks about it too. |
| **Audio to speakers** | Plays your PC's sound on HomePods, HomePod minis, stereo pairs, Apple TVs and other AirPlay 2 speakers. Click the speaker's row to start or stop. |
| **Speaker groups** | Stereo pairs and multi-room groups show as one row and play in sync. You can also play on several rows at the same time. |
| **Volume slider** | Each playing device gets a volume slider under its row. All the way left mutes. |
| **Quality: Auto** | The default. The app watches your Wi-Fi and raises or lowers the picture quality (the bitrate) by itself, between 6 and 25 Mbps. If the network gets busy, it lowers the quality to keep the picture moving, and raises it again when things are clean. It remembers the best rate for each TV for next time. |
| **Quality: High, Balanced, Data saver** | A fixed quality: High 25 Mbps (sharpest, needs strong Wi-Fi), Balanced 12, Data saver 6. If your Wi-Fi or TV can't take that much, it is set lower at the start. It does not adapt while you mirror; Auto does. |
| **Quality: Ultra** | Turn on the **Ultra** switch for a fifth choice, Ultra (25 Mbps and up, as high as your TV and Wi-Fi allow). With Ultra on, Auto can climb above 25 Mbps too. Good for strong Wi-Fi and an Apple TV 4K. |
| **Frame rate** | 60 fps (smooth, the default) or 30 fps (lighter on Wi-Fi and the PC). |
| **Include sound** | Sends your PC's sound to the TV together with the picture. Turn it off for picture only. |
| **Laptop volume controls AirPlay** | On by default. While you cast sound, your keyboard's volume keys, the Windows volume slider and the mute key set the volume of the TV and speakers. Your PC stays silent so you do not hear everything twice, and gets its own volume back when you stop. |
| **Mute this PC while casting** | Used when the volume link above is off. Silences your PC's speakers while their sound plays on AirPlay. |
| **Starting volume** | The volume a cast starts at (25% by default). A device that joins while others play takes their current volume. With **Laptop volume controls AirPlay** off, a speaker you used before starts where its slider was, and a mirrored TV keeps the volume it already has, so check that it isn't loud. |
| **Show what's playing** | Sends the song title, artist and cover art of what Windows is playing (for example Spotify or a browser) to your speakers and TV while you play audio. |
| **PIN pairing** | The first time you use a TV that asks for it, the TV shows a 4-digit code. Type it into the panel once. The pairing is saved, encrypted for your Windows user, and later connections are silent. **Settings > Devices** lists paired TVs and lets you forget them. |
| **Tray icon** | A line-drawn two-screens icon next to the clock. It follows your taskbar's light or dark colour and **turns blue while you are casting**. Right-click it for Settings, Logs, Stop casting, Start with Windows and Quit. |
| **Ctrl+Alt+A** | Opens and closes the panel from anywhere. You can turn the shortcut off in Settings. |
| **Start with Windows** | Starts the app quietly in the tray when you sign in. You can switch it on or off on the panel's home page or in Settings. |
| **Theme** | The panel follows Windows' light or dark mode, or you can pick Light or Dark. |
| **Logs page** | A live log viewer with level and category filters, search, pause, copy and clear. While you mirror, a card at the top shows the picture size, frame rate, bitrate, dropped frames and more. |
| **Export diagnostics** | Saves one zip with the logs, system and display information and the list of devices the app sees. Attach it to a bug report. It never contains your pairing keys. |
| **Recovers by itself** | Display changes, a UAC prompt, the lock screen, a stalled graphics encoder or a Wi-Fi hiccup may pause the picture for a moment, then the app picks up again by itself. Audio reconnects if the connection drops. If the TV itself ends the session, start mirroring again. |

</details>

## Download

**[Click here to install the latest version](https://github.com/qSbinA/airplay-for-windows/releases/latest/download/AirPlayForWindows-Setup.exe)** (`AirPlayForWindows-Setup.exe`).
Older versions and release notes are on the [Releases page](https://github.com/qSbinA/airplay-for-windows/releases).

## Install

1. Double-click the Setup file you downloaded. It installs for your user only, so it does not ask
   for an administrator password. You do not need to install .NET or anything else first.
2. Accept the license and keep the folder it suggests. On a new install, Setup then asks two things,
   both ticked by default:
   **Start AirPlay for Windows when I sign in**, and **Match HDR colours on the TV (recommended)**,
   which sets Settings > Match HDR colours to Auto (untick it for Off). The next page,
   **Default settings**, lists what the app starts with; there is nothing to choose there.
3. At the end, let it open the app. You get a Start menu shortcut too.

**Start with Windows** follows your choice in Setup. You can change it any time on the panel's home
page or in Settings > General.

To update, run a newer Setup over the old one. Your settings and paired TVs are kept.

### "Windows protected your PC"

The app is not code-signed yet (it doesn't carry a paid certificate that tells Windows who made it), so Microsoft Defender SmartScreen may show a blue box when you open
the Setup file. Click **More info**, then **Run anyway**. See
[Troubleshooting](docs/TROUBLESHOOTING.md#windows-protected-your-pc) for more.

## First use

1. Click the AirPlay icon next to the clock (you may need to open the `^` arrow first), or press
   **Ctrl+Alt+A**. The panel opens and lists the AirPlay devices it finds, usually within a few
   seconds.
2. To mirror your screen, click **Mirror Screen** on a TV.
3. **The first time**, the TV may show a 4-digit PIN. The panel shows **Pair with ...**: type the PIN
   and click **Pair**. You only do this once per TV.
4. To play sound only, click a speaker's row (or **Audio** on a TV). A volume slider appears.
5. **Stop AirPlay** stops everything. The tray icon is blue while something is casting.

If Windows Firewall asks whether the app may use the network, allow it on **private** networks.
AirPlay needs that to find your devices.

## Settings

Open them from the bottom of the panel. The defaults suit most people, and every change is saved at once.

<details>
<summary><b>Every setting, with its default</b></summary>

Open them from the **AirPlay Settings** row at the bottom of the panel, or right-click the tray icon
and choose **Settings...**. Every change is saved straight away.

<p align="center">
  <img src="docs/images/settings-light.png" width="300" alt="The Settings page in light mode">
  &nbsp;
  <img src="docs/images/settings-dark.png" width="300" alt="The Settings page in dark mode">
</p>

| Section | Setting | What it does | Default |
|---|---|---|---|
| General | Start with Windows | Starts the app quietly in the tray when you sign in. | On |
| | Keyboard shortcut | Ctrl+Alt+A opens and closes the panel. Shows "In use by another app" if another program already uses it. | On |
| | Appearance | System (follow Windows), Light or Dark. | System |
| | Language | System (follow Windows), English or Türkçe. | System |
| Screen mirroring | Frame rate | 30 or 60 fps. Applies the next time you start mirroring. | 60 fps |
| | Quality | Auto, High, Balanced, Data saver (and Ultra when the Ultra switch is on). Applies at once, even while you mirror. | Auto |
| | Ultra | Adds the Ultra quality (25 Mbps and up) and lets Auto climb into it. | Off |
| | Include sound | Sends your PC's sound with the picture. Applies the next time you start mirroring. | On |
| | Match HDR colours | Auto: when Windows HDR is on, the picture is tone-mapped so the TV shows the colours and contrast you see. On: asks Windows for an HDR picture and maps it, even if the display does not report HDR. Most people never need it. Off: standard capture (with HDR on, the TV may look washed out). Applies the next time you start mirroring. | Auto |
| | Run HDR match | Checks the display again (HDR on or off, SDR content brightness) and shows the result under the button. | |
| Audio | Laptop volume controls AirPlay | Volume keys and the Windows slider set the TV and speaker volume. | On |
| | Mute this PC while casting | Silences your PC while its sound plays on AirPlay (always on while the option above is on). | On |
| | Starting volume | The volume a cast normally starts at, 0 to 100%. The exceptions are under **Starting volume** in the features table above. | 25% |
| | Show what's playing on the TV | Song title, artist and cover art. | On |
| Devices | Paired devices | Every TV you paired with a PIN. **Forget** one, or **Forget all devices**. A forgotten TV asks for its PIN again. | |
| Advanced | Log level | How much the app writes to its log: Errors, Warnings, Info, Debug or Trace. | Info |
| | Save log to file | Keeps a log file for troubleshooting. | On |
| | Log file size | 1, 5, 10 or 20 MB per file (five files are kept). | 1 MB |
| | View logs, Open log folder | Opens the Logs page, or the folder with the log files. | |
| | Reset all settings | Puts the settings back to their defaults. Start with Windows and paired devices stay as they are. | |
| About | About AirPlay for Windows | Version, live memory use, the data folder, and **Quit AirPlay**. | |

</details>

## Logs and diagnostics

<details>
<summary><b>The log page, and the file for a bug report</b></summary>

If something goes wrong, open **Settings > Advanced > View logs** (or right-click the tray icon and
choose **View logs...**). **Export diagnostics...** saves everything needed for a bug report into one
zip file.

<p align="center">
  <img src="docs/images/logs-light.png" width="300" alt="The Logs page in light mode">
  &nbsp;
  <img src="docs/images/logs-dark.png" width="300" alt="The Logs page in dark mode">
</p>

</details>

## Uninstall

Open **Settings > Apps > Installed apps**, find **AirPlay for Windows**, click **...** and choose
**Uninstall**. It then asks whether to also delete your settings and logs, and whether to forget
your paired TVs and speakers; both answers are No unless you choose Yes. If your PC's speakers stay muted afterwards, click the speaker icon on the taskbar and
unmute them.

## Where things are kept

<details>
<summary><b>Folders and files</b></summary>

Some folders still use older names: "WinPlay", from the project this app is based on, and
"AirPlayWindows", an earlier name of this app.

| What | Where |
|---|---|
| The program (`WinPlay.App.exe`) | The folder Setup installed it to, inside your user profile |
| Settings | `%LOCALAPPDATA%\AirPlayWindows\settings.json` |
| Logs | `%LOCALAPPDATA%\AirPlayWindows\airplay.log` (older ones are `airplay.1.log` to `airplay.4.log`) |
| Paired TVs | `%APPDATA%\WinPlay\credentials.dat`, encrypted for your Windows user |

In the log, the app calls itself "AirPlay Windows".

</details>

## Requirements

- Windows 11 22H2 (build 22621) or later, 64-bit (x64). Setup does not run on Windows 10.
- Your PC and your AirPlay devices on the same network (the same Wi-Fi or wired network).
- AirPlay 2 receivers: Apple TV, TVs with AirPlay 2 built in, HomePod and HomePod mini, AirPlay 2
  speakers, or a Mac with AirPlay Receiver turned on. Mirroring needs a TV, Apple TV or Mac;
  HomePods and speakers play sound only.
- Any graphics card with Direct3D 11. A hardware H.264 encoder (AMD, Intel, NVIDIA or Qualcomm) is
  used when there is one.
- No administrator rights, and no .NET install (Setup includes everything).

## Known limitations

- **Not code-signed yet.** SmartScreen warns you on download and first run (see above). If
  Microsoft Defender's "Use advanced protection against ransomware" rule is turned on, Defender may
  also block the unsigned app from starting. [Troubleshooting](docs/TROUBLESHOOTING.md#the-app-is-blocked-from-starting)
  shows how to allow it.
- **The picture is limited to the size your TV reports.** Many TVs report 1920×1080, so the picture
  is sent at up to 1080p even on a 4K TV.
- **No protected video.** Netflix and other DRM-protected video shows up black. That is how Windows
  screen capture works.
- **One display at a time.** It mirrors your main display or the one you choose in Settings. It cannot
  extend the desktop to the TV.
- **No automatic reconnect for mirroring.** If the TV ends the session (input change, standby),
  start mirroring again. Audio does reconnect by itself.
- **Windows only.** There is no macOS or Linux version.

## Build from source

<details>
<summary><b>For programmers: how to build it</b></summary>

You need Windows 11, the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and Git.

```powershell
git clone https://github.com/qSbinA/airplay-for-windows.git
cd airplay-for-windows
dotnet build WinPlay.sln -c Release -p:Platform=x64      # builds the app, the library and the tools
dotnet test tests\WinPlay.Core.Tests -c Release          # runs the unit tests
& "src\WinPlay.App\bin\x64\Release\net8.0-windows10.0.22621.0\win-x64\WinPlay.App.exe"
```

Build `WinPlay.sln`, not `WinPlay.slnx`: many .NET 8 SDKs cannot read `.slnx`. Only one copy of the
app runs at a time, so quit an installed copy (tray icon > Quit) before you start your own build.
The internal project names stay `WinPlay.*` and the program file is `WinPlay.App.exe`, after the
project this app is based on.

The repository also has a command-line tool, `winplay`, for discovery, pairing, audio and mirroring
tests. See [Usage](docs/USAGE.md#the-command-line-tool).

</details>

## Documentation

<details>
<summary><b>All documents</b></summary>

- [Install](docs/INSTALL.md): Setup, upgrade, uninstall, silent install and building the installer.
- [Usage](docs/USAGE.md): the panel, mirroring, audio, settings, logs and the command-line tool.
- [Troubleshooting](docs/TROUBLESHOOTING.md): SmartScreen, missing devices, pairing, a frozen or
  blurry picture, no sound, and more.
- [Features](docs/FEATURES.md): every feature and setting in detail, with its default.
- [Architecture](docs/ARCHITECTURE.md): how the program is put together.
- [Contributing](CONTRIBUTING.md): how to report a bug or send a change.
- [Security](SECURITY.md): how to report a vulnerability.
- [Changelog](CHANGELOG.md): what changed in each version.

</details>

## Contributing

Bug reports and ideas are welcome. Please
[open an issue](https://github.com/qSbinA/airplay-for-windows/issues), and attach a diagnostics zip
if you can. If you want to send a change, read [CONTRIBUTING.md](CONTRIBUTING.md) first.

## Credits

AirPlay for Windows is a modified version of **[WinPlay](https://github.com/dineshdhotrad/WinPlay)**
by Dinesh Dhotrad (version 0.1.1). The AirPlay protocol engine (discovery, pairing, audio streaming,
the PTP clock, FairPlay setup and mirroring) comes from WinPlay. This fork rebuilt the app as a tray
panel and reworked mirroring, capture, encoding, bitrate control and volume handling. It also includes
code from [airplay-sender-windows](https://github.com/tling0001/airplay-sender-windows) by tling0001.
Thank you to both projects.

WinPlay itself builds on the open-source AirPlay community, most directly
[doubletake](https://github.com/omarroth/doubletake) (FairPlay SAP),
[OwnTone](https://github.com/owntone/owntone-server) (PTP clock and RAOP) and
[pyatv](https://github.com/postlund/pyatv) (pairing).

Libraries used: [NAudio](https://github.com/naudio/NAudio) (Windows audio capture),
[Bouncy Castle](https://github.com/bcgit/bc-csharp) (cryptography for pairing),
[Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) (Direct3D 11, Media Foundation and
the shader compiler), and Microsoft's System.Security.Cryptography.ProtectedData (encrypted pairing
storage). The tests use [xUnit](https://xunit.net/). Full credits and licenses are in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## License

Copyright (c) 2026 Dinesh Dhotrad (WinPlay). Copyright (c) 2026 qSbinA (this fork's changes).

AirPlay for Windows is free software under the **GNU General Public License, version 3 or later**
(GPL-3.0-or-later), the same license as WinPlay. In plain words:

- **You may** use it for free, at home or at work, and share it.
- **You may** change it and share your changed version.
- **If you share a changed version**, you must also share its source code under the same license.
- It comes with **no warranty**.

The exact terms are in [LICENSE](LICENSE).

AirPlay for Windows is not affiliated with or endorsed by Apple Inc. AirPlay, Apple TV, HomePod and
Mac are trademarks of Apple Inc. The app contains no Apple source code. The part that lets it talk to
Apple devices (FairPlay) comes from the open-source doubletake project, including the fixed key values
that project published.
