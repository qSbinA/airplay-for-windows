// SPDX-License-Identifier: GPL-3.0-or-later
namespace WinPlay.Core.Audio;

/// <summary>
/// Maps a 0–100 % volume (the panel slider, the Windows volume level) to AirPlay's dB scale
/// and back. AirPlay volume is -30 dB (quietest audible) to 0 dB (full), and -144 means mute.
/// </summary>
public static class AirPlayVolume
{
    public const double MuteDb = -144.0;

    public static double PercentToDb(double percent) =>
        percent <= 0.5 ? MuteDb : -30.0 + (Math.Clamp(percent, 0, 100) / 100.0) * 30.0;

    public static double DbToPercent(double db) =>
        db <= -30.0 ? 0 : Math.Clamp((db + 30.0) / 30.0 * 100.0, 0, 100);
}
