using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using UndertaleModLib;
using UndertaleModLib.Models;
using GameObject = UndertaleModLib.Models.UndertaleRoom.GameObject;
using SpriteInstance = UndertaleModLib.Models.UndertaleRoom.SpriteInstance;

namespace UndertaleModTool;

internal sealed partial class RoomInstanceAppearance
{
    internal sealed class RevisionState : INotifyPropertyChanged
    {
        public int Version { get; private set; }
        public bool Enabled => Settings.Instance.PreviewCreationCode;
        public event PropertyChangedEventHandler PropertyChanged;
        internal void advance()
        {
            Version++;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Version)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Enabled)));
        }
    }

    internal static readonly RevisionState Revision = new();
    private static readonly ConditionalWeakTable<UndertaleData, RoomInstanceAppearance> appearances = new();
    private static readonly ConditionalWeakTable<BitmapSource, Dictionary<uint, BitmapSource>> Tints = new();
    private static readonly DependencyProperty PlaybackFrameOffsetProperty = DependencyProperty.RegisterAttached(
        "PlaybackFrameOffset", typeof(int), typeof(RoomInstanceAppearance), new PropertyMetadata(0));

    internal static void set_enabled(bool enabled)
    {
        if (Revision.Enabled == enabled)
            return;
        Settings.Instance.PreviewCreationCode = enabled;
        Settings.Save();
        Revision.advance();
    }

    private static Appearance find(GameObject instance, int frameOffset = 0)
    {
        var data = (Application.Current?.MainWindow as MainWindow)?.Data;
        return for_data(data).find(instance, Revision.Enabled, frameOffset);
    }

    internal static RoomInstanceAppearance for_data(UndertaleData data)
    {
        RoomInstanceAppearance create(UndertaleData project) => new(project,
            expression => UndertaleCodeEditor.find_static_color(expression, out Color tint)
                ? (uint)(tint.R | tint.G << 8 | tint.B << 16) : null);
        return data == null ? create(null) : appearances.GetValue(data, create);
    }

    internal static UndertaleSprite find_sprite_tex(GameObject instance) => find(instance).Sprite;
    internal static UndertaleTexturePageItem find_texture(GameObject instance) => find(instance).Texture;
    internal static int offset_x(GameObject instance) => Revision.Enabled ? find(instance).XOffset : instance.SpriteXOffset;
    internal static int offset_y(GameObject instance) => Revision.Enabled ? find(instance).YOffset : instance.SpriteYOffset;

    private static BitmapSource tint(BitmapSource source, uint color)
    {
        color &= 0xffffffu;
        if (color == 0xffffffu)
            return source;
        var cache = Tints.GetOrCreateValue(source);
        if (cache.TryGetValue(color, out BitmapSource tinted))
            return tinted;
        var bitmap = source.Format == PixelFormats.Pbgra32 ? source :
            new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        int stride = checked(bitmap.PixelWidth * 4);
        var pixels = new byte[checked(stride * bitmap.PixelHeight)];
        bitmap.CopyPixels(pixels, stride, 0);
        RoomAppearanceAssignments.multiply_bgra(pixels, color);
        tinted = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, bitmap.DpiX, bitmap.DpiY,
            PixelFormats.Pbgra32, null, pixels, stride);
        tinted.Freeze();
        if (cache.Count < 8)
            cache[color] = tinted;
        return tinted;
    }

    private enum Output { Image, Opacity, CenterX, CenterY, X, Y }

    private sealed class AppearanceConverter : IMultiValueConverter
    {
        private readonly Output output;
        internal AppearanceConverter(Output output) => this.output = output;
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length == 0)
                return DependencyProperty.UnsetValue;
            try
            {
                int offset = values[^1] is int frameOffset ? frameOffset : 0;
                Appearance appearance;
                double x, y, originX, originY;
                bool tint;
                if (values[0] is GameObject instance)
                {
                    appearance = find(instance, offset);
                    tint = Revision.Enabled;
                    x = instance.X;
                    y = instance.Y;
                    originX = tint || offset != 0 ? appearance.XOffset : instance.SpriteXOffset;
                    originY = tint || offset != 0 ? appearance.YOffset : instance.SpriteYOffset;
                }
                else if (values[0] is SpriteInstance spriteInstance)
                {
                    appearance = find(spriteInstance, offset);
                    tint = false;
                    x = spriteInstance.X;
                    y = spriteInstance.Y;
                    originX = offset != 0 ? appearance.XOffset : spriteInstance.SpriteXOffset;
                    originY = offset != 0 ? appearance.YOffset : spriteInstance.SpriteYOffset;
                }
                else return DependencyProperty.UnsetValue;
                return output switch
                {
                    Output.Image => new UndertaleCachedImageLoader().Convert(appearance.Texture, null, null, null) is BitmapSource bitmap
                        ? (tint ? RoomInstanceAppearance.tint(bitmap, appearance.Color) : bitmap) : null,
                    Output.Opacity => (appearance.Color >> 24) / 255.0,
                    Output.CenterX => -originX,
                    Output.CenterY => -originY,
                    Output.X => x + originX,
                    Output.Y => y + originY,
                    _ => DependencyProperty.UnsetValue
                };
            }
            catch (Exception ex)
            {
                error_log.Report(nameof(AppearanceConverter) + ": ", ex);
                return DependencyProperty.UnsetValue;
            }
        }
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private static void bind(Rectangle rectangle, DependencyObject target, DependencyProperty property, Output output)
    {
        var binding = new MultiBinding { Mode = BindingMode.OneWay, Converter = new AppearanceConverter(output) };
        string[] paths = rectangle.DataContext is SpriteInstance
            ? new[] { "DataContext", "DataContext.Sprite", "DataContext.FrameIndex", "DataContext.Color", "DataContext.X", "DataContext.Y" }
            : new[] { "DataContext", "DataContext.ObjectDefinition.Sprite", "DataContext.PreCreateCode",
                "DataContext.CreationCode", "DataContext.PreCreateCode.content_revision", "DataContext.CreationCode.content_revision", "DataContext.ImageIndex", "DataContext.Color", "DataContext.X", "DataContext.Y" };
        foreach (string path in paths)
            binding.Bindings.Add(new Binding(path) { Source = rectangle, Mode = BindingMode.OneWay });
        binding.Bindings.Add(new Binding(nameof(RevisionState.Version)) { Source = Revision, Mode = BindingMode.OneWay });
        binding.Bindings.Add(new Binding { Source = rectangle, Path = new PropertyPath(PlaybackFrameOffsetProperty), Mode = BindingMode.OneWay });
        BindingOperations.SetBinding(target, property, binding);
    }

    private sealed record SpriteBinding(DependencyObject Target, DependencyProperty Property, BindingBase Native, BindingBase Preview);
    private static readonly ConditionalWeakTable<Rectangle, List<SpriteBinding>> SpriteInstanceBindings = new();

    private static void restore_sprite_instance_bindings(Rectangle rectangle)
    {
        if (!SpriteInstanceBindings.TryGetValue(rectangle, out var bindings))
            return;
        SpriteInstanceBindings.Remove(rectangle);
        foreach (var binding in bindings)
            if (ReferenceEquals(BindingOperations.GetBindingBase(binding.Target, binding.Property), binding.Preview))
                BindingOperations.SetBinding(binding.Target, binding.Property, binding.Native);
    }

    internal static void attach(Rectangle rectangle, bool includeSpriteInstances = false)
    {
        if ((rectangle.DataContext is not GameObject && !(includeSpriteInstances && rectangle.DataContext is SpriteInstance)) || rectangle.Fill is not ImageBrush brush || brush.IsFrozen ||
            rectangle.RenderTransform is not TransformGroup group || group.Children.Count != 3 ||
            group.Children[0] is not ScaleTransform scale || group.Children[1] is not RotateTransform rotate ||
            group.Children[2] is not TranslateTransform translate || group.IsFrozen)
            return;
        if (BindingOperations.GetMultiBinding(brush, ImageBrush.ImageSourceProperty)?.Converter is not CachedImageLoaderWithIndex)
            return;
        var spriteBindings = rectangle.DataContext is SpriteInstance ? SpriteInstanceBindings.GetOrCreateValue(rectangle) : null;
        void Apply(DependencyObject target, DependencyProperty property, Output output)
        {
            var native = BindingOperations.GetBindingBase(target, property);
            if (spriteBindings != null && native == null)
                return;
            bind(rectangle, target, property, output);
            if (spriteBindings != null)
                spriteBindings.Add(new SpriteBinding(target, property, native, BindingOperations.GetBindingBase(target, property)));
        }
        Apply(brush, ImageBrush.ImageSourceProperty, Output.Image);
        Apply(rectangle, UIElement.OpacityProperty, Output.Opacity);
        Apply(scale, ScaleTransform.CenterXProperty, Output.CenterX);
        Apply(scale, ScaleTransform.CenterYProperty, Output.CenterY);
        Apply(rotate, RotateTransform.CenterXProperty, Output.CenterX);
        Apply(rotate, RotateTransform.CenterYProperty, Output.CenterY);
        Apply(translate, TranslateTransform.XProperty, Output.X);
        Apply(translate, TranslateTransform.YProperty, Output.Y);
    }

    internal static void on_rectangle_loaded(object sender, RoutedEventArgs e)
    {
        if (sender is Rectangle rectangle)
            attach(rectangle);
    }
}
