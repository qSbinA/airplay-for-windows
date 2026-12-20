// SPDX-License-Identifier: GPL-3.0-or-later
namespace WinPlay.Core.Mirror;

/// <summary>Kind of network adapter that routes to the receiver.</summary>
public enum LinkKind { Unknown, WiFi, Ethernet }

/// <summary>The link to the receiver as probed at connect time.</summary>
/// <param name="Kind">Adapter kind.</param>
/// <param name="RateMbps">Wi-Fi transmit rate or Ethernet link speed in Mbps (0 = unknown).</param>
/// <param name="SignalPercent">Wi-Fi signal quality 1..100 (0 = unknown or not Wi-Fi).</param>
public readonly record struct LinkInfo(LinkKind Kind, int RateMbps, int SignalPercent);

/// <summary>
/// Mirroring quality choice. Ultra is appended last and only offered when the Ultra setting
/// is on. Auto, and Ultra, are adaptive; the other three are fixed bitrates.
/// </summary>
public enum BitrateMode { Auto, High, Balanced, DataSaver, Ultra }

/// <summary>Everything <see cref="BitratePlan.Compute"/> needs, gathered at connect time.</summary>
/// <param name="EncodeWidth">Negotiated encode width in pixels.</param>
/// <param name="EncodeHeight">Negotiated encode height in pixels.</param>
/// <param name="Fps">Configured frame rate.</param>
/// <param name="Mode">Quality the user picked.</param>
/// <param name="UltraEnabled">The Ultra setting; without it Ultra is treated as Auto and Auto stays at or below 25 Mbps.</param>
/// <param name="Receiver">Recognised receiver (device cap).</param>
/// <param name="Link">Probed link to the receiver (network cap).</param>
/// <param name="LastGoodMbps">Highest bitrate that stayed clean on this receiver last time, if any.</param>
public readonly record struct BitratePlanInput(int EncodeWidth, int EncodeHeight, int Fps, BitrateMode Mode, bool UltraEnabled,
    ReceiverProfile Receiver, LinkInfo Link, int? LastGoodMbps);

