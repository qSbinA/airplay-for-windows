// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;

namespace WinPlay.Capture;

/// <summary>
/// Minimal ICodecAPI access for Media Foundation encoder MFTs (Vortice 3.6.2 does not wrap
/// ICodecAPI). Used to set a real keyframe interval, to force a keyframe on demand and to
/// change the bitrate of a running encoder (adaptive bitrate).
/// </summary>
internal static class CodecApi
{
    private static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

    /// <summary>CODECAPI_AVEncMPVGOPSize: frames between keyframes (VT_UI4).</summary>
    public static readonly Guid GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");

    /// <summary>CODECAPI_AVEncVideoForceKeyFrame: next input frame is coded as an IDR (VT_UI4 1).</summary>
    public static readonly Guid ForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");

    /// <summary>CODECAPI_AVEncCommonMeanBitRate: target average bitrate in bits/s (VT_UI4); can change mid-stream.</summary>
    public static readonly Guid MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");

    /// <summary>CODECAPI_AVEncCommonMaxBitRate: peak bitrate in bits/s (VT_UI4).</summary>
    public static readonly Guid MaxBitRate = new("9651eae4-39b9-4ebf-85ef-d7f444ec7465");

    /// <summary>CODECAPI_AVEncCommonRateControlMode (VT_UI4): 0 = CBR, 1 = peak-constrained VBR, 2 = unconstrained VBR.</summary>
    public static readonly Guid RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");

    private const ushort VT_UI4 = 19;

    /// <summary>ICodecAPI::SetValue(api, VT_UI4 value) on the given MFT. Returns false if unsupported.</summary>
    public static unsafe bool SetUInt32(IntPtr transform, Guid api, uint value)
    {
        Guid iid = IID_ICodecAPI;
        if (Marshal.QueryInterface(transform, ref iid, out IntPtr codec) < 0 || codec == IntPtr.Zero)
            return false;
        try
        {
            byte* variant = stackalloc byte[24]; // VARIANT on x64/ARM64
            new Span<byte>(variant, 24).Clear();
            *(ushort*)variant = VT_UI4;
            *(uint*)(variant + 8) = value;
            // ICodecAPI vtable: IUnknown(0-2), IsSupported 3, IsModifiable 4, GetParameterRange 5,
            // GetParameterValues 6, GetDefaultValue 7, GetValue 8, SetValue 9.
            void** vtbl = *(void***)codec;
            var setValue = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, void*, int>)vtbl[9];
            return setValue(codec, &api, variant) >= 0;
        }
        finally
        {
            Marshal.Release(codec);
        }
    }
}
