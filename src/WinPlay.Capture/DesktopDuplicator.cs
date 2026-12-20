// SPDX-License-Identifier: GPL-3.0-or-later
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace WinPlay.Capture;

/// <summary>
/// Captures the primary desktop via the DXGI Desktop Duplication API. GPU-composited,
/// low-overhead, and vendor-independent (Intel/AMD/NVIDIA/Qualcomm/MediaTek on Windows).
/// Each captured frame is copied on the GPU into a caller-owned texture and the DXGI
/// frame is released immediately, minimizing duplication back-pressure. One instance per
/// capture thread; not thread-safe.
///
/// HDR-aware: when Windows HDR is on, the desktop is duplicated in its native FP16 scRGB
/// form and tone-mapped back to standard SDR (see <see cref="HdrToSdrConverter"/>), so
/// the TV gets the same colors and contrast the laptop shows for SDR content.
/// </summary>
internal sealed class DesktopDuplicator : IDisposable
{
    private readonly IDXGIOutputDuplication _duplication;
    private readonly HdrToSdrConverter? _hdr;

    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public int Width { get; }
    public int Height { get; }
    public Format Format { get; }

    /// <summary>True when the desktop is duplicated as FP16 scRGB (HDR on) and tone-mapped to SDR.</summary>
    public bool IsHdrToneMapped => _hdr is not null;

    /// <summary>Human-readable description of the display mode and capture path.</summary>
    public string ModeDescription { get; }

    /// <param name="hdrMatch">The "Match HDR colours" setting: Auto tone-maps when Windows reports
    /// HDR (the original behaviour); On also asks for the FP16 desktop when the colour space does
    /// not say HDR (a display or driver that misreports it); Off asks only for the legacy 8-bit
    /// duplication. If Windows returns FP16 even then, it is still mapped (no other correct picture).</param>
    public DesktopDuplicator(HdrMatchMode hdrMatch = HdrMatchMode.Auto)
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
        // BgraSupport enables the video processor; VideoSupport enables the color-convert path.
        D3D11.D3D11CreateDevice(null, DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, levels,
            out ID3D11Device? device).CheckError();
        Device = device!;
        Context = Device.ImmediateContext;

