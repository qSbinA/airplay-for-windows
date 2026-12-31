// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using WinPlay.Core.Diagnostics;
using WinPlay.Core.Mirror;

namespace WinPlay.Capture;

/// <summary>
/// <see cref="IH264VideoSource"/> that mirrors one display (the main one by default): DXGI Desktop
/// Duplication → GPU BGRA → NV12 (color-convert + scale) → Media Foundation H.264 →
/// Annex-B access units. The encode resolution is negotiated from the receiver's
/// advertised display size (never hardcoded), fit to the desktop aspect ratio. Runs the
/// capture/encode on a dedicated MTA thread paced to the target frame rate; when the
/// screen is unchanged it re-encodes the previous frame so the receiver's clock keeps
/// advancing (which the AirPlay pipeline requires).
/// </summary>
public sealed class ScreenMirrorSource : IH264VideoSource
{
    private const string CaptureCat = "capture";
    private const string EncoderCat = "encoder";

    private readonly int _fps;
    private readonly int _bitrateOverride;
    private readonly Func<int, int, int>? _chooseStartBitrateMbps;
    private readonly HdrMatchMode _hdrMatch;
    private readonly string? _displayId;
    private Thread? _thread;

    // Adaptive bitrate: requests from any thread, applied on the capture thread before the next frame.
    private int _requestedBitrateMbps;     // 0 = no pending change (Interlocked)
    private volatile int _encodeFps;       // frames per second actually encoded (= _fps, or _fps / 2)
    private volatile bool _stopped;
    private int _receiverDisplayW;
    private int _receiverDisplayH;

    // Stats, written by the capture thread and read by the UI once a second.
    private volatile int _bitrateUsed;
    private volatile string _encoderName = "";
    private volatile bool _hdr;
    private int _captureRecoveries;
    private int _encoderRestarts;

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>Capture/encode state: lock-free reads, safe to sample from any thread.</summary>
    public MirrorCaptureStats CaptureStats => new(Width, Height, _encodeFps,
        (int)Math.Round(_bitrateUsed / 1_000_000.0), _encoderName, _hdr,
        Volatile.Read(ref _captureRecoveries), Volatile.Read(ref _encoderRestarts));

    public event Action<ReadOnlyMemory<byte>, bool>? FrameEncoded;
    public event Action<string>? Diagnostic;

    /// <param name="bitrateMbps">Encoder bitrate; 0 = auto (scaled to the negotiated resolution).</param>
    /// <param name="chooseStartBitrateMbps">Optional: called once on the capture thread with the
    /// negotiated (encodeWidth, encodeHeight); a result &gt; 0 is the start bitrate in Mbps and
    /// overrides <paramref name="bitrateMbps"/>. Null or a result &lt;= 0 keeps the old behaviour.</param>
    /// <param name="hdrMatch">The "Match HDR colours" setting (see <see cref="HdrMatchMode"/>).</param>
    /// <param name="displayId">The display to mirror (<see cref="DisplayInfo.Id"/>); null, or one that is
    /// not connected when mirroring starts, = the main display.</param>
    public ScreenMirrorSource(int fps = 60, int bitrateMbps = 0, Func<int, int, int>? chooseStartBitrateMbps = null,
        HdrMatchMode hdrMatch = HdrMatchMode.Auto, string? displayId = null)
    {
        _displayId = displayId;
        _hdrMatch = hdrMatch;
        _fps = Math.Max(1, fps);
        _encodeFps = _fps;
        _bitrateOverride = bitrateMbps * 1_000_000;
        _chooseStartBitrateMbps = chooseStartBitrateMbps;
    }

    /// <summary>
    /// Changes the encoder bitrate (Mbps) while mirroring. Thread-safe: the change is applied on
    /// the capture thread before the next frame is encoded, live through ICodecAPI if the encoder
    /// accepts it, otherwise by restarting the encoder at the new rate (first output is an IDR).
    /// The last request before a frame wins. The resolution never changes.
    /// </summary>
    public void SetTargetBitrate(int mbps)
    {
        if (mbps <= 0) return;
        Interlocked.Exchange(ref _requestedBitrateMbps, Math.Min(mbps, 500));
    }

