// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;
using WinPlay.Core.Diagnostics;

namespace WinPlay.Capture;

/// <summary>
/// Hardware-accelerated H.264 encoder using an asynchronous Media Foundation Transform.
/// <see cref="MediaFactory.MFTEnumEx"/> selects the system's hardware encoder — Intel
/// Quick Sync, AMD VCE/VCN, NVIDIA NVENC or Qualcomm/Adreno — so encoding runs on the GPU
/// and keeps up with high-resolution, high-frame-rate mirroring (software H.264 cannot).
/// Configured for low-latency realtime streaming (CBR, short GOP). NV12 system-memory
/// frames in, Annex-B access units out via <see cref="Encoded"/>.
///
/// If no hardware encoder is available this throws, and the caller falls back to the
/// software <see cref="MediaFoundationH264Encoder"/>.
/// </summary>
internal sealed class HardwareH264Encoder : IH264Encoder
{
    private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    // Color signalling: BT.709 primaries/transfer/matrix, studio (16-235) range. The encoder
    // writes these into the SPS VUI so the TV decodes the colors exactly as they were encoded.
    private static readonly Guid MF_MT_YUV_MATRIX = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    private static readonly Guid MF_MT_VIDEO_NOMINAL_RANGE = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    private static readonly Guid MF_MT_VIDEO_PRIMARIES = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
    private static readonly Guid MF_MT_TRANSFER_FUNCTION = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");
    private const uint MFVideoTransferMatrix_BT709 = 1, MFNominalRange_16_235 = 2, MFVideoPrimaries_BT709 = 2, MFVideoTransFunc_709 = 5;

