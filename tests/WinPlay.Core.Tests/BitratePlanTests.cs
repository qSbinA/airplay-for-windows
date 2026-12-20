// SPDX-License-Identifier: GPL-3.0-or-later
using WinPlay.Core.Mirror;
using Xunit;

namespace WinPlay.Core.Tests;

public class BitratePlanTests
{
    private static readonly ReceiverProfile Tv = ReceiverProfile.Recognize("SmartTV-55X", 1920, 1080);
    private static readonly ReceiverProfile AppleTv4K = ReceiverProfile.Recognize("AppleTV11,1", 3840, 2160);
    private static readonly ReceiverProfile AppleTvLegacy = ReceiverProfile.Recognize("AppleTV3,2", 1920, 1080);

    private static readonly LinkInfo FastWifi = new(LinkKind.WiFi, 1200, 90);
    private static readonly LinkInfo Unknown = new(LinkKind.Unknown, 0, 0);

    private static BitratePlan Plan(BitrateMode mode, bool ultra, ReceiverProfile rx, LinkInfo link,
        int? lastGood = null, int w = 1728, int h = 1080, int fps = 60) =>
        BitratePlan.Compute(new BitratePlanInput(w, h, fps, mode, ultra, rx, link, lastGood));

    private static void AssertRange(BitratePlan p, BitrateMode mode, bool adaptive, int min, int max, int start)
    {
        Assert.Equal(mode, p.Mode);
        Assert.Equal(adaptive, p.Adaptive);
        Assert.Equal(min, p.MinMbps);
        Assert.Equal(max, p.MaxMbps);
        Assert.Equal(start, p.StartMbps);
        Assert.False(string.IsNullOrWhiteSpace(p.Summary));
        Assert.DoesNotContain('\n', p.Summary);
    }

    [Fact]
    public void AirPlayTv_1728x1080at60_On1200MbpsWifi_AutoIs6To25_Start11()
    {
        var p = Plan(BitrateMode.Auto, ultra: false, Tv, FastWifi);
        AssertRange(p, BitrateMode.Auto, true, 6, 25, 11);
        Assert.Equal(300, p.NetworkCapMbps);
        Assert.Equal(50, p.CeilingMbps);
    }

    // Every mode x Ultra on/off on a TV with AirPlay (C = 50) over fast Wi-Fi.
    [Theory]
    [InlineData(BitrateMode.Auto, false, BitrateMode.Auto, true, 6, 25, 11)]
    [InlineData(BitrateMode.Auto, true, BitrateMode.Auto, true, 6, 50, 11)]
    [InlineData(BitrateMode.Ultra, true, BitrateMode.Ultra, true, 25, 50, 40)]
    [InlineData(BitrateMode.Ultra, false, BitrateMode.Auto, true, 6, 25, 11)]  // Ultra without the setting runs as Auto
    [InlineData(BitrateMode.High, false, BitrateMode.High, false, 25, 25, 25)]
    [InlineData(BitrateMode.High, true, BitrateMode.High, false, 25, 25, 25)]
    [InlineData(BitrateMode.Balanced, false, BitrateMode.Balanced, false, 12, 12, 12)]
    [InlineData(BitrateMode.Balanced, true, BitrateMode.Balanced, false, 12, 12, 12)]
    [InlineData(BitrateMode.DataSaver, false, BitrateMode.DataSaver, false, 6, 6, 6)]
    [InlineData(BitrateMode.DataSaver, true, BitrateMode.DataSaver, false, 6, 6, 6)]
    public void EveryMode_OnAnAirPlayTv(BitrateMode mode, bool ultra, BitrateMode effective, bool adaptive, int min, int max, int start)
    {
        var p = Plan(mode, ultra, Tv, FastWifi);
        AssertRange(p, effective, adaptive, min, max, start);
        Assert.Equal(50, p.CeilingMbps);
    }

