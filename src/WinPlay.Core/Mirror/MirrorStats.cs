// SPDX-License-Identifier: GPL-3.0-or-later
namespace WinPlay.Core.Mirror;

/// <summary>Cumulative send-side counters of a <see cref="MirrorSession"/> (read via <c>MirrorSession.SendStats</c>).</summary>
/// <param name="FramesSent">Video frames written to the socket.</param>
/// <param name="FramesDropped">Video frames thrown away by congestion handling.</param>
/// <param name="KeyframesSent">IDR frames written to the socket.</param>
/// <param name="BytesSent">Video payload bytes written to the socket.</param>
/// <param name="CongestionEvents">Times the send queue overflowed.</param>
/// <param name="QueuedBytes">Bytes of packets queued but not yet written to the socket (a snapshot, not cumulative).</param>
public readonly record struct MirrorSendStats(long FramesSent, long FramesDropped, long KeyframesSent, long BytesSent, int CongestionEvents,
    long QueuedBytes);

/// <summary>Capture/encode state of a screen source (read via <c>ScreenMirrorSource.CaptureStats</c>).</summary>
/// <param name="Width">Encoded width in pixels (0 before the first frame).</param>
/// <param name="Height">Encoded height in pixels.</param>
/// <param name="TargetFps">Frame rate the source aims for.</param>
/// <param name="BitrateMbps">Encoder target bitrate.</param>
/// <param name="EncoderName">Human-readable encoder, e.g. "Hardware H.264 (AMD)" or "Media Foundation H.264".</param>
/// <param name="Hdr">True when the desktop is captured as HDR and tone-mapped.</param>
/// <param name="CaptureRecoveries">Times desktop capture was rebuilt after being lost.</param>
/// <param name="EncoderRestarts">Times a stalled encoder was replaced.</param>
public readonly record struct MirrorCaptureStats(int Width, int Height, int TargetFps, int BitrateMbps, string EncoderName,
    bool Hdr, int CaptureRecoveries, int EncoderRestarts);
