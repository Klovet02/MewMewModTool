using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed class InspectorRoomPreview : Border
{
    private sealed class PreviewViewportConverter : IMultiValueConverter
    {
        private readonly IMultiValueConverter inner;
        internal bool Retired { get; set; }

        internal PreviewViewportConverter(IMultiValueConverter inner) => this.inner = inner;

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
            Retired ? Binding.DoNothing : inner.Convert(values, targetType, parameter, culture);

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            inner.ConvertBack(value, targetTypes, parameter, culture);
    }

    private const int MaximumBitmapSide = 4096;
    private readonly Canvas viewport = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Image image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly ScaleTransform scale = new();
    private readonly TranslateTransform translate = new();
    private Point? dragPosition;
    private readonly DispatcherTimer previewDelay;
    private bool fit = true;
    internal UndertaleRoom Room { get; }

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    internal InspectorRoomPreview(UndertaleRoom room)
    {
        Room = room;
        Height = 260;
        Margin = new Thickness(0, 6, 0, 6);
        BorderThickness = new Thickness(1);
        SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
        SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
        Child = viewport;
        viewport.Children.Add(image);
        image.Width = Math.Max(1.0, room.Width);
        image.Height = Math.Max(1.0, room.Height);
        var transform = new TransformGroup();
        transform.Children.Add(scale);
        transform.Children.Add(translate);
        var roomBackground = new Rectangle { Width = image.Width, Height = image.Height, RenderTransform = transform, IsHitTestVisible = false };
        roomBackground.SetResourceReference(Shape.FillProperty, "MewMewRoomBackground");
        viewport.Children.Insert(0, roomBackground);
        image.RenderTransform = transform;
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);

        previewDelay = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(1500d, GetDoubleClickTime() + 150d))
        };
        previewDelay.Tick += (_, _) => RenderPendingPreview();

        System.ComponentModel.PropertyChangedEventManager.AddHandler(RoomInstanceAppearance.Revision,
            OnAppearanceChanged, nameof(RoomInstanceAppearance.RevisionState.Version));
        Loaded += (_, _) => QueuePreview();
        IsVisibleChanged += (_, _) => QueuePreview();
        viewport.SizeChanged += (_, _) =>
        {
            if (fit)
                Fit();
        };
        viewport.PreviewMouseWheel += (_, e) =>
        {
            if (image.Source == null)
                return;
            double previous = scale.ScaleX;
            double next = Math.Clamp(previous * Math.Pow(1.2, e.Delta / 120.0),
                Math.Min(FitScale(), 1.0) / 2.0, Math.Max(FitScale(), 8.0));
            Point cursor = e.GetPosition(viewport);
            translate.X = cursor.X - (cursor.X - translate.X) * next / previous;
            translate.Y = cursor.Y - (cursor.Y - translate.Y) * next / previous;
            scale.ScaleX = scale.ScaleY = next;
            fit = false;
            e.Handled = true;
        };
        viewport.PreviewMouseDown += (_, e) =>
        {
            if (image.Source == null)
                return;
            if (e.ChangedButton == MouseButton.Middle)
            {
                if (viewport.CaptureMouse())
                    dragPosition = e.GetPosition(viewport);
                e.Handled = true;
            }
            else if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
            {
                Fit();
                e.Handled = true;
            }
        };
        viewport.PreviewMouseMove += (_, e) =>
        {
            if (dragPosition is not Point previous)
                return;
            if (e.MiddleButton != MouseButtonState.Pressed)
            {
                viewport.ReleaseMouseCapture();
                dragPosition = null;
                return;
            }
            Point current = e.GetPosition(viewport);
            translate.X += current.X - previous.X;
            translate.Y += current.Y - previous.Y;
            dragPosition = current;
            fit = false;
            e.Handled = true;
        };
        viewport.PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || dragPosition == null)
                return;
            viewport.ReleaseMouseCapture();
            dragPosition = null;
            e.Handled = true;
        };
        viewport.LostMouseCapture += (_, _) => dragPosition = null;
        Unloaded += (_, _) =>
        {
            previewDelay.Stop();
            if (viewport.IsMouseCaptured)
                viewport.ReleaseMouseCapture();
        };
    }

    private double FitScale() => Math.Max(0.000001,
        Math.Min(viewport.ActualWidth / image.Width, viewport.ActualHeight / image.Height));

    private void Fit()
    {
        fit = true;
        double value = FitScale();
        scale.ScaleX = scale.ScaleY = value;
        translate.X = (viewport.ActualWidth - image.Width * value) / 2;
        translate.Y = (viewport.ActualHeight - image.Height * value) / 2;
    }

    private void QueuePreview()
    {
        if (image.Source != null || !IsLoaded || !IsVisible)
        {
            previewDelay.Stop();
            return;
        }

        if (!previewDelay.IsEnabled)
            previewDelay.Start();
    }

    private void RenderPendingPreview()
    {
        previewDelay.Stop();
        if (!IsLoaded || !IsVisible || image.Source != null ||
            (Application.Current?.MainWindow as MainWindow)?.Data?.Rooms?.Contains(Room) != true)
            return;
        try
        {
            image.Source = RenderRoom(Room);
            if (fit)
                Fit();
        }
        catch (Exception ex)
        {
            ToolTip = ex.GetBaseException().Message;
        }
    }

    private void OnAppearanceChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        invalidate();
    }

    internal void invalidate()
    {
        image.Source = null;
        QueuePreview();
    }

    private static BitmapSource RenderRoom(UndertaleRoom room)
    {
        double width = room.Width, height = room.Height;
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Invalid room dimensions.");
        double gridWidth = room.GridWidth, gridHeight = room.GridHeight;
        double gridThickness = room.GridThicknessPx;
        var layerParents = room.Layers.Where(layer => layer != null)
            .Select(layer => (Layer: layer, Parent: layer.ParentRoom)).ToArray();
        var backgroundParents = room.Backgrounds.Where(background => background != null)
            .Select(background => (Background: background, Parent: background.ParentRoom)).ToArray();
        UndertaleRoomRenderer renderer = null;
        PreviewViewportConverter viewportConverter = null;
        try
        {
            renderer = new UndertaleRoomRenderer { inspector_preview = true };
            if (renderer.Resources["BGViewportConverter"] is IMultiValueConverter nativeConverter)
            {
                viewportConverter = new PreviewViewportConverter(nativeConverter);
                renderer.Resources["BGViewportConverter"] = viewportConverter;
            }
            renderer.DataContext = room;
            var size = new Size(width, height + 50);
            renderer.Measure(size);
            renderer.Arrange(new Rect(size));
            renderer.UpdateLayout();
            foreach (Rectangle rectangle in MainWindow.FindVisualChildren<Rectangle>(renderer))
                RoomInstanceAppearance.attach(rectangle);
            renderer.UpdateLayout();
            var graphics = renderer.FindName("RoomGraphics") as FrameworkElement;
            var canvas = FindRoomCanvas(graphics);
            if (canvas == null || canvas.RenderSize.Width <= 0 || canvas.RenderSize.Height <= 0)
                throw new InvalidOperationException("Room renderer did not produce a canvas.");
            canvas.OpacityMask = null;

            double factor = Math.Min(1.0, MaximumBitmapSide / Math.Max(width, height));
            int pixelWidth = Math.Max(1, (int)Math.Ceiling(width * factor));
            int pixelHeight = Math.Max(1, (int)Math.Ceiling(height * factor));
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
            using (DrawingContext drawing = visual.RenderOpen())
            {
                var brush = new VisualBrush(canvas)
                {
                    AutoLayoutContent = false,
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(0, 0, width, height),
                    Stretch = Stretch.Fill
                };
                drawing.DrawRectangle(brush, null, new Rect(0, 0, pixelWidth, pixelHeight));
            }
            var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            try
            {
                if (viewportConverter != null)
                    viewportConverter.Retired = true;
                if (renderer != null)
                {
                    ClearViewportBindings(renderer);
                    renderer.Content = null;
                    renderer.DataContext = null;
                }
            }
            finally
            {
                room.GridWidth = gridWidth;
                room.GridHeight = gridHeight;
                room.GridThicknessPx = gridThickness;
                foreach (var entry in layerParents)
                    if (!ReferenceEquals(entry.Layer.ParentRoom, entry.Parent))
                        entry.Layer.ParentRoom = entry.Parent;
                foreach (var entry in backgroundParents)
                    if (!ReferenceEquals(entry.Background.ParentRoom, entry.Parent))
                        entry.Background.ParentRoom = entry.Parent;
            }
        }
    }

    private static void ClearViewportBindings(DependencyObject element)
    {
        if (element is Rectangle rectangle && rectangle.Fill is ImageBrush brush &&
            !brush.IsFrozen && BindingOperations.IsDataBound(brush, ImageBrush.ViewportProperty))
            BindingOperations.ClearBinding(brush, ImageBrush.ViewportProperty);
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            ClearViewportBindings(VisualTreeHelper.GetChild(element, i));
    }

    private static Canvas FindRoomCanvas(DependencyObject element)
    {
        if (element == null)
            return null;
        if (element is Canvas canvas && canvas.Name == "RoomCanvas")
            return canvas;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (FindRoomCanvas(VisualTreeHelper.GetChild(element, i)) is Canvas child)
                return child;
        return null;
    }
}