    // Every mode x Ultra on/off on an Apple TV 4K (C = 100) with a 4K encode (estimate 50).
    [Theory]
    [InlineData(BitrateMode.Auto, false, BitrateMode.Auto, true, 6, 25, 25)]
    [InlineData(BitrateMode.Auto, true, BitrateMode.Auto, true, 6, 100, 50)]
    [InlineData(BitrateMode.Ultra, true, BitrateMode.Ultra, true, 25, 100, 80)]
    [InlineData(BitrateMode.Ultra, false, BitrateMode.Auto, true, 6, 25, 25)]
    [InlineData(BitrateMode.High, true, BitrateMode.High, false, 25, 25, 25)]
    [InlineData(BitrateMode.Balanced, true, BitrateMode.Balanced, false, 12, 12, 12)]
    [InlineData(BitrateMode.DataSaver, true, BitrateMode.DataSaver, false, 6, 6, 6)]
    public void EveryMode_OnAnAppleTv4K_Ethernet(BitrateMode mode, bool ultra, BitrateMode effective, bool adaptive, int min, int max, int start)
    {
        var p = Plan(mode, ultra, AppleTv4K, new LinkInfo(LinkKind.Ethernet, 1000, 0), w: 3840, h: 2160);
        AssertRange(p, effective, adaptive, min, max, start);
        Assert.Equal(500, p.NetworkCapMbps);
        Assert.Equal(100, p.CeilingMbps);
    }

    [Theory]
    [InlineData(866, 80, 217)]   // 0.25 x 866 = 216.5 -> 217
    [InlineData(200, 50, 50)]    // 50 % is not weak
    [InlineData(200, 49, 25)]    // weak signal halves it
    [InlineData(200, 1, 25)]
    [InlineData(200, 0, 50)]     // 0 = signal unknown, not weak
    [InlineData(0, 90, 0)]       // rate unknown -> no network cap
    public void WifiCap_QuarterOfTxRate_HalvedOnWeakSignal(int rate, int signal, int cap)
    {
        var p = Plan(BitrateMode.Auto, true, AppleTv4K, new LinkInfo(LinkKind.WiFi, rate, signal));
        Assert.Equal(cap, p.NetworkCapMbps);
        Assert.Equal(cap > 0 ? Math.Min(100, cap) : 100, p.CeilingMbps);
    }

    [Theory]
    [InlineData(1000, 500, 100)]
    [InlineData(100, 50, 50)]
    [InlineData(10, 5, 6)]       // the ceiling never goes below 6
    [InlineData(0, 0, 100)]      // speed unknown -> no network cap
    public void EthernetCap_HalfTheLinkSpeed(int speed, int cap, int ceiling)
    {
        var p = Plan(BitrateMode.Auto, true, AppleTv4K, new LinkInfo(LinkKind.Ethernet, speed, 0));
        Assert.Equal(cap, p.NetworkCapMbps);
        Assert.Equal(ceiling, p.CeilingMbps);
    }

    [Fact]
    public void UnknownLink_NoNetworkCap_CeilingIsTheDeviceCap()
    {
        Assert.Equal(0, Plan(BitrateMode.Auto, true, AppleTv4K, Unknown).NetworkCapMbps);
        Assert.Equal(100, Plan(BitrateMode.Auto, true, AppleTv4K, Unknown).CeilingMbps);
        Assert.Equal(50, Plan(BitrateMode.Auto, true, Tv, Unknown).CeilingMbps);
        Assert.Equal(20, Plan(BitrateMode.Auto, true, AppleTvLegacy, Unknown).CeilingMbps);
        // Even a reported rate on an unknown adapter kind is ignored.
        Assert.Equal(0, Plan(BitrateMode.Auto, true, AppleTv4K, new LinkInfo(LinkKind.Unknown, 100, 0)).NetworkCapMbps);
    }

    [Fact]
    public void WeakSignal_PullsAnAppleTv4KDownToExactly25_UltraStillRuns()
    {
        var p = Plan(BitrateMode.Ultra, true, AppleTv4K, new LinkInfo(LinkKind.WiFi, 200, 40));
        Assert.Equal(25, p.CeilingMbps);
        AssertRange(p, BitrateMode.Ultra, true, 25, 25, 25); // 0.8 x 25 = 20, clamped up to the Ultra floor
    }

