// SPDX-License-Identifier: GPL-3.0-or-later
using WinPlay.App.Localization;
using WinPlay.Core.Discovery;

namespace WinPlay.App.ViewModels;

/// <summary>
/// One device card (a collapsed <see cref="PickerEntry"/>) with its audio + mirroring state.
/// Exposes friendly, user-facing status — raw protocol stage messages are filtered out so
/// the panel never shows log noise (those go to the Logs page).
/// </summary>
public sealed class PickerRowViewModel : ObservableObject
{
    private bool _isAudioChecked;
    private bool _isMirrorChecked;
    private int _busyCount;
    private string? _statusOverride;
    private double _volumePercent;
    private string? _mirrorStatsText;

    public PickerRowViewModel(PickerEntry entry, double defaultVolumePercent)
    {
        Entry = entry;
        _volumePercent = Math.Clamp(defaultVolumePercent, 0, 100);
    }

    /// <summary>Invoked when the user turns audio streaming on/off for this row.</summary>
    public Func<PickerRowViewModel, bool, Task>? AudioToggleRequested { get; set; }

    /// <summary>Invoked when the user turns screen mirroring on/off for this row.</summary>
    public Func<PickerRowViewModel, bool, Task>? MirrorToggleRequested { get; set; }

    public Func<PickerRowViewModel, double, Task>? VolumeChanged { get; set; }

    public PickerEntry Entry { get; private set; }

    public string Key => Entry.Key;
    public string DisplayName => Entry.DisplayName;
    public bool IsAudioCapable => Entry.IsAudioCapable;

    /// <summary>Mirroring is offered for any receiver advertising AirPlay screen support; audio-only receivers remain speakers.</summary>
    public bool CanMirror => Entry.IsMirroringCapable;

    /// <summary>Audio-only device (speaker / HomePod / stereo pair) — the whole row toggles audio.</summary>
    public bool IsAudioOnly => !CanMirror;

    /// <summary>Friendly device-kind label (e.g. "HomePod mini", "Stereo Pair", "Apple TV").</summary>
    public string TypeLabel => Entry.Subtitle;

    public string Subtitle => _statusOverride is not null ? Loc.T(_statusOverride)
        : Entry.Kind == PickerEntryKind.Group ? Loc.F("{0} devices", Entry.Members.Count) : Loc.T(Entry.Subtitle);

    /// <summary>Segoe Fluent Icons glyph, chosen by device kind.</summary>
    public string Glyph => CanMirror
        ? "\uE7F4"                                                   // TV
        : Entry.Kind == PickerEntryKind.Group ? "\uE902" : "\uE7F5"; // group / speaker

    /// <summary>Mirror-pill glyph.</summary>
    public string MirrorGlyph => "\uEBC6";

    public string MembersTooltip => string.Join("\n",
        Entry.Members.Select(m => $"{m.Name} — {Loc.T(DevicePicker.FriendlyModel(m.Model))}"));

    /// <summary>Streaming anything to this device (drives the blue badge).</summary>
    public bool IsActive => _isAudioChecked || _isMirrorChecked;

    // ---- audio toggle ----

    public bool IsAudioChecked
    {
        get => _isAudioChecked;
        set
        {
            if (_isAudioChecked == value) return;
            _isAudioChecked = value;
            RaiseAudioState();
            _ = AudioToggleRequested?.Invoke(this, value);
        }
    }

    public void SetAudioCheckedSilently(bool value)
    {
        if (_isAudioChecked == value) return;
        _isAudioChecked = value;
        RaiseAudioState();
    }

    private void RaiseAudioState()
    {
        OnPropertyChanged(nameof(IsAudioChecked));
        OnPropertyChanged(nameof(ShowVolume));
        OnPropertyChanged(nameof(ShowAudioCheck));
        OnPropertyChanged(nameof(IsActive));
    }

    // ---- mirror toggle ----

    public bool IsMirrorChecked
    {
        get => _isMirrorChecked;
        set
        {
            if (_isMirrorChecked == value) return;
            _isMirrorChecked = value;
            RaiseMirrorState();
            _ = MirrorToggleRequested?.Invoke(this, value);
        }
    }

    public void SetMirrorCheckedSilently(bool value)
    {
        if (_isMirrorChecked == value) return;
        _isMirrorChecked = value;
        RaiseMirrorState();
    }

