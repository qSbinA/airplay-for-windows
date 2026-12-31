// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;
using WinPlay.App.Localization;
using WinPlay.Core.Diagnostics;
using WinPlay.Capture;
using WinPlay.Core.Mirror;

namespace WinPlay.App.Settings;

public enum AppTheme { System, Light, Dark }

/// <summary>
/// Mirroring quality presets; mapped to an encoder bitrate by <see cref="AppSettings.BitrateFor"/>
/// and to the adaptive plan by <see cref="AppSettings.ModeFor"/>. Ultra is appended last (stored
/// by name) and only offered while <see cref="AppSettings.UltraEnabled"/> is on.
/// </summary>
public enum MirrorQuality { Auto, High, Balanced, DataSaver, Ultra }


/// <summary>
/// Every user setting of the app. Plain data: read it from <see cref="SettingsStore.Current"/>,
/// change it only through <see cref="SettingsStore.Update"/>. "Start with Windows" is not here:
/// the Run registry value is the source of truth (see StartupManager).
/// </summary>
public sealed class AppSettings
{
    // ---- General ----
    /// <summary>Ctrl+Alt+A opens and closes the AirPlay panel.</summary>
    public bool HotkeyEnabled { get; set; } = true;
    public AppTheme Theme { get; set; } = AppTheme.System;
    /// <summary>Code of the panel's language ("en", "tr", see <see cref="Loc.Available"/>); null follows Windows.</summary>
    public string? Language { get; set; }

    // ---- Screen mirroring (fps, display and sound: next mirroring session; quality and Ultra: at once) ----
    /// <summary>30 or 60.</summary>
    public int MirrorFps { get; set; } = 60;
    public MirrorQuality MirrorQuality { get; set; } = MirrorQuality.Auto;
    /// <summary>Offers the adaptive Ultra quality (25 Mbps up to the TV and Wi-Fi limit) and lets Auto climb into it.</summary>
    public bool UltraEnabled { get; set; }
    /// <summary>
    /// Highest bitrate (Mbps) that stayed clean for 20 s on each receiver, keyed by its device id;
    /// the next mirror to it starts there. Written when a mirror stops.
    /// </summary>
    public Dictionary<string, int> LastGoodMbps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The display to mirror (<see cref="DisplayInfo.Id"/>, next mirroring start); null = Windows' main display.</summary>
    public string? MirrorDisplayId { get; set; }
    /// <summary>Send this PC's sound to the TV together with the picture.</summary>
    public bool MirrorIncludesAudio { get; set; } = true;
    /// <summary>
    /// "Match HDR colours on the TV" (next mirroring start). Auto: tone-map when Windows reports HDR,
    /// checked at every start, so HDR turned on later needs nothing. On: also when the display does
    /// not report HDR. Off: asks only for the legacy 8-bit capture (Windows may still return FP16, which is then mapped). Set in Settings or by <c>--hdr-match</c> (Setup).
    /// </summary>
    public HdrMatchMode HdrMatch { get; set; } = HdrMatchMode.Auto;
    /// <summary>Last "Run HDR match" / <c>--hdr-match</c> result: when, and the one-line summary shown in Settings.</summary>
    public DateTime? HdrCheckedAt { get; set; }
    public string? HdrCheckSummary { get; set; }

    // ---- Audio ----
    /// <summary>
    /// While casting sound, the laptop's volume keys and Windows volume slider set the AirPlay
    /// volume (every device that plays this PC's sound), and this PC stays muted. When on,
    /// <see cref="MuteThisPcWhileCasting"/> does not apply.
    /// </summary>
    public bool LaptopVolumeControlsAirPlay { get; set; } = true;
    /// <summary>Silence this PC's speakers while its sound plays on the receiver (avoids an echo). Used when <see cref="LaptopVolumeControlsAirPlay"/> is off.</summary>
    public bool MuteThisPcWhileCasting { get; set; } = true;
    /// <summary>Volume (0–100) a new audio stream starts at.</summary>
    public int DefaultVolumePercent { get; set; } = 25; // quiet: a cast must never start loud
    /// <summary>Show the song title, artist and cover art on the receiver.</summary>
    public bool SendNowPlaying { get; set; } = true;

    // ---- Logging ----
    public LogLevel LogLevel { get; set; } = LogLevel.Info;
    public bool WriteLogFile { get; set; } = true;
    /// <summary>Size of each log file in MB; five files are kept.</summary>
    public int MaxLogFileMB { get; set; } = 1;

    public static int BitrateFor(MirrorQuality quality) => quality switch
    {
        MirrorQuality.High => 25,
        MirrorQuality.Balanced => 12,
        MirrorQuality.DataSaver => 6,
        _ => 0, // 0 = the source picks a bitrate from resolution and frame rate (or the adaptive plan does)
    };

    public static BitrateMode ModeFor(MirrorQuality quality) => quality switch
    {
        MirrorQuality.High => BitrateMode.High,
        MirrorQuality.Balanced => BitrateMode.Balanced,
        MirrorQuality.DataSaver => BitrateMode.DataSaver,
        MirrorQuality.Ultra => BitrateMode.Ultra,
        _ => BitrateMode.Auto,
    };

