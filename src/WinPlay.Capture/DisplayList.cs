// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace WinPlay.Capture;

/// <summary>A display that is part of the Windows desktop.</summary>
/// <param name="Id">Stable id: the monitor's device path. Unlike \\.\DISPLAY1 it survives a restart
/// and re-plugging. Falls back to the GDI name when Windows reports no path.</param>
/// <param name="Name">The monitor's own name, or "Display" when it has none (many laptop panels).
/// Displays that share a name are numbered.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="IsPrimary">Windows' main display.</param>
public sealed record DisplayInfo(string Id, string Name, int Width, int Height, bool IsPrimary);

/// <summary>
/// Lists the connected displays and opens the one to capture. A null display id always means
/// "the main display", whichever that is when the capture starts.
/// </summary>
public static class DisplayList
{
    /// <summary>Every display on the desktop, the main one first. Empty when DXGI is unavailable.</summary>
    public static IReadOnlyList<DisplayInfo> GetAll()
    {
        var found = new List<DisplayInfo>();
        try
        {
            var monitors = MonitorNames.Read();
            ForEachOutput((_, output) =>
            {
                var desc = output.Description;
                var r = desc.DesktopCoordinates;
                monitors.TryGetValue(desc.DeviceName, out var monitor);
                found.Add(new DisplayInfo(
                    string.IsNullOrEmpty(monitor.Path) ? desc.DeviceName : monitor.Path,
                    string.IsNullOrWhiteSpace(monitor.Name) ? "Display" : monitor.Name.Trim(),
                    r.Right - r.Left, r.Bottom - r.Top,
                    IsPrimary: r.Left == 0 && r.Top == 0)); // the main display is at the desktop origin
                return false;
            });
        }
        catch (Exception) { return []; }
        var sorted = found.OrderByDescending(d => d.IsPrimary).ToList();
        return sorted.Select(d =>
        {
            var sameName = sorted.Where(o => o.Name == d.Name).ToList();
            return sameName.Count > 1 ? d with { Name = $"{d.Name} {sameName.IndexOf(d) + 1}" } : d;
        }).ToList();
    }

    /// <summary><paramref name="displayId"/> when that display is connected, otherwise null (the main display).</summary>
    internal static string? ConnectedOrMain(string? displayId) =>
        displayId is not null && GetAll().Any(d => SameId(d.Id, displayId)) ? displayId : null;

    public static bool SameId(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Creates a D3D11 device on the graphics card that drives the display (desktop duplication
    /// only works there) and returns it with the display's output. The caller disposes both.
    /// </summary>
    /// <exception cref="InvalidOperationException">The chosen display is not connected.</exception>
    internal static (ID3D11Device Device, IDXGIOutput Output) Open(string? displayId, DeviceCreationFlags flags)
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
        ID3D11Device? device = null;
        IDXGIOutput? chosen = null;

        if (displayId is null)
        {
            D3D11.D3D11CreateDevice(null, DriverType.Hardware, flags, levels, out device).CheckError();
            try
            {
                using var dxgiDevice = device!.QueryInterface<IDXGIDevice>();
                using var adapter = dxgiDevice.GetAdapter();
                adapter.EnumOutputs(0, out chosen).CheckError();
            }
            catch { device!.Dispose(); throw; }
            return (device, chosen!);
        }

        var monitors = MonitorNames.Read();
        ForEachOutput((adapter, output) =>
        {
            string gdiName = output.Description.DeviceName;
            bool match = SameId(gdiName, displayId)
                || (monitors.TryGetValue(gdiName, out var monitor) && SameId(monitor.Path, displayId));
            if (!match) return false;
            // An explicit adapter requires DriverType.Unknown.
            D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, flags, levels, out device).CheckError();
            chosen = output.QueryInterface<IDXGIOutput>(); // own reference: the loop releases its one
            return true;
        });
        return device is not null && chosen is not null
            ? (device, chosen)
            : throw new InvalidOperationException("the chosen display is not connected");
    }

    /// <summary>Visits the outputs attached to the desktop on every adapter until <paramref name="visit"/> returns true.</summary>
    private static void ForEachOutput(Func<IDXGIAdapter1, IDXGIOutput, bool> visit)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1? adapter).Success && adapter is not null; a++)
        {
            using (adapter)
            {
                for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput? output).Success && output is not null; o++)
                {
                    using (output)
                    {
                        if (output.Description.AttachedToDesktop && visit(adapter, output)) return;
                    }
                }
            }
        }
    }
}

/// <summary>Reads monitor names and device paths from the Windows display configuration.</summary>
internal static class MonitorNames
{
    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const int PathSize = 72, ModeSize = 64;
    private const int SourceNameType = 1, SourceNameSize = 84;   // header(20) + WCHAR[32]
    private const int TargetNameType = 2, TargetNameSize = 420;  // header(20) + 16 + WCHAR[64] name + WCHAR[128] path
    private const int FriendlyNameOffset = 36, DevicePathOffset = 164;

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint paths, IntPtr pathArray, ref uint modes, IntPtr modeArray, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(IntPtr packet);

    /// <summary>GDI name (\\.\DISPLAY1) → monitor name and device path. With duplicated displays the first one wins.</summary>
    public static Dictionary<string, (string Name, string Path)> Read()
    {
        var result = new Dictionary<string, (string Name, string Path)>(StringComparer.OrdinalIgnoreCase);
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != 0) return result;
        IntPtr paths = Marshal.AllocHGlobal((int)(np * PathSize));
        IntPtr modes = Marshal.AllocHGlobal((int)(nm * ModeSize));
        IntPtr packet = Marshal.AllocHGlobal(TargetNameSize);
        try
        {
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return result;
            for (int i = 0; i < np; i++)
            {
                IntPtr path = paths + i * PathSize;
                WriteHeader(packet, SourceNameType, SourceNameSize, Marshal.ReadInt64(path, 0), Marshal.ReadInt32(path, 8));
                if (DisplayConfigGetDeviceInfo(packet) != 0) continue;
                string gdiName = Marshal.PtrToStringUni(packet + 20) ?? "";

                WriteHeader(packet, TargetNameType, TargetNameSize, Marshal.ReadInt64(path, 20), Marshal.ReadInt32(path, 28));
                if (DisplayConfigGetDeviceInfo(packet) != 0) continue;
                result.TryAdd(gdiName, (Marshal.PtrToStringUni(packet + FriendlyNameOffset) ?? "",
                    Marshal.PtrToStringUni(packet + DevicePathOffset) ?? ""));
            }
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
            Marshal.FreeHGlobal(modes);
            Marshal.FreeHGlobal(paths);
        }
    }

    private static void WriteHeader(IntPtr p, int type, int size, long adapter, int id)
    {
        for (int o = 0; o < TargetNameSize; o += 4) Marshal.WriteInt32(p, o, 0);
        Marshal.WriteInt32(p, 0, type);
        Marshal.WriteInt32(p, 4, size);
        Marshal.WriteInt64(p, 8, adapter);
        Marshal.WriteInt32(p, 16, id);
    }
}
