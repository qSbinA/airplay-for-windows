// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace WinPlay.App.Localization;

/// <summary>
/// The app's texts in the chosen language. The English text in the code is the key; a language is
/// one file, <c>Languages/&lt;code&gt;.json</c> (English to translation), built into the exe. A text
/// without a translation is shown in English. Log lines are never translated.
/// XAML uses <c>{loc:T 'English text'}</c>, code uses <see cref="T"/> and <see cref="F"/>.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public const string English = "en";
    private const string ResourcePrefix = "Languages.";
    private static IReadOnlyDictionary<string, string> _texts = new Dictionary<string, string>();

    private Loc() { }

    /// <summary>Binding source of <c>{loc:T}</c>: raises a change when the language changes.</summary>
    public static Loc Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Only there to be bound to; its change makes every <c>{loc:T}</c> read its text again.</summary>
    public int Revision { get; private set; }

    /// <summary>Codes of the languages in the app, English first.</summary>
    public static IReadOnlyList<string> Available { get; } =
        [English, .. Assembly.GetExecutingAssembly().GetManifestResourceNames()
            .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))
            .Select(n => n[ResourcePrefix.Length..^".json".Length])
            .Order(StringComparer.Ordinal)];

    /// <summary>The language's own name, e.g. "English".</summary>
    public static string NativeName(string code)
    {
        var culture = CultureInfo.GetCultureInfo(code);
        return culture.TextInfo.ToTitleCase(culture.NativeName);
    }

    /// <summary>Switches the language; null follows Windows (English when Windows' language is not in the app).</summary>
    public static void Apply(string? code)
    {
        code ??= CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        using var stream = code == English ? null
            : Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourcePrefix + code + ".json");
        _texts = stream is null ? new Dictionary<string, string>() : Parse(stream);
        Instance.Revision++;
        Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs(nameof(Revision)));
    }

    internal static Dictionary<string, string> Parse(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in doc.RootElement.EnumerateObject()) texts.Add(p.Name, p.Value.GetString() ?? p.Name);
        return texts;
    }

    /// <summary>The text in the chosen language.</summary>
    public static string T(string english) => _texts.GetValueOrDefault(english, english);

    /// <summary>Like <see cref="T"/>, with {0}, {1} and so on filled in.</summary>
    public static string F(string english, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(english), args);

    /// <summary>Marks a text that is kept in English and passed to <see cref="T"/> when it is shown.</summary>
    public static string Key(string english) => english;

    /// <summary>A monitor's name; only the stand-in "Display" / "Display 2" of a nameless one is translated.</summary>
    public static string DisplayName(string name)
    {
        const string standIn = "Display";
        if (!name.StartsWith(standIn, StringComparison.Ordinal)) return name;
        string rest = name[standIn.Length..];
        return rest.Length == 0 || int.TryParse(rest, NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out _)
            ? Loc.T("Display") + rest : name;
    }
}
