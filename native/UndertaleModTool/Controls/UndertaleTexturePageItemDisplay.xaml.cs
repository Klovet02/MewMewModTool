using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace UndertaleModTool
{
    /// <summary>
    /// Logika interakcji dla klasy UndertaleTexturePageItemDisplay.xaml
    /// </summary>
    public partial class UndertaleTexturePageItemDisplay : UserControl
    {
        public static readonly DependencyProperty DisplayBorderProperty =
            DependencyProperty.Register("DisplayBorder", typeof(bool),
                typeof(UndertaleTexturePageItemDisplay),
                new FrameworkPropertyMetadata(true,
                    FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (sender, e) =>
                    {
                        var inst = sender as UndertaleTexturePageItemDisplay;
                        if (inst is null)
                            return;
                        if (e.NewValue is not bool val)
                            return;

                        if (!BindingOperations.IsDataBound(inst.RenderAreaBorder, Border.BorderThicknessProperty))
                            inst.RenderAreaBorder.BorderThickness = new Thickness(val ? 1 : 0);
                    }));
        public bool DisplayBorder
        {
            get { return (bool)GetValue(DisplayBorderProperty); }
            set { SetValue(DisplayBorderProperty, value); }
        }

        private sealed class PreviewBorderThicknessConverter : IMultiValueConverter
        {
            public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                if (values.Length != 8 || values[0] is not bool display || !display ||
                    values[1] is not double viewWidth || values[2] is not double viewHeight ||
                    values[3] is not ushort boundingWidth || values[4] is not ushort boundingHeight ||
                    values[5] is not ushort targetWidth || values[6] is not ushort targetHeight ||
                    values[7] is not StretchDirection direction ||
                    boundingWidth == 0 || boundingHeight == 0 || targetWidth == 0 || targetHeight == 0)
                    return new Thickness(0);

                double scale = Math.Min(viewWidth / boundingWidth, viewHeight / boundingHeight);
                if (direction == StretchDirection.DownOnly)
                    scale = Math.Min(1, scale);
                if (direction == StretchDirection.UpOnly)
                    scale = Math.Max(1, scale);
                double thickness = Math.Min(1, Math.Min(targetWidth, targetHeight) / 4.0);
                if (double.IsFinite(scale) && scale > 0)
                    thickness = Math.Min(thickness, 1.0 / scale);
                return new Thickness(thickness);
            }

            public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture)
                => throw new NotSupportedException();
        }

        internal void attach_adaptive_preview_border(Viewbox viewbox)
        {
            var display = this;
            var border = RenderAreaBorder;

            border.UseLayoutRounding = false;
            var binding = new MultiBinding { Mode = BindingMode.OneWay, Converter = new PreviewBorderThicknessConverter() };
            binding.Bindings.Add(new Binding(nameof(display.DisplayBorder)) { Source = display });
            binding.Bindings.Add(new Binding(nameof(viewbox.ActualWidth)) { Source = viewbox });
            binding.Bindings.Add(new Binding(nameof(viewbox.ActualHeight)) { Source = viewbox });
            foreach (string property in new[] { "BoundingWidth", "BoundingHeight", "TargetWidth", "TargetHeight" })
                binding.Bindings.Add(new Binding("DataContext." + property) { Source = display });
            binding.Bindings.Add(new Binding(nameof(viewbox.StretchDirection)) { Source = viewbox });
            BindingOperations.SetBinding(border, Border.BorderThicknessProperty, binding);
        }

        public UndertaleTexturePageItemDisplay()
        {
            InitializeComponent();
        }
    }
}