    private void RaiseMirrorState()
    {
        if (!_isMirrorChecked) _mirrorHasSound = false;
        _mirroredDisplay = _isMirrorChecked ? _nextDisplay : null;
        RaiseMirrorDisplay();
        OnPropertyChanged(nameof(IsMirrorChecked));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(ShowMirrorStats));
        OnPropertyChanged(nameof(ShowVolume));
        if (!_isMirrorChecked) MirrorStatsText = null;
    }

    private string? _nextDisplay;
    private string? _mirroredDisplay;

    /// <summary>
    /// "Will mirror: PHL 245E1 · 2560 × 1440" before mirroring starts, "Mirroring: ..." while it runs.
    /// A display chosen while mirroring applies to the next start, so the running line stays as it is.
    /// </summary>
    public string? MirrorDisplayText => _isMirrorChecked
        ? _mirroredDisplay is null ? null : Loc.F("Mirroring: {0}", _mirroredDisplay)
        : _nextDisplay is null ? null : Loc.F("Will mirror: {0}", _nextDisplay);

    /// <summary>While mirroring the display is only named; before, the line is a button that switches it.</summary>
    public bool ShowMirrorDisplay => _isMirrorChecked && MirrorDisplayText is not null;
    public bool ShowDisplaySwitch => !_isMirrorChecked && MirrorDisplayText is not null;

    /// <summary>The display the next mirror shows; null hides the line (only one display).</summary>
    public void SetNextDisplay(string? display)
    {
        if (_nextDisplay == display) return;
        _nextDisplay = display;
        RaiseMirrorDisplay();
    }

    private void RaiseMirrorDisplay()
    {
        OnPropertyChanged(nameof(MirrorDisplayText));
        OnPropertyChanged(nameof(ShowMirrorDisplay));
        OnPropertyChanged(nameof(ShowDisplaySwitch));
    }

    private bool _mirrorHasSound;

    /// <summary>The running mirror carries this PC's sound, so the row shows its volume slider.</summary>
    public bool MirrorHasSound
    {
        get => _mirrorHasSound;
        set { if (SetProperty(ref _mirrorHasSound, value)) OnPropertyChanged(nameof(ShowVolume)); }
    }

    /// <summary>True while this row plays the PC's sound (audio-only, or a mirror with sound).</summary>
    public bool IsPlayingSound => _isAudioChecked || (_isMirrorChecked && _mirrorHasSound);

    // ---- shared state ----

    /// <summary>True while any start/stop for this row is in flight (audio and mirror can overlap).</summary>
    public bool IsBusy => _busyCount > 0;

    /// <summary>Latest audio / mirror request; completions of older ones must not touch the row.</summary>
    internal int AudioGeneration;
    internal int MirrorGeneration;

    public void BeginBusy()
    {
        if (++_busyCount == 1) RaiseBusy();
    }

    public void EndBusy()
    {
        if (_busyCount == 0) return;
        if (--_busyCount == 0) RaiseBusy();
    }

    private void RaiseBusy()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(ShowVolume));
        OnPropertyChanged(nameof(ShowAudioCheck));
        OnPropertyChanged(nameof(ShowMirrorStats));
    }

    public bool ShowVolume => IsPlayingSound && !IsBusy;

    /// <summary>Trailing checkmark: audio is on and not mid-connect.</summary>
    public bool ShowAudioCheck => _isAudioChecked && !IsBusy;

    /// <summary>Live "1920×1080 · 60 fps · 14 Mbps" line while mirroring (set by the stats sampler).</summary>
    public string? MirrorStatsText
    {
        get => _mirrorStatsText;
        set { if (SetProperty(ref _mirrorStatsText, value)) OnPropertyChanged(nameof(ShowMirrorStats)); }
    }

    public bool ShowMirrorStats => _isMirrorChecked && !IsBusy && !string.IsNullOrEmpty(_mirrorStatsText);

    /// <summary>0–100 UI volume; mapped to AirPlay dBFS by the caller.</summary>
    public double VolumePercent
    {
        get => _volumePercent;
        set
        {
            if (Math.Abs(_volumePercent - value) < 0.5) return;
            _volumePercent = value;
            OnPropertyChanged();
            _ = VolumeChanged?.Invoke(this, value);
        }
    }

    /// <summary>Changes the starting volume without sending it anywhere (settings default).</summary>
    public void SetVolumeSilently(double percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (Math.Abs(_volumePercent - percent) < 0.5) return;
        _volumePercent = percent;
        OnPropertyChanged(nameof(VolumePercent));
    }

    /// <summary>Shows a status (an English text, translated when it is shown); null shows the device kind again.</summary>
    public void SetStatus(string? status)
    {
        _statusOverride = status;
        OnPropertyChanged(nameof(Subtitle));
    }

    /// <summary>Shows every text again after the language changed.</summary>
    public void RefreshTexts() => OnPropertyChanged(string.Empty);

    public void SetStreamingStatus() => SetStatus(_isMirrorChecked ? Loc.Key("Mirroring your screen") : Loc.Key("Streaming system audio"));

    /// <summary>Translates a raw protocol stage into a friendly status while connecting.</summary>
    public void OnStage(string stage)
    {
        if (!IsBusy)
        {
            // Once connected only the audio reconnect loop is worth showing.
            if (!_isAudioChecked) return;
            if (stage == "reconnected") SetStreamingStatus();
            else if (stage.Contains("reconnect", StringComparison.OrdinalIgnoreCase)) SetStatus(Loc.Key("Reconnecting…"));
            return;
        }
        string friendly = stage switch
        {
            _ when stage.Contains("PIN", StringComparison.OrdinalIgnoreCase) => Loc.Key("Enter the PIN shown on your device"),
            _ when stage.Contains("pair", StringComparison.OrdinalIgnoreCase) => Loc.Key("Pairing…"),
            _ when stage.Contains("session live", StringComparison.Ordinal) => Loc.Key("Almost ready…"),
            _ when stage.Contains("reconnect", StringComparison.OrdinalIgnoreCase) => Loc.Key("Reconnecting…"),
            _ => Loc.Key("Connecting…"),
        };
        SetStatus(friendly);
    }

    /// <summary>A running stream of one kind ended on its own; the other kind is untouched.</summary>
    public void OnStreamEnded(bool mirror, string friendlyMessage)
    {
        if (mirror) SetMirrorCheckedSilently(false);
        else SetAudioCheckedSilently(false);
        SetStatus(friendlyMessage);
    }

    /// <summary>Refreshes from a newer collapse result, preserving interaction state.</summary>
    public void Update(PickerEntry entry)
    {
        Entry = entry;
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(TypeLabel));
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(MembersTooltip));
        OnPropertyChanged(nameof(IsAudioCapable));
        OnPropertyChanged(nameof(CanMirror));
        OnPropertyChanged(nameof(IsAudioOnly));
    }
}
