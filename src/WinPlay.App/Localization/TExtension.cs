// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;

namespace WinPlay.App.Localization;

/// <summary><c>{loc:T 'English text'}</c>: the text in the chosen language, updated when the language changes.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension(string text) : MarkupExtension
{
    [ConstructorArgument("text")]
    public string Text { get; set; } = text;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding(nameof(Loc.Revision))
        {
            Source = Loc.Instance,
            Mode = BindingMode.OneWay,
            Converter = Translate.Instance,
            ConverterParameter = Text,
        }.ProvideValue(serviceProvider);

    private sealed class Translate : IValueConverter
    {
        public static readonly Translate Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Loc.T((string)parameter);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
