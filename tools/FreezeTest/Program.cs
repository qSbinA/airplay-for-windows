// FreezeTest: drives WinPlay.Capture.ScreenMirrorSource (capture + H.264 encode) without a TV
// and logs frames/s, keyframes and capture/encoder recovery. See README.md in this folder.
//   WinPlay.FreezeTest.exe [outFile] [mode]
//   mode omitted : 4 s capture, temporary refresh-rate switch for 3 s (forces ACCESS_LOST), recover, stop at 14 s
//   mode "list"  : same timeline, but only lists the display modes instead of switching
//   mode "kf"    : RequestKeyframe() after 3.3 s, run 5 s more (keyframe spacing / forced-keyframe latency)
//   mode "br"    : 25 Mbps for 12 s, SetTargetBitrate(8) live, 12 s more; PASS if the 16-24 s average
//                  is < 60% of the 4-12 s average. Shows a noise window; never switches the display mode.
//   mode "displays": captures every connected display for 4 s each at its own size; PASS if each one
//                  gives frames of the right size. Never switches the display mode.
//   mode "brstill": as br without the noise window; reports the still-desktop rate, no verdict
using System.Diagnostics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using WinPlay.Capture;

static class P
{
    static readonly object L = new();
    static readonly List<string> Log = new();
    public static string Out = "freezetest.txt"; static void W(string s) { lock (L) { Log.Add($"{DateTime.Now:HH:mm:ss.fff} {s}"); File.AppendAllText(Out, $"{DateTime.Now:HH:mm:ss.fff} {s}\n"); } }

    [STAThread]
    static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        string outFile = args.Length > 0 ? args[0] : "freezetest.txt"; Out = outFile;
        if (args.Length > 1 && (args[1] == "br" || args[1] == "brstill")) { BitrateTest(args[1] == "br"); return; }
        if (args.Length > 1 && args[1] == "displays") { DisplaysTest(); return; }
        var src = new ScreenMirrorSource(60);
        src.Configure(1920, 1080);
        long frames = 0;
        src.FrameEncoded += (au, kf) => { long n = Interlocked.Increment(ref frames); if (kf) W($"keyframe at frame {n}"); };
        src.Diagnostic += d => W("diag: " + d);
        using var cts = new CancellationTokenSource();
        src.StartAsync(cts.Token);

        var sw = Stopwatch.StartNew();
        var sampler = new Thread(() =>
        {
            long last = 0;
            while (sw.Elapsed.TotalSeconds < 14)
            {
                Thread.Sleep(1000);
                long n = Interlocked.Read(ref frames);
                W($"t={sw.Elapsed.TotalSeconds:F0}s frames/s={n - last}");
                last = n;
            }
        }) { IsBackground = true };
        sampler.Start();

