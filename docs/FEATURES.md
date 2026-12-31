# Features

Every user-visible feature and every setting of AirPlay for Windows. For each: what it does,
its default, where the code applies it, and how to verify it. Code pointers are file + type
or member, relative to `src/WinPlay.App/` unless the path says otherwise. How the pieces fit
together is in [ARCHITECTURE.md](ARCHITECTURE.md).

"Verify" steps that need a receiver call it "TV" (a TV with AirPlay) or "Living Room" (a
speaker); use the names of your own devices. Keep the volume low when you test sound.

Useful for every check: the Logs page (tray → right-click → "View logs…"), and
`%LOCALAPPDATA%\AirPlayWindows\airplay.log`. Raise Settings → Advanced → Log level to Debug or
Trace for more detail.

---

## Shell and tray

### Tray icon
- **What:** an icon next to the clock. Line-only two-screens symbol: a dark variant on a
  light taskbar, a light variant on a dark taskbar, and the same symbol in blue while
  casting. Tooltip "AirPlay", or "AirPlay - casting".
- **Default:** on. Pinned next to the clock on first run.
- **Code:** `Tray/TrayIcon.cs` (`AddIcon`, `SetIcon`, `SetTooltip`); `App.UpdateTray`,
  `App.TrayIconPath`; `Services/TrayPromotion.cs`; icons in `Assets/tray-*.ico`.
- **Verify:** start casting and the icon turns blue; stop and it returns to grey/black.
  Switch Windows between light and dark mode: the idle icon follows the *taskbar* colour.
  Restart Explorer: the log shows `[tray] taskbar restarted; re-adding the tray icon` and
  the icon comes back.

### Open and close the panel
- **What:** left-click the tray icon, or press **Ctrl+Alt+A**, to toggle the panel. It closes
  with the **X** (top right), Esc on Home, clicking elsewhere, or Alt+F4 (which only hides).
  A click that lands within 400 ms of a hide does not reopen it.
- **Default:** on.
- **Code:** `Shell/PanelWindow.xaml.cs` (`Toggle`, `ShowPanel`, `HidePanel`,
  `OnDeactivated`, `OnPreviewKeyDown`, `OnClosing`); `Pages/HomePage.xaml.cs` (`Close_Click`).
- **Verify:** click the icon (opens), click it again (closes and stays closed). Press
  Ctrl+Alt+A twice. With Log level Debug: `[ui] panel shown (Home)` / `[ui] panel hidden`.

### Panel placement
- **What:** 360 px wide, 12 px from the screen edge, above the taskbar on the tray side;
  correct with an auto-hide taskbar and with taskbars on any edge; per-monitor DPI; height
  fits the content up to 85% of the work area.
- **Code:** `Shell/PanelPlacement.cs` (`Compute`), `PanelWindow.PlaceNow`,
  `Shell/ContentSizeReporter.cs`.
- **Verify:** with the taskbar on auto-hide, the panel bottom stays 12 px above where the
  taskbar appears. Turn on audio for a device: the panel grows to show the slider.

### Tray right-click menu
- **What:** "AirPlay panel" (bold, default), "Settings…", "View logs…", "Stop casting" (only
  while casting), "Start with Windows" (check mark), "Quit".
- **Code:** `App.BuildTrayMenu`; `TrayIcon.ShowMenu`.
- **Verify:** right-click while idle: there is no "Stop casting". Toggle "Start with Windows"
  and look at the Run key (see below).

### Single instance and "open the panel" launch
- **What:** launching the exe again (Start Menu, shortcut) does not start a second copy. The
  running copy opens its panel. A launch with `--background` (the Run key) starts hidden; any
  other first launch shows the panel once.
- **Code:** `App.OnStartup` (mutex `Local\AirPlayWindows.SingleInstance`, event
  `Local\AirPlayWindows.ShowWindow`); `Services/StartupManager.cs` (`LaunchedInBackground`).
- **Verify:** with the app running, open the Start Menu entry "AirPlay for Windows": the panel
  appears and the log shows `[app] another launch asked for the panel`. Task Manager still
  shows one `WinPlay.App.exe`.

### First run
- **What:** on the first launch for a Windows user, it pins the tray icon next to the clock.
  When the app was installed by Setup (Setup leaves `installed-by-setup.txt` next to the exe),
  Start with Windows stays as you chose it in Setup. A copy not installed by Setup turns Start
  with Windows on. Never forced again.
- **Code:** `App.FirstRunSetup`; marker `%LOCALAPPDATA%\AirPlayWindows\first-run-done`.
- **Verify:** only on a clean profile: the log shows `[app] first run: start with Windows left
  as Setup set it, pinning the tray icon` (or `first run: start with Windows on, pinning the
  tray icon` without Setup), then `[tray] tray icon pinned next to the clock`. Deleting the
  marker makes the next start a first run again.

