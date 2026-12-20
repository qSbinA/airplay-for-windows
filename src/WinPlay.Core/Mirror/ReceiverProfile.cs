// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;

namespace WinPlay.Core.Mirror;

/// <summary>What kind of AirPlay receiver a mirror session is talking to.</summary>
public enum ReceiverKind
{
    /// <summary>A TV (or other non-Apple device) with AirPlay built in.</summary>
    AirPlayTV,
    /// <summary>Apple TV 4K (any generation, model AppleTV6,x and later).</summary>
    AppleTV4K,
    /// <summary>Apple TV HD (AppleTV5,x).</summary>
    AppleTVHD,
    /// <summary>Apple TV 3rd generation and older (AppleTV2,x .. AppleTV3,x).</summary>
    AppleTVLegacy,
}

/// <summary>
/// The receiver as recognised at connect time from its <c>GET /info</c> model and its
/// reported display size. <see cref="DeviceCapMbps"/> is the highest video bitrate the
/// device class is trusted to decode: an Apple TV 4K takes 100 Mbps, an Apple TV HD and a
/// TV with built-in AirPlay 50 Mbps (H.264 level 4.2 Main), older Apple TVs 20 Mbps.
/// The resolution always comes from the reported display, never from the model.
/// </summary>
public sealed record ReceiverProfile(ReceiverKind Kind, string Model, int DisplayWidth, int DisplayHeight, int DeviceCapMbps, string Label)
{
    private const string AppleTvPrefix = "AppleTV";

    public static ReceiverProfile Recognize(string? model, int displayWidth, int displayHeight)
    {
        string m = model?.Trim() ?? "";
        int w = Math.Max(0, displayWidth), h = Math.Max(0, displayHeight);
        ReceiverKind kind = AppleTvMajor(m) switch
        {
            >= 6 => ReceiverKind.AppleTV4K,
            5 => ReceiverKind.AppleTVHD,
            > 0 => ReceiverKind.AppleTVLegacy,
            _ => ReceiverKind.AirPlayTV,
        };
        (int cap, string label) = kind switch
        {
            ReceiverKind.AppleTV4K => (100, "Apple TV 4K"),
            ReceiverKind.AppleTVHD => (50, "Apple TV HD"),
            ReceiverKind.AppleTVLegacy => (20, "Apple TV (older)"),
            _ => (50, "TV with AirPlay"),
        };
        return new ReceiverProfile(kind, m, w, h, cap, label);
    }

    /// <summary>Major number of an "AppleTV&lt;major&gt;,&lt;minor&gt;" model, or 0 if it is not one.</summary>
    private static int AppleTvMajor(string model)
    {
        if (!model.StartsWith(AppleTvPrefix, StringComparison.OrdinalIgnoreCase)) return 0;
        string rest = model[AppleTvPrefix.Length..];
        int comma = rest.IndexOf(',');
        if (comma <= 0) return 0;
        return int.TryParse(rest[..comma], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            && int.TryParse(rest[(comma + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out _)
            && major > 0
            ? major
            : 0;
    }
}
