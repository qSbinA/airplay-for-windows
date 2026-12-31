# Architecture

How AirPlay for Windows is built, from the tray icon down to the TCP socket. This file
describes the code as it is. When the code and this file disagree, the code wins, and this
file should be fixed. What each feature does for you is in [USAGE.md](USAGE.md), and the
contribution rules are in [CONTRIBUTING.md](../CONTRIBUTING.md).

Pointers name a file plus a type or member (for example
`Services/StreamController.cs` → `StartMirrorAsync`) rather than line numbers. Paths under
`src/WinPlay.App/` are written relative to that folder when the context is obviously the app.

---

## 1. Project layout

| Project | Path | TFM | Role |
|---|---|---|---|
| `WinPlay.App` | `src/WinPlay.App` | `net8.0-windows10.0.22621.0`, WPF, x64, `WinExe` | The tray app. Panel-only UI, view models, services, settings, tray. Output `WinPlay.App.exe` (the name is load-bearing; see §13). |
| `WinPlay.Core` | `src/WinPlay.Core` | `net8.0` (marked Windows-only) | Protocol engine: mDNS/DNS-SD, HAP pairing, RTSP, RAOP audio, PTP, FairPlay SAP, mirroring session and send queue, logging. No UI and no GPU. |
| `WinPlay.Capture` | `src/WinPlay.Capture` | `net8.0-windows10.0.22621.0`, unsafe | Screen capture and H.264 encode: DXGI Desktop Duplication, HDR tone map, D3D11 video processor, Media Foundation encoders, ICodecAPI. |
| `WinPlay.Core.Tests` | `tests/WinPlay.Core.Tests` | `net8.0` | xUnit tests (256). Core only. |
| `WinPlay.DiscoveryCli` | `tools/WinPlay.DiscoveryCli` | `net8.0-windows…` | `winplay.exe` CLI: `discover`, `info`, `play`, `pair`, `mirror`. Uses Core and Capture directly. See [USAGE.md](USAGE.md#the-command-line-tool). |
| `WinPlay.FreezeTest` | `tools/FreezeTest` | `net8.0-windows…`, WinForms | Hardware harness for capture/encode recovery, no TV needed. See [tools/FreezeTest/README.md](../tools/FreezeTest/README.md). |

Third-party packages (no others): `NAudio.Wasapi` 2.2.1, `BouncyCastle.Cryptography` 2.4.0,
`System.Security.Cryptography.ProtectedData` 8.0.0 (Core); `Vortice.Direct3D11`,
`Vortice.MediaFoundation`, `Vortice.D3DCompiler` 3.6.2 (Capture). The app adds none.
There is no Windows App SDK and no WinUI.

Shared build properties (version, product "AirPlay for Windows") are in
`Directory.Build.props`. `WinPlay.sln` and `WinPlay.slnx` list the same six projects; many .NET 8
SDKs cannot read `.slnx`, so build `WinPlay.sln`.

### App folder map (`src/WinPlay.App`)

```
App.xaml(.cs)          entry point: single instance, startup, tray menu, settings dispatch, quit
app.manifest           PerMonitorV2 DPI, Windows 10/11
Assets/                winplay.ico (exe), tray-light/dark/casting.ico, airplay-badge-light/dark/casting.png
Shell/                 PanelWindow, Navigator, ContentSizeReporter, PanelPlacement, Backdrop,
                       MemoryTrimmer, SmoothScroll
Pages/                 HomePage, SettingsPage, LogsPage, AboutPage, PinPromptView (UserControls)
ViewModels/            ObservableObject, MainViewModel, PickerRowViewModel, SettingsViewModel
                       (+ PairedDeviceViewModel), LogsViewModel (+ LogRow, CategoryFilter,
                       MirrorStatsCard, BulkObservableCollection)
Services/              StreamController, NowPlayingService, StatsSampler, StartupManager,
                       TrayPromotion, DiagnosticsExport, NetworkProbe
Settings/AppSettings.cs AppSettings, SettingsStore, SettingsJsonContext
Theme/                 Colors.Light.xaml, Colors.Dark.xaml, Controls.xaml, ThemeManager,
                       Converters (BoolToVisibilityConverter), Spinner
Tray/TrayIcon.cs       Shell_NotifyIcon, popup menu, RegisterHotKey, WM_SETTINGCHANGE, TaskbarCreated
```

### What this fork changed (relative to WinPlay 0.1.1)

In short:

- **App rewritten** from a WinUI 3 main window + flyout to a panel-only WPF app. Deleted:
  `MainWindow`, `FlyoutWindow`, `Package.appxmanifest`, the MSIX tile assets,
  `Services/DiagnosticsLog.cs`. New: everything under `Shell/`, `Pages/`, `Settings/`,
  `Theme/`, plus `ViewModels/SettingsViewModel.cs`, `ViewModels/LogsViewModel.cs`,
  `Services/StatsSampler.cs`, `Services/DiagnosticsExport.cs`, `Services/TrayPromotion.cs`.
  Heavily changed: `App.xaml.cs`, `Tray/TrayIcon.cs`, `Services/StreamController.cs`,
  `Services/NowPlayingService.cs`, `ViewModels/MainViewModel.cs`.
- **Core:** new `Diagnostics/Log.cs` and `Mirror/MirrorStats.cs`; new
  `Mirror/MirrorSendQueue.cs` (encrypt-at-send, keyframe resync, `QueuedBytes`); new
  `Mirror/BitratePlan.cs`, `Mirror/BitrateController.cs`, `Mirror/ReceiverProfile.cs`
  (adaptive bitrate); new `Audio/SystemVolumeLink.cs`, `Audio/AirPlayVolume.cs` (laptop
  volume link); `MirrorSession.SetVolumeAsync`, `ReceiverModel`; `MirrorSession`
  (FairPlay optional, `Ended` event, stats, congestion handling, codec-packet resend);
  `SystemAudioMover.MuteLocalOutput`; `CredentialStore.ListDeviceIds/Clear`; logging added
  throughout (`AirPlayBrowser`, `MdnsClient`, `RtspConnection`, `Hap*`, `RaopSession`).
- **Capture:** new `HdrToSdrConverter.cs` and `CodecApi.cs`; `DesktopDuplicator` (FP16
  `DuplicateOutput1`), `GpuColorConverter` (BT.709 limited range), `HardwareH264Encoder`
  (ICodecAPI GOP and forced keyframes, stall detection, wedged-MFT abandonment),
  `ScreenMirrorSource` (capture rebuild, encoder watchdog, stats).
- **Tests:** `MirrorSendQueueTests.cs`, `LogTests.cs` (and more, 256 in total).
- **Tools:** `tools/FreezeTest`, `WinPlay.sln` (for SDK 8).

The user-facing summary of these changes is in [CHANGELOG.md](../CHANGELOG.md).

---

## 2. Process and thread model

One process, `WinPlay.App.exe`. It runs always, in the tray.

| Thread | Created by | Runs | Notes |
|---|---|---|---|
| UI (STA, WPF dispatcher) | WPF | All UI, all view models, the tray's hidden window (`TrayIcon` is created on it, so tray clicks, hotkey and `WM_SETTINGCHANGE` arrive on it), `DispatcherTimer`s (`MemoryTrimmer`, `StatsSampler`, Logs drain/search, About memory) | Everything public on `MainViewModel` is UI-thread only. Worker threads marshal with `Dispatcher.BeginInvoke` (`MainViewModel.Post`). |
| Thread pool | various | mDNS receive loop (`MdnsClient.ReceiveLoopAsync`), browse loop (`AirPlayBrowser.QueryLoopAsync`), all `StreamController` start/stop/reconnect work, RTSP I/O, RAOP and mirror loops (timing, sync, feedback, heartbeat, event channel), `MirrorSession.SendLoopAsync` (blocks on the send queue), PTP loops, log file writer (`Log.WriterLoopAsync`), the `AdaptiveBitrate` 1 s `PeriodicTimer` loop (one per adaptive mirror), `VolumePushLoopAsync` (only while the volume changes). `SystemVolumeLink` endpoint-volume callbacks arrive on a COM worker thread | Async; no locks are held across awaits on the UI thread. |
| `WinPlay-Mirror` (MTA, Highest) | `ScreenMirrorSource.StartAsync` | Capture → convert → encode loop, paced to the frame rate | One per mirroring destination. |
| `WinPlay-HwEncoder` | `HardwareH264Encoder` ctor | Async MFT event loop (`TransformNeedInput`/`HaveOutput`) | Abandoned (left parked) when the MFT is wedged. |
| `WinPlay-MirrorAudio` (Highest) | `MirrorSession.StartStreamingAsync` | ALAC RTP pump for audio inside a mirror session | Only when the mirror carries sound. |
| (unnamed, Highest) | `RaopSession` | ALAC RTP pump for an audio session | One per receiver session. |
| `WinPlay-ProcLoopback` | `ProcessLoopbackCapture` | WASAPI process-loopback capture | One per capture source. |

Events raised by Core (`MirrorSession.StageChanged`, `Ended`, `GroupSession.Faulted`,
`AirPlayBrowser.DevicesChanged`, `Log.EntryWritten`) are raised on worker threads.

---

## 3. Startup, single instance and shutdown

`App.OnStartup` (`App.xaml.cs`), in order:

1. `HookUnhandledExceptions`: `DispatcherUnhandledException` (logged, marked handled so the
   tray app survives), `AppDomain.UnhandledException` (logged and flushed),
   `TaskScheduler.UnobservedTaskException` (logged, observed).
2. **Single instance.** `new Mutex(true, "Local\AirPlayWindows.SingleInstance")`. If it
   already exists, the second process calls `AllowSetForegroundWindow(ASFW_ANY)`, sets the
   event `Local\AirPlayWindows.ShowWindow`, and exits. The running copy waits on that event
   with `ThreadPool.RegisterWaitForSingleObject` and calls `ShowPanel()` on the UI thread.
3. `SettingsStore.Load()` → `ApplyLogSettings` (level and file sink) → first log line
   `AirPlay Windows <ver> starting (pid, runtime, OS[, background])`.
4. `ThemeManager.Apply(settings.Theme)`.
5. `new MainViewModel(Dispatcher)`: creates `StreamController`, `NowPlayingService`,
   `StatsSampler`, and `AirPlayBrowser`, and **starts discovery** at once. Then
   `ApplySettings(settings)`.
6. `new TrayIcon(tooltip, iconPath)`: hidden top-level window class `WinPlayTrayWindow`,
   `Shell_NotifyIcon(NIM_ADD)`, then `SetHotkeyEnabled(settings.HotkeyEnabled)`. A failure
   is logged; the app then opens the panel on launch only.
7. `new PanelWindow(vm)`: `EnsureHandle`, DWM corners and backdrop, `Navigator.ResetToHome()`
   (creates `HomePage`). The window is not shown yet.
8. Subscribe `SettingsStore.Changed` → `App.OnSettingsChanged`.
9. `FirstRunSetup()`: only if `%LOCALAPPDATA%\AirPlayWindows\first-run-done` is missing:
   turn on Start with Windows, write the marker, then try `TrayPromotion.Promote` once a
   second for 10 s.
10. `StartupManager.RefreshIfEnabled()`: re-points the Run value at this exe if it moved.
11. Logs `started in N ms`. A normal launch shows the panel. A `--background` launch (the
    Run key) does not; it schedules `MemoryTrimmer` after 8 s instead.

**Quit** (`App.QuitAsync`, from the tray menu or the About page): unhook settings, hide the
panel, remove the tray icon, `RestoreSpeakers()` first (unmute at once), then
`MainViewModel.DisposeAsync()` with a 5 s cap, close the window, `Log.Shutdown()`, release
the mutex, `Shutdown(0)`.

**Sign-out / shutdown** (`App.OnSessionEnding`): restore speakers, dispose streams on the
thread pool with a 3 s cap, remove the tray icon, `Log.Shutdown()`.

---

## 4. The panel shell (`Shell/`)

```
PanelWindow (Window, borderless, Topmost, no taskbar button)
 └─ Border "Surface"      PanelTintBrush (acrylic) or PanelSolidBrush (fallback), 1 px stroke
     └─ ContentSizeReporter   measures content at unlimited height → NaturalHeightChanged
         └─ Grid "Root"       (fade/slide-in on show)
             └─ ContentControl "PageHost"   ← Navigator puts the current page here
```

### PanelWindow (`Shell/PanelWindow.xaml(.cs)`)
- Built once in `App.OnStartup` and reused for the life of the app. `OnClosing` cancels
  close (Alt+F4 hides) unless `AllowClose()` was called by Quit.
- `ShowPanel(page)`: cancels a pending memory trim, resets to Home (or navigates to `page`
  without animation), refreshes Start with Windows, `PlaceNow()`, `Show()`, activates
  (`SetForegroundWindow` fallback), `AnimateIn()` (12 px slide up + fade, 160 ms), sets
  `MainViewModel.PanelVisible = true`, raises `PanelVisibilityChanged`.
- `HidePanel()`: records the hide time, `Hide()`, `PanelVisible = false`,
  `Navigator.OnPanelHidden()` (drops non-Home pages), schedules `MemoryTrimmer` unless
  streaming.
- `Toggle()` (tray left-click and hotkey): hides if visible; otherwise shows, except within
  400 ms of the last hide (`ToggleGuardMs`). Without the guard, clicking the tray icon to
  close would deactivate-hide and then reopen.
- Auto-hide: `Deactivated` hides the panel, except while the PIN card is open
  (`IsPinPromptOpen`) or a page set `AutoHideSuspended` (the diagnostics Save dialog). When
  the PIN card closes while the panel is inactive, the skipped hide is done then.
- Esc (`OnPreviewKeyDown`): cancel the PIN card, else `Navigator.Back()`, else hide.
- Sizing: `QueueResize()` (coalesced at `DispatcherPriority.Loaded`) → `PlaceNow()` measures
  `Surface` at width 360 and infinite height, calls `PanelPlacement.Compute`, and applies
  position and size with one `SetWindowPos`. Triggered by `ContentSizeReporter`,
  navigation, show, and `WM_DPICHANGED`.
- Theme: `ApplyTheme(dark)` calls `Backdrop.TryApplyAcrylic`; if that fails it paints a
  solid surface and sets the composition background colour.

### Navigator (`Shell/Navigator.cs`)
- `enum PanelPage { Home, Settings, Logs, About }`. A stack of pages, Home at the bottom.
- `Navigate(page)` pushes, or pops back if the page is already in the stack. `Back()` pops.
  Transition: 24 px horizontal slide + fade, 160 ms, direction-aware. Focus moves to the
  first control of the new page.
- Pages are created lazily in `GetOrCreate` with a `(MainViewModel, Navigator)`
  constructor. Home lives for the life of the app. `OnPanelHidden()` resets to Home and
  **drops and disposes** every other page, so their visuals and view models can be
  collected.
- `GoBackCommand` (a `RoutedUICommand`) is bound in `PanelWindow` and used by the
  `BackButton`/`BackHeader` styles in `Theme/Controls.xaml`.

### ContentSizeReporter (`Shell/ContentSizeReporter.cs`)
A `Decorator` that measures its child at infinite height to learn the natural height and
raises `NaturalHeightChanged` when it changes by more than 0.5 DIP. It re-measures the child
inside the real window size **only** when the content is taller than the window by more than
2 DIP. That rule is the fix for clipped Logs buttons: a
bounded last measure would cap later growth so the panel would never see it, and DPI
rounding can leave the constraint a fraction of a pixel short of the natural height.

### PanelPlacement (`Shell/PanelPlacement.cs`)
`Compute(widthDip, contentHeightDip, margin = 12, maxFraction = 0.85)`:
`SHAppBarMessage(ABM_GETTASKBARPOS)` gives the real taskbar rectangle and edge, even when it
auto-hides (an auto-hide taskbar reserves no work area). It takes that monitor's work area,
subtracts the taskbar on its edge, scales by `GetDpiForMonitor`, caps the height at 85% of
the available height (and leaves room for both margins), and anchors to the tray corner
(right, or left for a left taskbar; bottom, or top for a top taskbar). It returns physical
pixels plus `MaxHeightDip` (used by `LogsPage` to size its list).

### Backdrop (`Shell/Backdrop.cs`)
DWM helpers: `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`, `DWMWA_USE_IMMERSIVE_DARK_MODE`,
`DwmExtendFrameIntoClientArea(-1)` and `DWMWA_SYSTEMBACKDROP_TYPE = 3` (transient/acrylic),
build 22621 or later only. Every call is best effort; `TryApplyAcrylic` returns false so the
caller can paint solid.

### MemoryTrimmer (`Shell/MemoryTrimmer.cs`)
`Schedule(stillHidden, delay = 3 s)` uses one background-priority `DispatcherTimer`. When it
fires and `stillHidden()` is still true, `TrimNow()` runs a forced, blocking, compacting gen-2
GC with LOH compaction, waits for finalizers, collects again, then `K32EmptyWorkingSet`
(fallback `SetProcessWorkingSetSize(-1,-1)`) and logs before/after at Debug. Called on hide
(not while streaming), after a background launch (8 s), and when casting stops while the
panel is hidden (`MainViewModel.RefreshStatus`). `Cancel()` on show.

### SmoothScroll (`Shell/SmoothScroll.cs`)
Attached property `SmoothScroll.IsEnabled`, set by the `ThinScrollViewer` style in
`Theme/Controls.xaml` (Home's device list and the Settings page). On `PreviewMouseWheel` it
moves a target offset by 40 px per notch (touchpad deltas scale proportionally) and glides
there with an exponential ease (time constant 55 ms, about 150 ms to settle) using
`CompositionTarget.Rendering`, which is hooked **only while a glide runs**. It ignores
item-scrolled viewers (`CanContentScroll=True`, such as the log list) and lets a nested
scrollable control under the mouse scroll itself.

---

## 5. Pages (`Pages/`)

| Page | Created | View model | Lives | What it shows |
|---|---|---|---|---|
| `HomePage` | at startup | `MainViewModel` | app lifetime | Header (badge, "AirPlay", status, Refresh, Close X); "Looking for AirPlay devices…" spinner when empty; device cards; `PinPromptView` overlay; footer ("Stop AirPlay" while casting, Start with Windows switch, "AirPlay Settings" row). |
| `SettingsPage` | first visit | `SettingsViewModel` (new per page) | until the panel hides | GENERAL, SCREEN MIRRORING, AUDIO, DEVICES, ADVANCED, ABOUT cards. Re-reads the Run key and the paired list on each visit (`OnIsVisibleChanged`). |
| `LogsPage` | first visit | `LogsViewModel` (new per page) | until the panel hides | Stats cards while mirroring, level chips, category filter, search, virtualized list, Copy/Clear/Open file/Open folder, Export diagnostics. |
| `AboutPage` | first visit | `MainViewModel` | until the panel hides | Icon, version, "Panel-only · WPF · .NET 8", private memory and working set every 2 s while visible, data folder, View logs, Quit. |
| `PinPromptView` | inside Home | `MainViewModel` (inherited) | with Home | "Pair with <name>", 4-digit box (digits only, paste filtered), Pair/Cancel, Enter submits. |

Device card details (`HomePage.xaml` data template, `PickerRowViewModel`):
- Audio-only devices (`IsAudioOnly`, HomePods, stereo pairs, speaker groups) are one
  `DeviceRowToggle`: clicking the whole row toggles audio. A checkmark shows when audio is
  on.
- Mirror-capable devices (`CanMirror`) show two `PillToggle`s, "Mirror Screen" and "Audio".
- The round badge turns blue (`IsActive`) while either stream runs.
- A spinner shows while a start or stop is in flight (`IsBusy`).
- Under the device: a live stats line (`MirrorStatsText`, e.g. "1728×1080 · 60 fps · 11 Mbps")
  while mirroring, and a blue volume slider (`ShowVolume`) while audio is on.
- The tooltip lists the members (`MembersTooltip`).

The header badge (`HomePage.UpdateHeaderBadge`) loads `airplay-badge-casting.png` while
streaming, otherwise the light or dark variant for the panel theme, at 24 px.

---

## 6. View models (`ViewModels/`)

### MainViewModel
The app state. UI-thread only.
- **Discovery projection.** `AirPlayBrowser.DevicesChanged` (worker thread) →
  `DevicePicker.Collapse` → `Post(Apply)`. `Apply` updates `Rows` in place, keyed by
  `PickerEntry.Key`: existing rows are updated and moved, new rows are inserted with the
  current `DefaultVolumePercent`, and vanished rows are removed **unless** they are
  streaming or starting. It also updates `KnownDevices`, `HasNoDevices` and `Status`.
- **Row actions.** `PickerRowViewModel.IsAudioChecked/IsMirrorChecked` setters call
  `OnAudioToggleAsync`/`OnMirrorToggleAsync`. Each bumps the row's generation counter, so a
  late completion of an older request only refreshes the header and never overwrites a
  newer state. Errors become friendly text via `FriendlyError` and uncheck the pill
  silently.
- **Volume.** `PercentToDb` → Core `AirPlayVolume.PercentToDb` (≤ 0.5 % → −144 dB, else
  −30 + % × 0.3). While linked (`StreamController.IsVolumeLinked`) a slider on a row playing
  sound calls `SetLinkedVolume` (all devices + Windows follow); `LinkedVolumeChanged` sets
  every `IsPlayingSound` row silently. Otherwise `SetVolumeAsync(key)` (audio or mirror with
  sound). `StartVolumeDb`: a start that begins a fresh link asks for `DefaultVolumePercent`,
  not the level the keys left on the row last cast.
- **Status and casting state.** `RefreshStatus` computes the header text ("Streaming to N
  destination(s)", "N destination(s) available", "Looking for AirPlay devices…"), and the
  `IsStreaming`, `IsMirroring` and sending-audio flags. Those drive `StreamingChanged`
  (tray icon and header badge), `UpdateSampler`, `UpdateNowPlaying`, and a memory trim
  when casting stops while hidden.
- **PIN prompt.** `RequestPinAsync` is installed as `StreamController.PinPrompt`. It opens
  the card on the UI thread (`IsPinPromptOpen`, `PinDeviceName`, `PinPromptOpened` →
  `PanelWindow` shows Home). `SubmitPin(pin|null)` completes it. If the controller cancels
  (stop, the 120 s timeout), the card closes by itself.
- **Live stats.** `PanelVisible` (set by `PanelWindow`) plus `IsMirroring` start/stop
  `StatsSampler`. `OnStatsUpdated` updates each row's `MirrorStatsText` and raises
  `StatsUpdated` (the Logs page listens).
- `StopAll()` unchecks every row, then calls `StreamController.StopAllAsync()` so starts
  that are still connecting are cancelled too.
- `StartWithWindows` reads and writes the Run key through `StartupManager`.

### PickerRowViewModel
One card. Holds `Entry` (`PickerEntry`), the checked flags, a busy counter, the status
override and the stats text. `OnStage(stage)` maps raw protocol stages to friendly text while
busy ("Enter the PIN shown on your device", "Pairing…", "Almost ready…", "Reconnecting…",
"Connecting…"). Once connected, only the audio reconnect messages get through. Raw text never
reaches the card. `MirrorHasSound` is set after a mirror with sound starts; `IsPlayingSound` =
audio checked or mirror with sound; `ShowVolume` = `IsPlayingSound` and not busy.

### SettingsViewModel (+ PairedDeviceViewModel)
Every property reads `SettingsStore.Current` and writes through `Change(mutate, differs, what)`,
which logs `[settings] <what>` and calls `SettingsStore.Update`. It listens to
`SettingsStore.Changed` and raises `PropertyChanged(string.Empty)` to refresh every binding.
It also listens to `TrayIcon.HotkeyRegistrationChanged` (shortcut status) and
`MainViewModel.KnownDevicesChanged` (paired device names). Paired devices come from
`StreamController.ListPairedDevices` (cached, because reading decrypts the store). Inline
confirms: `IsConfirming` per device, `IsConfirmingForgetAll`, `IsConfirmingReset`. Disposed
with the page.

### LogsViewModel
See §9.

---

## 7. Services (`Services/`)

### StreamController
Owns every session. Thread-safe, called from the UI via async methods.

State:
- `_audio: ConcurrentDictionary<key, AudioDestination>`: entry, volume, a linked
  `CancellationTokenSource`, a `SemaphoreSlim Gate`, the live `GroupSession`, a `Stopped`
  flag.
- `_mirrors: ConcurrentDictionary<key, MirrorDestination>`: entry, `MirrorSession`,
  `ScreenMirrorSource`, start time, `UsesCapturedAudio`, `VolumeDb` (mirror sound),
  `VolumeSent` (a volume was sent; until then the TV keeps its own), `AdaptiveBitrate Bitrate`.
- `_mirrorStarts: Dictionary<key, PendingMirror>`, guarded by `_mirrorLock`: mirror starts
  that are still pairing or connecting (CTS, `Done` TCS, `StopRequested`).
- `_starting`: keys with a start in flight (stage messages reach the UI only then).
- `CredentialStore`, `SystemAudioMover`, a lifetime CTS.

**Audio lifecycle** (`StartAudioAsync`):
1. `TryAdd` the destination (a second start for the same key is a no-op).
2. Take `Gate` for the whole connect, so a stop that lands mid-connect waits and then
   disposes what the start produced.
3. `GroupSession.MembersOf(entry, credentials)` → `GroupSession.ConnectAsync` with a 25 s
   timeout (`ConnectAudioAsync`). If any member throws `PairingRequiredException` and a PIN
   prompt exists: `PairLeaderAsync`, then connect again.
4. `EnterStreaming(startPercent)` (volume link or mute) → linked: join at `LinkedDb` →
   `session.StartStreamingAsync(_mover.CreateCaptureSource(), volumeDb)` → push the latest
   linked level if keys moved it.
5. On failure: release the gate, remove **this** destination (compare-and-remove, so a
   newer start for the same key survives), tear it down, rethrow.

**Audio reconnect** (`OnAudioFaulted`): ignored if the destination was stopped or the faulting
session is no longer the live one. Otherwise, under the gate: dispose the failed session and
retry with backoff 2, 4, 8, 16, 30, 30… s (stage "connection lost — reconnecting in Ns",
then "reconnected"). Stops at once when the destination's token is cancelled.

**Audio stop** (`StopAudioAsync` → `TearDownAudioAsync`): set `Stopped`, cancel the token
(kills a reconnect), wait for the gate, dispose the session, then
`RestoreSpeakersIfIdle()`.

**Mirror lifecycle** (`StartMirrorAsync`):
1. Under `_mirrorLock`: return if already mirroring. If another start for this key is
   pending (usually one the user just cancelled), await its `Done` and loop. Otherwise
   register a `PendingMirror`.
2. Check `leader.IsMirroringCandidate` and an IPv4 address.
3. Read `SettingsStore.Current` (fps, quality → `BitrateFor`/`ModeFor`, Ultra, include sound);
   start `NetworkProbe.Probe(address)` on the thread pool.
4. `CredentialStore.Load(deviceId)`. If missing: `PairLeaderAsync` (PIN card).
5. `MirrorSession.ConnectAsync(address, port, credentials, stage → Stage(...))`, 25 s
   timeout.
6. `withAudio = MirrorIncludesAudio && session.HasAudio` (an audio-only stream to this key was
   closed first). Await the link probe; `ReceiverProfile.Recognize(session.ReceiverModel,
   display size)`; `new AdaptiveBitrate(deviceId, name, BitratePlanInput(..., LastGoodMbps[deviceId]))`;
   `new ScreenMirrorSource(fps, bitrate, adaptive.ChooseStart)`.
7. Publish atomically under `_mirrorLock`: only if no stop was requested and the token is not
   cancelled. Otherwise dispose the session and source, `adaptive.Stop()`, and throw
   `OperationCanceledException`. Once published, `adaptive.Replan(current quality, Ultra)`
   catches a change made while connecting.
8. If `withAudio`: apply the mute setting, `EnterStreaming(percent of the row volume)`; linked:
   `volumeDb = LinkedDb`; `CreateCaptureSource()`. Hook `session.Ended → OnMirrorEnded`.
   `session.StartStreamingAsync(source, audio)`. After start, linked: `QueueVolumePush(LinkedDb)`.
   `adaptive.Run(session, source)` only if still mirroring.
9. `finally`: remove the pending entry, `Done.TrySetResult()`, `EndStarting`.

**Mirror stop** (`StopMirrorAsync`): under the lock, mark a pending start `StopRequested` and
cancel it, and remove a running destination; then tear down (`Bitrate.Stop()` first: it cancels
the loop and saves `LastGoodMbps` silently; then dispose session, then source; log the uptime) and `RestoreSpeakersIfIdle()`.

**Mirror ended by the receiver** (`OnMirrorEnded`): if the destination is still registered,
remove it, tear it down, and raise `SessionFailed(key, Mirror, cause)`. `MainViewModel`
turns that into "Mirroring ended by the device" on the card. **There is no automatic mirror
reconnect** yet.

**Speakers restore.** `RestoreSpeakersIfIdle()` unmutes once no audio stream and no mirror
that carries captured sound is left. `RestoreSpeakers()` unmutes unconditionally (quit,
sign-out, dispose); it is called before the slow teardowns.

**Volume link.** `SetLinkedVolume(percent)` (a panel slider) sets the Windows level and pushes
it to every device playing sound. `OnLaptopVolumeChanged` (volume keys, Windows slider) and
`OnLaptopMuteKey` (toggles `_receiversMuted`) come from `SystemVolumeLink` on a COM thread.
`QueueVolumePush`/`VolumePushLoopAsync` coalesce: one push in flight, always ending on the
latest level, each device bounded by a 2 s timeout. `_receiversMuted` clears when the last
stream stops. `ApplySettings` turning the link on mid-cast starts it at
`QuietestPlayingPercent()` (a mirror whose volume was never sent counts as muted).

**Paired devices.** `ListPairedDevices(reload)` caches `CredentialStore.ListDeviceIds()`.
`Forget(id)`, `ForgetAll()` and a successful pairing invalidate the cache.

**Stats.** `GetMirrorStats()` returns `MirrorStatsSnapshot(key, name, start, SendStats,
CaptureStats, Ultra)` per mirror. It is cheap (Interlocked reads).

**Stages.** `Stage(key, category, text)` logs at Trace, and forwards to `SessionStage` only
while that key is starting, or when the text mentions "reconnect". A running stream does
not wake the UI thread with routine progress.

### NowPlayingService
`GlobalSystemMediaTransportControlsSessionManager` (WinRT). Event-driven: it hooks
`CurrentSessionChanged` and `MediaPropertiesChanged`. `PushAsync` (serialised by a semaphore)
reads title, artist (falls back to album artist) and album, de-duplicates by signature,
reads the thumbnail bytes and content type, and calls
`StreamController.PushNowPlayingAsync`, which sends DAAP metadata and artwork to every
**audio** session. `Start()`/`Stop()` are generation-guarded. `MainViewModel.UpdateNowPlaying`
runs it only while at least one audio stream is active **and** `SendNowPlaying` is on.
`Resend()` is called when a new audio destination connects. Mirroring alone sends no
metadata.

### StatsSampler
A 1 s `DispatcherTimer` (background priority) that calls `StreamController.GetMirrorStats()`
and computes fps and Mbps from the deltas of `FramesSent` and `BytesSent` since the previous
sample, per key. It produces `MirrorStatsSample` (with `Summary` and `Uptime`). It runs only
while mirroring **and** the panel is visible (`MainViewModel.UpdateSampler`). `Start()`
samples at once (totals appear immediately; rates appear on the next tick).

### StartupManager
`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `WinPlay` =
`"<exe>" --background`. `IsEnabled`, `SetEnabled`, `RefreshIfEnabled` (rewrites the value
if it points elsewhere), and `LaunchedInBackground` (checks the command line). The Run value
is the source of truth; it is not stored in `AppSettings`.

### TrayPromotion
Finds this exe's entry under `HKCU\Control Panel\NotifyIconSettings\<id>`. `ExecutablePath`
may be absolute or `{KnownFolderGuid}\rest`, and `Matches` compares the suffix. It sets
`IsPromoted = 1`, which shows the icon next to the clock rather than in the overflow. It is
used only on first run.

### DiagnosticsExport
`ExportAsync(zipPath, vm)`: captures UI state on the UI thread, then on the thread pool:
`Log.Flush()`, writes `<zip>.partial`, and moves it into place. Contents:
- `logs/airplay*.log`: every log file (opened with share read/write/delete).
  `logs/memory-buffer.log` is added from the ring buffer when file logging is off or there
  is no file yet.
- `system.txt`: app version, runtime, background launch, Start with Windows, hotkey state,
  streaming state, log settings, process uptime and memory, threads and handles; Windows
  product (rewritten to "Windows 11" for build ≥ 22000), edition, version and build; CPU,
  logical processors, RAM; every DXGI adapter (vendor and device ids, VRAM) and output
  (desktop size, current mode via `EnumDisplaySettings`, HDR state, colour space, bits per
  colour, max nits). Fallback without DXGI: `EnumDisplayDevices`. "Mirroring now" when a
  mirror runs.
- `devices.txt`: every discovered device (id, model, kind, host, addresses, ports, feature
  bits with names, status flags, mirroring and audio support, paired, source version,
  group, tight sync id, all `_airplay` and `_raop` TXT records with `pk` replaced by
  "(omitted)"), plus paired ids not seen now.
- `settings.json`.

It never reads `credentials.dat`. Default name
`AirPlay-diagnostics-yyyyMMdd-HHmmss.zip` in Documents. `Reveal(path)` opens Explorer with
the file selected.

---

## 8. Tray, hotkey and theme

`Tray/TrayIcon.cs`, raw Win32, created on the UI thread:
- Hidden top-level window (class `WinPlayTrayWindow`; not message-only, so broadcasts
  arrive). Callback message `WM_APP + 1` (0x8001), icon id 1.
- `WM_LBUTTONUP` → `LeftClicked` → `PanelWindow.Toggle()`. `WM_RBUTTONUP`/`WM_CONTEXTMENU` →
  native popup menu built fresh by `App.BuildTrayMenu` (so check marks are current):
  "AirPlay panel" (default), "Settings…", "View logs…", separator, "Stop casting" (only while
  streaming), "Start with Windows" (checked state from the Run key), separator, "Quit".
- `WM_HOTKEY` → `HotkeyPressed` → `Toggle()`. `SetHotkeyEnabled(bool)` calls
  `RegisterHotKey(MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 'A')`. `HotkeyRegistered` is false
  when another app owns the shortcut; `HotkeyWanted` records the setting;
  `HotkeyRegistrationChanged` notifies the Settings page.
- `WM_SETTINGCHANGE` → `SystemSettingsChanged` → `ThemeManager.OnSystemSettingsChanged()` and
  `App.UpdateTray()`.
- `TaskbarCreated` (Explorer restarted, or not ready at sign-in) → add the icon again.
- `SetIcon(path)` loads the `.ico` at `SM_CXSMICON` size (DPI-correct) and destroys the old
  `HICON`. `SetTooltip` caps at 127 characters.

`App.UpdateTray()` picks `tray-casting.ico` while streaming, otherwise `tray-light.ico` when
the taskbar is light (`SystemUsesLightTheme = 1`) or `tray-dark.ico`. Tooltip: "AirPlay" or
"AirPlay - casting".

`Theme/ThemeManager.cs`: `Apply(AppTheme)` resolves System via `AppsUseLightTheme` and swaps
merged dictionary index 0 between `Colors.Light.xaml` and `Colors.Dark.xaml` (a no-op when
the effective palette does not change). It raises `ThemeChanged`, which `PanelWindow`
(backdrop) and `HomePage` (badge) listen to. Every brush in pages is a `DynamicResource`.
`Theme/Spinner.cs` animates only while visible.

---

## 9. Settings and logging

### Settings (`Settings/AppSettings.cs`)
- `AppSettings`: plain properties with defaults (full list with defaults in
  [FEATURES.md](FEATURES.md#settings)).
- `SettingsStore`: `DataDirectory = %LOCALAPPDATA%\AirPlayWindows`,
  `FilePath = …\settings.json`. `Load()`: a missing or broken file gives the defaults (a
  warning is logged), then `Sanitize`. `Update(mutate)`: under a lock it clones, mutates,
  sanitises, makes the result current and saves it atomically (`.tmp` then `File.Move`
  overwrite), then raises `Changed` on the calling thread. `Reset()` copies every writable
  property from `new AppSettings()` (reflection), so new properties reset automatically.
  `UpdateSilently(mutate)`: like `Update` but does not raise `Changed` (used only for
  `LastGoodMbps` when a mirror stops, so saving it never re-plans running casts).
- `Sanitize`: fps snaps to 30 or 60; volume is clamped to 0..100; log size snaps to
  1/5/10/20 MB; undefined enum values fall back to the defaults. Quality Ultra with
  `UltraEnabled` off becomes Auto. `LastGoodMbps` drops blank ids, keeps at most 32 entries
  and clamps each to 6..100 Mbps.
- JSON: System.Text.Json source generator (`SettingsJsonContext`), indented, enums as
  strings, property names as in C#.

How each setting is applied:

| Setting | Applied | Where |
|---|---|---|
| `HotkeyEnabled` | live | `App.OnSettingsChanged` → `TrayIcon.SetHotkeyEnabled` |
| `Theme` | live | `App.OnSettingsChanged` → `ThemeManager.Apply` |
| `MirrorDisplayId` | next mirror start | `StreamController.StartMirrorAsync` → `ScreenMirrorSource(displayId:)` → `DisplayList.Open` |
| `MirrorFps` | next mirror start | `StreamController.StartMirrorAsync` → `new ScreenMirrorSource(fps, …)` |
| `MirrorQuality`, `UltraEnabled` | live (re-plans running mirrors) | `MainViewModel.ApplySettings` → `StreamController.ApplySettings` → `AdaptiveBitrate.Replan` → `BitrateController.Replan`; before capture starts, `ChooseStart` reads them |
| `MirrorIncludesAudio` | next mirror start | `StreamController.StartMirrorAsync` (`withAudio`) |
| `LastGoodMbps` | written at mirror stop, read at the next mirror start | `AdaptiveBitrate.Stop` → `BitrateController.LastGoodToSave` → `SettingsStore.UpdateSilently`; read in `StartMirrorAsync` |
| `LaptopVolumeControlsAirPlay` | live (links or unlinks at once; turned on mid-cast it starts at the quietest playing level) | `StreamController.ApplySettings` → `SystemAudioMover.SetLinkVolume` → `SystemVolumeLink` |
| `MuteThisPcWhileCasting` | live (mutes or unmutes at once while streaming), only while `LaptopVolumeControlsAirPlay` is off | `MainViewModel.ApplySettings` → `StreamController.ApplySettings` → `SystemAudioMover.MuteLocalOutput` |
| `DefaultVolumePercent` | live, for rows not playing sound (audio or a mirror with sound), new rows, and the level the volume link starts at | `MainViewModel.ApplySettings` → `PickerRowViewModel.SetVolumeSilently`; `MainViewModel.Apply`; `MainViewModel.StartVolumeDb` |
| `SendNowPlaying` | live | `MainViewModel.ApplySettings` → `UpdateNowPlaying` |
| `LogLevel`, `WriteLogFile`, `MaxLogFileMB` | live | `App.ApplyLogSettings` → `Log.MinimumLevel`, `Log.ConfigureFile(DataDirectory, write, MB × 1,000,000, 5)` |
| Start with Windows | live | not a setting: `StartupManager` (Run key) |

### Logging (`src/WinPlay.Core/Diagnostics/Log.cs`)
A static, process-wide logger shared by Core, Capture, the app and the CLI.
- API: `Trace/Debug/Info(category, message)`, `Warn/Error(category, message, ex?)`,
  `Write(level, …)`, `IsEnabled(level)`, `MinimumLevel` (default Info; `None` turns logging
  off). Guard hot paths: `if (Log.IsEnabled(LogLevel.Trace)) Log.Trace(...)`.
- `LogLevel { Trace, Debug, Info, Warning, Error, None }`. `LogEntry(Time local, Level,
  Category, Message, Exception?)`, with `Format()` →
  `2026-12-19 22:41:03.123 INF [mirror] message` plus the exception text on the following
  lines. Tags: TRC, DBG, INF, WRN, ERR.
- **Ring buffer:** the last `RingCapacity = 2000` entries, under a lock. `Snapshot()`
  (oldest first), `ClearBuffer()`.
- **`EntryWritten`** is raised synchronously on the writing thread for every entry that
  passes the level. Subscriber exceptions are swallowed. Subscribers must only enqueue.
- **File sink:** `ConfigureFile(dir, enabled, maxFileBytes ≥ 16 KB, maxFiles 1..20)`. One
  bounded channel (10,000 items, drop-oldest) feeds one writer task, so callers never block
  on disk. Files: `airplay.log`, then rotation to `airplay.1.log` … `airplay.{maxFiles-1}.log`
  (leftovers from an earlier, larger limit are deleted). UTF-8 without BOM, a 16 KB buffer,
  opened `FileShare.ReadWrite | Delete` so Notepad, Explorer and the export can read it
  live. If the file cannot be opened, it retries after 500 ms and later writes a
  "N log entries were not written" note. A locked rotation retries after 5 s.
  Reconfiguring with the same folder changes limits in place; a new folder restarts the
  writer. `Flush(timeout)` pushes a marker and waits. `Shutdown()` completes and joins
  (3 s). `LogFiles()` (newest first), `Directory`, `CurrentFilePath`, `FileEnabled`.
- The app writes to `%LOCALAPPDATA%\AirPlayWindows\airplay.log` (5 files × 1 MB by default).
  The CLI and FreezeTest do not configure a file.

**Categories** (string constants, lower case; each becomes a filter chip on the Logs page as
soon as it is seen):

| Category | Written by |
|---|---|
| `app` | App lifecycle, settings applied, Start with Windows, diagnostics export, the log sink's own notes |
| `tray` | Tray icon add/re-add, icon swaps, hotkey registration, tray pinning |
| `ui` | Panel show/hide, pages, theme, memory trims, open-folder/clipboard problems |
| `settings` | Each settings change (`SettingsViewModel.Change`), settings.json read/save errors, forget/reset |
| `discovery` | `AirPlayBrowser`, `MdnsClient`, row add/remove in `MainViewModel` |
| `pairing` | PIN flow (`StreamController.PairLeaderAsync`, `MainViewModel` PIN card), `Hap*`, `CredentialStore`; never PINs or keys |
| `rtsp` | `RtspConnection`: connects; every request and response at Trace; failures at Debug |
| `audio` | `StreamController` audio lifecycle and reconnect, `RaopSession`, `GroupSession`, `SystemAudioMover`, `SystemVolumeLink` (the volume link: laptop volume, mute key), loopback capture |
| `mirror` | `StreamController` mirror lifecycle, `MirrorSession` stages, congestion and resume, 30 s stats summary (Debug), per-frame lines (Trace) |
| `capture` | `ScreenMirrorSource`/`DesktopDuplicator`: SDR/HDR mode, capture lost/recovered, luma stats every 10 s (Debug) |
| `encoder` | Encoder choice, GOP via ICodecAPI, stall restarts, wedged-MFT abandonment, keyframe requests (Trace), live bitrate and frame-rate changes |
| `bitrate` | `NetworkProbe` (link to the receiver), the bitrate plan at connect, `BitrateController` probe raises, cuts/raises/fps changes, mid-cast re-plans and the floor warning, last good bitrate saved; per-second samples at Trace |
| `nowplaying` | `NowPlayingService` start/stop, media session, pushed track (Debug) |

**Levels in practice:** Info = connections, pairing, stages, recoveries (the default). Debug
adds device diffs, SPS, event-channel requests, per-30 s stats, luma, memory trims. Trace
adds every RTSP request and response, every frame, keyframe requests and stage relays.

**Log viewer (`ViewModels/LogsViewModel.cs`, `Pages/LogsPage.xaml(.cs)`).** `Activate()` (page
visible) subscribes to `Log.EntryWritten` **before** taking `Snapshot()`, and removes the
overlap with a dedupe set of the last 256 snapshot entries on the first drain. New entries go
into a `ConcurrentQueue` (bounded at 2 × 2000) and a 250 ms `DispatcherTimer` drains them in
batches. A batch above 150 changes becomes one `Reset`. The list is capped at 2000 rows.
Filters: level chips (All, Info+, Warnings+, Errors), category chips (any selected means
only those), and a search debounced by 250 ms (message, category, exception). Pause collects
up to 2000 pending rows. `Deactivate()` (page hidden) unsubscribes and stops the timers.
`LogsPage` keeps the newest row in view unless the user scrolled up (a "jump to newest"
button appears), sizes the list to fit the panel (`QueueSizeList`, 140–460 DIP, so a
virtualized list is never measured at infinite height), expands a row on click, copies the
selection or all visible rows (Ctrl+C, the Copy button; three clipboard attempts), and runs
the export with `AutoHideSuspended` set while the Save dialog is open.

---

## 10. Pipelines

### 10.1 Discovery

```
MdnsClient (UDP 0.0.0.0:5353, reuse addr, joins 224.0.0.251 on every IPv4 interface, QM queries)
   │ NetworkChanged (NetworkAddressChanged event, 1 s settle); RejoinInterfaces() on every new search
   │ DnsMessage per packet (thread pool)
   ▼
AirPlayBrowser  PTR/SRV/TXT/A/AAAA for _airplay._tcp + _raop._tcp, merged by device id
   │  browse query at start, then after 1, 2, 4, 8, 16 s, then every 16 s; ProbeIncompleteEntries chases missing SRV/TXT
   │  DevicesChanged(full snapshot)  (diffs logged at Debug)
   ▼
DevicePicker.Collapse  gid/pgid groups, igl=1 leader, 2 × HomePod + same tsid = stereo pair, gpn label
   ▼
MainViewModel.Apply → Rows (PickerRowViewModel)
```

`AirPlayDevice.IsMirroringCandidate` = Apple TV subtype, or (not a HomePod and the
`SupportsAirPlayScreen` feature bit). `SupportsAudio` = the audio feature bit or a RAOP
port.

A **new search** starts on launch, on Refresh (`AirPlayBrowser.Refresh()`), when Windows reports an
address change, and after sleep (a query wait that ran more than 30 s over). It joins the multicast
group again on the adapters that are up now, because adapters and their index numbers change while the
app runs, restarts the query backoff, and after `SearchWindow` (4 s) removes every device that did not
answer. Between searches a device expires after 120 s without an answer. With no network at launch the
app waits for the change event. `MainViewModel.RemoveLostRows` keeps a casting row until its cast ends.

### 10.2 Pairing and credentials

- **Transient pair-setup** (`Hap/HapPairing.cs`, SRP-6a 3072-bit, SHA-512, fixed PIN) for
  receivers that accept it (HomePods). Channel keys by HKDF-SHA512; the audio key is the
  first 32 bytes of K.
- **PIN pairing** (`Hap/ReceiverPairing.cs` → `HapVerifiedPairing`): `BeginAsync` opens
  RTSP and `POST /pair-pin-start` (the TV shows a PIN); `FinishAsync(pin)` runs SRP M1–M4
  with the PIN, then the M5/M6 Ed25519 identity exchange. The result is
  `HapPairingCredentials` (receiver public key and id, our Ed25519 seed and id).
- **Pair-verify** on every later connection: X25519 ECDH + Ed25519 signatures; the 32-byte
  shared secret drives the channel keys.
- **`CredentialStore`**: `%APPDATA%\WinPlay\credentials.dat`, a DPAPI (CurrentUser) protected
  map of normalised device id → credentials. `Load/Save/Remove/ListDeviceIds/Clear`.
- **Channel encryption** (`Net/ChannelCrypto.cs`): ChaCha20-Poly1305 frames
  `[2-byte LE length][ciphertext][16-byte tag]`, AAD = the length, a per-direction 64-bit
  counter nonce, at most 1024 plaintext bytes per frame. Used for RTSP control and the event
  channel.
- `PairingRequiredException` is thrown when a receiver rejects transient pairing (`RaopSession`: RTSP 470 or 401).
  `StreamController` turns it into the PIN card.

### 10.3 Screen mirroring, end to end

```
 StreamController.StartMirrorAsync
   │ credentials (PIN card on first use)
   ▼
 MirrorSession.ConnectAsync                                  (Core/Mirror/MirrorSession.cs)
   GET /info (receiver name, model, display size)
   pair-verify with stored credentials → encrypted RTSP (ChannelCrypto)
   POST /fp-setup (FairPlay SAP)  ── 404/501/400 → "receiver has no FairPlay - using pair-verify keys only"
   SETUP (session, no streams) → eventPort ; connect event channel (HAP Events keys), answer 200 OK
   SETUP (streams: video type 110 [+ audio type 96]) → dataPort [, audio ports]
   connect TCP data channel ; RECORD ; NTP timing responder ; "session live"
   ▼
 MirrorSession.StartStreamingAsync(source, audio?)
   source.Configure(receiverDisplayW, H) ; FrameEncoded += OnFrameEncoded
   loops: SendLoop, DataHeartbeat (1 s, type 0x02), Feedback (POST /feedback every 2 s)
   [audio: AudioSyncLoop (1 Hz 0xD4) + WinPlay-MirrorAudio ALAC pump]
   ▼
 ScreenMirrorSource.CaptureLoop  (thread WinPlay-Mirror, paced to fps)     (Capture/)
   DesktopDuplicator ─ SDR: DuplicateOutput → BGRA8
                     └ HDR: DuplicateOutput1 (vtable slot 26) → R16G16B16A16_Float scRGB
                             → HdrToSdrConverter (pixel shader: scale to SDR white, soft
                               knee for highlights, clamp to BT.709, sRGB encode) → BGRA8
   GpuColorConverter  D3D11 Video Processor: BGRA full-range BT.709 → NV12 studio range
                      (16–235) BT.709, scaled to the negotiated size; one staging read-back
   IH264Encoder       HardwareH264Encoder (async MFT, MF_MT_AVG_BITRATE, peak-constrained VBR via
                      ICodecAPI RateControlMode 1 + MaxBitRate 1.5×, Main profile, MF_LOW_LATENCY,
                      BT.709 type attributes, GOP = fps × 2 via ICodecAPI; ForceKeyFrame and live
                      MeanBitRate applied on the event thread before ProcessInput)
                      └ fallback MediaFoundationH264Encoder (Microsoft software MFT)
   → FrameEncoded(Annex-B, isKeyframe)
   ▼
 MirrorSession.OnFrameEncoded
   split NALs ; remember SPS/PPS
   first time, or SPS/PPS changed (restarted encoder): codec packet = 128-byte header + avcC
     (encode size + receiver display size), queued as CONTROL (never dropped)
   VCL NALs → AVCC payload ; 128-byte video header (NTP frame timestamp, keyframe flag)
   MirrorSendQueue.EnqueueVideo(header, PLAINTEXT payload, isKeyframe)
   ▼
 MirrorSendQueue (capacity 30 ≈ 0.5 s at 60 fps)
   full → drop ALL queued video (keep control), set awaitKeyframe, Congested(dropped)
          → MirrorSession requests a keyframe from the source
   awaitKeyframe → skip P-frames until an IDR, then Resumed(total)
   ▼
 SendLoopAsync: TakeWirePackets(videoCipher)  ← ChaCha20-Poly1305 seal HAPPENS HERE
   (key = HKDF-SHA512(pair-verify secret, "DataStream-Salt<id>", "DataStream-Output-Encryption-Key"),
    nonce = frame counter kept by both sides, header = AAD)
   → NetworkStream.WriteAsync → TV
```

Key invariants:
- **Encrypt at send.** The receiver's nonce counter is implicit. Sealing a frame and then
  dropping it desynchronises every later frame and freezes the picture for good. Only frames that are actually written consume a nonce.
  `MirrorSendQueueTests` decrypt the output as the TV would.
- **Never send P-frames after a gap.** After a drop, video resumes only on a keyframe, and
  one is requested immediately. The GOP of 2 s bounds the wait even if a request is lost.
- **Encode size** (`ScreenMirrorSource.NegotiateEncodeSize`): fit the desktop into the
  receiver's advertised display, keeping the aspect ratio, even dimensions, no fixed cap
  (for example 2880×1800 into 1920×1080 → 1728×1080).
- **Bitrate:** decided at connect by `BitratePlan.Compute` (Core `Mirror/BitratePlan.cs`) from
  the quality, the Ultra setting, `ReceiverProfile.Recognize(model, display size)` and
  `NetworkProbe.Probe(receiver)`. Ceiling C = min(device cap, network cap), at least 6.
  High 25 / Balanced 12 / Data saver 6 are fixed (held at C). Auto is adaptive in
  [6, min(25, C)] ([6, C] with Ultra on), starting at width × height × fps × 0.10 (1728×1080
  at 60 fps ≈ 11 Mbps) or the receiver's last good rate. Ultra is adaptive in [25, C],
  starting at the receiver's last good rate, or 0.8 × C when none is saved (clamped to 25..C); C < 25 runs Auto. `ScreenMirrorSource` asks for the start rate through
  `chooseStartBitrateMbps` once the encode size is known. Without it the old `AutoBitrate`
  (clamped 4–60 Mbps) still applies.
- **Adaptive loop:** `StreamController.AdaptiveBitrate.Run` starts a 1 s `PeriodicTimer` task
  after the mirror is published, and only for an adaptive plan (a fixed plan's loop exits at
  its first tick). `TearDownMirrorAsync` calls `Stop()` first, which cancels it and saves
  `LastGoodMbps`. So it ticks only while that mirror runs. Each tick feeds
  `MirrorSession.SendStats` (congestion events, frames dropped, `QueuedBytes` as backlog ms)
  to `BitrateController.Update` (pure, unit-tested) and applies a decision with
  `ScreenMirrorSource.SetTargetBitrate` / `SetFrameRate`. The capture thread applies a new
  rate before the next frame: `IH264Encoder.TrySetBitrate` (ICodecAPI MeanBitRate, MaxBitRate
  = 1.5×; on the hardware MFT queued and set on its event thread just before ProcessInput),
  or an encoder restart at the new rate with a forced IDR if refused. 30 fps = encode every
  second paced frame with a 2-frame sample duration, plus a forced IDR every 2 s. The
  resolution never changes mid-cast.
- **Probe phase:** from the start (and after every re-plan) until the first trouble, the
  controller raises every `ProbeInterval` (5 s) of clean link with backlog under
  `ProbeBacklogMs` (50 ms) by `ProbeStep` (×1.25, at least +2 Mbps), capped at the maximum
  (a TV with AirPlay, Auto with Ultra on: 11 → 14 → 18 → 23 → 29 → 36 → 45 → 50 at 35 s). The first
  trouble, or reaching the maximum, ends it; then the normal rules apply (cut 30 %, 5 s
  cooldown, +10 % per 20 s clean). A rate held only 5 s while probing never becomes
  `LastGoodMbps`; the 20 s rule still records it.
- **Live re-plan:** `MainViewModel.ApplySettings` → `StreamController.ApplySettings` calls
  `AdaptiveBitrate.Replan(mode, ultra)` on each running mirror when `MirrorQuality` or
  `UltraEnabled` changed (fps still needs a new cast). It recomputes the plan from the stored
  `BitratePlanInput` (same receiver, link and encode size, last good ignored), logs
  `… (changed during the cast)`, and calls `BitrateController.Replan` under `_gate`, the same
  lock the 1 s loop takes around `Update`. An adaptive plan clamps the target into the new
  range or jumps up to its start, and probes again; a fixed plan sets its rate and stops
  adapting (the loop exits; a later adaptive re-plan restarts it after `SyncCounters` re-seeds
  the congestion/drop baseline). Before capture starts, `ChooseStart` just reads the new
  settings; between `ChooseStart` and `Run`, `_applyOnRun` makes `Run` push the controller's
  rate and fps to the source once. No new timers.
- **Pacing:** the loop sleeps to the next frame slot. If it falls more than 250 ms behind it
  skips the missed slots instead of bursting. When the screen did not change it re-encodes
  the last NV12 frame, so the receiver's clock keeps moving.

### 10.4 Audio

```
SystemAudioMover.CreateCaptureSource()
   ├ ProcessLoopbackAudioSource (WASAPI process loopback, excludes this process; works while
   │   the endpoint is muted) → float, 48 kHz → WDL resample → 44.1 kHz S16 stereo ring
   └ fallback LoopbackAudioSource (endpoint loopback) — local mute disabled for that run
SystemAudioMover.EnterStreaming(startPercent): with LinkVolume, SystemVolumeLink.Start mutes
   the endpoint and makes its level the AirPlay level; otherwise mute if MuteLocalOutput (and
   it was audible; remembers its id). ExitStreaming(): restores the level and mute, or unmutes
   exactly that device
   ▼
GroupSession (Core/Raop/GroupSession.cs)
   MembersOf(entry, credentials): one member per physical receiver (stereo pairs and groups
     are NOT relayed by the leader); PTP when feature bit 41; Apple-TV-led home theatre →
     stream to its paired speakers, the ATV as an extra timing peer
   ConnectAsync: one RaopSession per member; tolerates partial failure
   BroadcastAudioSource: one capture teed to every member (sample-identical)
   ▼
RaopSession (per receiver)
   GET /info → transient pair-setup or pair-verify → encrypted RTSP → SETUP (session) →
   event channel → RECORD → SETPEERS (PTP) → SETUP (stream: ALAC 44100/16/2, spf 352,
   latency 11025..88200) → RTP/UDP
   pump thread: 352-sample ALAC verbatim frames (AlacFramer) → RTP →
     AudioPacketCrypto (ChaCha20-Poly1305, nonce from the RTP sequence number)
   sync 1 Hz (0xD7 PTP time announce, or 0xD4 NTP), timing responder (NTP mode),
   retransmit replies (0xD5 → 0xD6), POST /feedback every 2 s, SET_PARAMETER volume (dB)
   ▼
PtpMaster.Shared (UDP 319/320): process-wide IEEE 1588 grandmaster, Announce + Signaling
   1 Hz, two-step Sync/Follow_Up every 125 ms, Delay_Resp, peers ref-counted by address
```

Audio inside a mirror session uses `MirrorSession`'s own ALAC pump and 0xD4 sync on the
mirror's NTP clock, not `RaopSession` or PTP.

---

## 11. Recovery mechanisms

| Failure | Detection | Recovery | Where |
|---|---|---|---|
| Desktop duplication lost (mode change, UAC, lock, HDR toggle, driver reset) | exception from `TryCaptureInto` | Dispose capture and converter; rebuild every 250 ms (first retry after 100 ms); keep re-encoding the last frame meanwhile; `CaptureRecoveries++`; log "capture recovered after N attempt(s)" | `ScreenMirrorSource.CaptureLoop` |
| Encoder stall (AMD MFT after a mode change: input goes in, nothing comes out) | `HardwareH264Encoder.IsStalled(1500)`: fed within 1.5 s, no output for 1.5 s, encoder older than 1.5 s | Dispose and recreate the same encoder kind and settings; `EncoderRestarts++`; retry every 500 ms on failure | `ScreenMirrorSource.CaptureLoop` |
| Encoder exception | any exception from `Encode` | Same as a stall | same |
| Wedged MFT (any COM call would crash the process with an uncatchable AV) | `IsWedged()` in `Dispose`: fed after the last output, nothing for 1 s | Return without any COM call; leak the MFT and its parked event thread. Also leaked if the event thread does not stop in 2 s. | `HardwareH264Encoder.Dispose` |
| False stall on a new encoder | — | `_createdTicks` is set at the end of the constructor (construction can take seconds) | `HardwareH264Encoder` ctor |
| New SPS/PPS after an encoder restart | SPS or PPS bytes differ from the ones sent | Resend the codec packet before the next frame | `MirrorSession.OnFrameEncoded` |
| Live bitrate refused | `TrySetBitrate` false or `LiveBitrateRefused` | Restart the encoder at the new rate with a forced IDR (planned restart, Info-level, counts in `EncoderRestarts`) | `ScreenMirrorSource.CaptureLoop` |
| Sustained congestion/backlog in Auto/Ultra | `BitrateController.Update` | Cut to 70 %, Ultra → Auto range, 30 fps at 6 Mbps | `StreamController.AdaptiveBitrate` |
| Network congestion | send queue full | Drop queued video, keep control, wait for an IDR, request one; logged at most once per 5 s; `CongestionEvents++` | `MirrorSendQueue`, `MirrorSession.StartStreamingAsync` |
| Only one keyframe ever (AMD ignores `MF_MT_MAX_KEYFRAME_SPACING`) | — | GOP via ICodecAPI `CODECAPI_AVEncMPVGOPSize`; forced IDR via `CODECAPI_AVEncVideoForceKeyFrame` (vtable slot 9) | `CodecApi`, encoders |
| Receiver ends mirroring (left the input, power off, Wi-Fi loss) | data channel write fails, or `POST /feedback` fails | `OnChannelLost`: complete the queue, cancel loops, raise `Ended` once → `StreamController.OnMirrorEnded` → teardown, speakers restored, card shows "Mirroring ended by the device" | `MirrorSession`, `StreamController` |
| Audio session drop | `GroupSession.Faulted` | Reconnect with backoff 2 → 30 s until stopped | `StreamController.OnAudioFaulted` |
| Stop during connect | stop while pending | Mirror: `StopRequested` + cancel, publish refused atomically. Audio: gate held by the start; the stop waits, then disposes. | `StreamController` |
| App killed while casting | — | **Not recovered:** the endpoint stays muted (and, with the volume link, at the last AirPlay level) until fixed by hand (see [TROUBLESHOOTING.md](TROUBLESHOOTING.md#no-sound-from-the-pc-speakers)) | — |
| Explorer restart | `TaskbarCreated` | Re-add the tray icon | `TrayIcon.WndProc` |
| Unhandled exception | dispatcher, AppDomain, TaskScheduler hooks | Logged; UI exceptions are marked handled | `App.HookUnhandledExceptions` |

---

## 12. Idle cost: what runs when nothing is casting and the panel is hidden

By design, only:
- the mDNS receive loop (blocked in a receive) and the browse query, which backs off to
  one query every 16 s;
- a Windows callback for network address changes (no timer until one arrives);
- the tray window's message loop;
- the log writer task (blocked on its channel).

Not running: `StatsSampler`, the adaptive bitrate loop (mirroring only), the volume link
(it holds an endpoint-volume callback only while casting sound, has no timer, and is released
at `ExitStreaming`), `NowPlayingService`, the Logs drain timer, the About memory
timer, `SmoothScroll`, the `Spinner` animation, and any page other than Home (dropped on
hide). `MemoryTrimmer` gives memory back 3 s after a hide.

**Known exception:** `PtpMaster.Shared` is created on the first PTP audio session and is never
disposed. From then on its Announce/Signaling (1 Hz) and Sync/Follow_Up (8 Hz) loops keep
waking up even with no peers (they send nothing). This is a small idle cost that breaks the
"no timers while idle" rule after the first HomePod session; it is a candidate fix.

---

## 13. Data and system locations

| What | Where |
|---|---|
| Settings | `%LOCALAPPDATA%\AirPlayWindows\settings.json` (incl. per-receiver `LastGoodMbps`) |
| Logs | `%LOCALAPPDATA%\AirPlayWindows\airplay.log`, `airplay.1.log` … `airplay.4.log` |
| First-run marker | `%LOCALAPPDATA%\AirPlayWindows\first-run-done` |
| Pairing credentials | `%APPDATA%\WinPlay\credentials.dat` (DPAPI, current user; upstream path kept) |
| Start with Windows | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `WinPlay` = `"<exe>" --background` |
| Tray pin | `HKCU\Control Panel\NotifyIconSettings\<id>\IsPromoted = 1` |
| Installed app | the folder chosen in Setup (per-user, no admin), `WinPlay.App.exe` |
| Start Menu shortcut | `%APPDATA%\Microsoft\Windows\Start Menu\Programs\` (created by Setup) |
| Named kernel objects | mutex `Local\AirPlayWindows.SingleInstance`, event `Local\AirPlayWindows.ShowWindow` |
| Tray window | class `WinPlayTrayWindow`, callback `0x8001` |

Network: UDP 5353 (mDNS), TCP 7000 (RTSP/HTTP, from the TXT/SRV port), TCP data and event
channels and UDP audio, control and timing ports negotiated in SETUP, UDP 319/320 (PTP).

---

## 14. Extension points

### How to add a setting
1. `Settings/AppSettings.cs`: add a property with its default to `AppSettings`, in the right
   section. If it has a range or an enum, add a line to `SettingsStore.Sanitize`. `Reset()`
   and JSON need nothing more.
2. `ViewModels/SettingsViewModel.cs`: add a property that reads `_s.X` and writes with
   `Change(s => s.X = value, _s.X != value, "<log text>")`. Segmented controls use one bool
   property per option (see `IsFps30`/`IsFps60`).
3. `Pages/SettingsPage.xaml`: add a `SettingsRow` (with a `RowDivider` between rows) in the
   right card. Use `IosSwitch`, `Segmented`/`SegmentedHost` or `BlueSlider`, and a
   `RowHint` line. Keep the copy short and use `DynamicResource` colours only (no hard-coded colours).
4. Apply it:
   - live, app-wide: compare `old` and `s` in `App.OnSettingsChanged`;
   - live, streaming: `MainViewModel.ApplySettings` or `StreamController.ApplySettings`;
   - at the next start: read `SettingsStore.Current` in `StreamController.Start*Async`, and
     add a note like "Changes apply the next time you start mirroring." under the card.
5. If it matters for support, add a line to `DiagnosticsExport.SystemReport`
   (`settings.json` is always included).
6. Document it in [FEATURES.md](FEATURES.md#settings) (default, where applied, how to
   verify).

### How to add a page
1. Add a value to `PanelPage` (`Shell/Navigator.cs`) and a case to `Navigator.GetOrCreate`.
2. Create `Pages/XPage.xaml(.cs)` as a `UserControl` with a
   `(MainViewModel vm, Navigator nav)` constructor. Start the layout with
   `<ContentControl Style="{StaticResource BackHeader}" Content="Title" />`.
3. Scrolling content goes in a `ScrollViewer` with `Style="{StaticResource ThinScrollViewer}"`
   (this gives smooth scrolling). Remember that the panel measures pages at **infinite
   height**: a list must get an explicit height (see `LogsPage.QueueSizeList`), or a
   virtualized list will realise every item.
4. Live data: subscribe in `IsVisibleChanged` when it becomes true, unsubscribe when false,
   and implement `IDisposable`. The navigator disposes non-Home pages when the panel hides.
   Nothing may tick while the panel is hidden.
5. Add an entry point: a `RowButton` row in Settings, and optionally a tray menu item in
   `App.BuildTrayMenu` that calls `ShowPanel(PanelPage.X)`.

### How to add a log category
Categories are plain strings. Use a lower-case `private const string Cat = "name";` in the
class and call `Log.Info(Cat, ...)`. The Logs page creates a chip when the first entry
arrives (`LogsViewModel.NoteCategory`). Add the category to the table in §9. Rules: hot paths
log only at Trace and behind `Log.IsEnabled`; never log keys, PINs, credential bytes or the
`pk` TXT value.

### How to add a stat
1. Add a field to `MirrorSendStats` (send side) or `MirrorCaptureStats` (capture side) in
   `src/WinPlay.Core/Mirror/MirrorStats.cs`. These are positional records, so update every
   constructor call: `MirrorSession.SendStats`, `ScreenMirrorSource.CaptureStats`, and any
   tests.
2. Maintain the counter with `Interlocked`/`Volatile` on the producing thread. Reads must stay
   lock-free.
3. Rates (per second) go in `StatsSampler.Sample` (keep the previous value per key) and
   `MirrorStatsSample`.
4. Show it: `MirrorStatsCard` (`ViewModels/LogsViewModel.cs`) plus a cell in the stats grid of
   `Pages/LogsPage.xaml`; optionally `MirrorStatsSample.Summary` (Home card line) and the
   "Mirroring now" section of `DiagnosticsExport.SystemReport`.

### Other seams
- `IH264VideoSource` (`Core/Mirror`) and `IH264Encoder` (`Capture`) are the codec and source
  extension points (HEVC, another capture API).
- `IAudioSource` (`Core/Audio`) for other audio inputs. `BroadcastAudioSource` tees a source
  to several sessions.
- `IMdnsTransport` (`Core/Mdns`) lets tests drive `AirPlayBrowser` without a network.
