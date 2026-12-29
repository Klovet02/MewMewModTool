using System;
using System.Globalization;
using System.Windows.Data;

namespace UndertaleModTool;

public sealed class GmlDisplayNameConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        string name = values.Length > 0 ? values[0] as string ?? "" : "";
        return GmlResourceNames.Display(name, values.Length > 1 && values[1] is true, values.Length > 2 && values[2] is true);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();

    internal static MultiBinding GmlNameBinding(Binding name)
    {
        var binding = new MultiBinding { Converter = new GmlDisplayNameConverter(), Mode = BindingMode.OneWay };
        binding.Bindings.Add(name);
        binding.Bindings.Add(new Binding(nameof(Settings.HideGmlPrefixes)) { Source = Settings.Instance });
        return binding;
    }
}