### Theme
- **What:** the panel follows the Windows app theme live. It can be forced to Light or Dark.
  The acrylic backdrop and DWM-rounded corners fall back to a solid surface where DWM
  cannot provide them.
- **Code:** `Theme/ThemeManager.cs`, `Theme/Colors.*.xaml`, `Shell/Backdrop.cs`,
  `PanelWindow.ApplyTheme`.
- **Verify:** see the *Appearance* setting below.

### Smooth scrolling
- **What:** in Settings and in the Home device list, one wheel notch moves 40 px and glides
  for about 150 ms. Touchpads scroll proportionally. The log list keeps standard scrolling.
- **Code:** `Shell/SmoothScroll.cs`, enabled by the `ThinScrollViewer` style in
  `Theme/Controls.xaml`.
- **Verify:** open Settings and scroll one notch: the page glides rather than jumping.

### Memory trim after hide
- **What:** about 3 s after the panel hides (8 s after a background start, and when casting
  stops while hidden), it runs a compacting GC and empties the working set. It never does
  this while casting.
- **Code:** `Shell/MemoryTrimmer.cs`; callers `PanelWindow.HidePanel`, `App.OnStartup`,
  `MainViewModel.RefreshStatus`.
- **Verify:** Log level Debug, open and close the panel, and wait 3 s:
  `[ui] memory trimmed: working set X MB -> Y MB`. Task Manager → Details → Working set.
  Waiting in the tray, it uses about 23 MB after a quiet start and about 28 MB after the panel has
  been opened (working set). Private memory is higher: about 70 MB, and about 144 MB afterwards.

---

## Home page

### Device list
- **What:** every AirPlay receiver on the network, with stereo pairs and multi-room groups
  shown as one row (Control Center style). Each row has a round device glyph (TV, speaker,
  group), the name, and a subtitle (model or kind; status text while busy). Hover shows the
  members. "Looking for AirPlay devices…" with a spinner while nothing has been found. The
  header subtitle shows "N destinations available" or "Streaming to N destination(s)".
- **Code:** Core `Discovery/AirPlayBrowser.cs`, `Discovery/DevicePicker.cs`;
  `ViewModels/MainViewModel.cs` (`OnDevicesChanged`, `Apply`, `RefreshStatus`);
  `ViewModels/PickerRowViewModel.cs`; `Pages/HomePage.xaml`.
- **Changing network:** when the PC joins another Wi-Fi or wakes from sleep, the app searches again
  by itself. Devices that do not answer within 4 s are removed; new ones appear.
- **Verify:** devices appear within a few seconds of opening. Unplug a speaker: after about 2 minutes
  without an answer the row disappears, unless it is streaming. Log level Debug:
  `[discovery] found <name> (<subtitle>)`.

### Refresh
- **What:** the round ↻ button starts a new search: the network adapters are read again, and
  devices that do not answer within 4 s are removed (pressed during a search, it runs one more
  after it). The subtitle reads
  "Refreshing discovery…" meanwhile.
- **Code:** `HomePage.Refresh_Click` → `MainViewModel.RefreshDevices` →
  `AirPlayBrowser.Refresh`.
- **Verify:** click it: `[discovery] refresh: searching again`.

### Mirror Screen
- **What:** on receivers that advertise AirPlay screen support (Apple TV, Macs, AirPlay 2
  TVs, never HomePods), the "Mirror Screen" pill mirrors the primary display, or the one chosen in Settings. The badge turns
  blue, the subtitle reads "Mirroring your screen", and a live line shows
  "<width>×<height> · <fps> fps · <Mbps> Mbps" (plus " · Ultra" while the adaptive bitrate runs in the Ultra range: Ultra mode, or a target above 25 Mbps; the measured Mbps can be lower on a still screen) while the panel is open. Click again to stop.
  Clicking while it is still connecting cancels the start.
- **Code:** `MainViewModel.OnMirrorToggleAsync` → `Services/StreamController.cs`
  (`StartMirrorAsync`, `StopMirrorAsync`) → Core `Mirror/MirrorSession.cs` + Capture
  `ScreenMirrorSource.cs`. Stats: `Services/StatsSampler.cs`.
- **Verify:** turn it on for "TV". The log shows the stages, then
  `[mirror] mirroring to TV (sound on)` and `[mirror] first video frame sent`. For a TV that
  reports a 1920×1080 display, a 16:10 laptop screen gives a stats line like
  "1728×1080 · 60 fps · 11 Mbps" with Quality = Auto. The picture appears on the TV.

### Audio
- **What:** plays this PC's sound on the receiver. On speakers (HomePod, stereo pair, group)
  the whole row is the toggle, with a check mark when on. On TVs and Macs it is the "Audio"
  pill. A blue volume slider appears under the row while audio plays (0% mutes). Several
  destinations can play at once. A dropped connection reconnects by itself ("Reconnecting…").