    private static void SetBt709(IMFMediaType type)
    {
        type.Set(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709);
        type.Set(MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
        type.Set(MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709);
        type.Set(MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709);
    }
    private static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    private static readonly Guid MF_MT_ALL_SAMPLES_INDEPENDENT = new("c9173739-5e56-461c-b713-46fb995cb95f");
    private static readonly Guid MF_MT_MAX_KEYFRAME_SPACING = new("c16eb52b-73a1-476f-8d62-839d6a020652");
    private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_NV12 = new("3231564e-0000-0010-8000-00aa00389b71");
    private static readonly Guid MF_TRANSFORM_ASYNC_UNLOCK = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
    private static readonly Guid MF_LOW_LATENCY = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");

    private const uint MFT_ENUM_FLAG_SYNCMFT = 0x00000001;
    private const uint MFT_ENUM_FLAG_ASYNCMFT = 0x00000002;
    private const uint MFT_ENUM_FLAG_HARDWARE = 0x00000004;
    private const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x00000040;
    private const uint InterlaceProgressive = 2;
    private const uint ProfileMain = 77;

    private readonly IMFTransform _transform;
    private readonly IMFMediaEventGenerator _events;
    private readonly int _width;
    private readonly int _height;
    private readonly int _fps;
    private readonly Thread _eventThread;
    private readonly BlockingCollection<(byte[] Frame, int Span)> _pending =
        new(new ConcurrentQueue<(byte[] Frame, int Span)>(), boundedCapacity: 8);
    private volatile bool _stopped;
    private long _frameIndex;

    /// <summary>"Hardware H.264 (AMD)" etc.</summary>
    public string Name { get; }

    /// <summary>The MFT's own friendly name, e.g. "AMDh264Encoder".</summary>
    public string FriendlyName { get; }

    public event Action<byte[]>? Encoded;

    public HardwareH264Encoder(int width, int height, int fps, int bitrate)
    {
        _width = width;
        _height = height;
        _fps = Math.Max(1, fps);
        MediaFactory.MFStartup(false).CheckError();

        (_transform, FriendlyName) = ActivateHardwareEncoder();
        Name = $"Hardware H.264 ({VendorOf(FriendlyName)})";

        // Unlock the async MFT (required before configuring a hardware encoder). MFT
        // attributes come from the transform's Attributes, not a QueryInterface.
        using (var attrs = _transform.Attributes)
        {
            attrs.Set(MF_TRANSFORM_ASYNC_UNLOCK, 1u);
            attrs.Set(MF_LOW_LATENCY, 1u);
        }

        // MF_MT_MAX_KEYFRAME_SPACING is ignored by the AMD encoder (it emits ONE keyframe at the
        // start and never another), so any lost frame would break the TV picture for good. Set the
        // GOP through ICodecAPI so a fresh IDR arrives every ~2 s.
        _gopSet = CodecApi.SetUInt32(_transform.NativePointer, CodecApi.GopSize, (uint)(Math.Max(1, fps) * 2));
        // Peak-constrained VBR: the AMD default overshot the target by 2x (FreezeTest br: 50 Mbps
        // at 25), and CBR pads a still screen up to the full rate. PCVBR holds busy content at the
        // target and lets a still screen fall to a few Mbps. Peak = 1.5x, as on a live change.
        bool rc = CodecApi.SetUInt32(_transform.NativePointer, CodecApi.RateControlMode, 1u)
                  & CodecApi.SetUInt32(_transform.NativePointer, CodecApi.MaxBitRate, (uint)Math.Min(uint.MaxValue, bitrate * 3L / 2));
        Log.Debug("encoder", $"{FriendlyName}: peak-constrained VBR via ICodecAPI {(rc ? "set" : "NOT fully supported")}");
        Log.Debug("encoder", $"{FriendlyName}: GOP {Math.Max(1, fps) * 2} frames via ICodecAPI {(_gopSet ? "set" : "NOT supported")}, " +
                             $"{width}x{height} @ {fps} fps, {bitrate / 1_000_000} Mbps, low latency");

        using (var outType = MediaFactory.MFCreateMediaType())
        {
            outType.Set(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            outType.Set(MF_MT_SUBTYPE, MFVideoFormat_H264);
            outType.Set(MF_MT_AVG_BITRATE, (uint)bitrate);
            outType.Set(MF_MT_INTERLACE_MODE, InterlaceProgressive);
            outType.Set(MF_MT_MPEG2_PROFILE, ProfileMain);
            outType.Set(MF_MT_FRAME_SIZE, Pack(width, height));
            outType.Set(MF_MT_FRAME_RATE, Pack(fps, 1));
            outType.Set(MF_MT_PIXEL_ASPECT_RATIO, Pack(1, 1));
            outType.Set(MF_MT_MAX_KEYFRAME_SPACING, (uint)(fps * 2)); // GOP ~2 s so SPS/PPS recur
            SetBt709(outType);
            _transform.SetOutputType(0, outType, 0);
        }

        using (var inType = MediaFactory.MFCreateMediaType())
        {
            inType.Set(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            inType.Set(MF_MT_SUBTYPE, MFVideoFormat_NV12);
            inType.Set(MF_MT_INTERLACE_MODE, InterlaceProgressive);
            inType.Set(MF_MT_FRAME_SIZE, Pack(width, height));
            inType.Set(MF_MT_FRAME_RATE, Pack(fps, 1));
            inType.Set(MF_MT_PIXEL_ASPECT_RATIO, Pack(1, 1));
            SetBt709(inType);
            _transform.SetInputType(0, inType, 0);
        }

        _events = _transform.QueryInterface<IMFMediaEventGenerator>();
        _transform.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
        _transform.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);

        _createdTicks = Environment.TickCount64; // construction can take seconds during a display change
        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "WinPlay-HwEncoder" };
        _eventThread.Start();
    }

    private static (IMFTransform Transform, string Name) ActivateHardwareEncoder()
    {
        RegisterTypeInfo? register = new() { GuidMajorType = MFMediaType_Video, GuidSubtype = MFVideoFormat_H264 };
        MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoEncoder,
            MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER,
            null, register, out IntPtr activatesPtr, out uint count);

        if (count == 0 || activatesPtr == IntPtr.Zero)
            throw new InvalidOperationException("no hardware H.264 encoder available");

        try
        {
            // Take the first (best) hardware encoder. Each array element is an AddRef'd
            // IMFActivate we must release; wrapping in a ComObject transfers that one
            // reference (disposing it releases exactly once — do NOT also Marshal.Release).
            IntPtr first = Marshal.ReadIntPtr(activatesPtr, 0);
            using var activate = new IMFActivate(first);
            string name = TryGetName(activate);
            var transform = activate.ActivateObject<IMFTransform>();
            for (int i = 1; i < count; i++)
            {
                IntPtr p = Marshal.ReadIntPtr(activatesPtr, i * IntPtr.Size);
                if (p != IntPtr.Zero) Marshal.Release(p);
            }
            return (transform, name);
        }
        finally
        {
            Marshal.FreeCoTaskMem(activatesPtr);
        }
    }

