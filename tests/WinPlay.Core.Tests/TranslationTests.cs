// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using WinPlay.App.Localization;
using Xunit;

namespace WinPlay.Core.Tests;

/// <summary>Reads the app's sources and language files: every text shown must have a translation that fits it.</summary>
public class TranslationTests
{
    private static readonly string AppDir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src", "WinPlay.App"));

    // Texts that come from WinPlay.Core (device names) and are translated where they are shown.
    private static readonly string[] CoreTexts = ["Stereo Pair", "AirPlay device", "HomePod (2nd generation)"];

    private static string ThisFile([CallerFilePath] string path = "") => path;

    public static TheoryData<string> Languages()
    {
        var data = new TheoryData<string>();
        foreach (string file in Directory.GetFiles(Path.Combine(AppDir, "Languages"), "*.json"))
            data.Add(Path.GetFileNameWithoutExtension(file));
        return data;
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Every_text_is_translated_and_nothing_is_left_over(string language)
    {
        var texts = Read(language);
        var used = UsedTexts();
        Assert.True(used.Count > 100, "the sources were not found");
        Assert.Equal([], used.Except(texts.Keys).Order());
        Assert.Equal([], texts.Keys.Except(used).Order());
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Translations_keep_the_placeholders(string language)
    {
        foreach (var (english, translated) in Read(language))
        {
            Assert.False(string.IsNullOrWhiteSpace(translated), english);
            Assert.Equal(Placeholders(english), Placeholders(translated));
        }
    }

    private static Dictionary<string, string> Read(string language)
    {
        using var stream = File.OpenRead(Path.Combine(AppDir, "Languages", language + ".json"));
        return Loc.Parse(stream);
    }

    private static string[] Placeholders(string s) =>
        Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).Distinct().Order().ToArray();

    private static HashSet<string> UsedTexts()
    {
        var used = new HashSet<string>(CoreTexts);
        foreach (string file in Directory.EnumerateFiles(AppDir, "*.*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(AppDir, file);
            if (relative.StartsWith("bin", StringComparison.Ordinal) || relative.StartsWith("obj", StringComparison.Ordinal)) continue;
            string pattern = Path.GetExtension(file) switch
            {
                ".cs" => @"Loc\.(?:T|F|Key)\(\s*""((?:[^""\\]|\\.)*)""",
                ".xaml" => @"\{loc:T '((?:[^'\\]|\\.)*)'\}",
                _ => "",
            };
            if (pattern.Length == 0) continue;
            foreach (Match m in Regex.Matches(File.ReadAllText(file), pattern))
                used.Add(m.Groups[1].Value.Replace("\\'", "'"));
        }
        return used;
    }
}