- **Code:** `MainViewModel.OnAudioToggleAsync`, `OnVolumeAsync`, `PercentToDb`;
  `StreamController.StartAudioAsync`, `SetVolumeAsync`, `OnAudioFaulted`; Core
  `Raop/GroupSession.cs`, `Raop/RaopSession.cs`, `Audio/SystemAudioMover.cs`,
  `Ptp/PtpMaster.cs`.
- **Verify:** turn on a speaker, here "Living Room": `[audio] audio streaming to Living Room`;
  the PC speakers go silent if "Mute this PC while casting" is on. Move the slider:
  Trace-level `[audio] Living Room volume -X dB`.

### Laptop volume controls AirPlay (volume link)
- **What:** while this PC's sound plays on AirPlay (audio-only, or a mirror with sound), the
  laptop's volume keys, the Windows volume slider and the Windows volume popup set the AirPlay
  volume, like a Mac. Every device playing the sound follows one shared level. The laptop
  stays muted the whole time, so nothing is heard twice. The mute key mutes and unmutes the
  AirPlay devices. Row sliders (shown under audio rows and, now, under a mirror with sound)
  move the same level, and Windows follows them. The link starts at Settings → Starting volume, never at the laptop's
  own level or at a level the keys left on a row last cast, so the TV can't jump loud. When
  the last stream stops, the laptop gets back its own level and mute state.
- **Off:** each row slider sets its own device, and "Mute this PC while casting" decides
  whether the laptop plays too.
- **Mirror volume:** a mirror with sound has a row slider (`SET_PARAMETER volume` on the
  mirror session; TVs with AirPlay built in follow it). Linked, the TV takes the shared
  level when the mirror starts. Not linked, the TV keeps its own volume until the slider moves.
- **Never louder by surprise:** turning the link on mid-cast starts it at the quietest level a
  device plays at now. A mirror whose volume was never sent (the TV kept its own) counts as
  muted, so it can only get quieter; the keys bring it up. A mute-key mute ends with the cast. Volume requests time out after 2 s
  per device, so one stuck device does not block the others.
- **Code:** Core `Audio/SystemVolumeLink.cs` (mute, level notifications, re-mute, mute key,
  restore), `Audio/SystemAudioMover.cs` (`SetLinkVolume`/`LinkVolume`, `EnterStreaming(startPercent)`),
  `Audio/AirPlayVolume.cs` (% ↔ dB), `Mirror/MirrorSession.SetVolumeAsync`; App
  `StreamController` (`SetLinkedVolume`, `OnLaptopVolumeChanged`, coalescing
  `QueueVolumePush`), `MainViewModel.OnVolumeAsync`, `PickerRowViewModel.MirrorHasSound`.
- **Verify:** at a quiet volume, mirror to the TV with sound. The log shows
  `[audio] laptop volume controls AirPlay: "Speakers (...)" muted, level 25%`. Press volume
  down once: the Windows popup shows the level and the TV gets quieter (Trace:
  `[audio] laptop volume N% → AirPlay X dB` at Trace). Stop: `[audio] laptop volume released: ... back to N%`.
- **Known limits:** Windows unmutes the speakers for a few milliseconds on each volume-key
  press before the app mutes them again. The link stays on the output that was the default
  when casting started: plugging in headphones mid-cast does not move it (that device is not
  muted), and it still restores the original device at the end.

### Stop AirPlay
- **What:** a blue pill shown while anything is casting. Stops every mirror and audio
  stream, including starts that are still connecting. The tray menu's "Stop casting" does
  the same.
- **Code:** `HomePage.StopAll_Click` → `MainViewModel.StopAll` →
  `StreamController.StopAllAsync`; `App.BuildTrayMenu`.
- **Verify:** `[ui] stop all streams`, then `[app] casting stopped`; the tray icon is no
  longer blue.

### PIN pairing
- **What:** the first time a receiver needs it (many TVs with AirPlay built in do), the TV shows a
  4-digit PIN and the panel opens on Home with a "Pair with <name>" card: a 4-digit box,
  Pair and Cancel. The panel stays open while you look at the TV. Credentials are stored
  (DPAPI) and later connections are silent. The card closes by itself if pairing is
  abandoned (stop, a 120 s timeout).
- **Code:** `Pages/PinPromptView.xaml(.cs)`; `MainViewModel.RequestPinAsync`, `SubmitPin`;
  `StreamController.PairLeaderAsync`; Core `Hap/ReceiverPairing.cs`,
  `Hap/HapVerifiedPairing.cs`, `Hap/CredentialStore.cs`.