    private static string TryGetName(IMFActivate activate)
    {
        try { return activate.GetString(new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3")); } // MFT_FRIENDLY_NAME_Attribute
        catch (SharpGenException) { return "GPU"; }
    }

    /// <summary>Short vendor label from the MFT friendly name ("AMDh264Encoder" → "AMD").</summary>
    internal static string VendorOf(string friendlyName)
    {
        foreach (string vendor in (string[])["AMD", "NVIDIA", "Intel", "Qualcomm", "MediaTek"])
            if (friendlyName.Contains(vendor, StringComparison.OrdinalIgnoreCase)) return vendor;
        return string.IsNullOrWhiteSpace(friendlyName) ? "GPU" : friendlyName;
    }

    private static ulong Pack(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;

    /// <summary>Queues one NV12 system-memory frame for encoding (drops if the encoder is saturated).</summary>
    public void Encode(byte[] nv12, int frameSpan = 1)
    {
        if (_stopped) return;
        // Non-blocking: if the encoder is behind, drop this frame to stay live (better than a stall).
        _pending.TryAdd((nv12.Clone() as byte[] ?? nv12, Math.Max(1, frameSpan)), 0);
        Interlocked.Exchange(ref _lastFedTicks, Environment.TickCount64);
    }

    private void EventLoop()
    {
        try
        {
            while (!_stopped)
            {
                IMFMediaEvent evt;
                try { evt = _events.GetEvent(0); }
                catch (SharpGenException) { return; }

                using (evt)
                {
                    switch (evt.EventType)
                    {
                        case MediaEventTypes.TransformNeedInput:
                            if (_pending.TryTake(out var item, Timeout.Infinite) && item.Frame is not null)
                                FeedInput(item.Frame, item.Span);
                            break;
                        case MediaEventTypes.TransformHaveOutput:
                            DrainOutput();
                            break;
                    }
                }
            }
        }
        catch (Exception) { /* shutting down */ }
    }

    private void FeedInput(byte[] nv12, int span)
    {
        using var buffer = MediaFactory.MFCreateMemoryBuffer(nv12.Length);
        buffer.Lock(out IntPtr ptr, out int _, out int _);
        Marshal.Copy(nv12, 0, ptr, nv12.Length);
        buffer.Unlock();
        buffer.CurrentLength = nv12.Length;

        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        long duration = 10_000_000 / _fps;
        sample.SampleTime = _frameIndex * duration;
        sample.SampleDuration = duration * span;
        _frameIndex += span; // timestamps stay at real time when frames are skipped (30 of 60 fps)
        ApplyPendingBitrate();
        if (Interlocked.Exchange(ref _forceKeyframe, 0) == 1)
            CodecApi.SetUInt32(_transform.NativePointer, CodecApi.ForceKeyFrame, 1);
        try { _transform.ProcessInput(0, sample, 0); }
        catch (SharpGenException) { /* encoder not ready; drop */ }
    }

    private void DrainOutput()
    {
        var streamInfo = _transform.GetOutputStreamInfo(0);
        bool providesSamples = (streamInfo.Flags & 0x300) != 0; // PROVIDES_SAMPLES | CAN_PROVIDE_SAMPLES

        using var outBuffer = providesSamples ? null : MediaFactory.MFCreateMemoryBuffer(Math.Max(streamInfo.Size, _width * _height));
        using var outSample = providesSamples ? null : MediaFactory.MFCreateSample();
        if (outSample is not null && outBuffer is not null) outSample.AddBuffer(outBuffer);

        var dataBuffer = new OutputDataBuffer { StreamID = 0, Sample = outSample! };
        Result result = _transform.ProcessOutput(ProcessOutputFlags.None, 1, ref dataBuffer, out ProcessOutputStatus _);
        if (result == ResultCode.TransformNeedMoreInput || result.Failure) return;

        var produced = dataBuffer.Sample;
        using var converted = produced.ConvertToContiguousBuffer();
        converted.Lock(out IntPtr ptr, out int _, out int cur);
        byte[] annexB = new byte[cur];
        Marshal.Copy(ptr, annexB, 0, cur);
        converted.Unlock();
        if (providesSamples) produced.Dispose();
        MarkOutput();
        Encoded?.Invoke(annexB);
    }

    /// <summary>
    /// The encoder is stalled: it has been fed frames for <paramref name="stallMs"/> but has
    /// produced nothing in that time (seen with the AMD MFT after a display mode change).
    /// </summary>
    public bool IsStalled(int stallMs)
    {
        long fed = Interlocked.Read(ref _lastFedTicks), produced = Interlocked.Read(ref _lastOutputTicks);
        long now = Environment.TickCount64;
        return fed != 0 && now - _createdTicks > stallMs && now - Math.Max(produced, _createdTicks) > stallMs
               && now - fed < stallMs; // frames are still being fed
    }

    /// <summary>Frames went in after the last output and nothing has come out for over a second.</summary>
    private bool IsWedged()
    {
        long fed = Interlocked.Read(ref _lastFedTicks), produced = Interlocked.Read(ref _lastOutputTicks);
        long since = Math.Max(produced, _createdTicks);
        return fed > since && Environment.TickCount64 - since > 1000;
    }

    private long _createdTicks = Environment.TickCount64;
    private int _forceKeyframe;
    private readonly bool _gopSet;

    /// <summary>True if the keyframe interval could be configured via ICodecAPI.</summary>
    public bool GopConfigured => _gopSet;

    /// <summary>Codes the next fed frame as an IDR (applied on the encoder thread just before ProcessInput).</summary>
    public void RequestKeyframe() => Interlocked.Exchange(ref _forceKeyframe, 1);

    /// <summary>
    /// Live bitrate change through ICodecAPI: CODECAPI_AVEncCommonMeanBitRate, then
    /// CODECAPI_AVEncCommonMaxBitRate = 1.5x. Like <see cref="RequestKeyframe"/>, the request is
    /// only queued here and applied on the encoder's event thread just before the next
    /// ProcessInput, so no MFT call ever runs concurrently with ProcessInput/ProcessOutput (the
    /// AMD MFT can crash on a badly timed call). True = queued. False = not possible: stopped,
    /// wedged (never call into it), or this MFT already refused a live change; the caller then
    /// restarts the encoder. A refusal found on the event thread shows up as
    /// <see cref="LiveBitrateRefused"/>, which the capture thread checks after each frame.
    /// </summary>
    public bool TrySetBitrate(int bitsPerSecond)
    {
        if (_stopped || bitsPerSecond <= 0 || IsWedged() || LiveBitrateRefused) return false;
        Interlocked.Exchange(ref _pendingBitrate, bitsPerSecond);
        return true;
    }

    /// <summary>The MFT refused a queued live bitrate change: restart the encoder at the new rate.</summary>
    public bool LiveBitrateRefused => Volatile.Read(ref _liveBitrateRefused) == 1;

    private int _pendingBitrate; // bits/s queued for the event thread; 0 = none
    private int _liveBitrateRefused;

    /// <summary>Event thread only, just before ProcessInput.</summary>
    private void ApplyPendingBitrate()
    {
        int bitsPerSecond = Interlocked.Exchange(ref _pendingBitrate, 0);
        if (bitsPerSecond <= 0) return;
        bool mean = CodecApi.SetUInt32(_transform.NativePointer, CodecApi.MeanBitRate, (uint)bitsPerSecond);
        bool max = mean && CodecApi.SetUInt32(_transform.NativePointer, CodecApi.MaxBitRate,
            (uint)Math.Min(uint.MaxValue, (long)bitsPerSecond * 3 / 2));
        Log.Debug("encoder", $"{FriendlyName}: live bitrate {bitsPerSecond / 1_000_000} Mbps " +
                             $"(mean {(mean ? "set" : "NOT supported")}, max {(max ? "set" : "not set")})");
        if (!mean) Volatile.Write(ref _liveBitrateRefused, 1);
    }
    private long _lastFedTicks;
    private long _lastOutputTicks;

    private void MarkOutput() => Interlocked.Exchange(ref _lastOutputTicks, Environment.TickCount64);

    public void Dispose()
    {
        bool wedged = IsWedged();
        _stopped = true;
        _pending.CompleteAdding();
        // A wedged driver MFT (the AMD encoder after a display mode change) crashes the whole
        // process with an access violation on ANY further call — ProcessMessage, Shutdown, even
        // Release — and .NET cannot catch that. Abandon it untouched: its idle event thread
        // stays parked in GetEvent, a small leak that is far better than a crash.
        if (wedged)
        {
            Log.Warn("encoder", $"{FriendlyName} is wedged - abandoning it without release (avoids a driver crash)");
            return;
        }
        try { _transform.ProcessMessage(TMessageType.MessageNotifyEndOfStream, UIntPtr.Zero); } catch (SharpGenException) { }
        try { _transform.ProcessMessage(TMessageType.MessageCommandDrain, UIntPtr.Zero); } catch (SharpGenException) { }
        if (!_eventThread.Join(2000))
        {
            Log.Warn("encoder", $"{FriendlyName} event thread did not stop - leaking the MFT instead of releasing it");
            // Releasing COM objects another thread is still inside also crashes; leak instead.
            return;
        }
        try { _events.Dispose(); } catch (SharpGenException) { }
        try { _transform.Dispose(); } catch (SharpGenException) { }
        try { MediaFactory.MFShutdown(); } catch (SharpGenException) { }
    }
}