/// <summary>
/// The bitrate range for one mirror session, decided once at connect time:
/// ceiling C = min(device cap, network cap), at least 6 Mbps; Auto runs in [6, min(25, C)]
/// (or [6, C] with Ultra on), Ultra in [25, C]; High/Balanced/Data saver are fixed at
/// 25/12/6 Mbps, held at C when above it.
/// </summary>
/// <param name="Mode">Effective mode (Ultra falls back to Auto when C &lt; 25 or Ultra is not enabled).</param>
/// <param name="Adaptive">True when the live loop may move the bitrate.</param>
/// <param name="MinMbps">Lowest bitrate the live loop may use.</param>
/// <param name="MaxMbps">Highest bitrate the live loop may use.</param>
/// <param name="CeilingMbps">C: min(device cap, network cap), at least <see cref="AutoFloorMbps"/>.</param>
/// <param name="StartMbps">Bitrate the encoder starts at.</param>
/// <param name="NetworkCapMbps">Cap derived from the link (0 = no network cap, link unknown).</param>
/// <param name="Summary">One log line describing the decision.</param>
public sealed record BitratePlan(BitrateMode Mode, bool Adaptive, int MinMbps, int MaxMbps, int CeilingMbps, int StartMbps,
    int NetworkCapMbps, string Summary)
{
    public const int AutoFloorMbps = 6, UltraFloorMbps = 25, AutoMaxWithoutUltraMbps = 25;

    private const int HighMbps = 25, BalancedMbps = 12, DataSaverMbps = 6;
    private const int WeakSignalPercent = 50;

    public static BitratePlan Compute(BitratePlanInput input)
    {
        int deviceCap = Math.Max(AutoFloorMbps, input.Receiver.DeviceCapMbps);
        int networkCap = NetworkCap(input.Link);
        int ceiling = Math.Max(AutoFloorMbps, networkCap > 0 ? Math.Min(deviceCap, networkCap) : deviceCap);

        string why = $"receiver {input.Receiver.Label} ({Display(input.Receiver.Model)}) cap {deviceCap}, "
            + $"link {LinkText(input.Link)} cap {(networkCap > 0 ? networkCap.ToString() : "none")}, C {ceiling}";
        string note = "";

        BitrateMode mode = input.Mode;
        if (mode == BitrateMode.Ultra && !input.UltraEnabled)
        {
            mode = BitrateMode.Auto;
            note = "; Ultra is not enabled, running Auto";
        }
        else if (mode == BitrateMode.Ultra && ceiling < UltraFloorMbps)
        {
            mode = BitrateMode.Auto;
            note = $"; Ultra needs C >= {UltraFloorMbps}, running Auto";
        }

        int? fixedMbps = mode switch
        {
            BitrateMode.High => HighMbps,
            BitrateMode.Balanced => BalancedMbps,
            BitrateMode.DataSaver => DataSaverMbps,
            _ => null,
        };
        if (fixedMbps is int preset)
        {
            int rate = Math.Min(preset, ceiling);
            if (rate < preset) note += $"; {Name(mode)} {preset} held at C {ceiling}";
            return new BitratePlan(mode, false, rate, rate, ceiling, rate, networkCap,
                $"bitrate plan: {Name(mode)} fixed {rate} Mbps ({why}){note}");
        }

        int min, max, start;
        string startFrom;
        if (mode == BitrateMode.Ultra)
        {
            min = UltraFloorMbps;
            max = ceiling;
            start = input.LastGoodMbps ?? RoundMbps(0.8 * ceiling);
            startFrom = input.LastGoodMbps is not null ? "last good" : "0.8 x C";
        }
        else
        {
            min = AutoFloorMbps;
            max = input.UltraEnabled ? ceiling : Math.Min(AutoMaxWithoutUltraMbps, ceiling);
            start = input.LastGoodMbps ?? Estimate(input.EncodeWidth, input.EncodeHeight, input.Fps);
            startFrom = input.LastGoodMbps is not null ? "last good" : "estimate";
        }
        start = Math.Clamp(Math.Min(start, ceiling), min, max);

        return new BitratePlan(mode, true, min, max, ceiling, start, networkCap,
            $"bitrate plan: {Name(mode)} adaptive {min}-{max} Mbps, start {start} ({startFrom}), "
            + $"{input.EncodeWidth}x{input.EncodeHeight}@{input.Fps} ({why}){note}");
    }

    /// <summary>~0.10 bits per pixel per frame, in whole Mbps (same formula as the encoder's auto bitrate).</summary>
    internal static int Estimate(int width, int height, int fps) =>
        RoundMbps(Math.Max(0, width) * (double)Math.Max(0, height) * Math.Max(0, fps) * 0.10 / 1e6);

    /// <summary>Wi-Fi: a quarter of the transmit rate, halved on a weak signal. Ethernet: half the link speed.</summary>
    internal static int NetworkCap(LinkInfo link)
    {
        if (link.RateMbps <= 0) return 0;
        return link.Kind switch
        {
            LinkKind.WiFi => RoundMbps(0.25 * link.RateMbps
                * (link.SignalPercent > 0 && link.SignalPercent < WeakSignalPercent ? 0.5 : 1.0)),
            LinkKind.Ethernet => RoundMbps(0.5 * link.RateMbps),
            _ => 0,
        };
    }

    internal static int RoundMbps(double mbps) => (int)Math.Round(mbps, MidpointRounding.AwayFromZero);

    internal static string Name(BitrateMode mode) => mode switch
    {
        BitrateMode.DataSaver => "Data saver",
        _ => mode.ToString(),
    };

    private static string Display(string model) => model.Length > 0 ? model : "no model";

    private static string LinkText(LinkInfo link) => link.Kind switch
    {
        LinkKind.WiFi => $"Wi-Fi {(link.RateMbps > 0 ? $"{link.RateMbps} Mbps" : "rate unknown")}"
            + (link.SignalPercent > 0 ? $" signal {link.SignalPercent}%" : ""),
        LinkKind.Ethernet => $"Ethernet {(link.RateMbps > 0 ? $"{link.RateMbps} Mbps" : "speed unknown")}",
        _ => "unknown",
    };
}
