// SPDX-License-Identifier: GPL-3.0-or-later
using WinPlay.Core.Mirror;
using Xunit;

namespace WinPlay.Core.Tests;

public class ReceiverProfileTests
{
    [Theory]
    [InlineData("AppleTV14,1", ReceiverKind.AppleTV4K, 100, "Apple TV 4K")]   // 4K 3rd gen
    [InlineData("AppleTV11,1", ReceiverKind.AppleTV4K, 100, "Apple TV 4K")]   // 4K 2nd gen
    [InlineData("AppleTV6,2", ReceiverKind.AppleTV4K, 100, "Apple TV 4K")]    // 4K 1st gen
    [InlineData("AppleTV5,3", ReceiverKind.AppleTVHD, 50, "Apple TV HD")]
    [InlineData("AppleTV3,2", ReceiverKind.AppleTVLegacy, 20, "Apple TV (older)")]
    [InlineData("AppleTV2,1", ReceiverKind.AppleTVLegacy, 20, "Apple TV (older)")]
    [InlineData("SmartTV-55X", ReceiverKind.AirPlayTV, 50, "TV with AirPlay")]  // a TV with built-in AirPlay
    [InlineData(null, ReceiverKind.AirPlayTV, 50, "TV with AirPlay")]
    [InlineData("", ReceiverKind.AirPlayTV, 50, "TV with AirPlay")]
    [InlineData("AppleTV", ReceiverKind.AirPlayTV, 50, "TV with AirPlay")]
    [InlineData("AppleTVx,1", ReceiverKind.AirPlayTV, 50, "TV with AirPlay")]
    [InlineData("AppleTV11", ReceiverKind.AirPlayTV, 50, "TV with AirPlay")]
    [InlineData("AppleTV11,", ReceiverKind.AirPlayTV, 50, "TV with AirPlay")]
    [InlineData("AppleTV0,1", ReceiverKind.AirPlayTV, 50, "TV with AirPlay")]
    [InlineData("AppleTV-11,1", ReceiverKind.AirPlayTV, 50, "TV with AirPlay")]
    [InlineData("AudioAccessory5,1", ReceiverKind.AirPlayTV, 50, "TV with AirPlay")]
    [InlineData("\u0000garbage\u00ff,,", ReceiverKind.AirPlayTV, 50, "TV with AirPlay")]
    public void Recognize_MapsModelToKindCapAndLabel(string? model, ReceiverKind kind, int cap, string label)
    {
        var p = ReceiverProfile.Recognize(model, 1920, 1080);
        Assert.Equal(kind, p.Kind);
        Assert.Equal(cap, p.DeviceCapMbps);
        Assert.Equal(label, p.Label);
    }

    [Fact]
    public void Recognize_KeepsTheModelText_EmptyForNull()
    {
        Assert.Equal("AppleTV11,1", ReceiverProfile.Recognize("AppleTV11,1", 0, 0).Model);
        Assert.Equal("", ReceiverProfile.Recognize(null, 0, 0).Model);
    }

    [Fact]
    public void Recognize_ResolutionAlwaysFromTheReportedDisplay_NeverFromTheModel()
    {
        // An Apple TV 4K attached to a 1080p screen is a 1080p receiver.
        var p = ReceiverProfile.Recognize("AppleTV11,1", 1920, 1080);
        Assert.Equal((1920, 1080), (p.DisplayWidth, p.DisplayHeight));

        var tv = ReceiverProfile.Recognize("SmartTV-55X", 3840, 2160);
        Assert.Equal((3840, 2160), (tv.DisplayWidth, tv.DisplayHeight));

        var none = ReceiverProfile.Recognize("AppleTV14,1", 0, 0);
        Assert.Equal((0, 0), (none.DisplayWidth, none.DisplayHeight));

        var bad = ReceiverProfile.Recognize("AppleTV14,1", -5, -1);
        Assert.Equal((0, 0), (bad.DisplayWidth, bad.DisplayHeight));
    }

    [Fact]
    public void Recognize_IsCaseInsensitiveAndTrims()
    {
        Assert.Equal(ReceiverKind.AppleTV4K, ReceiverProfile.Recognize(" appletv11,1 ", 0, 0).Kind);
    }
}
