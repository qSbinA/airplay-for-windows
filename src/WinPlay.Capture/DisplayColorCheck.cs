// SPDX-License-Identifier: GPL-3.0-or-later
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace WinPlay.Capture;

/// <summary>"Match HDR colours on the TV" as the capture sees it (the app's HdrMatch setting).</summary>
public enum HdrMatchMode
{
    /// <summary>Tone-map an FP16 capture when Windows reports HDR for the display (the original behaviour).</summary>
    Auto,
    /// <summary>Always ask for the FP16 capture and map it to SDR, even when the colour space does not say HDR.</summary>
    On,
    /// <summary>Ask only for the legacy 8-bit capture. Where Windows returns FP16 anyway, it is still mapped.</summary>
    Off,
}

/// <summary>Result of <see cref="DisplayColorCheck.Run"/> for the display that is mirrored.</summary>
/// <param name="Hdr">Windows HDR is on for this display.</param>
/// <param name="ColorSpace">DXGI colour space name, e.g. RgbFullG2084NoneP2020 (HDR) or RgbFullG22NoneP709 (SDR).</param>
/// <param name="SdrWhiteNits">Windows' "SDR content brightness" in nits; null when Windows does not report it.</param>
/// <param name="Fp16Capture">The FP16 HDR capture opened (null: not tried, because HDR is off or a mirror is running).</param>
/// <param name="Error">Why the check failed, or null.</param>
public sealed record DisplayColorInfo(bool Hdr, string ColorSpace, float? SdrWhiteNits, bool? Fp16Capture, string? Error)
{
    /// <summary>True when an HDR desktop can be matched exactly: FP16 capture works and the SDR white level is known.</summary>
    public bool FullyMatched => Hdr && Fp16Capture == true && SdrWhiteNits is not null;
}

/// <summary>
/// "HDR match" check: reads what <see cref="DesktopDuplicator"/> will see for the mirrored display
/// (Windows HDR on or off, colour space, SDR white level) and, when HDR is on, briefly opens the
/// FP16 capture the tone mapping needs. Takes well under a second; nothing runs afterwards.
/// </summary>
public static class DisplayColorCheck
{
    /// <summary>SDR white assumed when Windows does not report it (Windows' default on many laptops).</summary>
    public const float FallbackSdrWhiteNits = 240f;

    /// <param name="probeCapture">Also open the FP16 capture once (skip it while a mirror is running).</param>
    public static DisplayColorInfo Run(bool probeCapture = true)
    {
        try
        {
            FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels,
                out ID3D11Device? device).CheckError();
            using (device)
            {
                using var dxgiDevice = device!.QueryInterface<IDXGIDevice>();
                using var adapter = dxgiDevice.GetAdapter();
                adapter.EnumOutputs(0, out IDXGIOutput output).CheckError();
                using (output)
                {
                    var (hdr, colorSpace) = ReadColorSpace(output);
                    float? white = hdr ? SdrWhiteLevel.GetNits(output.Description.DeviceName) : null;
                    bool? fp16 = null;
                    if (hdr && probeCapture)
                    {
                        using var output5 = output.QueryInterfaceOrNull<IDXGIOutput5>();
                        using var dup = output5 is null ? null : DesktopDuplicator.DuplicateOutput1(output5, device);
                        fp16 = dup is not null && dup.Description.ModeDescription.Format == Format.R16G16B16A16_Float;
                    }
                    return new DisplayColorInfo(hdr, colorSpace, white, fp16, null);
                }
            }
        }
        catch (Exception ex)
        {
            return new DisplayColorInfo(false, "unknown", null, null, ex.Message);
        }
    }

    /// <summary>(HDR on, colour space name) for <paramref name="output"/>.</summary>
    internal static (bool Hdr, string ColorSpace) ReadColorSpace(IDXGIOutput output)
    {
        using var output6 = output.QueryInterfaceOrNull<IDXGIOutput6>();
        if (output6 is null) return (false, "unknown");
        var cs = output6.Description1.ColorSpace;
        return (cs == ColorSpaceType.RgbFullG2084NoneP2020, cs.ToString());
    }
}
