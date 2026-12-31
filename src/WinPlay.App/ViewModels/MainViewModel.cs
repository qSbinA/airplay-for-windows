// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Net.Sockets;
using WinPlay.App.Localization;
using WinPlay.Core.Audio;
using System.Windows.Threading;
using WinPlay.App.Services;
using WinPlay.App.Settings;
using WinPlay.App.Shell;
using WinPlay.Capture;
using WinPlay.Core.Diagnostics;
using WinPlay.Core.Discovery;
using WinPlay.Core.Hap;

namespace WinPlay.App.ViewModels;

/// <summary>
/// The app's state: discovery, streaming, now playing, live stats and the PIN prompt.
/// Projects browser snapshots into device rows on the UI thread (updated in place, keyed by
/// group/device id) and turns row actions into <see cref="StreamController"/> sessions.
/// Everything public is meant to be used from the UI thread.
/// </summary>
public sealed class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly AirPlayBrowser _browser;
    private readonly StreamController _streams = new();
    private readonly NowPlayingService _nowPlaying;
    private readonly StatsSampler _sampler;
    private readonly Dispatcher _dispatcher;
    private string _status = Loc.T("Looking for AirPlay devices…");
    private int _deviceCount;
    private bool _isStreaming;
    private bool _isMirroring;
    private bool _isSendingAudio;
    private bool _panelVisible;
    private IReadOnlyList<AirPlayDevice> _knownDevices = [];
    private HashSet<string> _presentKeys = []; // rows in the last discovery snapshot
    private IReadOnlyList<MirrorStatsSample> _currentStats = [];
    private TaskCompletionSource<string?>? _pinRequest;
    private string? _pinDeviceName;

    public MainViewModel(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _streams.PinPrompt = RequestPinAsync;
        _streams.SessionStage += (key, stage) => Post(() => FindRow(key)?.OnStage(stage));
        // Laptop volume keys / Windows slider (or another row's slider) moved the shared level.
        _streams.LinkedVolumeChanged += percent => Post(() =>
        {
            foreach (var row in Rows)
                if (row.IsPlayingSound) row.SetVolumeSilently(percent);
        });
        _streams.SessionFailed += (key, kind, ex) => Post(() =>
        {
            var row = FindRow(key);
            // Audio-only gave way to a mirror on the same TV: only the pill changes, the
            // row keeps its mirroring status.
            if (ex is MirrorOwnsDeviceException && row?.IsMirrorChecked == true) row.SetAudioCheckedSilently(false);
            else row?.OnStreamEnded(kind == StreamKind.Mirror,
                kind == StreamKind.Mirror ? Loc.Key("Mirroring ended by the device") : FriendlyError(ex));
            RefreshStatus();
        });

        _nowPlaying = new NowPlayingService(_streams);
        _sampler = new StatsSampler(_streams, dispatcher);
        _sampler.Updated += OnStatsUpdated;

        _browser = new AirPlayBrowser();
        _browser.DevicesChanged += OnDevicesChanged;
        _browser.Start(); // the browser logs its own start
    }

    /// <summary>Streaming engine (paired devices: ListPairedDevices / Forget / ForgetAll).</summary>
    public StreamController Streams => _streams;

    /// <summary>Device cards, in display order.</summary>
    public ObservableCollection<PickerRowViewModel> Rows { get; } = [];

    /// <summary>Header subtitle, e.g. "3 destinations available" / "Streaming to 1 destination".</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public bool HasNoDevices => _deviceCount == 0 && Rows.Count == 0;
    public bool HasDevices => !HasNoDevices;

    /// <summary>Every AirPlay device discovered so far (raw, not collapsed into groups).</summary>
    public IReadOnlyList<AirPlayDevice> KnownDevices => _knownDevices;

    /// <summary>Raised on the UI thread when <see cref="KnownDevices"/> changed.</summary>
    public event Action? KnownDevicesChanged;

    /// <summary>Friendly name for a device id (e.g. a paired device), or null when it has not been seen.</summary>
    public string? DeviceNameFor(string deviceId)
    {
        string wanted = Normalize(deviceId);
        return _knownDevices.FirstOrDefault(d => Normalize(d.DeviceId) == wanted)?.Name;
    }

    private static string Normalize(string id) => id.Replace(":", "").Replace("-", "").ToUpperInvariant();

    public void RefreshDevices()
    {
        Status = Loc.T("Refreshing discovery…");
        Log.Debug("ui", "refresh requested");
        _browser.Refresh();
        // A refresh that finds nothing new raises no snapshot; put the normal status back anyway,
        // once devices that did not answer are gone.
        _ = Task.Delay(AirPlayBrowser.SearchWindow + TimeSpan.FromMilliseconds(300)).ContinueWith(_ => Post(RefreshStatus), TaskScheduler.Default);
    }

    // ------------------------------------------------------------ streaming state

    /// <summary>True while mirroring or audio is going to any receiver.</summary>
    public bool IsStreaming => _isStreaming;

    /// <summary>True while the screen is mirrored to at least one receiver.</summary>
    public bool IsMirroring => _isMirroring;

    /// <summary>Raised on the UI thread when streaming starts or stops (drives the tray icon).</summary>
    public event Action<bool>? StreamingChanged;

    /// <summary>Stops every mirror and audio stream (the panel's "Stop AirPlay" button, the tray's "Stop casting").</summary>
    public void StopAll()
    {
        Log.Info("ui", "stop all streams");
        foreach (var row in Rows)
        {
            if (row.IsMirrorChecked) row.IsMirrorChecked = false;
            if (row.IsAudioChecked) row.IsAudioChecked = false;
        }
        // The controller's own list is the truth: also stop anything whose row lost its flag
        // (or is still starting), so Stop always stops.
        _ = StopRemainingAsync();
    }

    private async Task StopRemainingAsync()
    {
        try { await _streams.StopAllAsync(); }
        catch (Exception ex) { Log.Warn("ui", "stopping all streams failed", ex); }
        Post(RefreshStatus);
    }

    /// <summary>Unmutes this PC at once (quit / sign-out), before the slower session teardown.</summary>
    public void RestoreSpeakers() => _streams.RestoreSpeakers();

    /// <summary>"Start with Windows" (silently, in the tray) — the Run key is the source of truth.</summary>
    public bool StartWithWindows
    {
        get => StartupManager.IsEnabled();
        set
        {
            if (value == StartupManager.IsEnabled()) return;
            StartupManager.SetEnabled(value);
            OnPropertyChanged();
        }
    }

    /// <summary>Re-reads the Run key (it can be changed from Task Manager or Settings).</summary>
    public void RefreshStartWithWindows() => OnPropertyChanged(nameof(StartWithWindows));

    /// <summary>Set by the panel; stats are sampled only while it is visible.</summary>
    public bool PanelVisible
    {
        get => _panelVisible;
        set
        {
            if (!SetProperty(ref _panelVisible, value)) return;
            UpdateSampler();
            if (value) RefreshDisplays();
        }
    }

    // ------------------------------------------------------------ display to mirror

    private IReadOnlyList<DisplayInfo> _displays = [];

    /// <summary>Reads the connected displays off the UI thread (each time the panel opens) and updates the rows.</summary>
    private async void RefreshDisplays()
    {
        _displays = await Task.Run(DisplayList.GetAll);
        UpdateNextDisplay();
    }

    private void UpdateNextDisplay()
    {
        string? text = NextDisplayText();
        foreach (var row in Rows) row.SetNextDisplay(text);
    }

    /// <summary>The display the next mirror shows, or null when there is only one to show.</summary>
    private string? NextDisplayText()
    {
        if (_displays.Count < 2) return null;
        var d = _displays[NextDisplayIndex()];
        return $"{Loc.DisplayName(d.Name)} · {d.Width} × {d.Height}";
    }

    /// <summary>Position of the chosen display; the main one (0) when it is chosen or the chosen one is missing.</summary>
    private int NextDisplayIndex()
    {
        string? id = SettingsStore.Current.MirrorDisplayId;
        return Math.Max(0, _displays.ToList().FindIndex(d => DisplayList.SameId(d.Id, id)));
    }

    /// <summary>Quick choice on the panel: the next mirror shows the following display (same setting as on the Settings page).</summary>
    public void SwitchDisplay()
    {
        if (_displays.Count < 2) return;
        var d = _displays[(NextDisplayIndex() + 1) % _displays.Count];
        Log.Info("settings", $"display to mirror: {(d.IsPrimary ? "main display" : d.Name)}");
        SettingsStore.Update(s => s.ChooseDisplay(d.IsPrimary ? null : d.Id));
    }

    // ------------------------------------------------------------ live stats

    /// <summary>Latest mirroring stats, one per mirroring destination (updated each second while sampling).</summary>
    public IReadOnlyList<MirrorStatsSample> CurrentStats => _currentStats;

    /// <summary>Raised on the UI thread after <see cref="CurrentStats"/> changed.</summary>
    public event Action? StatsUpdated;

    private void OnStatsUpdated(IReadOnlyList<MirrorStatsSample> samples)
    {
        _currentStats = samples;
        foreach (var row in Rows)
        {
            if (!row.IsMirrorChecked) continue;
            var sample = samples.FirstOrDefault(s => s.Key == row.Key);
            row.MirrorStatsText = sample?.Summary;
        }
        OnPropertyChanged(nameof(CurrentStats));
        StatsUpdated?.Invoke();
    }

    private void UpdateSampler()
    {
        if (_isMirroring && _panelVisible) _sampler.Start();
        else
        {
            _sampler.Stop();
            if (!_isMirroring && _currentStats.Count > 0)
            {
                _currentStats = [];
                OnPropertyChanged(nameof(CurrentStats));
                StatsUpdated?.Invoke();
            }
        }
    }

    // ------------------------------------------------------------ PIN prompt

    /// <summary>True while a receiver shows a PIN and waits for it.</summary>
    public bool IsPinPromptOpen => _pinRequest is not null;

    /// <summary>Name of the receiver asking for a PIN.</summary>
    public string? PinDeviceName => _pinDeviceName;

    /// <summary>Raised on the UI thread when a PIN is requested (the panel opens on Home).</summary>
    public event Action? PinPromptOpened;

    /// <summary>Answers the pending PIN request; null cancels.</summary>
    public void SubmitPin(string? pin)
    {
        var request = _pinRequest;
        if (request is null) return;
        _pinRequest = null;
        _pinDeviceName = null;
        OnPropertyChanged(nameof(IsPinPromptOpen));
        OnPropertyChanged(nameof(PinDeviceName));
        Log.Info("pairing", string.IsNullOrWhiteSpace(pin) ? "PIN entry cancelled" : "PIN entered");
        request.TrySetResult(string.IsNullOrWhiteSpace(pin) ? null : pin.Trim());
    }

    private Task<string?> RequestPinAsync(string deviceName, CancellationToken ct)
    {
        var request = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            if (request.Task.IsCompleted) return; // abandoned before the card could open
            _pinRequest?.TrySetResult(null); // only one prompt at a time
            _pinRequest = request;
            _pinDeviceName = deviceName;
            OnPropertyChanged(nameof(IsPinPromptOpen));
            OnPropertyChanged(nameof(PinDeviceName));
            Log.Info("pairing", $"asking for the PIN shown on {deviceName}");
            PinPromptOpened?.Invoke();
        });
        // The controller abandoned the pairing (stop, timeout, failure): close the card with it.
        var registration = ct.Register(() =>
        {
            request.TrySetResult(null);
            Post(() => ClosePinPrompt(request));
        });
        _ = request.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
        return request.Task;
    }

    private void ClosePinPrompt(TaskCompletionSource<string?> request)
    {
        if (_pinRequest != request) return;
        _pinRequest = null;
        _pinDeviceName = null;
        OnPropertyChanged(nameof(IsPinPromptOpen));
        OnPropertyChanged(nameof(PinDeviceName));
        Log.Debug("pairing", "PIN prompt closed (pairing ended)");
    }

    // ------------------------------------------------------------ settings

    /// <summary>Applies live settings (called by the app whenever SettingsStore changes).</summary>
    public void ApplySettings(AppSettings settings)
    {
        _streams.ApplySettings(settings);
        UpdateNextDisplay();
        foreach (var row in Rows)
            if (!row.IsPlayingSound) row.SetVolumeSilently(settings.DefaultVolumePercent);
        UpdateNowPlaying();
    }

    /// <summary>Shows every text again after the language changed (called by the app).</summary>
    public void RefreshTexts()
    {
        RefreshStatus();
        UpdateNextDisplay();
        foreach (var row in Rows) row.RefreshTexts();
    }

    private void UpdateNowPlaying()
    {
        // Only audio streams take now-playing metadata; mirroring alone has nothing to send it to.
        if (_isSendingAudio && SettingsStore.Current.SendNowPlaying) _nowPlaying.Start();
        else _nowPlaying.Stop();
    }

    // ------------------------------------------------------------ row actions

    // Each toggle bumps the row's generation; an older request that finishes late (e.g. a start
    // cancelled by a quick off/on) only refreshes the header and leaves the row to the newest one.

    private async Task OnAudioToggleAsync(PickerRowViewModel row, bool on)
    {
        int gen = ++row.AudioGeneration;
        bool Current() => gen == row.AudioGeneration;
        row.BeginBusy();
        try
        {
            if (on)
            {
                row.SetStatus(Loc.Key("Connecting…"));
                await _streams.StartAudioAsync(row.Entry, StartVolumeDb(row), CancellationToken.None);
                bool silent = _streams.IsSendingSilence(row.Key);
                double? linked = _streams.IsVolumeLinked ? _streams.LinkedVolumePercent : null;
                Post(() =>
                {
                    if (linked is { } p) row.SetVolumeSilently(p);
                    if (Current()) { if (silent) row.SetStatus(NoSoundOutput); else row.SetStreamingStatus(); }
                    RefreshStatus();
                    _nowPlaying.Resend();
                });
            }
            else
            {
                await _streams.StopAudioAsync(row.Key);
                Post(() => { if (Current()) row.SetStatus(row.IsMirrorChecked ? Loc.Key("Mirroring your screen") : null); RefreshStatus(); });
            }
        }
        catch (Exception ex)
        {
            Post(() =>
            {
                if (Current()) { row.SetAudioCheckedSilently(false); row.SetStatus(FriendlyError(ex)); }
                RefreshStatus();
            });
        }
        finally { Post(row.EndBusy); }
    }

    private async Task OnMirrorToggleAsync(PickerRowViewModel row, bool on)
    {
        int gen = ++row.MirrorGeneration;
        bool Current() => gen == row.MirrorGeneration;
        row.BeginBusy();
        try
        {
            if (on)
            {
                row.SetStatus(Loc.Key("Starting mirroring…"));
                // The controller closes audio-only to this receiver (one sender per TV); the
                // mirror carries the sound. Clear the audio pill and void its pending completion.
                if (row.IsAudioChecked)
                {
                    row.AudioGeneration++;
                    row.SetAudioCheckedSilently(false);
                }
                await _streams.StartMirrorAsync(row.Entry, CancellationToken.None, StartVolumeDb(row));
                bool silent = _streams.IsSendingSilence(row.Key);
                bool withSound = _streams.IsMirrorWithSound(row.Key);
                double? linked = _streams.IsVolumeLinked ? _streams.LinkedVolumePercent : null;
                Post(() =>
                {
                    if (Current())
                    {
                        row.MirrorHasSound = withSound;
                        if (linked is { } p) row.SetVolumeSilently(p);
                        row.SetStatus(silent ? Loc.Key("Mirroring · no sound output on this PC") : Loc.Key("Mirroring your screen"));
                    }
                    RefreshStatus();
                });
            }
            else
            {
                await _streams.StopMirrorAsync(row.Key); // also cancels a start still connecting
                Post(() => { if (Current()) row.SetStatus(row.IsAudioChecked ? Loc.Key("Streaming system audio") : null); RefreshStatus(); });
            }
        }
        catch (Exception ex)
        {
            Post(() =>
            {
                if (Current()) { row.SetMirrorCheckedSilently(false); row.SetStatus(FriendlyError(ex)); }
                RefreshStatus();
            });
        }
        finally { Post(row.EndBusy); }
    }

    private Task OnVolumeAsync(PickerRowViewModel row, double percent)
    {
        // Linked: one shared level — the laptop volume and every playing device follow this slider.
        if (_streams.IsVolumeLinked && row.IsPlayingSound)
        {
            _streams.SetLinkedVolume(percent);
            return Task.CompletedTask;
        }
        return _streams.SetVolumeAsync(row.Key, PercentToDb(percent));
    }

    private static double PercentToDb(double percent) => AirPlayVolume.PercentToDb(percent);

    /// <summary>
    /// The volume a start asks for. A volume link that starts fresh starts at the Starting volume:
    /// an idle row can still hold the level the laptop keys (or the mute key, 0) left on it during
    /// the last cast, and starting there could be loud. A link already running is joined at its
    /// own level by the controller, and with the link off the row keeps its slider value.
    /// </summary>
    private double StartVolumeDb(PickerRowViewModel row)
    {
        var settings = SettingsStore.Current;
        bool freshLink = settings.LaptopVolumeControlsAirPlay && !_streams.IsVolumeLinked;
        if (freshLink) row.SetVolumeSilently(settings.DefaultVolumePercent); // the slider shows what is sent
        return PercentToDb(row.VolumePercent);
    }

    /// <summary>Windows has no playback device, so there is nothing to send (see SystemAudioMover).</summary>
    private static readonly string NoSoundOutput = Loc.Key("No sound output on this PC");

    private static string FriendlyError(Exception ex) => ex switch
    {
        OperationCanceledException => Loc.Key("Cancelled"),
        MirrorOwnsDeviceException => Loc.Key("Sound plays through mirroring"),
        TimeoutException => Loc.Key("Couldn't reach the device"),
        SocketException => Loc.Key("Couldn't reach the device"),
        PairingRequiredException => Loc.Key("Pairing needed — try again"),
        AggregateException agg when agg.InnerExceptions.Count == 1 => FriendlyError(agg.InnerExceptions[0]),
        _ when ex.Message.Contains("no member", StringComparison.OrdinalIgnoreCase) => Loc.Key("Device not ready yet — try again"),
        _ when ex.Message.Contains("IPv4", StringComparison.OrdinalIgnoreCase) => Loc.Key("Device not ready yet — try again"),
        _ when ex.Message.Contains("mirroring", StringComparison.OrdinalIgnoreCase) => ex.Message,
        _ => Loc.Key("Couldn't connect — try again"),
    };

    // ------------------------------------------------------------ discovery

    private void OnDevicesChanged(IReadOnlyList<AirPlayDevice> devices)
    {
        var entries = DevicePicker.Collapse(devices);
        Post(() => Apply(devices, entries));
    }

    private void Apply(IReadOnlyList<AirPlayDevice> devices, List<PickerEntry> entries)
    {
        int before = _knownDevices.Count;
        _knownDevices = devices;
        var byKey = Rows.ToDictionary(r => r.Key);
        var seen = _presentKeys = [];
        double defaultVolume = SettingsStore.Current.DefaultVolumePercent;
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            seen.Add(entry.Key);
            if (byKey.TryGetValue(entry.Key, out var row))
            {
                row.Update(entry);
                int currentIndex = Rows.IndexOf(row);
                if (currentIndex != i) Rows.Move(currentIndex, Math.Min(i, Rows.Count - 1));
            }
            else
            {
                Rows.Insert(Math.Min(i, Rows.Count), new PickerRowViewModel(entry, defaultVolume)
                {
                    AudioToggleRequested = OnAudioToggleAsync,
                    MirrorToggleRequested = OnMirrorToggleAsync,
                    VolumeChanged = OnVolumeAsync,
                });
                Log.Debug("discovery", $"found {entry.DisplayName} ({entry.Subtitle})");
            }
        }
        if (devices.Count != before) Log.Debug("discovery", $"{devices.Count} device(s), {entries.Count} destination(s)");
        _deviceCount = devices.Count;
        UpdateNextDisplay(); // new rows
        RefreshStatus(); // also removes the rows of lost devices
        OnPropertyChanged(nameof(HasNoDevices));
        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(KnownDevices));
        KnownDevicesChanged?.Invoke();
    }

    /// <summary>
    /// Removes rows whose device is gone. A row that is casting stays until the cast ends, so this
    /// runs on every status change and not only when discovery reports something.
    /// </summary>
    private void RemoveLostRows()
    {
        int before = Rows.Count;
        for (int i = Rows.Count - 1; i >= 0; i--)
        {
            string key = Rows[i].Key;
            if (!_presentKeys.Contains(key) && !_streams.IsAudioActive(key) && !_streams.IsMirroring(key)
                && !_streams.IsMirrorStarting(key))
            {
                Log.Debug("discovery", $"lost {Rows[i].DisplayName}");
                Rows.RemoveAt(i);
            }
        }
        if (Rows.Count == before) return;
        OnPropertyChanged(nameof(HasNoDevices));
        OnPropertyChanged(nameof(HasDevices));
    }

    private void RefreshStatus()
    {
        RemoveLostRows();
        int active = _streams.ActiveCount;
        Status = active > 0
            ? (active == 1 ? Loc.T("Streaming to 1 destination") : Loc.F("Streaming to {0} destinations", active))
            : Rows.Count == 0 ? Loc.T("Looking for AirPlay devices…")
            : Rows.Count == 1 ? Loc.T("1 destination available") : Loc.F("{0} destinations available", Rows.Count);

        bool streaming = active > 0;
        bool mirroring = _streams.MirrorCount > 0;
        if (mirroring != _isMirroring)
        {
            _isMirroring = mirroring;
            OnPropertyChanged(nameof(IsMirroring));
            UpdateSampler();
        }
        bool sendingAudio = _streams.AudioCount > 0;
        if (sendingAudio != _isSendingAudio)
        {
            _isSendingAudio = sendingAudio;
            UpdateNowPlaying();
        }
        if (streaming != _isStreaming)
        {
            _isStreaming = streaming;
            OnPropertyChanged(nameof(IsStreaming));
            Log.Info("app", streaming ? "casting started" : "casting stopped");
            StreamingChanged?.Invoke(streaming);
            // Casting buffers (frames, encoder, capture) are released now; give the memory
            // back if nobody is looking at the panel (a hide trims by itself).
            if (!streaming && !_panelVisible)
                MemoryTrimmer.Schedule(() => !_panelVisible && !_isStreaming);
        }
    }

    private PickerRowViewModel? FindRow(string key) => Rows.FirstOrDefault(r => r.Key == key);

    private void Post(Action action)
    {
        if (_dispatcher.HasShutdownStarted) return;
        _dispatcher.BeginInvoke(action);
    }

    public async ValueTask DisposeAsync()
    {
        _streams.RestoreSpeakers();
        _browser.DevicesChanged -= OnDevicesChanged;
        _sampler.Stop();
        _pinRequest?.TrySetResult(null);
        try { _browser.Dispose(); } catch (Exception ex) { Log.Debug("discovery", $"browser dispose: {ex.Message}"); }
        await _nowPlaying.DisposeAsync();
        await _streams.DisposeAsync();
    }
}