- **Verify:** Settings → Devices lists the receiver after pairing. The log shows
  `[pairing] paired with <name>; credentials stored` (never the PIN).

### Friendly errors
- **What:** the card subtitle shows short text instead of protocol errors: "Couldn't reach
  the device", "Pairing needed — try again", "Device not ready yet — try again",
  "Couldn't connect — try again", "Cancelled", "Mirroring ended by the device". The full
  error is in the log.
- **Code:** `MainViewModel.FriendlyError`, `PickerRowViewModel.OnStage/OnStreamEnded`.
- **Verify:** turn off the TV while mirroring: the card shows "Mirroring ended by the device"
  and the log shows `[mirror] mirroring to TV ended by the receiver` with the cause.

### Start with Windows switch and AirPlay Settings row
- **What:** the footer of Home has a Start with Windows switch (the same setting as in
  Settings → General) and the only entry into Settings, the "AirPlay Settings ›" row.
- **Code:** `Pages/HomePage.xaml`; `MainViewModel.StartWithWindows`.

---

## Settings

All are in `Settings/AppSettings.cs` (`AppSettings`), saved to
`%LOCALAPPDATA%\AirPlayWindows\settings.json` on every change, and bound through
`ViewModels/SettingsViewModel.cs`. Each change is logged as `[settings] <what>` (except `LastGoodMbps`, saved silently). Defaults
come from `new AppSettings()`; "Reset all settings" restores them.

Default `settings.json`:

```json
{
  "HotkeyEnabled": true,
  "Theme": "System",
  "MirrorFps": 60,
  "MirrorQuality": "Auto",
  "UltraEnabled": false,
  "LastGoodMbps": {},
  "MirrorDisplayId": null,
  "MirrorIncludesAudio": true,
  "HdrMatch": "Auto",
  "HdrCheckedAt": null,
  "HdrCheckSummary": null,
  "LaptopVolumeControlsAirPlay": true,
  "MuteThisPcWhileCasting": true,
  "DefaultVolumePercent": 25,
  "SendNowPlaying": true,
  "LogLevel": "Info",
  "WriteLogFile": true,
  "MaxLogFileMB": 1
}
```

### GENERAL

| Setting | What it does | Default | Applied where | How to verify |
|---|---|---|---|---|
| Start with Windows | Starts the app hidden in the tray at sign-in. Not in settings.json: the Run key is the truth. | Your Setup choice (on by default); a copy not installed by Setup turns it on at first run | `Services/StartupManager.cs` → `HKCU\…\Run`, value `WinPlay` = `"<exe>" --background`; `MainViewModel.StartWithWindows` | `reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v WinPlay`. Log `[app] start with Windows on/off`. |
| Keyboard shortcut | Ctrl+Alt+A opens and closes the panel. The status line shows "Ctrl+Alt+A", "Off", or "In use by another app" (orange). | On | `App.OnSettingsChanged` → `TrayIcon.SetHotkeyEnabled` (`RegisterHotKey`) | Toggle off: Ctrl+Alt+A does nothing; log `[tray] panel shortcut Ctrl+Alt+A turned off`. |
| Appearance | System (follow Windows) / Light / Dark. Applies at once. | System | `App.OnSettingsChanged` → `ThemeManager.Apply` | Pick Dark with Windows in light mode: the panel turns dark at once; log `[ui] theme changed to dark (setting Dark)`. |
| Language | System (follow Windows) / English / Türkçe. Applies at once. | System | `App.OnSettingsChanged` → `Loc.Apply` | Pick Türkçe: the panel and the tray menu turn Turkish at once; log lines stay English. |

### SCREEN MIRRORING (display, frame rate, sound and HDR colours apply the next time mirroring starts; quality and Ultra apply at once)

