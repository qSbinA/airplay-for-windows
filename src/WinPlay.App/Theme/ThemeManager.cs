// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using Microsoft.Win32;
using WinPlay.App.Settings;
using WinPlay.Core.Diagnostics;

namespace WinPlay.App.Theme;

/// <summary>
/// Light / Dark skin of the panel. Swaps the colour dictionary at index 0 of the
/// application resources; every brush is used through DynamicResource, so the switch is live.
/// With <see cref="AppTheme.System"/> it follows the Windows app theme (AppsUseLightTheme) —
/// call <see cref="OnSystemSettingsChanged"/> on WM_SETTINGCHANGE.
/// </summary>
public static class ThemeManager
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static readonly Uri LightUri = new("pack://application:,,,/WinPlay.App;component/Theme/Colors.Light.xaml");
    private static readonly Uri DarkUri = new("pack://application:,,,/WinPlay.App;component/Theme/Colors.Dark.xaml");

    private static AppTheme _mode = AppTheme.System;
    private static bool? _appliedDark;

    /// <summary>True when the dark palette is active.</summary>
    public static bool IsDark => _appliedDark == true;

    /// <summary>The user's choice (System / Light / Dark).</summary>
    public static AppTheme Mode => _mode;

    /// <summary>Raised on the UI thread after the palette changed; the argument is <see cref="IsDark"/>.</summary>
    public static event Action<bool>? ThemeChanged;

    /// <summary>Applies a theme choice (no-op when the effective palette does not change).</summary>
    public static void Apply(AppTheme mode)
    {
        _mode = mode;
        bool dark = mode switch
        {
            AppTheme.Light => false,
            AppTheme.Dark => true,
            _ => !SystemAppsUseLightTheme(),
        };
        if (_appliedDark == dark) return;

        var app = Application.Current;
        if (app is null) return;
        var dictionary = new ResourceDictionary { Source = dark ? DarkUri : LightUri };
        var merged = app.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = dictionary;
        else merged.Add(dictionary);

        bool first = _appliedDark is null;
        _appliedDark = dark;
        if (first) Log.Debug("ui", $"theme {(dark ? "dark" : "light")} (setting {mode})");
        else Log.Info("ui", $"theme changed to {(dark ? "dark" : "light")} (setting {mode})");
        ThemeChanged?.Invoke(dark);
    }

    /// <summary>Re-evaluates the System theme after Windows broadcast a settings change.</summary>
    public static void OnSystemSettingsChanged()
    {
        if (_mode == AppTheme.System) Apply(AppTheme.System);
    }

    /// <summary>Windows "app mode" (light apps).</summary>
    public static bool SystemAppsUseLightTheme() => ReadPersonalize("AppsUseLightTheme", true);

    /// <summary>Windows "system mode" (taskbar / tray colour) — picks the tray icon variant.</summary>
    public static bool SystemUsesLightTaskbar() => ReadPersonalize("SystemUsesLightTheme", false);

    private static bool ReadPersonalize(string name, bool fallback)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue(name) is int v ? v == 1 : fallback;
        }
        catch (Exception) { return fallback; }
    }
}
