// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using WinPlay.App.Localization;
using WinPlay.App.Settings;
using WinPlay.App.Tray;
using WinPlay.Capture;
using WinPlay.Core.Diagnostics;
using CoreLogLevel = WinPlay.Core.Diagnostics.LogLevel;

namespace WinPlay.App.ViewModels;

/// <summary>One paired device on the Settings page, with its inline "Forget?" confirm.</summary>
public sealed class PairedDeviceViewModel : ObservableObject
{
    private string _name;
    private bool _isKnown;
    private bool _isConfirming;

    public PairedDeviceViewModel(string id, string? name)
    {
        Id = id;
        _name = name ?? id;
        _isKnown = name is not null;
    }

    public string Id { get; }

    /// <summary>The discovered device name, or the id when the device has not been seen.</summary>
    public string Name { get => _name; private set => SetProperty(ref _name, value); }

    /// <summary>Second line: the id when a name is known, otherwise "Not on the network right now".</summary>
    public string Subtitle => _isKnown ? Id : Loc.T("Not on the network right now");

    public string ForgetLabel => Loc.F("Forget {0}", Name);
    public string ConfirmForgetLabel => Loc.F("Confirm forget {0}", Name);

    public bool IsConfirming { get => _isConfirming; set => SetProperty(ref _isConfirming, value); }

    /// <summary>Shows every text again after the language changed.</summary>
    internal void RefreshTexts() => OnPropertyChanged(string.Empty);

    internal void UpdateName(string? name)
    {
        Name = name ?? Id;
        OnPropertyChanged(nameof(ForgetLabel));
        OnPropertyChanged(nameof(ConfirmForgetLabel));
        if (_isKnown == name is not null) return;
        _isKnown = name is not null;
        OnPropertyChanged(nameof(Subtitle));
    }
}

/// <summary>One segment of "Language" on the Settings page; a null code follows Windows.</summary>
public sealed class LanguageChoiceViewModel(string? code, Action<string?> choose) : ObservableObject
{
    public string? Code => code;
    public string Name => code is null ? Loc.T("System") : Loc.NativeName(code);
    public bool IsSelected { get => SettingsStore.Current.Language == code; set { if (value) choose(code); } }

    internal void Refresh() => OnPropertyChanged(string.Empty);
}

/// <summary>One segment of "Display to mirror" on the Settings page.</summary>
public sealed class DisplayChoiceViewModel : ObservableObject
{
    private readonly Action<string?> _choose;
    private bool _isSelected;

    public DisplayChoiceViewModel(DisplayInfo display, Action<string?> choose)
    {
        Id = display.Id;
        IsMain = display.IsPrimary;
        Name = Loc.DisplayName(display.Name);
        LogName = display.Name;
        Detail = $"{(IsMain ? Loc.T("Main") + " · " : "")}{display.Width} × {display.Height}";
        _choose = choose;
    }

    public string Id { get; }
    public bool IsMain { get; }
    public string Name { get; }
    public string Detail { get; }
    internal string LogName { get; }
    public string AccessibleName => $"{Name}, {Detail}";

    /// <summary>The main display is saved as null, so the choice follows Windows' main display.</summary>
    public bool IsSelected { get => _isSelected; set { if (value) _choose(IsMain ? null : Id); } }

    internal void UpdateSelection(bool selected) => SetProperty(ref _isSelected, selected, nameof(IsSelected));
}

