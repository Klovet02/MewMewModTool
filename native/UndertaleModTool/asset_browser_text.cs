using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace UndertaleModTool;

public sealed class asset_browser_text : MarkupExtension
{
    public string Text { get; set; }
    public string Path { get; set; }

    public asset_browser_text()
    {
    }

    public asset_browser_text(string text) => Text = text;

    internal static string format(string text) => format(text, Settings.Instance?.rename_asset_browser == true);

    internal static string format(string text, bool rename)
    {
        if (!rename || text == null)
            return text;

        if (text.StartsWith("It's the Asset Browser!", StringComparison.Ordinal))
            text = text.Replace("UTMT", "GameMaker", StringComparison.Ordinal);

        return text.Replace("Asset Browser", "Resource Tree", StringComparison.Ordinal)
            .Replace("Browser ", "Tree ", StringComparison.Ordinal)
            .Replace("browser tab", "tree tab", StringComparison.Ordinal);
    }

    private sealed class text_converter : IValueConverter, IMultiValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            format(parameter as string, value is true);

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
            format(values[0] as string, values[1] is true);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private static readonly text_converter converter = new();

    private static Binding setting() => new(nameof(Settings.rename_asset_browser))
    {
        Source = Settings.Instance,
        Mode = BindingMode.OneWay
    };

    private static Binding binding(string text)
    {
        var binding = setting();
        binding.Converter = converter;
        binding.ConverterParameter = text;
        binding.FallbackValue = text;
        return binding;
    }

    internal static void bind(DependencyObject target, DependencyProperty property, string text)
    {
        if (text != null)
            BindingOperations.SetBinding(target, property, binding(text));
    }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (Path == null)
            return binding(Text).ProvideValue(serviceProvider);
        var multi = new MultiBinding { Converter = converter, Mode = BindingMode.OneWay };
        multi.Bindings.Add(new Binding(Path) { Mode = BindingMode.OneWay });
        multi.Bindings.Add(setting());
        return multi.ProvideValue(serviceProvider);
    }
}
