// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace WinPlay.Capture;

/// <summary>
/// When Windows HDR is on, the desktop is composed in scRGB (linear, BT.709 primaries,
/// FP16, 1.0 = 80 nits) and SDR content sits at the user's "SDR content brightness"
/// white level. Legacy 8-bit duplication of that surface gives washed-out / wrong-contrast
/// colors. This pass takes the FP16 desktop and maps it back to the standard SDR signal
/// a TV expects: scale so SDR white = 1.0, soft-roll-off HDR highlights, clamp the wide
/// gamut into BT.709, and re-apply the sRGB transfer curve (the exact inverse of how
/// Windows linearised the SDR content), writing 8-bit BGRA for the video processor.
/// </summary>
internal sealed class HdrToSdrConverter : IDisposable
{
    private const string Shader = """
        Texture2D<float4> Src : register(t0);
        cbuffer Params : register(b0) { float Scale; float Knee; float2 Pad; };

        float4 VS(uint id : SV_VertexID) : SV_Position
        {
            float2 uv = float2((id << 1) & 2, id & 2);
            return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
        }

        float3 SrgbEncode(float3 l)
        {
            float3 lo = l * 12.92;
            float3 hi = 1.055 * pow(max(l, 0.0), 1.0 / 2.4) - 0.055;
            return l <= 0.0031308 ? lo : hi;
        }

        float4 PS(float4 pos : SV_Position) : SV_Target
        {
            float3 c = max(Src.Load(int3(pos.xy, 0)).rgb * Scale, 0.0);
            // Highlights above SDR white (HDR video/games): smooth shoulder instead of a hard clip.
            float m = max(c.r, max(c.g, c.b));
            if (m > Knee && Knee < 1.0)
            {
                float over = m - Knee;
                float room = 1.0 - Knee;
                float mapped = Knee + room * (over / (over + room));
                c *= mapped / m;
            }
            return float4(SrgbEncode(saturate(c)), 1.0);
        }
        """;

    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11PixelShader _ps;
    private readonly ID3D11Buffer _params;
    private readonly ID3D11Texture2D _hdrTexture;
    private readonly ID3D11ShaderResourceView _hdrView;
    private readonly int _width;
    private readonly int _height;
    private ID3D11Texture2D? _rtTexture;
    private ID3D11RenderTargetView? _rtView;

    /// <summary>FP16 texture the duplication frame is copied into.</summary>
    public ID3D11Texture2D HdrTexture => _hdrTexture;

    public HdrToSdrConverter(ID3D11Device device, int width, int height, float sdrWhiteNits)
    {
        _context = device.ImmediateContext;
        _width = width;
        _height = height;

        ReadOnlyMemory<byte> vsCode = Compiler.Compile(Shader, "VS", "HdrToSdr", "vs_5_0");
        ReadOnlyMemory<byte> psCode = Compiler.Compile(Shader, "PS", "HdrToSdr", "ps_5_0");
        _vs = device.CreateVertexShader(vsCode.Span);
        _ps = device.CreatePixelShader(psCode.Span);

        // scRGB 1.0 = 80 nits; SDR white sits at sdrWhiteNits.
        // Knee 1.0 = SDR content (everything up to SDR white) passes through bit-exact; only
        // HDR highlights brighter than SDR white are clipped, as on any SDR display.
        float[] p = [80f / Math.Max(80f, sdrWhiteNits), 1.0f, 0f, 0f];
        _params = device.CreateBuffer(p, BindFlags.ConstantBuffer);

        _hdrTexture = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R16G16B16A16_Float,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource,
        });
        _hdrView = device.CreateShaderResourceView(_hdrTexture);
    }

    /// <summary>Renders <see cref="HdrTexture"/> as SDR sRGB into <paramref name="dest"/> (BGRA8, render-target capable).</summary>
    public void Render(ID3D11Device device, ID3D11Texture2D dest)
    {
        if (!ReferenceEquals(_rtTexture, dest))
        {
            _rtView?.Dispose();
            _rtView = device.CreateRenderTargetView(dest);
            _rtTexture = dest;
        }
        _context.OMSetRenderTargets(_rtView!);
        _context.RSSetViewport(new Viewport(0, 0, _width, _height));
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_vs);
        _context.PSSetShader(_ps);
        _context.PSSetShaderResource(0, _hdrView);
        _context.PSSetConstantBuffer(0, _params);
        _context.Draw(3, 0);
        _context.PSSetShaderResource(0, null!);
        _context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
    }

    public void Dispose()
    {
        _rtView?.Dispose();
        _hdrView.Dispose();
        _hdrTexture.Dispose();
        _params.Dispose();
        _ps.Dispose();
        _vs.Dispose();
    }
}

/// <summary>Reads Windows' "SDR content brightness" (SDR white level) for a display.</summary>
internal static class SdrWhiteLevel
{
    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const int PathSize = 72, ModeSize = 64;

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint paths, IntPtr pathArray, ref uint modes, IntPtr modeArray, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(IntPtr packet);

    /// <summary>Returns the SDR white level in nits for the GDI device (e.g. \\.\DISPLAY1), or null.</summary>
    public static float? GetNits(string gdiDeviceName)
    {
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != 0) return null;
            IntPtr paths = Marshal.AllocHGlobal((int)(np * PathSize));
            IntPtr modes = Marshal.AllocHGlobal((int)(nm * ModeSize));
            IntPtr packet = Marshal.AllocHGlobal(128);
            try
            {
                if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return null;
                for (int i = 0; i < np; i++)
                {
                    IntPtr path = paths + i * PathSize;
                    long srcAdapter = Marshal.ReadInt64(path, 0);
                    int srcId = Marshal.ReadInt32(path, 8);
                    long tgtAdapter = Marshal.ReadInt64(path, 20);
                    int tgtId = Marshal.ReadInt32(path, 28);

                    // DISPLAYCONFIG_SOURCE_DEVICE_NAME (type 1, size 84): header + WCHAR[32]
                    WriteHeader(packet, 1, 84, srcAdapter, srcId);
                    if (DisplayConfigGetDeviceInfo(packet) != 0) continue;
                    string name = Marshal.PtrToStringUni(packet + 20) ?? "";
                    if (!string.Equals(name, gdiDeviceName, StringComparison.OrdinalIgnoreCase)) continue;

                    // DISPLAYCONFIG_SDR_WHITE_LEVEL (type 11, size 24): header + ULONG (1000 = 80 nits)
                    WriteHeader(packet, 11, 24, tgtAdapter, tgtId);
                    if (DisplayConfigGetDeviceInfo(packet) != 0) return null;
                    uint level = (uint)Marshal.ReadInt32(packet, 20);
                    return level / 1000f * 80f;
                }
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(packet);
                Marshal.FreeHGlobal(modes);
                Marshal.FreeHGlobal(paths);
            }
        }
        catch { return null; }
    }

    private static void WriteHeader(IntPtr p, int type, int size, long adapter, int id)
    {
        for (int o = 0; o < 128; o += 4) Marshal.WriteInt32(p, o, 0);
        Marshal.WriteInt32(p, 0, type);
        Marshal.WriteInt32(p, 4, size);
        Marshal.WriteInt64(p, 8, adapter);
        Marshal.WriteInt32(p, 16, id);
    }
}
