# Changelog

All notable changes to AirPlay for Windows are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/).

AirPlay for Windows is a fork of [WinPlay](https://github.com/dineshdhotrad/WinPlay) 0.1.1. Version
1.0.0 is its first public release. WinPlay's own history is at the end of this file.

## [Unreleased]

### Added
- **Choose which display to mirror.** With more than one display connected, Settings > Screen
  mirroring > **Display to mirror** lists them. The main display stays the default. The choice applies
  the next time you start mirroring, also when the display is on another graphics card. If the chosen
  display is not connected, the main display is mirrored. The panel shows which display the TV will
  get under **Mirror Screen**, before you click it; click that line to switch to the other display.
- **Turkish.** The panel, the tray menu and Settings are now also in Turkish. The app follows the
  Windows language; Settings > General > **Language** changes it at once. Log lines stay in English.

## [1.0.3] - 2026-12-29

### Fixed
- **No leftover devices after a network change.** A device that answered at the very moment your PC
  changed networks could stay in the list for up to two minutes, even though it was no longer there.
  It now goes away after about four seconds, like the others.

## [1.0.2] - 2026-12-29

The app itself works the same as 1.0.1.

### Changed
- A new front page that says what was really tested.
- Credit for airplay-sender-windows by tling0001, and the full license texts of every borrowed part,
  in the repository and in Setup.
- Corrected: the app does include fixed FairPlay values from the open-source doubletake project.

## [1.0.1] - 2026-12-26

### Fixed
- **Devices follow the network you are on.** After you change Wi-Fi or wake the PC, devices that can't
  be reached disappear by themselves and the ones on the new network appear, without a restart.
- **Refresh does a real new search** and removes devices that no longer answer.
- The app starts normally when there is no network yet.

## [1.0.0] - 2026-12-20

First public release, with a Setup installer. Compared with WinPlay 0.1.1:

### Added
- **Installer.** `AirPlayForWindows-Setup.exe` installs for your user only (no administrator
  password), includes everything it needs (no .NET install), adds a Start menu shortcut, offers to
  start the app when you sign in, and adds an uninstaller to Settings > Apps.
- **Match HDR colours.** With Windows HDR on, the screen is captured in HDR and converted
  (tone-mapped) to normal (SDR) colours on the graphics card, so the TV shows the colours and
  contrast you see instead of a washed-out picture. The picture uses the standard TV colour range
  (BT.709, 16 to 235). Settings > Screen mirroring > **Match HDR colours** controls it: Auto (the
  default, recommended), On or Off, plus a **Run HDR match** button that checks the display again.
- **Match HDR colours in Setup.** A new install asks "Match HDR colours on the TV (recommended)"
  (ticked by default): ticked sets Auto, unticked sets Off.
- **Adaptive bitrate (Auto).** The app checks the connection once a second while you mirror. It
  raises the quality quickly while the network is clean, lowers it before the picture freezes, and
  remembers the best rate for each TV for next time. It takes the TV type and your Wi-Fi speed into
  account.
- **Ultra quality.** An optional fifth quality (25 Mbps and up, as high as your TV and Wi-Fi allow)
  for strong Wi-Fi and an Apple TV 4K. Quality and Ultra changes apply at once, even while you
  mirror.
- **Laptop volume controls AirPlay.** Your volume keys, the Windows volume slider and the mute key
  set the volume of every device playing your PC's sound, while your PC stays silent. Your PC's own
  volume comes back when you stop. A mirror with sound also has a volume slider.
- **Starting volume** setting (25% by default), so a cast never starts loud.
- **Logging and diagnostics.** A Logs page with filters, search, pause and copy; rotating log files
  with a choice of level and size; a live mirroring card (size, frame rate, bitrate, dropped frames,
  recoveries); and **Export diagnostics**, one zip for bug reports that never contains pairing keys.
- **Settings page** with every option, including frame rate, quality, include sound, mute this PC,
  now playing, keyboard shortcut, theme and the paired devices list with Forget.
- A warning on the row when Windows has no sound output, instead of a silent cast.

### Changed
- **The app is now one panel above the tray.** There is no main window. Click the tray icon or
  press **Ctrl+Alt+A** to open it. Devices, PIN pairing, settings, logs and About all live in the
  panel. It follows light and dark mode and closes with X or Esc on the main page, or a click elsewhere.
- **New icons.** A line-drawn two-screens tray icon that follows the taskbar colour and **turns
  blue while you cast**.
- **Very light when idle:** about 23 to 29 MB of memory in use and close to 0% CPU while it waits in the
  tray. After you play sound on a HomePod or another speaker that shares a clock, that clock keeps
  running until you quit.
- Rebuilt on WPF and .NET 8 instead of WinUI 3 and the Windows App SDK, which made the program
  much smaller and lighter (measured).
- Start with Windows follows your choice in Setup. A copy not installed with Setup turns it on at
  its first start. Either way the app pins its icon next to the clock once; you can change both.
- TVs with AirPlay built in that do not use FairPlay now mirror with the pairing keys alone.
- The picture size follows the size your TV reports, keeping your screen's shape.

### Fixed
- **The picture no longer freezes** after a display change (for example a refresh-rate switch), a
  UAC prompt, the lock screen or an HDR toggle: capture rebuilds itself, a stalled graphics encoder
  is restarted, and a broken one is replaced without crashing the app.
- **The picture no longer freezes for good after Wi-Fi congestion.** Frames are encrypted only when
  they are sent, and after a gap the video resumes on a fresh keyframe.
- The picture's keyframe interval and forced keyframes now work on AMD encoders, so recovery after
  congestion is quick.
- The encoder holds its bitrate instead of using twice as much on AMD graphics.
- Mirroring to a TV with sound no longer conflicts with an audio-only stream to the same TV.
- The panel is placed correctly with an auto-hiding taskbar, a taskbar on any edge and any display
  scaling, and its buttons are never cut off.
- Your PC's speakers are unmuted again when you quit, sign out or stop the last stream.

## WinPlay history (upstream)

These versions were released by the WinPlay project and are listed for completeness.

### WinPlay 0.1.1 - 2026-08-18
- Maintenance release, the same as 0.1.0 plus a support link.

### WinPlay 0.1.0 - 2026-07-20
- First release: built-in device discovery (no Bonjour), audio to HomePods, stereo pairs, groups,
  Apple TV and other AirPlay 2 speakers, multi-room sync on a built-in PTP clock, PIN and
  pair-verify pairing with encrypted storage, FairPlay setup, screen mirroring with H.264, Now
  Playing information, automatic audio reconnect, a WinUI 3 tray flyout and a command-line tool.

[Unreleased]: https://github.com/qSbinA/airplay-for-windows/compare/v1.0.3...HEAD
[1.0.3]: https://github.com/qSbinA/airplay-for-windows/releases/tag/v1.0.3
[1.0.2]: https://github.com/qSbinA/airplay-for-windows/releases/tag/v1.0.2
[1.0.1]: https://github.com/qSbinA/airplay-for-windows/releases/tag/v1.0.1
[1.0.0]: https://github.com/qSbinA/airplay-for-windows/releases/tag/v1.0.0