/// <summary>
/// Backs the Settings page. Every property reads <see cref="SettingsStore.Current"/> and writes
/// through <see cref="SettingsStore.Update"/>; the app applies the change live (hotkey, theme,
/// logging, audio, quality, Ultra) or at the next mirroring start (fps, display, sound). Created with the page
/// and disposed when the panel hides.
/// </summary>
public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly TrayIcon? _tray;
    private AppSettings _s;
    private bool _confirmForgetAll;
    private bool _confirmReset;
    private bool _disposed;

    public SettingsViewModel(MainViewModel main, Dispatcher dispatcher)
    {
        Main = main;
        _dispatcher = dispatcher;
        _s = SettingsStore.Current;
        _tray = App.Instance.Tray;
        Languages = [new(null, SetLanguage), .. Loc.Available.Select(code => new LanguageChoiceViewModel(code, SetLanguage))];

        SettingsStore.Changed += OnSettingsChanged;
        Main.KnownDevicesChanged += OnKnownDevicesChanged;
        if (_tray is not null) _tray.HotkeyRegistrationChanged += OnHotkeyRegistrationChanged;
        RefreshPairedDevices();
    }

    public MainViewModel Main { get; }

    // ------------------------------------------------------------ general

    public bool HotkeyEnabled
    {
        get => _s.HotkeyEnabled;
        set => Change(s => s.HotkeyEnabled = value, _s.HotkeyEnabled != value, $"panel shortcut {(value ? "on" : "off")}");
    }

    /// <summary>"Ctrl+Alt+A", "Off" or "In use by another app".</summary>
    public string HotkeyStatus
    {
        get
        {
            if (!_s.HotkeyEnabled) return Loc.T("Off");
            if (_tray is null) return Loc.T("Unavailable");
            return _tray.HotkeyRegistered ? TrayIcon.HotkeyText : Loc.T("In use by another app");
        }
    }

    /// <summary>True when the shortcut is wanted but another app owns it (status shown in orange).</summary>
    public bool HotkeyConflict => _s.HotkeyEnabled && _tray is not null && !_tray.HotkeyRegistered;

    public bool IsThemeSystem { get => _s.Theme == AppTheme.System; set { if (value) SetTheme(AppTheme.System); } }
    public bool IsThemeLight { get => _s.Theme == AppTheme.Light; set { if (value) SetTheme(AppTheme.Light); } }
    public bool IsThemeDark { get => _s.Theme == AppTheme.Dark; set { if (value) SetTheme(AppTheme.Dark); } }

    private void SetTheme(AppTheme theme) => Change(s => s.Theme = theme, _s.Theme != theme, $"appearance {theme}");

    /// <summary>"System", then every language in the app under its own name.</summary>
    public IReadOnlyList<LanguageChoiceViewModel> Languages { get; }

    private void SetLanguage(string? code) =>
        Change(s => s.Language = code, _s.Language != code, $"language {code ?? "follows Windows"}");

    // ------------------------------------------------------------ screen mirroring

    public bool IsFps30 { get => _s.MirrorFps == 30; set { if (value) SetFps(30); } }
    public bool IsFps60 { get => _s.MirrorFps == 60; set { if (value) SetFps(60); } }

    private void SetFps(int fps) => Change(s => s.MirrorFps = fps, _s.MirrorFps != fps, $"mirroring frame rate {fps} fps");

    public bool IsQualityAuto { get => _s.MirrorQuality == MirrorQuality.Auto; set { if (value) SetQuality(MirrorQuality.Auto); } }
    public bool IsQualityHigh { get => _s.MirrorQuality == MirrorQuality.High; set { if (value) SetQuality(MirrorQuality.High); } }
    public bool IsQualityBalanced { get => _s.MirrorQuality == MirrorQuality.Balanced; set { if (value) SetQuality(MirrorQuality.Balanced); } }
    public bool IsQualityDataSaver { get => _s.MirrorQuality == MirrorQuality.DataSaver; set { if (value) SetQuality(MirrorQuality.DataSaver); } }
    public bool IsQualityUltra { get => _s.MirrorQuality == MirrorQuality.Ultra; set { if (value) SetQuality(MirrorQuality.Ultra); } }

    /// <summary>Offers the adaptive Ultra quality (fifth segment). Turning it off while Ultra is picked falls back to Auto.</summary>
    public bool UltraEnabled
    {
        get => _s.UltraEnabled;
        set => Change(s =>
        {
            s.UltraEnabled = value;
            if (!value && s.MirrorQuality == MirrorQuality.Ultra) s.MirrorQuality = MirrorQuality.Auto;
        }, _s.UltraEnabled != value, $"Ultra quality {(value ? "on" : "off")}"
            + (!value && _s.MirrorQuality == MirrorQuality.Ultra ? " (quality back to Auto)" : ""));
    }

    private void SetQuality(MirrorQuality q) =>
        Change(s => s.MirrorQuality = q, _s.MirrorQuality != q, $"mirroring quality {QualityName(q)}{RateSuffix(q)}");

    public string HighMbps => MbpsText(MirrorQuality.High);
    public string BalancedMbps => MbpsText(MirrorQuality.Balanced);
    public string DataSaverMbps => MbpsText(MirrorQuality.DataSaver);

    private static string MbpsText(MirrorQuality q) => $"{AppSettings.BitrateFor(q)} Mbps";

    private static string QualityName(MirrorQuality q) => q switch
    {
        MirrorQuality.High => Loc.Key("High"),
        MirrorQuality.Balanced => Loc.Key("Balanced"),
        MirrorQuality.DataSaver => Loc.Key("Data saver"),
        MirrorQuality.Ultra => "Ultra",
        _ => Loc.Key("Auto"),
    };

    private static string RateSuffix(MirrorQuality q) => AppSettings.BitrateFor(q) > 0 ? " · " + MbpsText(q) : "";

    /// <summary>Line under the quality control, e.g. "High · 25 Mbps — sharpest picture, needs strong Wi-Fi".</summary>
    public string QualityDescription => Loc.T(QualityName(_s.MirrorQuality)) + RateSuffix(_s.MirrorQuality) + " — " + _s.MirrorQuality switch
    {
        MirrorQuality.High => Loc.T("sharpest picture, needs strong Wi-Fi"),
        MirrorQuality.Balanced => Loc.T("good picture on most networks"),
        MirrorQuality.DataSaver => Loc.T("softer picture, steadiest on weak Wi-Fi"),
        MirrorQuality.Ultra => Loc.T("adaptive, 25 Mbps up to what the TV and Wi-Fi allow"),
        _ => _s.UltraEnabled
            ? Loc.T("adapts to your Wi-Fi and TV, up to the TV's limit")
            : Loc.T("adapts to your Wi-Fi and TV, up to 25 Mbps"),
    } + " · " + Loc.T("applies at once");

    /// <summary>The connected displays, the main one first (read on every visit to the page).</summary>
    public ObservableCollection<DisplayChoiceViewModel> Displays { get; } = [];

    /// <summary>The row is only useful with a second display, or to explain that the chosen one is gone.</summary>
    public bool ShowDisplayChoice => Displays.Count > 1 || IsChosenDisplayMissing;

    private bool IsChosenDisplayMissing => _s.MirrorDisplayId is { } id && Displays.Count > 0
        && !Displays.Any(d => DisplayList.SameId(d.Id, id));

    public string DisplayDescription => IsChosenDisplayMissing
        ? Loc.T("The display you chose isn't connected, so the main display is mirrored.")
        : Loc.T("The TV shows this display. Applies the next time you start mirroring.");

    /// <summary>Lists the displays off the UI thread, then shows them.</summary>
    public async void RefreshDisplays()
    {
        var found = await Task.Run(DisplayList.GetAll);
        if (_disposed) return;
        Displays.Clear();
        foreach (var d in found) Displays.Add(new DisplayChoiceViewModel(d, ChooseDisplay));
        UpdateDisplaySelection();
        OnPropertyChanged(nameof(ShowDisplayChoice));
        OnPropertyChanged(nameof(DisplayDescription));
    }

    private void UpdateDisplaySelection()
    {
        bool main = _s.MirrorDisplayId is null || IsChosenDisplayMissing;
        foreach (var d in Displays) d.UpdateSelection(main ? d.IsMain : DisplayList.SameId(d.Id, _s.MirrorDisplayId));
    }

    private void ChooseDisplay(string? id)
    {
        if (DisplayList.SameId(_s.MirrorDisplayId, id)) return;
        _hdrCheckText = null; // the last HDR check was for the other display
        Change(s => { s.MirrorDisplayId = id; s.HdrCheckedAt = null; s.HdrCheckSummary = null; }, true,
            $"display to mirror: {(id is null ? "main display" : Displays.FirstOrDefault(d => DisplayList.SameId(d.Id, id))?.LogName ?? "other")}");
    }

    public bool MirrorIncludesAudio
    {
        get => _s.MirrorIncludesAudio;
        set => Change(s => s.MirrorIncludesAudio = value, _s.MirrorIncludesAudio != value, $"mirror sound {(value ? "on" : "off")}");
    }

    // "Match HDR colours on the TV": Auto / On / Off. Applies at the next mirroring start.
    public bool IsHdrAuto { get => _s.HdrMatch == HdrMatchMode.Auto; set { if (value) SetHdrMatch(HdrMatchMode.Auto); } }
    public bool IsHdrOn { get => _s.HdrMatch == HdrMatchMode.On; set { if (value) SetHdrMatch(HdrMatchMode.On); } }
    public bool IsHdrOff { get => _s.HdrMatch == HdrMatchMode.Off; set { if (value) SetHdrMatch(HdrMatchMode.Off); } }

    private void SetHdrMatch(HdrMatchMode m) =>
        Change(s => s.HdrMatch = m, _s.HdrMatch != m, $"match HDR colours {m}");

    public string HdrMatchDescription => _s.HdrMatch switch
    {
        HdrMatchMode.On => Loc.T("Always captures in HDR and maps it for the TV, even if this display doesn't report HDR."),
        HdrMatchMode.Off => Loc.T("Standard capture, no HDR request. With Windows HDR on, the TV may look washed out (some PCs still match)."),
        _ => Loc.T("When Windows HDR is on, the TV gets the colours and contrast you see (recommended)."),
    };

    private string? _hdrCheckText;
    private bool _isCheckingHdr;

    /// <summary>Last "Run HDR match" result (this visit, or the one saved in settings).</summary>
    public string? HdrCheckText
    {
        get => _hdrCheckText is { } text ? Services.HdrMatchCommand.Localize(text) : StoredHdrCheck();
        private set { if (SetProperty(ref _hdrCheckText, value)) OnPropertyChanged(nameof(HasHdrCheckText)); }
    }

    public bool HasHdrCheckText => HdrCheckText is not null;

    public bool IsCheckingHdr { get => _isCheckingHdr; private set => SetProperty(ref _isCheckingHdr, value); }

    private string? StoredHdrCheck() => _s.HdrCheckSummary is { } t && _s.HdrCheckedAt is { } at
        ? Loc.F("Last check {0}: {1}", at.ToString("d MMM"), Services.HdrMatchCommand.Localize(t))
        : null;

    /// <summary>
    /// Re-checks the display (HDR on/off, colour space, SDR white level, FP16 capture) off the UI
    /// thread and saves the result. While mirroring, the capture probe is skipped (the mirror holds it).
    /// </summary>
    public async void RunHdrCheck()
    {
        if (IsCheckingHdr) return;
        IsCheckingHdr = true;
        HdrCheckText = Loc.Key("Checking the display…");
        bool mirroring = Main.IsMirroring;
        string? displayId = _s.MirrorDisplayId;
        try
        {
            var r = await Task.Run(() => DisplayColorCheck.Run(probeCapture: !mirroring, displayId));
            var saved = await Task.Run(() => Services.HdrMatchCommand.Store(r, mode: null));
            Log.Info("settings", $"HDR match check: HDR {(r.Hdr ? "on" : "off")} ({r.ColorSpace}), SDR white "
                + $"{(r.SdrWhiteNits is { } n ? $"{n:0} nits" : "unknown")}, FP16 capture "
                + $"{(r.Fp16Capture switch { true => "ok", false => "unavailable", _ => "not tried" })}, setting {saved.HdrMatch}"
                + (r.Error is null ? "" : $", error: {r.Error}"));
            if (_disposed) return;
            HdrCheckText = saved.HdrCheckSummary;
        }
        finally { IsCheckingHdr = false; }
    }

    // ------------------------------------------------------------ audio

    public bool LaptopVolumeControlsAirPlay
    {
        get => _s.LaptopVolumeControlsAirPlay;
        set => Change(s => s.LaptopVolumeControlsAirPlay = value, _s.LaptopVolumeControlsAirPlay != value,
            $"laptop volume controls AirPlay {(value ? "on" : "off")}");
    }

    /// <summary>The mute choice only applies when the laptop volume is not the AirPlay knob.</summary>
    public bool CanChooseMute => !_s.LaptopVolumeControlsAirPlay;

    public string MuteHint => _s.LaptopVolumeControlsAirPlay
        ? Loc.T("Always on while the laptop volume controls AirPlay.")
        : Loc.T("Avoids hearing the sound twice.");

    public bool MuteThisPcWhileCasting
    {
        get => _s.LaptopVolumeControlsAirPlay || _s.MuteThisPcWhileCasting;
        set => Change(s => s.MuteThisPcWhileCasting = value, _s.MuteThisPcWhileCasting != value, $"mute this PC while casting {(value ? "on" : "off")}");
    }

    public int DefaultVolumePercent
    {
        get => _s.DefaultVolumePercent;
        set
        {
            int v = Math.Clamp((int)Math.Round(value / 5.0) * 5, 0, 100);
            Change(s => s.DefaultVolumePercent = v, _s.DefaultVolumePercent != v, $"starting volume {v}%");
        }
    }

    public bool SendNowPlaying
    {
        get => _s.SendNowPlaying;
        set => Change(s => s.SendNowPlaying = value, _s.SendNowPlaying != value, $"show what's playing {(value ? "on" : "off")}");
    }

    // ------------------------------------------------------------ devices

    public ObservableCollection<PairedDeviceViewModel> PairedDevices { get; } = [];

    public bool HasPairedDevices => PairedDevices.Count > 0;
    public bool HasNoPairedDevices => PairedDevices.Count == 0;

    public bool IsConfirmingForgetAll
    {
        get => _confirmForgetAll;
        set => SetProperty(ref _confirmForgetAll, value);
    }

    /// <summary>Re-lists paired devices (from the controller's cache unless <paramref name="reload"/>).</summary>
    public void RefreshPairedDevices(bool reload = false)
    {
        var ids = Main.Streams.ListPairedDevices(reload);
        var existing = PairedDevices.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        for (int i = PairedDevices.Count - 1; i >= 0; i--)
            if (!ids.Contains(PairedDevices[i].Id, StringComparer.OrdinalIgnoreCase)) PairedDevices.RemoveAt(i);
        foreach (var id in ids)
        {
            if (existing.TryGetValue(id, out var row)) row.UpdateName(Main.DeviceNameFor(id));
            else PairedDevices.Add(new PairedDeviceViewModel(id, Main.DeviceNameFor(id)));
        }
        if (PairedDevices.Count == 0) IsConfirmingForgetAll = false;
        OnPropertyChanged(nameof(HasPairedDevices));
        OnPropertyChanged(nameof(HasNoPairedDevices));
    }

    public void AskForget(PairedDeviceViewModel device)
    {
        foreach (var d in PairedDevices) d.IsConfirming = ReferenceEquals(d, device);
    }

    public void Forget(PairedDeviceViewModel device)
    {
        Log.Info("settings", $"forget paired device {device.Name}");
        Main.Streams.Forget(device.Id);
        RefreshPairedDevices();
    }

    public void ForgetAll()
    {
        Log.Info("settings", $"forget all {PairedDevices.Count} paired devices");
        Main.Streams.ForgetAll();
        IsConfirmingForgetAll = false;
        RefreshPairedDevices();
    }

    // ------------------------------------------------------------ advanced

    public bool IsLogError { get => _s.LogLevel == CoreLogLevel.Error; set { if (value) SetLogLevel(CoreLogLevel.Error); } }
    public bool IsLogWarning { get => _s.LogLevel == CoreLogLevel.Warning; set { if (value) SetLogLevel(CoreLogLevel.Warning); } }
    public bool IsLogInfo { get => _s.LogLevel == CoreLogLevel.Info; set { if (value) SetLogLevel(CoreLogLevel.Info); } }
    public bool IsLogDebug { get => _s.LogLevel == CoreLogLevel.Debug; set { if (value) SetLogLevel(CoreLogLevel.Debug); } }
    public bool IsLogTrace { get => _s.LogLevel == CoreLogLevel.Trace; set { if (value) SetLogLevel(CoreLogLevel.Trace); } }

    private void SetLogLevel(CoreLogLevel level) => Change(s => s.LogLevel = level, _s.LogLevel != level, $"log level {level}");

    public string LogLevelDescription => _s.LogLevel switch
    {
        CoreLogLevel.Error => Loc.T("Only failures are recorded."),
        CoreLogLevel.Warning => Loc.T("Failures and recoverable problems."),
        CoreLogLevel.Info => Loc.T("Connections, pairing and stream stages (recommended)."),
        CoreLogLevel.Debug => Loc.T("More detail for troubleshooting."),
        CoreLogLevel.Trace => Loc.T("Everything, including every RTSP request. Slower, larger logs."),
        _ => "",
    };

    public bool WriteLogFile
    {
        get => _s.WriteLogFile;
        set => Change(s => s.WriteLogFile = value, _s.WriteLogFile != value, $"save log to file {(value ? "on" : "off")}");
    }

    public bool IsLogSize1 { get => _s.MaxLogFileMB == 1; set { if (value) SetLogSize(1); } }
    public bool IsLogSize5 { get => _s.MaxLogFileMB == 5; set { if (value) SetLogSize(5); } }
    public bool IsLogSize10 { get => _s.MaxLogFileMB == 10; set { if (value) SetLogSize(10); } }
    public bool IsLogSize20 { get => _s.MaxLogFileMB == 20; set { if (value) SetLogSize(20); } }

    private void SetLogSize(int mb) => Change(s => s.MaxLogFileMB = mb, _s.MaxLogFileMB != mb, $"log file size {mb} MB");

    public string LogSizeDescription => Loc.F("Up to {0} MB on disk (5 files of {1} MB).", _s.MaxLogFileMB * 5, _s.MaxLogFileMB);

    /// <summary>Opens Explorer at the log folder (the data folder when file logging has not started yet).</summary>
    public void OpenLogFolder()
    {
        string dir = Log.Directory ?? SettingsStore.DataDirectory;
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            Log.Info("ui", "opened the log folder");
        }
        catch (Exception ex) { Log.Warn("ui", $"could not open {dir}", ex); }
    }

    public bool IsConfirmingReset
    {
        get => _confirmReset;
        set => SetProperty(ref _confirmReset, value);
    }

    public void ResetAll()
    {
        Log.Info("settings", "reset all settings to defaults");
        IsConfirmingReset = false;
        SettingsStore.Reset();
    }

    public string Version => App.Version;

    // ------------------------------------------------------------ plumbing

    private void Change(Action<AppSettings> mutate, bool differs, string what)
    {
        if (!differs) return;
        Log.Info("settings", what);
        SettingsStore.Update(mutate);
    }

    private void OnSettingsChanged(AppSettings s)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => OnSettingsChanged(s));
            return;
        }
        if (_disposed) return;
        bool newLanguage = _s.Language != s.Language;
        _s = s;
        foreach (var l in Languages) l.Refresh();
        if (newLanguage)
        {
            foreach (var d in PairedDevices) d.RefreshTexts();
            RefreshDisplays(); // its names and sizes carry text
        }
        UpdateDisplaySelection();
        // Every bound property derives from the settings: refresh all of them at once.
        OnPropertyChanged(string.Empty);
    }

    private void OnHotkeyRegistrationChanged(bool registered)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => OnHotkeyRegistrationChanged(registered));
            return;
        }
        if (_disposed) return;
        OnPropertyChanged(nameof(HotkeyStatus));
        OnPropertyChanged(nameof(HotkeyConflict));
    }

    private void OnKnownDevicesChanged()
    {
        // Discovery changes only names: no need to re-read (and decrypt) the credential store.
        if (_disposed) return;
        foreach (var d in PairedDevices) d.UpdateName(Main.DeviceNameFor(d.Id));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SettingsStore.Changed -= OnSettingsChanged;
        Main.KnownDevicesChanged -= OnKnownDevicesChanged;
        if (_tray is not null) _tray.HotkeyRegistrationChanged -= OnHotkeyRegistrationChanged;
    }
}