        using var dxgiDevice = Device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        adapter.EnumOutputs(0, out IDXGIOutput output).CheckError();
        using (output)
        {
            var desc = output.Description;
            Width = desc.DesktopCoordinates.Right - desc.DesktopCoordinates.Left;
            Height = desc.DesktopCoordinates.Bottom - desc.DesktopCoordinates.Top;

            var (hdr, colorSpace) = DisplayColorCheck.ReadColorSpace(output);
            float? measuredWhite = hdr ? SdrWhiteLevel.GetNits(desc.DeviceName) : null;
            float sdrWhite = hdr ? measuredWhite ?? DisplayColorCheck.FallbackSdrWhiteNits : 80f;

            IDXGIOutputDuplication? dup = null;
            bool askFp16 = hdrMatch == HdrMatchMode.On || (hdr && hdrMatch == HdrMatchMode.Auto);
            if (askFp16)
            {
                // Ask for the FP16 scRGB desktop (needs Per-Monitor-V2 DPI awareness, which the app has).
                using var output5 = output.QueryInterfaceOrNull<IDXGIOutput5>();
                if (output5 is not null)
                {
                    dup = DuplicateOutput1(output5, Device);
                }
            }
            if (dup is null)
            {
                using var output1 = output.QueryInterface<IDXGIOutput1>();
                dup = output1.DuplicateOutput(Device);
            }
            _duplication = dup;

            Format captured = _duplication.Description.ModeDescription.Format;
            // An SDR desktop duplicated as FP16 (HDR match On) is scRGB with white = 1.0 = 80 nits.
            if (captured == Format.R16G16B16A16_Float)
                _hdr = new HdrToSdrConverter(Device, Width, Height, sdrWhite);

            // Off asks only for the legacy duplication, but on some PCs (seen on an AMD laptop)
            // Windows still returns the FP16 desktop. Converting that is the only
            // correct picture, so it is still mapped, and the log says so.
            string match = hdrMatch == HdrMatchMode.Off && captured == Format.R16G16B16A16_Float
                ? "HDR match Off, but Windows returned FP16 anyway"
                : $"HDR match {hdrMatch}";
            ModeDescription = hdr
                ? $"display HDR on ({colorSpace}), SDR white {sdrWhite:F0} nits{(measuredWhite is null ? " (unknown, assumed)" : "")}, capture {captured}, {match}" +
                  (_hdr is not null ? " → tone-mapped to SDR BT.709"
                   : hdrMatch == HdrMatchMode.Off ? " (legacy 8-bit path: HDR match off)" : " (legacy 8-bit path: FP16 capture unavailable)")
                : $"display SDR ({colorSpace}), capture {captured}, {match}" + (_hdr is not null ? " → FP16 mapped to SDR BT.709" : "");
        }
        Format = Format.B8G8R8A8_UNorm;
    }

    /// <summary>
    /// IDXGIOutput5::DuplicateOutput1 called through the COM vtable. Vortice 3.6.2's
    /// generated wrapper omits the ppOutputDuplication out-parameter, so Windows writes the
    /// result through a garbage pointer (access violation). Slot 26 = IUnknown(3) +
    /// IDXGIObject(4) + IDXGIOutput(12) + IDXGIOutput1(4) + IDXGIOutput2(1) + 3(1) + 4(1).
    /// </summary>
    internal static unsafe IDXGIOutputDuplication? DuplicateOutput1(IDXGIOutput5 output5, ID3D11Device device)
    {
        Format* formats = stackalloc Format[2] { Format.R16G16B16A16_Float, Format.B8G8R8A8_UNorm };
        IntPtr result = IntPtr.Zero;
        void** vtbl = *(void***)output5.NativePointer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, Format*, IntPtr*, int>)vtbl[26];
        int hr = fn(output5.NativePointer, device.NativePointer, 0u, 2u, formats, &result);
        return hr >= 0 && result != IntPtr.Zero ? new IDXGIOutputDuplication(result) : null;
    }

    /// <summary>Creates a texture matching the desktop, suitable as a video-processor input.</summary>
    public ID3D11Texture2D CreateBgraTexture() => Device.CreateTexture2D(new Texture2DDescription
    {
        Width = (uint)Width,
        Height = (uint)Height,
        MipLevels = 1,
        ArraySize = 1,
        Format = Format,
        SampleDescription = new SampleDescription(1, 0),
        Usage = ResourceUsage.Default,
        BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
        CPUAccessFlags = CpuAccessFlags.None,
        MiscFlags = ResourceOptionFlags.None,
    });

    /// <summary>
    /// Copies the next desktop frame into <paramref name="dest"/> (BGRA8) on the GPU and
    /// releases the DXGI frame. Returns false if no new frame arrived within the timeout
    /// (screen unchanged) so the caller can re-encode the previous frame.
    /// </summary>
    public bool TryCaptureInto(ID3D11Texture2D dest, int timeoutMs)
    {
        Result acquire = _duplication.AcquireNextFrame((uint)timeoutMs, out OutduplFrameInfo _, out IDXGIResource? resource);
        if (acquire == Vortice.DXGI.ResultCode.WaitTimeout)
        {
            resource?.Dispose();
            return false;
        }
        acquire.CheckError();
        try
        {
            using var texture = resource!.QueryInterface<ID3D11Texture2D>();
            if (_hdr is not null)
            {
                Context.CopyResource(_hdr.HdrTexture, texture);
            }
            else
            {
                Context.CopyResource(dest, texture);
                return true;
            }
        }
        finally
        {
            resource!.Dispose();
            _duplication.ReleaseFrame();
        }
        _hdr.Render(Device, dest);
        return true;
    }

    public void Dispose()
    {
        _hdr?.Dispose();
        _duplication.Dispose();
        Context.Dispose();
        Device.Dispose();
    }
}
