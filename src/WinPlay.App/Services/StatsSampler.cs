// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows.Threading;
using WinPlay.App.Localization;
using WinPlay.Core.Mirror;

namespace WinPlay.App.Services;

/// <summary>One second of mirroring for one destination: raw counters plus rates computed from the previous sample.</summary>
public sealed record MirrorStatsSample(string Key, string DeviceName, DateTime StartedUtc,
    MirrorSendStats Send, MirrorCaptureStats Capture, double Fps, double Mbps, bool Ultra = false)
{
    public TimeSpan Uptime => DateTime.UtcNow - StartedUtc;

    /// <summary>"1920×1080 · 60 fps · 14 Mbps", plus " · Ultra" in the Ultra range (parts that are not known yet are left out).</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>(4);
            if (Capture.Width > 0 && Capture.Height > 0) parts.Add($"{Capture.Width}×{Capture.Height}");
            if (Fps >= 0.5) parts.Add($"{Fps:0} fps");
            if (Mbps >= 0.05) parts.Add(Mbps >= 10 ? $"{Mbps:0} Mbps" : $"{Mbps:0.#} Mbps");
            if (parts.Count == 0) return Loc.T("Starting…");
            if (Ultra) parts.Add("Ultra");
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>
/// Samples mirroring counters once a second on the UI thread. The caller runs it only while
/// something is mirroring and the panel is visible, so an idle or hidden app never ticks.
/// </summary>
public sealed class StatsSampler
{
    private readonly StreamController _streams;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, (long Timestamp, long Frames, long Bytes)> _previous = [];

    public StatsSampler(StreamController streams, Dispatcher dispatcher)
    {
        _streams = streams;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Sample(), dispatcher);
        _timer.Stop();
    }

    public bool IsRunning => _timer.IsEnabled;

    /// <summary>The most recent samples (empty when nothing is mirroring).</summary>
    public IReadOnlyList<MirrorStatsSample> Latest { get; private set; } = [];

    /// <summary>Raised on the UI thread after each sample.</summary>
    public event Action<IReadOnlyList<MirrorStatsSample>>? Updated;

    public void Start()
    {
        if (_timer.IsEnabled) return;
        Sample(); // show resolution and totals at once; rates follow on the next tick
        _timer.Start();
    }

    public void Stop()
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        _previous.Clear();
    }

    private void Sample()
    {
        var raw = _streams.GetMirrorStats();
        long now = Stopwatch.GetTimestamp();
        var samples = new List<MirrorStatsSample>(raw.Count);
        var seen = new HashSet<string>();
        foreach (var s in raw)
        {
            seen.Add(s.Key);
            double fps = 0, mbps = 0;
            if (_previous.TryGetValue(s.Key, out var prev))
            {
                double seconds = (now - prev.Timestamp) / (double)Stopwatch.Frequency;
                if (seconds > 0.2)
                {
                    fps = Math.Max(0, (s.Send.FramesSent - prev.Frames) / seconds);
                    mbps = Math.Max(0, (s.Send.BytesSent - prev.Bytes) * 8 / seconds / 1_000_000);
                }
            }
            _previous[s.Key] = (now, s.Send.FramesSent, s.Send.BytesSent);
            samples.Add(new MirrorStatsSample(s.Key, s.DeviceName, s.StartedUtc, s.Send, s.Capture, fps, mbps, s.Ultra));
        }
        foreach (string gone in _previous.Keys.Where(k => !seen.Contains(k)).ToList()) _previous.Remove(gone);

        Latest = samples;
        Updated?.Invoke(samples);
    }
}
