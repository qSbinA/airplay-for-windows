// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;

namespace WinPlay.App.Shell;

/// <summary>
/// Where the panel goes: the tray corner of the monitor that holds the taskbar, clear of
/// the taskbar even when it auto-hides (an auto-hide taskbar reserves no work area, so its
/// real rectangle comes from SHAppBarMessage), in that monitor's own DPI.
/// </summary>
internal static class PanelPlacement
{
    /// <summary>Window rectangle in physical pixels plus the monitor scale (1.0 = 96 dpi).</summary>
    public readonly record struct Placement(int X, int Y, int Width, int Height, double Scale, double MaxHeightDip);

    private const uint AbmGetTaskbarPos = 5;
    private const uint AbeLeft = 0, AbeTop = 1, AbeRight = 2;

    /// <param name="widthDip">Panel width in DIPs.</param>
    /// <param name="contentHeightDip">Natural content height in DIPs.</param>
    /// <param name="marginDip">Gap to the screen edge / taskbar.</param>
    /// <param name="maxFraction">Largest share of the work-area height the panel may use.</param>
    public static Placement Compute(double widthDip, double contentHeightDip, double marginDip = 12, double maxFraction = 0.85)
    {
        var abd = new AppBarData { cbSize = Marshal.SizeOf<AppBarData>() };
        bool haveTaskbar = SHAppBarMessage(AbmGetTaskbarPos, ref abd) != UIntPtr.Zero;

        IntPtr monitor = haveTaskbar
            ? MonitorFromRect(ref abd.rc, 1 /*MONITOR_DEFAULTTOPRIMARY*/)
            : MonitorFromPoint(new Point32(0, 0), 1);
        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
            info.rcWork = new Rect32 { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };

        double scale = 1.0;
        try
        {
            if (GetDpiForMonitor(monitor, 0 /*MDT_EFFECTIVE_DPI*/, out uint dpiX, out _) == 0 && dpiX > 0)
                scale = dpiX / 96.0;
        }
        catch (Exception) { /* shcore missing: assume 96 dpi */ }

        int left = info.rcWork.Left, top = info.rcWork.Top, right = info.rcWork.Right, bottom = info.rcWork.Bottom;
        uint edge = 3; // ABE_BOTTOM
        if (haveTaskbar
            && abd.rc.Left < info.rcMonitor.Right && abd.rc.Right > info.rcMonitor.Left
            && abd.rc.Top < info.rcMonitor.Bottom && abd.rc.Bottom > info.rcMonitor.Top)
        {
            edge = abd.uEdge;
            switch (edge)
            {
                case AbeLeft: left = Math.Max(left, abd.rc.Right); break;
                case AbeTop: top = Math.Max(top, abd.rc.Bottom); break;
                case AbeRight: right = Math.Min(right, abd.rc.Left); break;
                default: bottom = Math.Min(bottom, abd.rc.Top); break;
            }
        }

        int margin = (int)Math.Round(marginDip * scale);
        int width = (int)Math.Round(widthDip * scale);
        int available = bottom - top;
        int maxHeight = Math.Max(120, Math.Min((int)(available * maxFraction), available - 2 * margin));
        int height = Math.Clamp((int)Math.Ceiling(contentHeightDip * scale), 1, maxHeight);

        int x = edge == AbeLeft ? left + margin : right - width - margin;
        int y = edge == AbeTop ? top + margin : bottom - height - margin;
        return new Placement(x, y, width, height, scale, maxHeight / scale);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32 { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32(int x, int y) { public int X = x, Y = y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public Rect32 rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect32 rcMonitor;
        public Rect32 rcWork;
        public uint dwFlags;
    }

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref Rect32 rect, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point32 pt, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
}