| Setting | What it does | Default | Applied where | How to verify |
|---|---|---|---|---|
| Display to mirror | Which display the TV shows. Listed only when more than one is connected, or when the chosen one is missing. Saved by the monitor's device path, which survives a restart and re-plugging; the main display is saved as `null` and follows Windows. Not connected at the start: the main display is mirrored. Disconnected while mirroring: the TV keeps the last picture until it is back. | Main display (`null`) | `AppSettings.MirrorDisplayId` → `StreamController.StartMirrorAsync` → `ScreenMirrorSource(displayId:)` → Capture `DisplayList.Open` | Pick the second display and mirror: `[capture] mirroring the display chosen in Settings`. `tools/FreezeTest` mode `displays` checks every display without a TV. |
| Frame rate | 30 or 60 fps capture and encode. | 60 fps | `StreamController.StartMirrorAsync` → `new ScreenMirrorSource(settings.MirrorFps, …)` | Start mirroring: `[mirror] starting mirroring to TV (…) at 30 fps …` and `[encoder] capture … → encode … @ 30fps`. The stats card target shows "x / 30". |
| Quality | Auto (adaptive), High 25, Balanced 12, Data saver 6 Mbps, and Ultra (adaptive, only shown when the Ultra switch is on). Auto starts at width × height × fps × 0.10 bits (or the receiver's last good rate) and moves between 6 and 25 Mbps, or up to C with Ultra on. Ultra moves between 25 and C and starts at the receiver's last good rate, or 0.8 × C when none is saved (clamped to 25..C). C = min(receiver cap, network cap). High/Balanced/Data saver are fixed, held at C if above it. A change while mirroring re-plans the running cast at once (same receiver, link and encode size; the saved last good rate is not used again): the target is clamped into the new range, or jumps to the new start when that is higher (Auto → Ultra), and probing starts again. See "Adaptive bitrate" below. | Auto | `AppSettings.BitrateFor`, `AppSettings.ModeFor` → `StreamController.StartMirrorAsync` (`AdaptiveBitrate`) → Core `Mirror/BitratePlan.cs` → `ScreenMirrorSource` (`chooseStartBitrateMbps`) | `[bitrate] TV: bitrate plan: Auto adaptive 6-25 Mbps, start 11 (estimate) …`, then `[encoder] capture … → encode … N Mbps (adaptive start)`. Fixed: `bitrate plan: High fixed 25 Mbps …`. Changed mid-cast: `bitrate plan: … (changed during the cast)`, then `re-plan: …`. |
| Ultra | Adds the fifth quality segment "Ultra · 25+ Mbps" and lets Auto climb above 25 Mbps. Turning it off while Ultra is picked sets Quality back to Auto. A settings.json with `"MirrorQuality": "Ultra"` but Ultra off loads as Auto. Applies to a running cast at once (Auto with Ultra on can climb past 25 Mbps right away). | Off | `AppSettings.UltraEnabled`; `SettingsViewModel.UltraEnabled`, `IsQualityUltra`; `SettingsPage.xaml` (Ultra row, Ultra segment); `SettingsStore.Sanitize` | Turn it on: the segment appears, log `[settings] Ultra quality on`. Pick Ultra and mirror: `bitrate plan: Ultra adaptive 25-50 Mbps …` on a TV with AirPlay (Wi-Fi permitting). The stats line ends in "· Ultra" while the target is in the Ultra range. |
| Include sound | Sends this PC's sound inside the mirroring session (the TV keeps A/V in sync). It is also skipped when the TV does not grant an audio stream. An Audio-only stream to the same device is stopped first, and the mirror carries the sound. | On | `StreamController.StartMirrorAsync` (`withAudio`) | `[mirror] mirroring to TV (sound on|off)`. |
| Match HDR colours | **Auto** (the original behaviour): when Windows reports HDR for the display, capture the FP16 desktop and tone-map it to SDR BT.709 at the display's SDR white level; checked at every mirroring start, so HDR turned on later needs nothing. **On**: also ask for the FP16 desktop when the display does not report HDR (a display or driver that misreports it); an SDR desktop that comes back as FP16 is mapped at the 80-nit reference. **Off**: ask only for the legacy 8-bit capture. Some PCs return FP16 even then, so it is still mapped (log `HDR match Off, but Windows returned FP16 anyway`). **Run HDR match** checks the display (HDR on/off, colour space, SDR white level, whether the FP16 capture opens; the capture probe is skipped while mirroring), saves the result (`HdrCheckedAt`, `HdrCheckSummary`) and shows one sentence, kept as "Last check …" for later visits. | Auto | `AppSettings.HdrMatch` (`HdrMatchMode` in `Capture/DisplayColorCheck.cs`); `SettingsViewModel.IsHdrAuto/On/Off`, `RunHdrCheck`; `Services/HdrMatchCommand.cs`; `StreamController.StartMirrorAsync` → `ScreenMirrorSource(hdrMatch:)` → `DesktopDuplicator(hdrMatch)` | Run HDR match on a PC with HDR on: `[settings] HDR match check: HDR on (RgbFullG2084NoneP2020), SDR white N nits, FP16 capture ok, setting Auto`. Mirror: `[capture] display HDR on (…), SDR white N nits, capture R16G16B16A16_Float, HDR match Auto → tone-mapped to SDR BT.709`. |

**`WinPlay.App.exe --hdr-match [auto|on|off] [--out <file>]`** (for Setup, silent). Runs the
same check, saves the result to settings.json and, when a mode is given, the HDR match
choice; without a mode the saved choice is kept. It runs before the single-instance check:
no window, no signal to a running copy, no Run key, about 0.3 s. A running copy keeps its
settings in memory and overwrites settings.json at its next change, so call it while the app
is closed (Setup closes it before copying). `--out` writes `result=`, `hdr=`, `colorspace=`,
`sdrwhite=`, `fp16=`, `setting=`, `summary=` lines (UTF-8). Exit codes: **0** HDR on and
matched; **1** HDR off (standard display, nothing to match now); **2** HDR on, SDR white level
unknown (240 nits assumed); **3** HDR on, the FP16 capture would not open (the TV may look
washed out; advise turning HDR off while mirroring); **4** the check failed; **5** bad
arguments (nothing saved). Code: `Services/HdrMatchCommand.cs`, called first in `App.OnStartup`.

`LastGoodMbps` (not shown in the UI): the highest bitrate held clean 20 s, per receiver id. It
is saved silently when a mirror stops (`[bitrate] <name>: last good bitrate N Mbps saved`, no
`[settings]` line), keeps at most 32 receivers at 6-100 Mbps, and the next start uses it.

### AUDIO

| Setting | What it does | Default | Applied where | How to verify |
|---|---|---|---|---|
| Laptop volume controls AirPlay | The laptop's volume keys and Windows slider set the volume of every AirPlay device playing this PC's sound, and the laptop stays muted. See "Laptop volume controls AirPlay" above. Applies at once, even mid-stream. | On | `AppSettings.LaptopVolumeControlsAirPlay` → `StreamController.ApplySettings` → `SystemAudioMover.SetLinkVolume(on, QuietestPlayingPercent())` → `Audio/SystemVolumeLink` | `[settings] laptop volume controls AirPlay on/off` and `[audio] laptop volume controls AirPlay: on/off`; while casting, `... "<device>" muted, level N%`. |
| Mute this PC while casting | Only when the volume link is off (shown "Always on" and dimmed while it is on). Mutes the default output device while its sound plays on a receiver (or in a mirror with sound), so it is not heard twice. Unmutes that same device afterwards. Applies at once, even mid-stream. If the device was already muted it is left alone. | On | `StreamController.ApplySettings` → `SystemAudioMover.MuteLocalOutput`; `EnterStreaming`/`ExitStreaming` | `[audio] muted local output "<device>" while casting`, then `unmuted …` when the last stream stops. |
| Starting volume | Volume (0–100%, 5% steps) for an audio stream that is not playing yet, and the level the volume link starts at. Mapped to dB: −30 + % × 0.3; 0% = mute (−144 dB). | 25% (was 60%) | `MainViewModel.ApplySettings` → `PickerRowViewModel.SetVolumeSilently`; new rows in `MainViewModel.Apply`; `PercentToDb` | Change it, then turn audio on: the slider starts at the new value. |
| Show what's playing on the TV | Sends title, artist, album and cover art of what Windows is playing (Spotify, a browser, any app using media controls) to **audio** destinations. Event-driven; runs only while audio streams. Mirroring alone sends none. | On | `MainViewModel.UpdateNowPlaying` → `Services/NowPlayingService.cs` → `StreamController.PushNowPlayingAsync` | While audio plays: `[nowplaying] started`; Debug shows `"<title>" — <artist> (+N KB art)`. Turn it off: `[nowplaying] stopped`. |

### DEVICES

| Item | What it does | Applied where | How to verify |
|---|---|---|---|
| Paired devices list | Every receiver with stored PIN-pairing credentials, named by discovery when it is on the network ("Not on the network right now" otherwise). Re-read on every visit. | `SettingsViewModel.RefreshPairedDevices` → `StreamController.ListPairedDevices` → `CredentialStore.ListDeviceIds` | After pairing the TV it shows "TV" with its device id. |
| Forget (per device) | Inline confirm, then deletes that device's credentials. The next connection asks for a PIN again. | `SettingsViewModel.Forget` → `StreamController.Forget` → `CredentialStore.Remove` | `[settings] forget paired device <name>`; the row disappears. |
| Forget all devices | Inline confirm ("Every TV will ask for its PIN again."), then clears the store. | `SettingsViewModel.ForgetAll` → `CredentialStore.Clear` | "No paired devices." text. |

Forgetting a TV means someone has to read its PIN on the TV again to pair.

### ADVANCED

| Setting | What it does | Default | Applied where | How to verify |
|---|---|---|---|---|
| Log level | Errors / Warnings / Info / Debug / Trace. The minimum level recorded (in memory and in the file). The description line explains each level. | Info | `App.ApplyLogSettings` → `Log.MinimumLevel` | Set Trace and start mirroring: `[rtsp] … → SETUP …` lines appear. The Logs page footer reads "Recording everything (Trace)". |
| Save log to file | Writes the log to `%LOCALAPPDATA%\AirPlayWindows\airplay.log` (rotating). Off keeps only the in-memory buffer (2000 entries). | On | `Log.ConfigureFile(dir, WriteLogFile, …)` | Off: Logs → Open log file says "Saving to file is off (Settings › Advanced)". |
| Log file size | 1 / 5 / 10 / 20 MB per file, five files kept ("Up to N MB on disk"). | 1 MB | `Log.ConfigureFile(dir, …, MaxLogFileMB × 1,000,000, 5)` | `[app] logging: level Info, file on (5 MB x 5)`. |
| View logs | Opens the Logs page. | — | `SettingsPage.ViewLogs_Click` | — |
| Open log folder | Opens Explorer at the log folder. | — | `SettingsViewModel.OpenLogFolder` | — |
| Reset all settings | Inline confirm, then every `AppSettings` value back to its default. Paired devices and Start with Windows are kept; the learned per-receiver bitrates (`LastGoodMbps`) are cleared and Ultra goes off. | — | `SettingsViewModel.ResetAll` → `SettingsStore.Reset` | `[settings] reset all settings to defaults`; settings.json shows the defaults. |

### ABOUT
The "About AirPlay for Windows" row opens the About page.

---

## Logs page ("advanced logging")

| Feature | What it does | Code | How to verify |
|---|---|---|---|
| Live list | The last 2000 entries, newest at the bottom, following new entries unless you scroll up (then a "jump to newest" button appears). Monospace time, level dot (grey/blue/orange/red), `[category]`, message. Click a row (or Enter/Space) to expand the full message and exception. Virtualized. | `ViewModels/LogsViewModel.cs`, `Pages/LogsPage.xaml(.cs)` | Open it while casting: new lines appear within 250 ms. |
| Level chips | All / Info+ / Warnings+ / Errors (a view filter; what gets *recorded* is the Settings log level). | `LogsViewModel.LevelFilter`, `PassesFilters` | Errors shows only red rows. |
| Category filter | "Filter" opens chips for every category seen so far. Selecting any limits the list to those; "All categories" clears. The button shows "Filter (N)". | `LogsViewModel.Categories`, `NoteCategory` | Select `mirror` and `encoder` while mirroring. |
| Search | Matches message, category and exception text, 250 ms after typing stops. | `LogsViewModel.SearchText`, `ApplySearch` | Type `keyframe`. |
| Pause / Resume | Freezes the list; new entries are counted ("Paused · N new") and added on resume. | `LogsViewModel.IsPaused` | — |
| Copy | Copies the selected rows (Ctrl+C), or all visible rows when nothing is selected, in log-file format. | `LogsPage.CopyRows` | Footer "Copied N lines". |
| Clear | Empties the in-memory buffer and the list. Files are kept. | `LogsViewModel.Clear` → `Log.ClearBuffer` | Footer "Cleared (log files are kept)". |
| Open log file / Open folder | Opens `airplay.log` in its default app, or the folder in Explorer. | `LogsPage.OpenFile_Click`, `OpenFolder_Click` | — |
| Export diagnostics… | Save dialog (default `Documents\AirPlay-diagnostics-yyyyMMdd-HHmmss.zip`). The zip holds all log files, `system.txt` (app, Windows, CPU, RAM, GPUs, displays, modes, HDR, process memory, live mirroring stats), `devices.txt` (every device with ports, feature bits and TXT records, plus paired status), and `settings.json`. **Never credentials** (`credentials.dat` is never read; the `pk` TXT value is omitted). Explorer opens with the zip selected. | `Services/DiagnosticsExport.cs` | Open the zip: four entries/folders, no `credentials.dat`. Log `[app] diagnostics saved (N KB, M ms)`. |
| Stats card (while mirroring) | Per destination: size, fps (actual / target), Mbps (actual / target), keyframes, frames sent / dropped, HDR ("On (tone-mapped)"), capture recoveries, encoder name, encoder restarts, congestion events, uptime. Updated every second while the panel is open. | `LogsViewModel.MirrorStatsCard`, `Services/StatsSampler.cs`, Core `Mirror/MirrorStats.cs` | Mirror to the TV and open Logs: the card appears at the top. |
| Recording line | The footer says what is being recorded ("Recording Info and above · more detail in Settings"). | `LogsViewModel.RecordingText` | — |

---

## About page

| Feature | What it does | Code |
|---|---|---|
| Identity | App icon, "AirPlay for Windows", "Version <version>", "Panel-only · WPF · .NET 8". | `Pages/AboutPage.xaml(.cs)`, `App.Version` |
| Memory | Private memory and working set, refreshed every 2 s only while the page is visible. | `AboutPage.UpdateMemory` |
| Data folder | Opens `%LOCALAPPDATA%\AirPlayWindows` (settings and logs). | `AboutPage.DataFolder_Click` |
| View logs | Opens the Logs page. | `AboutPage.Logs_Click` |
| Quit AirPlay | Stops casting (speakers restored first), removes the tray icon, exits. | `AboutPage.Quit_Click` → `App.Quit` |

---

## Behind the scenes (no control, always on)

| Feature | What it does | Code | How to verify |
|---|---|---|---|
| HDR-correct picture | With Windows HDR on, the desktop is captured as FP16 and tone-mapped to SDR BT.709 on the GPU, so the TV matches the laptop. This is what the **Match HDR colours** setting controls (Auto by default). | Capture `DesktopDuplicator`, `HdrToSdrConverter` | `[capture] HDR desktop: FP16 scRGB capture, tone-mapped to SDR BT.709`. Stats card HDR "On (tone-mapped)". |
| BT.709 limited range | NV12 is produced in studio range (16–235) BT.709 and signalled as such. | Capture `GpuColorConverter`, encoder `SetBt709` | Debug: `[capture] luma Y min=16 … max=235`. |
| Adaptive bitrate | At connect: recognise the receiver from its `/info` model (`AppleTV6,x`+ = Apple TV 4K cap 100; `AppleTV5,x` = Apple TV HD cap 50; older Apple TV cap 20; anything else = TV with AirPlay cap 50, H.264 level 4.2) and read the link that routes to it (Wi-Fi cap = 0.25 × transmit rate, halved under 50% signal; Ethernet cap = 0.5 × link speed; virtual adapters and unknown = no cap). While mirroring in Auto or Ultra, once a second. Probe phase (from the start and after every mid-cast re-plan) until the first trouble: every 5 s clean with a send backlog under 50 ms raises 25 % (at least 2 Mbps), up to the maximum (11 → 50 Mbps in 7 steps, ~35 s); reaching the maximum ends it too. After that: trouble (new congestion, new dropped frames, or send backlog over 150 ms) cuts the target to 70% (5 s cooldown); at the floor Ultra hands over to the Auto range, then Auto at 6 Mbps drops to 30 fps. 20 s clean restores 60 fps first, then raises 10% (at least 1 Mbps). The bitrate changes live through ICodecAPI; if the encoder refuses, it restarts at the new rate with an IDR. Resolution never changes mid-cast. Rates passed through while probing (held 5 s) never count as good. The highest rate that stayed clean 20 s is saved per receiver (`LastGoodMbps`) when the mirror stops and is the next start. The 1 s loop runs only while a mirror runs. | Core `Mirror/ReceiverProfile.cs`, `Mirror/BitratePlan.cs`, `Mirror/BitrateController.cs`; `Services/NetworkProbe.cs`; `StreamController.AdaptiveBitrate`; Capture `ScreenMirrorSource.SetTargetBitrate`, `SetFrameRate`, `IH264Encoder.TrySetBitrate` | Logs page, category `bitrate`: `link to …`, `bitrate plan: …`, then `clean 5 s (probing), raise 11 -> 14 Mbps (Auto 6-50 Mbps)` lines, `cut`/`raise` lines, `re-plan: …` on a mid-cast quality change, and `last good bitrate N Mbps saved`. FreezeTest `br` mode for the live encoder change. Unit tests: `BitratePlanTests`, `BitrateControllerTests`, `ReceiverProfileTests`. |
| Resolution from the TV | The encode size fits the desktop into the receiver's advertised display. | `ScreenMirrorSource.NegotiateEncodeSize` | `codec packet sent (encode 1728x1080, display 1920x1080)`. |
| Hardware encoder | GPU H.264 MFT (AMD/Intel/NVIDIA/Qualcomm), software MFT fallback. GOP 2 s and forced keyframes through ICodecAPI. | `HardwareH264Encoder`, `MediaFoundationH264Encoder`, `CodecApi` | `[encoder] using Hardware H.264 (AMD) - MFT "AMDh264Encoder"`. FreezeTest `kf` mode. |
| Freeze-proof mirroring | Capture rebuilds itself, a stalled encoder restarts, a wedged one is abandoned, congestion drops to the next keyframe, and frames are encrypted only when sent. | see [ARCHITECTURE.md §11](ARCHITECTURE.md#11-recovery-mechanisms) | `tools/FreezeTest` (default mode); Logs stats card Recoveries/Restarts/Congestion. |
| FairPlay optional | Receivers without FairPlay (`/fp-setup` → 404, as on many TVs with AirPlay built in) mirror with pair-verify keys only. | `MirrorSession.ConnectAsync` | `[mirror] receiver has no FairPlay (404) - using pair-verify keys only`. |
| Multi-room and stereo pairs | One session per member on a shared PTP clock; one capture teed to all. | Core `GroupSession`, `PtpMaster`, `BroadcastAudioSource` | Stream to a stereo pair: both speakers play. |
| Crash safety | Unhandled exceptions are logged; UI exceptions do not close the app. | `App.HookUnhandledExceptions` | `[app] unhandled UI exception` with the stack trace. |
