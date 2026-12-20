// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;

namespace WinPlay.App.Shell;

/// <summary>
/// DWM helpers for the borderless panel: Windows 11 rounded corners, the acrylic
/// ("transient") system backdrop, and the dark title-bar flag that tints that backdrop.
/// Every call is best effort; <see cref="TryApplyAcrylic"/> reports whether glass is on so
/// the caller can paint a solid surface instead.
/// </summary>
internal static class Backdrop
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwcpRound = 2;
    private const int DwmsbtNone = 1;
    private const int DwmsbtTransientWindow = 3; // acrylic

    /// <summary>DWMWA_SYSTEMBACKDROP_TYPE exists from Windows 11 22H2 (build 22621).</summary>
    public static bool IsSupported => Environment.OSVersion.Version.Build >= 22621;

    public static void SetRoundedCorners(IntPtr hwnd)
    {
        int value = DwmwcpRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref value, sizeof(int));
    }

    public static void SetDarkMode(IntPtr hwnd, bool dark)
    {
        int value = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
    }

    /// <summary>
    /// Makes the whole client area show the acrylic backdrop. Returns false when the system
    /// cannot (older Windows, DWM refused) — the panel then uses a solid surface.
    /// </summary>
    public static bool TryApplyAcrylic(IntPtr hwnd, bool dark)
    {
        SetDarkMode(hwnd, dark);
        if (!IsSupported) return false;
        try
        {
            // WPF must not paint an opaque background behind the content.
            if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } target })
                target.BackgroundColor = Colors.Transparent;
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            if (DwmExtendFrameIntoClientArea(hwnd, ref margins) != 0) return false;
            int type = DwmsbtTransientWindow;
            return DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref type, sizeof(int)) == 0;
        }
        catch (Exception) { return false; }
    }

    public static void Remove(IntPtr hwnd)
    {
        int type = DwmsbtNone;
        _ = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref type, sizeof(int));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
}