        if (args.Length > 1 && args[1] == "kf") { Thread.Sleep(3300); W($"--- RequestKeyframe at frame {Interlocked.Read(ref frames)} ---"); src.RequestKeyframe(); Thread.Sleep(5000); src.DisposeAsync().AsTask().Wait(); W("done"); return; }
        Thread.Sleep(4000);
        W("--- temporary refresh-rate switch (forces DXGI ACCESS_LOST) ---");
        try { if (args.Length > 1 && args[1] == "list") ModeSwitch.List(W); else ModeSwitch.Flip(TimeSpan.FromSeconds(3), W); }
        catch (Exception ex) { W("fullscreen helper failed: " + ex.Message); }
        W("--- back to desktop ---");
        sampler.Join();
        src.DisposeAsync().AsTask().Wait();
        W("done");
    }

    // Mode "displays": the display choice. No receiver size is configured, so the encode size must be
    // the size of the display that was asked for (rounded down to even).
    static void DisplaysTest()
    {
        var displays = DisplayList.GetAll();
        bool pass = displays.Count > 0;
        foreach (var d in displays)
        {
            W($"--- {d.Name} {d.Width}x{d.Height}{(d.IsPrimary ? " (main)" : "")} ---");
            var src = new ScreenMirrorSource(60, displayId: d.Id);
            long frames = 0;
            src.FrameEncoded += (_, _) => Interlocked.Increment(ref frames);
            src.Diagnostic += m => W("diag: " + m);
            src.StartAsync(CancellationToken.None);
            Thread.Sleep(4000);
            src.DisposeAsync().AsTask().Wait();
            long n = Interlocked.Read(ref frames);
            bool ok = n >= 120 && src.Width == (d.Width & ~1) && src.Height == (d.Height & ~1);
            pass &= ok;
            W($"{(ok ? "ok" : "FAILED")}: {n} frames, encoded at {src.Width}x{src.Height}");
        }
        W($"{(pass ? "PASS" : "FAIL")}: {displays.Count} display(s)");
        W("done");
    }

    // Mode "br": live bitrate change. Encodes at 25 Mbps, calls SetTargetBitrate(8) at 12 s (the
    // same call the adaptive controller makes), and compares the encoded rate before and after.
    // A noise window keeps the encoder busy so CBR actually reaches its target. No mode switch.
    static void BitrateTest(bool noisy)
    {
        const int StartMbps = 25, NewMbps = 8;
        const double ChangeAtS = 12, EndS = 24;
        var src = new ScreenMirrorSource(60, StartMbps);
        src.Configure(1920, 1080);
        var bytesPerSecond = new long[64];
        long frames = 0;
        var sw = Stopwatch.StartNew();
        int liveResult = -1; // -1 unknown, 1 live (TrySetBitrate true), 0 refused (encoder restarted)
        src.FrameEncoded += (au, kf) =>
        {
            int s = (int)sw.Elapsed.TotalSeconds;
            if (s >= 0 && s < bytesPerSecond.Length) Interlocked.Add(ref bytesPerSecond[s], au.Length);
            long n = Interlocked.Increment(ref frames);
            if (kf) W($"keyframe at frame {n}");
        };
        src.Diagnostic += d =>
        {
            W("diag: " + d);
            if (d.Contains("Mbps (live)", StringComparison.Ordinal)) Volatile.Write(ref liveResult, 1);
            // "refused a live change" (at once) or "refused a live bitrate change" (hardware MFT,
            // found on its event thread after "(live)" was already logged): both mean restarted.
            else if (d.Contains("refused a live", StringComparison.Ordinal)) Volatile.Write(ref liveResult, 0);
        };
        using var cts = new CancellationTokenSource();
        src.StartAsync(cts.Token);

        using var form = new Form { FormBorderStyle = FormBorderStyle.None, Text = "freeze test br", TopMost = true,
                                    StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(0, 0),
                                    Size = new System.Drawing.Size(1280, 720) };
        using var noise = new System.Drawing.Bitmap(640, 360, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        var pixels = new byte[640 * 360 * 4];
        var rng = new Random(1);
        form.Paint += (_, e) =>
        {
            e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            e.Graphics.DrawImage(noise, form.ClientRectangle);
        };
        if (noisy) form.Show();

        bool changed = false;
        int lastSecond = 0;
        long lastFrames = 0;
        while (sw.Elapsed.TotalSeconds < EndS)
        {
            rng.NextBytes(pixels);
            var data = noise.LockBits(new System.Drawing.Rectangle(0, 0, 640, 360), System.Drawing.Imaging.ImageLockMode.WriteOnly, noise.PixelFormat);
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            noise.UnlockBits(data);
            form.Invalidate();
            Application.DoEvents();
            Thread.Sleep(16);

            if (!changed && sw.Elapsed.TotalSeconds >= ChangeAtS)
            {
                changed = true;
                W($"--- SetTargetBitrate({NewMbps}) at frame {Interlocked.Read(ref frames)} ---");
                src.SetTargetBitrate(NewMbps);
            }
            int sec = (int)sw.Elapsed.TotalSeconds;
            if (sec != lastSecond)
            {
                long n = Interlocked.Read(ref frames);
                var stats = src.CaptureStats;
                W($"t={sec}s frames/s={n - lastFrames} Mbps={Interlocked.Read(ref bytesPerSecond[sec - 1]) * 8 / 1e6:F1} target={stats.BitrateMbps} fps={stats.TargetFps}");
                lastFrames = n; lastSecond = sec;
            }
        }
        form.Close();
        var final = src.CaptureStats;
        src.DisposeAsync().AsTask().Wait();

        double Avg(int from, int to) { long b = 0; for (int i = from; i < to; i++) b += Interlocked.Read(ref bytesPerSecond[i]); return b * 8 / 1e6 / (to - from); }
        double before = Avg(4, 12), after = Avg(16, 24);
        string live = liveResult switch { 1 => "true", 0 => "false (encoder restarted at the new rate)", _ => "unknown (no bitrate diag seen)" };
        W($"encoder {final.EncoderName}, encoder restarts {final.EncoderRestarts}");
        W($"average {before:F1} Mbps in 4-12 s (target {StartMbps}), {after:F1} Mbps in 16-24 s (target {NewMbps})");
        W($"TrySetBitrate returned {live}");
        if (!noisy)
        {
            // Still screen: no verdict on the change; the point is that a still desktop is not padded up to the target.
            W($"still screen: {before:F1} Mbps at target {StartMbps} (healthy: well below it; CBR would pad to {StartMbps})");
            return;
        }
        bool pass = before > 0 && after < 0.6 * before && before < 1.2 * StartMbps;
        W($"{(pass ? "PASS" : "FAIL")}: after/before = {(before > 0 ? after / before : 0):F2} (needs < 0.60), before {before:F1} Mbps (needs < {1.2 * StartMbps:F0}: the encoder must hold its target)");
        W("done");
    }

    static void ExclusiveFullscreen(TimeSpan hold)
    {
        using var form = new Form { FormBorderStyle = FormBorderStyle.None, BackColor = System.Drawing.Color.Black, Text = "freeze test", TopMost = true };
        form.Show();
        Application.DoEvents();
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, null, out ID3D11Device? dev).CheckError();
        using var device = dev!;
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        var scd = new SwapChainDescription
        {
            BufferCount = 1,
            BufferDescription = new ModeDescription(0, 0, Format.R8G8B8A8_UNorm),
            BufferUsage = Usage.RenderTargetOutput,
            OutputWindow = form.Handle,
            SampleDescription = new SampleDescription(1, 0),
            SwapEffect = SwapEffect.Discard,
            Windowed = true,
        };
        using var swap = factory.CreateSwapChain(device, scd);
        var hr = swap.SetFullscreenState(true, null);
        W($"SetFullscreenState(true) = 0x{hr.Code:X8}");
        var end = DateTime.Now + hold;
        while (DateTime.Now < end) { Application.DoEvents(); swap.Present(1, PresentFlags.None); }
        swap.SetFullscreenState(false, null);
        form.Close();
        Application.DoEvents();
    }
}
static class ModeSwitch
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    struct DEVMODE
    {
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, posX, posY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int i1, i2, i3, i4, i5, i6, i7, i8;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool EnumDisplaySettingsW(string? dev, int mode, ref DEVMODE dm);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int ChangeDisplaySettingsExW(string? dev, ref DEVMODE dm, IntPtr hwnd, int flags, IntPtr param);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int ChangeDisplaySettingsExW(string? dev, IntPtr dm, IntPtr hwnd, int flags, IntPtr param);
    const int CDS_FULLSCREEN = 4;

    static DEVMODE New() { var m = new DEVMODE(); m.dmSize = (short)System.Runtime.InteropServices.Marshal.SizeOf<DEVMODE>(); return m; }

    public static void List(Action<string> w)
    {
        var cur = New(); EnumDisplaySettingsW(null, -1, ref cur);
        w($"current {cur.dmPelsWidth}x{cur.dmPelsHeight}@{cur.dmDisplayFrequency} {cur.dmBitsPerPel}bpp");
        var seen = new HashSet<string>();
        for (int i = 0; ; i++) { var m = New(); if (!EnumDisplaySettingsW(null, i, ref m)) break;
            if (m.dmPelsWidth == cur.dmPelsWidth && m.dmPelsHeight == cur.dmPelsHeight && seen.Add($"{m.dmDisplayFrequency}/{m.dmBitsPerPel}")) w($"mode @{m.dmDisplayFrequency}Hz {m.dmBitsPerPel}bpp"); }
    }

    public static void Flip(TimeSpan hold, Action<string> w)
    {
        var cur = New(); EnumDisplaySettingsW(null, -1, ref cur);
        DEVMODE? alt = null;
        for (int i = 0; ; i++) { var m = New(); if (!EnumDisplaySettingsW(null, i, ref m)) break;
            if (m.dmPelsWidth == cur.dmPelsWidth && m.dmPelsHeight == cur.dmPelsHeight && m.dmBitsPerPel == cur.dmBitsPerPel && m.dmDisplayFrequency != cur.dmDisplayFrequency) { alt = m; break; } }
        if (alt is null) { w("no alternate refresh rate"); return; }
        var a = alt.Value; a.dmFields = 0x00080000 | 0x00100000 | 0x00400000; // width|height|frequency
        int r = ChangeDisplaySettingsExW(null, ref a, IntPtr.Zero, CDS_FULLSCREEN, IntPtr.Zero);
        w($"switch to @{a.dmDisplayFrequency}Hz (temporary) result={r}");
        Thread.Sleep(hold);
        r = ChangeDisplaySettingsExW(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero); // restore registry (original) mode
        w($"restored original mode result={r}");
    }
}