    public const int MaxLastGoodEntries = 32;

    /// <summary>Picks the display to mirror (null = main) and drops the HDR check, which was for the other display.</summary>
    public void ChooseDisplay(string? id)
    {
        MirrorDisplayId = id;
        HdrCheckedAt = null;
        HdrCheckSummary = null;
    }

    public AppSettings Clone()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.LastGoodMbps = new Dictionary<string, int>(LastGoodMbps ?? [], StringComparer.OrdinalIgnoreCase);
        return copy;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>Loads, saves (atomically) and broadcasts <see cref="AppSettings"/>. Thread-safe.</summary>
public static class SettingsStore
{
    private static readonly object Gate = new();
    private static AppSettings _current = new();

    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AirPlayWindows");

    public static string FilePath { get; } = Path.Combine(DataDirectory, "settings.json");

    /// <summary>The live settings. Treat as read-only; use <see cref="Update"/> to change.</summary>
    public static AppSettings Current { get { lock (Gate) return _current; } }

    /// <summary>Raised after every change, on the thread that made it, with the new settings.</summary>
    public static event Action<AppSettings>? Changed;

    /// <summary>Reads settings.json (missing or broken file → defaults). Call once at startup.</summary>
    public static AppSettings Load()
    {
        AppSettings loaded;
        try
        {
            loaded = File.Exists(FilePath)
                ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJsonContext.Default.AppSettings) ?? new()
                : new();
        }
        catch (Exception ex)
        {
            Log.Warn("settings", "settings.json could not be read; using defaults", ex);
            loaded = new();
        }
        Sanitize(loaded);
        lock (Gate) _current = loaded;
        return loaded;
    }

    /// <summary>Applies <paramref name="mutate"/> to a copy, saves it, makes it current and raises <see cref="Changed"/>.</summary>
    public static void Update(Action<AppSettings> mutate)
    {
        AppSettings next;
        lock (Gate)
        {
            next = _current.Clone();
            mutate(next);
            Sanitize(next);
            _current = next;
            Save(next);
        }
        Changed?.Invoke(next);
    }

    /// <summary>
    /// Like <see cref="Update"/> but does not raise <see cref="Changed"/>: for bookkeeping the app
    /// writes itself (per-receiver last good bitrate) that no page shows and nothing applies live,
    /// so saving it never re-applies settings to running streams.
    /// </summary>
    public static void UpdateSilently(Action<AppSettings> mutate)
    {
        lock (Gate)
        {
            var next = _current.Clone();
            mutate(next);
            Sanitize(next);
            _current = next;
            Save(next);
        }
    }

    /// <summary>Back to defaults (saved and broadcast).</summary>
    public static void Reset() => Update(s =>
    {
        var d = new AppSettings();
        foreach (var p in typeof(AppSettings).GetProperties()) if (p.CanWrite) p.SetValue(s, p.GetValue(d));
    });

    private static void Sanitize(AppSettings s)
    {
        s.MirrorFps = s.MirrorFps <= 30 ? 30 : 60;
        s.DefaultVolumePercent = Math.Clamp(s.DefaultVolumePercent, 0, 100);
        // Snap to the sizes the Settings page offers (1 / 5 / 10 / 20 MB).
        s.MaxLogFileMB = s.MaxLogFileMB <= 1 ? 1 : s.MaxLogFileMB <= 5 ? 5 : s.MaxLogFileMB <= 10 ? 10 : 20;
        if (!Enum.IsDefined(s.Theme)) s.Theme = AppTheme.System;
        if (s.Language is not null && !Loc.Available.Contains(s.Language)) s.Language = null;
        if (!Enum.IsDefined(s.MirrorQuality)) s.MirrorQuality = MirrorQuality.Auto;
        if (!Enum.IsDefined(s.HdrMatch)) s.HdrMatch = HdrMatchMode.Auto;
        if (string.IsNullOrWhiteSpace(s.MirrorDisplayId) || s.MirrorDisplayId.Length > 512) s.MirrorDisplayId = null;
        if (s.HdrCheckSummary is { Length: > 400 }) s.HdrCheckSummary = s.HdrCheckSummary[..400];
        if (s.MirrorQuality == MirrorQuality.Ultra && !s.UltraEnabled) s.MirrorQuality = MirrorQuality.Auto;
        var good = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, mbps) in s.LastGoodMbps ?? [])
        {
            if (good.Count >= AppSettings.MaxLastGoodEntries) break;
            if (!string.IsNullOrWhiteSpace(id) && !good.ContainsKey(id))
                good[id] = Math.Clamp(mbps, BitratePlan.AutoFloorMbps, 100);
        }
        s.LastGoodMbps = good;
        if (!Enum.IsDefined(s.LogLevel)) s.LogLevel = LogLevel.Info;
    }

    private static void Save(AppSettings s)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s, SettingsJsonContext.Default.AppSettings));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { Log.Warn("settings", "settings.json could not be saved", ex); }
    }
}
