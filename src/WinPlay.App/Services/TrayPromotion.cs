// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Win32;

namespace WinPlay.App.Services;

/// <summary>
/// Shows the tray icon next to the clock instead of in the hidden "^" overflow. Windows 11
/// keeps that choice per app in HKCU\Control Panel\NotifyIconSettings\&lt;id&gt;\IsPromoted (the
/// same switch as Settings → Personalization → Taskbar → Other system tray icons).
/// </summary>
public static class TrayPromotion
{
    private const string SettingsKey = @"Control Panel\NotifyIconSettings";

    /// <summary>Returns true once this exe's entry was found and promoted.</summary>
    public static bool Promote(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return false;
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(SettingsKey, writable: true);
            if (root is null) return false;
            foreach (string name in root.GetSubKeyNames())
            {
                using var entry = root.OpenSubKey(name, writable: true);
                if (entry?.GetValue("ExecutablePath") is not string stored || !Matches(stored, exePath)) continue;
                entry.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                return true;
            }
        }
        catch (Exception) { }
        return false;
    }

    /// <summary>
    /// Stored paths are either absolute or "{KnownFolderGuid}\rest\of\path" (e.g. Downloads);
    /// compare the part after the known-folder prefix.
    /// </summary>
    private static bool Matches(string stored, string exePath)
    {
        if (string.Equals(stored, exePath, StringComparison.OrdinalIgnoreCase)) return true;
        int close = stored.StartsWith('{') ? stored.IndexOf('}') : -1;
        if (close < 0) return false;
        string rest = stored[(close + 1)..];
        return rest.Length > 1 && exePath.EndsWith(rest, StringComparison.OrdinalIgnoreCase);
    }
}
