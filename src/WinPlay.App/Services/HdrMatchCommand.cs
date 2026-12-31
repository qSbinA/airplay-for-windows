// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text;
using WinPlay.App.Localization;
using WinPlay.App.Settings;
using WinPlay.Capture;

namespace WinPlay.App.Services;

/// <summary>
/// "HDR match": checks the display that is mirrored and stores the result (and optionally the
/// choice) in settings.json. Used by Settings → "Run HDR match" and, silently, by Setup:
/// <code>WinPlay.App.exe --hdr-match [auto|on|off] [--out &lt;file&gt;]</code>
/// The command runs before the single-instance check: it opens no window, does not signal or
/// touch a running copy, does not read or write the Run key, and exits at once.
/// </summary>
public static class HdrMatchCommand
{
    public const string Arg = "--hdr-match";

    /// <summary>Exit codes of <c>--hdr-match</c> (also the meaning of <see cref="Classify"/>).</summary>
    public const int HdrMatched = 0, DisplaySdr = 1, HdrWhiteUnknown = 2, HdrCaptureUnavailable = 3, CheckFailed = 4, BadArguments = 5;

    /// <summary>Runs <c>--hdr-match</c> when it is the first argument; returns the exit code, or null for a normal launch.</summary>
    public static int? TryRun(string[] args)
    {
        if (args.Length == 0 || !string.Equals(args[0], Arg, StringComparison.OrdinalIgnoreCase)) return null;
        HdrMatchMode? mode = null;
        string? outFile = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) outFile = args[++i];
            else if (mode is null && Enum.TryParse(args[i], ignoreCase: true, out HdrMatchMode m) && Enum.IsDefined(m)
                     && !int.TryParse(args[i], out _)) mode = m;
            else return BadArguments;
        }
        try
        {
            SettingsStore.Load();
            var r = DisplayColorCheck.Run(displayId: SettingsStore.Current.MirrorDisplayId);
            var settings = Store(r, mode);
            int code = Classify(r);
            if (outFile is not null) WriteReport(outFile, r, settings, code);
            return code;
        }
        catch (Exception) { return CheckFailed; }
    }

    /// <summary>Saves the check (and <paramref name="mode"/> when given) to settings.json, without re-applying settings.</summary>
    public static AppSettings Store(DisplayColorInfo r, HdrMatchMode? mode)
    {
        SettingsStore.UpdateSilently(s =>
        {
            if (mode is { } m) s.HdrMatch = m;
            s.HdrCheckedAt = DateTime.Now;
            s.HdrCheckSummary = Describe(r, mode ?? s.HdrMatch);
        });
        return SettingsStore.Current;
    }

    public static int Classify(DisplayColorInfo r) =>
        r.Error is not null ? CheckFailed
        : !r.Hdr ? DisplaySdr
        : r.Fp16Capture == false ? HdrCaptureUnavailable
        : r.SdrWhiteNits is null ? HdrWhiteUnknown
        : HdrMatched;

    /// <summary>One plain English sentence for settings.json and Setup; Settings shows it through <see cref="Localize"/>.</summary>
    public static string Describe(DisplayColorInfo r, HdrMatchMode mode)
    {
        if (r.Error is not null) return Loc.Key("Couldn't check the display.");
        if (!r.Hdr)
            return mode == HdrMatchMode.Off
                ? Loc.Key("HDR is off on this display, so nothing needs matching now.")
                : Loc.Key("HDR is off on this display, so nothing needs matching now. If you turn HDR on, colours are matched automatically.");
        if (mode == HdrMatchMode.Off) return Loc.Key("HDR is on, but matching is off, so the TV may look washed out. Choose Auto to match.");
        string white = r.SdrWhiteNits is { } n
            ? string.Format(BrightnessKnown, n.ToString("0"))
            : string.Format(BrightnessAssumed, DisplayColorCheck.FallbackSdrWhiteNits.ToString("0"));
        return r.Fp16Capture == false
            ? string.Format(HdrNotCaptured, white)
            : string.Format(HdrOk, white);
    }

    private static readonly string BrightnessKnown = Loc.Key("SDR content brightness {0} nits");
    private static readonly string BrightnessAssumed = Loc.Key("SDR content brightness unknown, {0} nits assumed");
    private static readonly string HdrNotCaptured = Loc.Key("HDR is on, but the graphics driver can't capture HDR, so the TV may look washed out. Turn HDR off in Windows display settings while you mirror. ({0})");
    private static readonly string HdrOk = Loc.Key("HDR is on. The TV gets the same colours and contrast you see ({0}).");

    /// <summary>A sentence from <see cref="Describe"/> in the chosen language.</summary>
    public static string Localize(string summary)
    {
        foreach (string pattern in new[] { HdrNotCaptured, HdrOk, BrightnessAssumed, BrightnessKnown })
        {
            int at = pattern.IndexOf("{0}", StringComparison.Ordinal);
            string before = pattern[..at], after = pattern[(at + 3)..];
            if (summary.Length >= before.Length + after.Length && summary.StartsWith(before, StringComparison.Ordinal)
                && summary.EndsWith(after, StringComparison.Ordinal))
                return Loc.F(pattern, Localize(summary[before.Length..^after.Length]));
        }
        return Loc.T(summary);
    }

    private static void WriteReport(string file, DisplayColorInfo r, AppSettings s, int code)
    {
        var sb = new StringBuilder();
        sb.Append("result=").Append(code).AppendLine();
        sb.Append("hdr=").Append(r.Hdr ? 1 : 0).AppendLine();
        sb.Append("colorspace=").AppendLine(r.ColorSpace);
        sb.Append("sdrwhite=").AppendLine(r.SdrWhiteNits?.ToString("0", CultureInfo.InvariantCulture) ?? "");
        sb.Append("fp16=").AppendLine(r.Fp16Capture switch { true => "1", false => "0", _ => "" });
        sb.Append("setting=").AppendLine(s.HdrMatch.ToString());
        sb.Append("summary=").AppendLine(s.HdrCheckSummary ?? "");
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
    }
}
