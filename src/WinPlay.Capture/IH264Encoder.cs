// SPDX-License-Identifier: GPL-3.0-or-later
namespace WinPlay.Capture;

/// <summary>
/// An H.264 encoder: NV12 system-memory frames in, Annex-B access units out. Implemented
/// by <see cref="HardwareH264Encoder"/> (GPU, preferred) and <see cref="MediaFoundationH264Encoder"/>
/// (software fallback). Output is delivered asynchronously via <see cref="Encoded"/>.
/// </summary>
internal interface IH264Encoder : IDisposable
{
    /// <summary>Human-readable encoder identity for diagnostics.</summary>
    string Name { get; }

    /// <summary>Raised for each encoded Annex-B access unit.</summary>
    event Action<byte[]>? Encoded;

    /// <summary>Submits one NV12 frame for encoding.</summary>
    /// <param name="frameSpan">How many frame intervals (at the configured frame rate) this frame
    /// covers: 1 normally, 2 when only every second captured frame is encoded (30 of 60 fps), so the
    /// sample timestamps keep running at real time.</param>
    void Encode(byte[] nv12, int frameSpan = 1);

    /// <summary>Asks the encoder to code the next frame as an IDR keyframe (best effort).</summary>
    void RequestKeyframe();

    /// <summary>
    /// Changes the target bitrate of the running encoder through ICodecAPI
    /// (CODECAPI_AVEncCommonMeanBitRate, plus MaxBitRate = 1.5x). Returns false if the encoder
    /// does not accept a live change; the caller then restarts the encoder at the new rate.
    /// </summary>
    bool TrySetBitrate(int bitsPerSecond);
}