    /// <summary>
    /// Sets the encoded frame rate: the configured fps, or a lower rate reached by encoding only
    /// every Nth captured frame (30 of 60). Capture pacing and timestamps keep running at the
    /// configured rate; the encoder's sample timestamps advance by N frames per encoded frame.
    /// Thread-safe; takes effect on the next frame.
    /// </summary>
    public void SetFrameRate(int fps)
    {
        int divisor = fps <= 0 || fps >= _fps ? 1 : Math.Max(1, (int)Math.Round((double)_fps / fps));
        int effective = Math.Max(1, _fps / divisor);
        int old = _encodeFps;
        _encodeFps = effective;
        if (old != effective) Log.Info(EncoderCat, $"frame rate {old} → {effective} fps (capture stays at {_fps})");
    }

    /// <summary>Encode every Nth paced frame: 1 at the configured rate, 2 for 30 of 60.</summary>
    private int FrameDivisor => Math.Max(1, (int)Math.Round((double)_fps / Math.Max(1, _encodeFps)));

    public void Configure(int receiverDisplayWidth, int receiverDisplayHeight)
    {
        _receiverDisplayW = receiverDisplayWidth;
        _receiverDisplayH = receiverDisplayHeight;
    }

    public Task StartAsync(CancellationToken ct)
    {
        _thread = new Thread(() => CaptureLoop(ct))
        {
            IsBackground = true,
            Priority = ThreadPriority.Highest,
            Name = "WinPlay-Mirror",
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
        return Task.CompletedTask;
    }

    private int _keyframeRequested;

    /// <summary>Asks the encoder for an IDR on the next frame (used to recover after dropped frames).</summary>
    public void RequestKeyframe() => Interlocked.Exchange(ref _keyframeRequested, 1);

    /// <summary>Logs <paramref name="message"/> and raises <see cref="Diagnostic"/> with it.</summary>
    private void Diag(LogLevel level, string category, string message, Exception? ex = null)
    {
        Log.Write(level, category, message, ex);
        Diagnostic?.Invoke(message);
    }

    private void OnCaptured(DesktopDuplicator capture)
    {
        bool hdr = capture.IsHdrToneMapped;
        if (hdr != _hdr || Volatile.Read(ref _captureRecoveries) == 0)
            Log.Info(CaptureCat, hdr ? "HDR desktop: FP16 scRGB capture, tone-mapped to SDR BT.709" : "SDR desktop: 8-bit BGRA capture");
        _hdr = hdr;
    }

    private void CaptureLoop(CancellationToken ct)
    {
        DesktopDuplicator? capture = null;
        GpuColorConverter? converter = null;
        IH264Encoder? encoder = null;
        try
        {
            // Decided once: if the chosen display goes away while mirroring, the TV keeps the last
            // picture until it is back. Jumping to another display could show something private.
            string? displayId = DisplayList.ConnectedOrMain(_displayId);
            if (_displayId is not null)
                Diag(displayId is null ? LogLevel.Warning : LogLevel.Info, CaptureCat, displayId is null
                    ? "the chosen display is not connected - mirroring the main display"
                    : "mirroring the display chosen in Settings");
            capture = new DesktopDuplicator(_hdrMatch, displayId);
            int srcW = capture.Width, srcH = capture.Height;
            OnCaptured(capture);

            // Negotiate the encode size: fit the desktop into the receiver's advertised
            // display (or use the desktop size if none advertised). Even dimensions only.
            (Width, Height) = NegotiateEncodeSize(srcW, srcH, _receiverDisplayW, _receiverDisplayH);
            int bitrate = _bitrateOverride > 0 ? _bitrateOverride : AutoBitrate(Width, Height, _fps);
            string bitrateSource = _bitrateOverride > 0 ? "" : " (auto)";
            if (_chooseStartBitrateMbps is not null)
            {
                try
                {
                    int chosen = _chooseStartBitrateMbps(Width, Height);
                    if (chosen > 0)
                    {
                        bitrate = Math.Min(chosen, 500) * 1_000_000;
                        bitrateSource = " (adaptive start)";
                    }
                }
                catch (Exception ex)
                {
                    Diag(LogLevel.Warning, EncoderCat, $"start bitrate choice failed ({Short(ex)}) - using {bitrate / 1_000_000} Mbps");
                }
            }
            _bitrateUsed = bitrate;

            // GPU color-convert + scale (BGRA → NV12) on the capture device — the heaviest
            // per-frame operation runs on the GPU (any vendor), keeping latency low.
            converter = new GpuColorConverter(capture.Device, srcW, srcH, Width, Height, _fps);

            // Prefer the GPU hardware encoder (NVENC/QuickSync/AMF/Adreno); fall back to
            // the software MFT only if no hardware encoder is present.
            encoder = CreateEncoder(Width, Height, _fps, bitrate);
            encoder.Encoded += au => FrameEncoded?.Invoke(au, IsKeyframe(au));
            _encoderName = encoder.Name;
            Diag(LogLevel.Info, CaptureCat, capture.ModeDescription);
            if (encoder is HardwareH264Encoder hwEnc && !hwEnc.GopConfigured)
                Diag(LogLevel.Warning, EncoderCat, "warning: encoder keyframe interval could not be set");
            Diag(LogLevel.Info, EncoderCat,
                $"capture {srcW}x{srcH} → encode {Width}x{Height} @ {_fps}fps, {bitrate / 1_000_000} Mbps" +
                $"{bitrateSource} ({encoder.Name})");

            byte[] nv12 = new byte[Width * Height * 3 / 2]; // NV12 = Y (w*h) + interleaved UV (w*h/2)
            bool haveFrame = false;

            var sw = Stopwatch.StartNew();
            long frameIndex = 0;
            double frameMs = 1000.0 / _fps;
            double nextRecoverMs = 0;
            int recoverAttempts = 0;
            double nextEncoderRetryMs = 0;
            bool hardwareEncoder = encoder is HardwareH264Encoder;

            while (!_stopped && !ct.IsCancellationRequested)
            {
                double dueMs = frameIndex * frameMs;
                double nowMs = sw.Elapsed.TotalMilliseconds;
                if (nowMs < dueMs)
                {
                    Thread.Sleep(Math.Max(1, (int)(dueMs - nowMs)));
                    continue;
                }
                if (nowMs - dueMs > 250)
                {
                    // Fell behind (e.g. while the desktop was being re-acquired): skip the missed
                    // frames rather than bursting them out at several times the frame rate.
                    long skipTo = (long)(nowMs / frameMs);
                    if (Log.IsEnabled(LogLevel.Trace))
                        Log.Trace(CaptureCat, $"fell {nowMs - dueMs:F0} ms behind, skipping {skipTo - frameIndex} frames");
                    frameIndex = skipTo;
                }

                // Windows revokes desktop duplication whenever the desktop is switched or
                // reconfigured: UAC prompt, lock screen, Ctrl+Alt+Del, sleep/wake, a full-screen
                // game or video, an HDR or resolution change, a driver reset. That used to kill
                // this thread, freezing the TV on the last frame. Now the capture side is
                // rebuilt (retrying until the desktop is available again) while the last frame
                // keeps being re-encoded so the receiver's stream and clock stay alive.
                if (capture is null && nowMs >= nextRecoverMs)
                {
                    try
                    {
                        capture = new DesktopDuplicator(_hdrMatch, displayId);
                        converter = new GpuColorConverter(capture.Device, capture.Width, capture.Height, Width, Height, _fps);
                        Interlocked.Increment(ref _captureRecoveries);
                        OnCaptured(capture);
                        Diag(LogLevel.Warning, CaptureCat,
                            $"capture recovered after {recoverAttempts} attempt(s): {capture.ModeDescription}, " +
                            $"capture {capture.Width}x{capture.Height} → encode {Width}x{Height}");
                        recoverAttempts = 0;
                    }
                    catch (Exception ex)
                    {
                        converter?.Dispose(); converter = null;
                        capture?.Dispose(); capture = null;
                        recoverAttempts++;
                        if (recoverAttempts == 1 || recoverAttempts % 20 == 0)
                            Diag(LogLevel.Warning, CaptureCat, $"capture unavailable ({Short(ex)}) - retrying");
                        nextRecoverMs = nowMs + 250;
                    }
                }

                // Reduced frame rate (adaptive bitrate at its floor): pacing stays at the configured
                // rate, but only every Nth tick captures and encodes. Skipped ticks do no GPU work.
                // The encoder is told each frame spans N intervals, so its timestamps keep real time;
                // the AirPlay packets are stamped from the session clock at send time.
                int divisor = FrameDivisor;
                if (divisor > 1 && frameIndex % divisor != 0) { frameIndex++; continue; }

                if (capture is not null && converter is not null)
                {
                    try
                    {
                        if (capture.TryCaptureInto(converter.InputTexture, timeoutMs: 12))
                        {
                            converter.Convert(nv12);
                            if (frameIndex % (_fps * 10) == 0 && Log.IsEnabled(LogLevel.Debug))
                            {
                                var (ymin, ymax, ymean) = converter.LumaStats(nv12);
                                Diag(LogLevel.Debug, CaptureCat, $"luma Y min={ymin} max={ymax} mean={ymean:F1} (studio range 16-235)");
                            }
                            haveFrame = true;
                        }
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested && !_stopped)
                    {
                        Diag(LogLevel.Warning, CaptureCat, $"capture lost ({Short(ex)}) - re-acquiring the desktop");
                        converter.Dispose(); converter = null;
                        capture.Dispose(); capture = null;
                        nextRecoverMs = nowMs + 100;
                    }
                }
                if (!haveFrame) { frameIndex++; continue; } // nothing captured yet

                string? restartReason = null;
                bool plannedRestart = false;

                // Adaptive bitrate: apply a pending target before this frame. Live through ICodecAPI
                // when the encoder accepts it; otherwise restart the encoder at the new rate (its
                // first output is an IDR) through the same path as a stalled encoder.
                int requestedMbps = Interlocked.Exchange(ref _requestedBitrateMbps, 0);
                if (requestedMbps > 0 && requestedMbps * 1_000_000 != bitrate)
                {
                    int oldMbps = bitrate / 1_000_000;
                    bitrate = requestedMbps * 1_000_000;
                    _bitrateUsed = bitrate;
                    bool live = false;
                    if (encoder is not null)
                    {
                        try { live = encoder.TrySetBitrate(bitrate); }
                        catch (Exception ex) when (!ct.IsCancellationRequested && !_stopped)
                        {
                            Log.Debug(EncoderCat, $"live bitrate change threw ({Short(ex)})");
                        }
                    }
                    if (live)
                        Diag(LogLevel.Info, EncoderCat, $"bitrate {oldMbps} → {requestedMbps} Mbps (live)");
                    else if (encoder is not null)
                    {
                        Diag(LogLevel.Info, EncoderCat, $"bitrate {oldMbps} → {requestedMbps} Mbps (encoder refused a live change - restarting it at the new rate)");
                        restartReason = "bitrate change";
                        plannedRestart = true;
                    }
                    else
                        Diag(LogLevel.Info, EncoderCat, $"bitrate {oldMbps} → {requestedMbps} Mbps (applied when the encoder is recreated)");
                }

                // At a reduced frame rate the encoder still counts its GOP in configured-rate frames
                // (fps*2), so its own IDRs would come twice as far apart. Force one every 2 s of
                // real time instead, matching the normal keyframe interval.
                if (divisor > 1 && frameIndex % (_fps * 2) < divisor)
                    Interlocked.Exchange(ref _keyframeRequested, 1);

                if (encoder is not null && restartReason is null)
                {
                    try
                    {
                        if (Interlocked.Exchange(ref _keyframeRequested, 0) == 1)
                        {
                            encoder.RequestKeyframe();
                            if (Log.IsEnabled(LogLevel.Trace)) Log.Trace(EncoderCat, $"keyframe requested at frame {frameIndex}");
                        }
                        encoder.Encode(nv12, divisor);
                        // The AMD hardware MFT silently stops producing output after a display
                        // mode change (HDR toggle, refresh-rate/resolution change, sleep): frames go
                        // in, nothing comes out, and the TV freezes. Detect that and restart it.
                        if (encoder is HardwareH264Encoder hw)
                        {
                            if (hw.IsStalled(1500))
                                restartReason = "encoder stopped producing frames";
                            else if (hw.LiveBitrateRefused)
                            {
                                // The live change was applied (and refused) on the encoder's own thread.
                                Diag(LogLevel.Info, EncoderCat, $"{hw.Name} refused a live bitrate change - restarting it at {bitrate / 1_000_000} Mbps");
                                restartReason = "bitrate change";
                                plannedRestart = true;
                            }
                        }
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested && !_stopped)
                    {
                        restartReason = $"encoder error ({Short(ex)})";
                    }
                }
                if (restartReason is not null || (encoder is null && nowMs >= nextEncoderRetryMs))
                {
                    if (restartReason is not null && !plannedRestart) Diag(LogLevel.Warning, EncoderCat, $"{restartReason} - restarting encoder");
                    try { encoder?.Dispose(); } catch { }
                    encoder = null;
                    try
                    {
                        // Same encoder kind + same settings produce the same SPS/PPS, so the codec
                        // packet the receiver already has stays valid; the first output is an IDR.
                        encoder = hardwareEncoder
                            ? new HardwareH264Encoder(Width, Height, _fps, bitrate)
                            : new MediaFoundationH264Encoder(Width, Height, _fps, bitrate);
                        encoder.Encoded += au => FrameEncoded?.Invoke(au, IsKeyframe(au));
                        _encoderName = encoder.Name;
                        Interlocked.Increment(ref _encoderRestarts);
                        if (plannedRestart)
                        {
                            encoder.RequestKeyframe(); // the first output is an IDR anyway; make sure
                            Diag(LogLevel.Info, EncoderCat, $"encoder restarted at {bitrate / 1_000_000} Mbps ({encoder.Name})");
                        }
                        else
                            Diag(LogLevel.Warning, EncoderCat, $"encoder restarted ({encoder.Name})");
                    }
                    catch (Exception ex)
                    {
                        Diag(LogLevel.Warning, EncoderCat, $"encoder restart failed ({Short(ex)}) - retrying");
                        encoder = null;
                        nextEncoderRetryMs = nowMs + 500;
                    }
                }
                frameIndex++;
            }
            Log.Info(CaptureCat, $"capture stopped (recoveries {Volatile.Read(ref _captureRecoveries)}, encoder restarts {Volatile.Read(ref _encoderRestarts)})");
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) Diag(LogLevel.Error, CaptureCat, $"capture/encode error: {ex.Message}", ex);
        }
        finally
        {
            encoder?.Dispose();
            converter?.Dispose();
            capture?.Dispose();
        }
    }

