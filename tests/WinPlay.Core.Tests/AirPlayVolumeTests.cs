// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using WinPlay.Core.Audio;
using WinPlay.Core.Mirror;
using Xunit;

namespace WinPlay.Core.Tests;

public class AirPlayVolumeTests
{
    [Theory]
    [InlineData(0, -144.0)]
    [InlineData(0.4, -144.0)]   // the slider's bottom is mute
    [InlineData(25, -22.5)]     // the default starting volume
    [InlineData(50, -15.0)]
    [InlineData(100, 0.0)]
    [InlineData(150, 0.0)]      // clamped
    public void PercentToDb(double percent, double db) =>
        Assert.Equal(db, AirPlayVolume.PercentToDb(percent), 6);

    [Theory]
    [InlineData(-144.0, 0)]
    [InlineData(-30.0, 0)]
    [InlineData(-22.5, 25)]
    [InlineData(0.0, 100)]
    public void DbToPercent(double db, double percent) =>
        Assert.Equal(percent, AirPlayVolume.DbToPercent(db), 6);

    [Theory]
    [InlineData(10)]
    [InlineData(25)]
    [InlineData(73)]
    public void RoundTrips(double percent) =>
        Assert.Equal(percent, AirPlayVolume.DbToPercent(AirPlayVolume.PercentToDb(percent)), 6);

    [Fact]
    public void MirrorVolumeBodyIsInvariantAndClamped()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // A decimal-comma culture must not leak into the RTSP body ("volume: -22,5").
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("volume: -22.500000\r\n", MirrorSession.FormatVolume(-22.5));
            Assert.Equal("volume: -144.000000\r\n", MirrorSession.FormatVolume(-500));
            Assert.Equal("volume: 0.000000\r\n", MirrorSession.FormatVolume(6));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}
