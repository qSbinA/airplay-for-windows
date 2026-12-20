// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Win32;
using WinPlay.Core.Diagnostics;

namespace WinPlay.App.Services;

/// <summary>
/// "Start with Windows" via the per-user Run key (no admin, no scheduled task). Points at
/// the current executable so a moved/updated install keeps working after the user re-toggles.
/// </summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WinPlay";

    /// <summary>Command-line flag: start hidden in the tray (used for the sign-in launch).</summary>
    public const string BackgroundArg = "--background";

    /// <summary>True when this process was started with <see cref="BackgroundArg"/>.</summary>
    public static bool LaunchedInBackground =>
        Environment.GetCommandLineArgs().Any(a => string.Equals(a, BackgroundArg, StringComparison.OrdinalIgnoreCase));

    /// <summary>Re-points an existing entry at this exe with the background flag (moved or upgraded install).</summary>
    public static void RefreshIfEnabled()
    {
        if (!IsEnabled()) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            string expected = $"\"{Environment.ProcessPath}\" {BackgroundArg}";
            if (key?.GetValue(ValueName) as string != expected)
            {
                Log.Info("app", "start-with-Windows entry pointed elsewhere; updated to this exe");
                SetEnabled(true);
            }
        }
        catch (Exception ex) { Log.Debug("app", $"start-with-Windows refresh failed: {ex.Message}"); }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        catch (Exception) { return false; }
    }

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
            {
                string exe = Environment.ProcessPath ?? "";
                if (exe.Length > 0) key.SetValue(ValueName, $"\"{exe}\" {BackgroundArg}");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            Log.Info("app", $"start with Windows {(enabled ? "on" : "off")}");
        }
        catch (Exception ex)
        {
            // Best effort — the switch reflects the real state the next time the panel opens.
            Log.Warn("app", "could not change start with Windows", ex);
        }
    }
}
