using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace UndertaleModTool;

internal sealed class SoundWaveformView : FrameworkElement
{
    private static readonly DependencyProperty SurfaceBrushProperty = DependencyProperty.Register(
        nameof(SurfaceBrush), typeof(Brush), typeof(SoundWaveformView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty WaveBrushProperty = DependencyProperty.Register(
        nameof(WaveBrush), typeof(Brush), typeof(SoundWaveformView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty PositionBrushProperty = DependencyProperty.Register(
        nameof(PositionBrush), typeof(Brush), typeof(SoundWaveformView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty FrameBrushProperty = DependencyProperty.Register(
        nameof(FrameBrush), typeof(Brush), typeof(SoundWaveformView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush SurfaceBrush
    {
        get => (Brush)GetValue(SurfaceBrushProperty);
        set => SetValue(SurfaceBrushProperty, value);
    }
    public Brush WaveBrush
    {
        get => (Brush)GetValue(WaveBrushProperty);
        set => SetValue(WaveBrushProperty, value);
    }
    public Brush PositionBrush
    {
        get => (Brush)GetValue(PositionBrushProperty);
        set => SetValue(PositionBrushProperty, value);
    }
    public Brush FrameBrush
    {
        get => (Brush)GetValue(FrameBrushProperty);
        set => SetValue(FrameBrushProperty, value);
    }

    private SoundWaveform waveform;
    private StreamGeometry geometry;
    private Size geometrySize;
    private double position;
    private double dragPosition;
    private bool dragging;

    internal event Action<double> SeekRequested;

    internal SoundWaveformView()
    {
        Height = 120;
        MinWidth = 40;
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Hand;
        SetResourceReference(SurfaceBrushProperty, SystemColors.WindowBrushKey);
        SetResourceReference(WaveBrushProperty, SystemColors.ControlTextBrushKey);
        SetResourceReference(PositionBrushProperty, SystemColors.HighlightBrushKey);
        SetResourceReference(FrameBrushProperty, SystemColors.ActiveBorderBrushKey);
    }

    internal void set_waveform(SoundWaveform value)
    {
        waveform = value;
        geometry = null;
        dragging = false;
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        position = 0;
        InvalidateVisual();
    }

    internal void set_position(double value)
    {
        value = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
        if (position == value)
            return;
        position = value;
        if (!dragging)
            InvalidateVisual();
    }

    private void make_geometry(Size size)
    {
        geometrySize = size;
        geometry = new StreamGeometry();
        if (waveform?.ChannelPeaks == null || waveform.Channels <= 0 || size.Width <= 2 || size.Height <= 2)
            return;
        using (StreamGeometryContext context = geometry.Open())
        {
            double lane = (size.Height - 2) / waveform.Channels;
            int pixels = Math.Max(1, (int)Math.Ceiling(size.Width - 2));
            for (int channel = 0; channel < waveform.Channels; channel++)
            {
                SoundWaveform.Peak[] peaks = waveform.ChannelPeaks[channel];
                if (peaks == null || peaks.Length == 0)
                    continue;
                int columns = Math.Min(pixels, peaks.Length);
                double center = 1 + lane * (channel + 0.5);
                double scale = Math.Max(0, lane * 0.45);
                for (int col = 0; col < columns; col++)
                {
                    int from = col * peaks.Length / columns;
                    int to = (col + 1) * peaks.Length / columns;
                    float minimum = 0;
                    float maximum = 0;
                    for (int i = from; i < to; i++)
                    {
                        minimum = Math.Min(minimum, peaks[i].Minimum);
                        maximum = Math.Max(maximum, peaks[i].Maximum);
                    }
                    double x = 1 + (col + 0.5) * (size.Width - 2) / columns;
                    double top = center - maximum * scale;
                    double bottom = center - minimum * scale;
                    context.BeginFigure(new Point(x, top), false, false);
                    context.LineTo(new Point(x, Math.Max(top + 0.5, bottom)), true, false);
                }
            }
        }
        geometry.Freeze();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        Size size = RenderSize;
        drawingContext.DrawRectangle(SurfaceBrush, null, new Rect(size));
        if (waveform != null && size.Width > 2 && size.Height > 2)
        {
            if (geometry == null || geometrySize != size)
                make_geometry(size);
            if (WaveBrush != null)
                drawingContext.DrawGeometry(null, new Pen(WaveBrush, 1), geometry);
            if (PositionBrush != null)
            {
                double x = 1 + (dragging ? dragPosition : position) * (size.Width - 2);
                drawingContext.DrawLine(new Pen(PositionBrush, 2), new Point(x, 1), new Point(x, size.Height - 1));
            }
        }
        if (FrameBrush != null && size.Width >= 1 && size.Height >= 1)
            drawingContext.DrawRectangle(null, new Pen(FrameBrush, 1),
                new Rect(0.5, 0.5, size.Width - 1, size.Height - 1));
    }

    private double fraction(Point point) =>
        Math.Clamp((point.X - 1) / Math.Max(1, ActualWidth - 2), 0, 1);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (waveform == null || waveform.Duration <= TimeSpan.Zero || !IsEnabled)
            return;
        Focus();
        dragPosition = fraction(e.GetPosition(this));
        dragging = CaptureMouse();
        if (!dragging)
            SeekRequested?.Invoke(dragPosition);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!dragging)
            return;
        dragPosition = fraction(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!dragging)
            return;
        double target = fraction(e.GetPosition(this));
        dragging = false;
        ReleaseMouseCapture();
        SeekRequested?.Invoke(target);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        dragging = false;
        InvalidateVisual();
    }
}
