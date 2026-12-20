// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Vortice.DXGI;
using WinPlay.App.Settings;
using WinPlay.App.ViewModels;
using WinPlay.Core.Diagnostics;
using WinPlay.Core.Discovery;

namespace WinPlay.App.Services;

/// <summary>
/// "Export diagnostics…": one zip with the log files, system.txt, devices.txt and settings.json.
/// Pairing credentials (credentials.dat) and keys are never read, let alone added: only the
/// files named here go in.
/// </summary>
public static class DiagnosticsExport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Folder the save dialog opens in (Documents).</summary>
    public static string DefaultDirectory => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    /// <summary>AirPlay-diagnostics-yyyyMMdd-HHmmss.zip</summary>
    public static string DefaultFileName(DateTime now) => $"AirPlay-diagnostics-{now.ToString("yyyyMMdd-HHmmss", Inv)}.zip";

    /// <summary>
    /// Writes the zip to <paramref name="zipPath"/>. Call on the UI thread: app state is read
    /// there, the file work runs on the thread pool.
    /// </summary>
    public static async Task ExportAsync(string zipPath, MainViewModel vm)
    {
        var clock = Stopwatch.StartNew();
        Log.Info("app", "exporting diagnostics");

        // UI-thread state, captured before leaving it.
        var devices = vm.KnownDevices.ToList();
        var paired = vm.Streams.ListPairedDevices();
        var stats = vm.CurrentStats.ToList();
        var settings = SettingsStore.Current.Clone();
        bool startWithWindows = StartupManager.IsEnabled();
        var tray = App.Instance.Tray;
        string hotkey = tray is null ? "no tray icon"
            : !tray.HotkeyWanted ? "off"
            : tray.HotkeyRegistered ? "on (registered)" : "on, but in use by another app";
        string streaming = vm.IsMirroring ? "mirroring" : vm.IsStreaming ? "audio" : "idle";

        await Task.Run(() =>
        {
            Log.Flush();
            string partial = zipPath + ".partial";
            try
            {
                using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    var logFiles = Log.LogFiles();
                    foreach (string path in logFiles) AddFile(zip, path, "logs/" + Path.GetFileName(path));
                    // Saving off (files may be stale) or no file yet: the buffer holds this session.
                    if (!Log.FileEnabled || logFiles.Count == 0)
                        AddText(zip, "logs/memory-buffer.log", string.Join(Environment.NewLine, Log.Snapshot().Select(e => e.Format())));

                    AddText(zip, "system.txt", SystemReport(settings, startWithWindows, hotkey, streaming, stats));
                    AddText(zip, "devices.txt", DevicesReport(devices, paired));
                    AddText(zip, "settings.json", JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings));
                }
                File.Move(partial, zipPath, overwrite: true);
            }
            catch
            {
                try { File.Delete(partial); } catch (Exception) { }
                throw;
            }
        }).ConfigureAwait(true);

        Log.Info("app", $"diagnostics saved ({new FileInfo(zipPath).Length / 1024} KB, {clock.ElapsedMilliseconds} ms)");
    }

    /// <summary>Opens Explorer with <paramref name="path"/> selected.</summary>
    public static void Reveal(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("ui", "could not open Explorer", ex); }
    }

    // ------------------------------------------------------------ zip helpers

    private static void AddFile(ZipArchive zip, string path, string entryName)
    {
        try
        {
            // The live log is open for writing by the logger: share read/write/delete.
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            entry.LastWriteTime = File.GetLastWriteTime(path);
            using var target = entry.Open();
            source.CopyTo(target);
        }
        catch (Exception ex)
        {
            Log.Warn("app", $"diagnostics: {Path.GetFileName(path)} could not be read", ex);
            AddText(zip, entryName + ".error.txt", ex.Message);
        }
    }

    private static void AddText(ZipArchive zip, string entryName, string text)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    // ------------------------------------------------------------ system.txt

    private static string SystemReport(AppSettings settings, bool startWithWindows, string hotkey, string streaming,
        IReadOnlyList<MirrorStatsSample> stats)
    {
        var sb = new StringBuilder(4096);
        void Line(string label, object? value) => sb.Append(label.PadRight(22)).Append(": ").AppendLine(Convert.ToString(value, Inv));
        void Section(string title) => sb.AppendLine().Append("== ").Append(title).AppendLine(" ==");

        sb.AppendLine("AirPlay for Windows diagnostics");
        Line("Generated", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", Inv));

        Section("App");
        Line("Version", App.Version);
        Line("Runtime", RuntimeInformation.FrameworkDescription);
        Line("Process arch", RuntimeInformation.ProcessArchitecture);
        Line("Background launch", StartupManager.LaunchedInBackground);
        Line("Start with Windows", startWithWindows);
        Line("Shortcut Ctrl+Alt+A", hotkey);
        Line("Streaming now", streaming);
        Line("Log level", Log.MinimumLevel);
        Line("Log file", Log.FileEnabled ? $"on, {settings.MaxLogFileMB} MB x 5" : "off");
        try
        {
            using var p = Process.GetCurrentProcess();
            Line("Uptime", (DateTime.Now - p.StartTime).ToString(@"d\.hh\:mm\:ss", Inv));
            Line("Private memory", $"{p.PrivateMemorySize64 / 1_048_576.0:0.0} MB");
            Line("Working set", $"{p.WorkingSet64 / 1_048_576.0:0.0} MB (peak {p.PeakWorkingSet64 / 1_048_576.0:0.0} MB)");
            Line("Managed heap", $"{GC.GetTotalMemory(false) / 1_048_576.0:0.0} MB");
            Line("Threads / handles", $"{p.Threads.Count} / {p.HandleCount}");
        }
        catch (Exception ex) { Line("Process", ex.Message); }

        Section("Windows");
        using (var key = OpenKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
        {
            string? product = key?.GetValue("ProductName") as string;
            // Windows 11 still reports "Windows 10 …" in ProductName; the build number tells them apart.
            if (product is not null && int.TryParse(key?.GetValue("CurrentBuild") as string, out int build) && build >= 22000)
                product = product.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
            Line("Product", product);
            Line("Edition", key?.GetValue("EditionID"));
            Line("Version", key?.GetValue("DisplayVersion"));
            Line("Build", $"{key?.GetValue("CurrentBuild")}.{key?.GetValue("UBR")}");
        }
        Line("OS description", RuntimeInformation.OSDescription);
        Line("OS arch", RuntimeInformation.OSArchitecture);
        Line("Culture", CultureInfo.CurrentCulture.Name);

        Section("CPU and memory");
        using (var key = OpenKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            Line("CPU", (key?.GetValue("ProcessorNameString") as string)?.Trim());
        Line("Logical processors", Environment.ProcessorCount);
        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref mem))
            Line("RAM", $"{mem.TotalPhys / 1_073_741_824.0:0.0} GB total, {mem.AvailPhys / 1_073_741_824.0:0.0} GB free");

        Section("Graphics adapters and displays");
        AppendGraphics(sb);

        if (stats.Count > 0)
        {
            Section("Mirroring now");
            foreach (var s in stats)
            {
                Line("Destination", s.DeviceName);
                Line("  Picture", $"{s.Capture.Width}x{s.Capture.Height}, {s.Fps:0}/{s.Capture.TargetFps} fps, {s.Mbps:0.0}/{s.Capture.BitrateMbps} Mbps");
                Line("  Encoder", $"{s.Capture.EncoderName}, HDR {(s.Capture.Hdr ? "on" : "off")}");
                Line("  Frames", $"{s.Send.FramesSent} sent, {s.Send.FramesDropped} dropped, {s.Send.KeyframesSent} keyframes");
                Line("  Problems", $"{s.Send.CongestionEvents} congestion, {s.Capture.CaptureRecoveries} capture recoveries, {s.Capture.EncoderRestarts} encoder restarts");
                Line("  Uptime", s.Uptime.ToString(@"hh\:mm\:ss", Inv));
            }
        }
        return sb.ToString();
    }

    private static RegistryKey? OpenKey(string path)
    {
        try { return Registry.LocalMachine.OpenSubKey(path); }
        catch (Exception) { return null; }
    }

    private static void AppendGraphics(StringBuilder sb)
    {
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1? adapter).Success && adapter is not null; a++)
            {
                using (adapter)
                {
                    var d = adapter.Description1;
                    bool software = (d.Flags & AdapterFlags.Software) != 0;
                    sb.Append("Adapter ").Append(a).Append(": ").Append(d.Description.Trim())
                      .Append(Inv, $" (vendor 0x{d.VendorId:X4}, device 0x{d.DeviceId:X4}, {(ulong)d.DedicatedVideoMemory / 1_048_576} MB")
                      .AppendLine(software ? ", software)" : ")");
                    for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput? output).Success && output is not null; o++)
                    {
                        using (output) AppendOutput(sb, output);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            sb.Append("DXGI unavailable: ").AppendLine(ex.Message);
            AppendDisplayDevices(sb);
        }
    }

    private static void AppendOutput(StringBuilder sb, IDXGIOutput output)
    {
        var desc = output.Description;
        var r = desc.DesktopCoordinates;
        sb.Append("  Display ").Append(desc.DeviceName).Append(Inv, $": desktop {r.Right - r.Left}x{r.Bottom - r.Top} at ({r.Left},{r.Top})");
        if (desc.Rotation is not ModeRotation.Identity and not ModeRotation.Unspecified) sb.Append(", rotated ").Append(desc.Rotation);
        sb.AppendLine();
        if (CurrentMode(desc.DeviceName) is { } mode) sb.Append("    Mode: ").AppendLine(mode);
        try
        {
            using var output6 = output.QueryInterfaceOrNull<IDXGIOutput6>();
            if (output6 is not null)
            {
                var d1 = output6.Description1;
                bool hdr = d1.ColorSpace == ColorSpaceType.RgbFullG2084NoneP2020;
                sb.Append(Inv, $"    HDR: {(hdr ? "on" : "off")} ({d1.ColorSpace}, {d1.BitsPerColor} bits per colour, max {d1.MaxLuminance:0} nits)").AppendLine();
            }
        }
        catch (Exception ex) { sb.Append("    HDR: unknown (").Append(ex.Message).AppendLine(")"); }
    }

    /// <summary>Fallback without DXGI: adapters and monitors from EnumDisplayDevices.</summary>
    private static void AppendDisplayDevices(StringBuilder sb)
    {
        var dev = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref dev, 0); i++)
        {
            bool attached = (dev.StateFlags & 0x1) != 0; // DISPLAY_DEVICE_ATTACHED_TO_DESKTOP
            sb.Append(dev.DeviceName).Append(": ").Append(dev.DeviceString).AppendLine(attached ? "" : " (not attached)");
            if (attached && CurrentMode(dev.DeviceName) is { } mode) sb.Append("    Mode: ").AppendLine(mode);
            dev = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
        }
    }

    private static string? CurrentMode(string deviceName)
    {
        var mode = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
        if (!EnumDisplaySettings(deviceName, -1 /*ENUM_CURRENT_SETTINGS*/, ref mode)) return null;
        return string.Create(Inv, $"{mode.dmPelsWidth}x{mode.dmPelsHeight} @ {mode.dmDisplayFrequency} Hz, {mode.dmBitsPerPel} bpp");
    }

    // ------------------------------------------------------------ devices.txt

    private static string DevicesReport(IReadOnlyList<AirPlayDevice> devices, IReadOnlyList<string> paired)
    {
        var sb = new StringBuilder(4096);
        sb.Append(Inv, $"{devices.Count} AirPlay device(s) discovered").AppendLine();
        var pairedSet = new HashSet<string>(paired.Select(AirPlayDevice.NormalizeDeviceId), StringComparer.OrdinalIgnoreCase);

        foreach (var d in devices.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            sb.AppendLine().Append("== ").Append(d.Name).AppendLine(" ==");
            void Line(string label, object? value)
            {
                if (value is null || value is string { Length: 0 }) return;
                sb.Append("  ").Append(label.PadRight(16)).Append(": ").AppendLine(Convert.ToString(value, Inv));
            }
            Line("Device id", d.DeviceId);
            Line("Model", d.Model);
            Line("Kind", d.Subtype);
            Line("Host", d.Hostname);
            Line("Addresses", string.Join(", ", d.Addresses));
            Line("AirPlay port", d.AirPlayPort);
            Line("RAOP port", d.RaopPort);
            string names = d.Features.ToString();
            Line("Features", names.All(char.IsDigit) ? $"0x{d.RawFeatures:X}" : $"0x{d.RawFeatures:X} ({names})");
            Line("Status flags", $"0x{d.StatusFlags:X}");
            Line("Mirroring", d.IsMirroringCandidate);
            Line("Audio", d.SupportsAudio);
            Line("Paired", pairedSet.Contains(AirPlayDevice.NormalizeDeviceId(d.DeviceId)));
            Line("Source version", d.SourceVersion);
            Line("Group", d.GroupId is null ? null : $"{d.GroupPublicName} ({d.GroupId}){(d.IsGroupLeader ? ", leader" : "")}");
            Line("Tight sync id", d.TightSyncId);
            AppendTxt(sb, "_airplay txt", d.AirPlayTxt);
            AppendTxt(sb, "_raop txt", d.RaopTxt);
        }

        var unseen = paired.Where(id => !devices.Any(d =>
            string.Equals(AirPlayDevice.NormalizeDeviceId(d.DeviceId), AirPlayDevice.NormalizeDeviceId(id), StringComparison.OrdinalIgnoreCase))).ToList();
        if (unseen.Count > 0)
        {
            sb.AppendLine().AppendLine("== Paired but not seen now ==");
            foreach (string id in unseen) sb.Append("  ").AppendLine(id);
        }
        return sb.ToString();
    }

    private static void AppendTxt(StringBuilder sb, string title, IReadOnlyDictionary<string, string> txt)
    {
        if (txt.Count == 0) return;
        sb.Append("  ").Append(title).AppendLine(":");
        foreach (var (key, value) in txt.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            // pk is the receiver's pairing key: keys stay out of the export, public or not.
            string shown = key.Equals("pk", StringComparison.OrdinalIgnoreCase) ? "(omitted)" : value;
            sb.Append("    ").Append(key).Append('=').AppendLine(shown);
        }
    }

    // ------------------------------------------------------------ native

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY;
        public int dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice displayDevice, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DevMode devMode);
}