    private IH264Encoder CreateEncoder(int width, int height, int fps, int bitrate)
    {
        try
        {
            var hw = new HardwareH264Encoder(width, height, fps, bitrate);
            Log.Info(EncoderCat, $"using {hw.Name} - MFT \"{hw.FriendlyName}\"");
            return hw;
        }
        catch (Exception ex)
        {
            Diag(LogLevel.Warning, EncoderCat, $"hardware encoder unavailable ({ex.Message}); using software");
            var sw = new MediaFoundationH264Encoder(width, height, fps, bitrate);
            Log.Info(EncoderCat, $"using {sw.Name} (software)");
            return sw;
        }
    }

    private static string Short(Exception ex)
    {
        string m = ex.Message;
        int i = m.IndexOf("ApiCode: [", StringComparison.Ordinal);
        if (i >= 0) { int j = m.IndexOf(']', i); if (j > i) m = $"{m[(i + 10)..j]} 0x{ex.HResult:X8}"; }
        return m.Split('\n')[0].Trim();
    }

    private static bool IsKeyframe(byte[] annexB) => H264.ContainsKeyframe(H264.SplitAnnexB(annexB));

    /// <summary>
    /// Fits the desktop into the receiver's display (if advertised), preserving aspect
    /// ratio; both dimensions rounded down to even (NV12 requires even width and height).
    /// No fixed cap — the resolution comes from what the receiver reports it can present.
    /// </summary>
    internal static (int Width, int Height) NegotiateEncodeSize(int srcW, int srcH, int dispW, int dispH)
    {
        int w = srcW, h = srcH;
        if (dispW > 0 && dispH > 0 && (srcW > dispW || srcH > dispH))
        {
            double scale = Math.Min((double)dispW / srcW, (double)dispH / srcH);
            w = (int)Math.Round(srcW * scale);
            h = (int)Math.Round(srcH * scale);
        }
        return (Math.Max(2, w & ~1), Math.Max(2, h & ~1));
    }

    /// <summary>Bitrate scaled to resolution + frame rate (~0.10 bits/pixel/frame), clamped to a sane range.</summary>
    internal static int AutoBitrate(int width, int height, int fps)
    {
        long bits = (long)(width * height * fps * 0.10);
        return (int)Math.Clamp(bits, 4_000_000, 60_000_000);
    }

    public ValueTask DisposeAsync()
    {
        _stopped = true;
        _thread?.Join(2000);
        return ValueTask.CompletedTask;
    }
}