    [Fact]
    public void UltraWithCeilingBelow25_RunsAsAuto_AndSaysSo()
    {
        var weak = new LinkInfo(LinkKind.WiFi, 72, 30); // 18 Mbps, halved -> 9
        var p = Plan(BitrateMode.Ultra, true, AppleTv4K, weak);
        Assert.Equal(9, p.CeilingMbps);
        AssertRange(p, BitrateMode.Auto, true, 6, 9, 9); // estimate 11 clamped to C
        Assert.Contains("Ultra", p.Summary);

        var legacy = Plan(BitrateMode.Ultra, true, AppleTvLegacy, FastWifi);
        AssertRange(legacy, BitrateMode.Auto, true, 6, 20, 11);
    }

    [Fact]
    public void UltraNotEnabled_SummaryExplainsTheFallback()
    {
        var p = Plan(BitrateMode.Ultra, false, Tv, FastWifi);
        Assert.Equal(BitrateMode.Auto, p.Mode);
        Assert.Contains("not enabled", p.Summary);
    }

    [Theory]
    [InlineData(BitrateMode.High, 18)]
    [InlineData(BitrateMode.Balanced, 12)]
    [InlineData(BitrateMode.DataSaver, 6)]
    public void FixedPresets_HeldAtTheCeiling_WhenAboveIt(BitrateMode mode, int expected)
    {
        var p = Plan(mode, false, Tv, new LinkInfo(LinkKind.WiFi, 72, 80)); // C = 18
        Assert.Equal(18, p.CeilingMbps);
        AssertRange(p, mode, false, expected, expected, expected);
        if (mode == BitrateMode.High) Assert.Contains("held", p.Summary);
        else Assert.DoesNotContain("held", p.Summary);
    }

    [Fact]
    public void FixedPresets_IgnoreLastGood()
    {
        AssertRange(Plan(BitrateMode.Balanced, true, Tv, FastWifi, lastGood: 40), BitrateMode.Balanced, false, 12, 12, 12);
    }

    [Theory]
    [InlineData(BitrateMode.Auto, false, 40, 25)]  // above the Auto range -> 25
    [InlineData(BitrateMode.Auto, true, 40, 40)]
    [InlineData(BitrateMode.Auto, true, 90, 50)]   // above C -> C
    [InlineData(BitrateMode.Auto, true, 3, 6)]     // below the floor -> 6
    [InlineData(BitrateMode.Auto, false, 9, 9)]    // lastGood wins over the estimate (11)
    [InlineData(BitrateMode.Ultra, true, 10, 25)]  // below the Ultra floor -> 25
    [InlineData(BitrateMode.Ultra, true, 30, 30)]  // lastGood wins over 0.8 x C (40)
    [InlineData(BitrateMode.Ultra, true, 90, 50)]
    public void LastGood_IsTheStart_ClampedIntoTheRange(BitrateMode mode, bool ultra, int lastGood, int start)
    {
        var p = Plan(mode, ultra, Tv, FastWifi, lastGood);
        Assert.Equal(start, p.StartMbps);
        Assert.Contains("last good", p.Summary);
    }

    [Fact]
    public void Estimate_UsesTheEncoderFormula_ClampedIntoTheRange()
    {
        Assert.Equal(11, BitratePlan.Estimate(1728, 1080, 60));
        Assert.Equal(50, BitratePlan.Estimate(3840, 2160, 60));
        Assert.Equal(6, BitratePlan.Estimate(1920, 1080, 30));   // 6.22
        Assert.Equal(0, BitratePlan.Estimate(0, 0, 60));
        // A tiny encode starts at the floor.
        Assert.Equal(6, Plan(BitrateMode.Auto, false, Tv, FastWifi, w: 640, h: 360, fps: 30).StartMbps);
    }

    [Fact]
    public void Constants_MatchTheDesign()
    {
        Assert.Equal(6, BitratePlan.AutoFloorMbps);
        Assert.Equal(25, BitratePlan.UltraFloorMbps);
        Assert.Equal(25, BitratePlan.AutoMaxWithoutUltraMbps);
    }
}
