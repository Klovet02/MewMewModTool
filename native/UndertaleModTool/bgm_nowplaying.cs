using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace UndertaleModTool;

internal static partial class BackgroundMusic
{
    private static NowPlayingAdorner nowPlaying;
    private static AdornerLayer nowPlayingLayer;

    internal static void ShowNowPlaying(string track, string contributor)
    {
        try
        {
            HideNowPlaying();
            if (Application.Current?.MainWindow is not Window main)
                return;
            Window window = main;
            foreach (Window candidate in Application.Current.Windows)
            {
                if (candidate.IsActive && candidate.IsVisible && IsOwnedBy(candidate, main))
                {
                    window = candidate;
                    break;
                }
            }
            if (!window.IsVisible || window.WindowState == WindowState.Minimized)
                return;
            if (!find_surface(window, out UIElement target, out AdornerLayer layer))
            {
                error_log.Report("Background music notification: ",
                    new InvalidOperationException("No notification overlay surface is available."), showInOutput: true);
                return;
            }
            var overlay = new NowPlayingAdorner(target, track, contributor,
                NativeTheme.current(Settings.Instance));
            layer.Add(overlay);
            nowPlaying = overlay;
            nowPlayingLayer = layer;
            overlay.Start();
        }
        catch (Exception ex)
        {
            HideNowPlaying();
            error_log.Report("Background music notification: ", ex, showInOutput: true);
        }
    }

    private static bool IsOwnedBy(Window window, Window main)
    {
        for (Window current = window; current != null; current = current.Owner)
            if (ReferenceEquals(current, main))
                return true;
        return false;
    }

    private static bool find_surface(Window window, out UIElement target, out AdornerLayer layer)
    {
        target = window.Content as UIElement;
        layer = target == null ? null : AdornerLayer.GetAdornerLayer(target);
        if (layer != null && target.RenderSize.Width > 0 && target.RenderSize.Height > 0)
            return true;

        var pending = new Queue<DependencyObject>();
        pending.Enqueue(window);
        double bestArea = 0;
        target = null;
        layer = null;
        while (pending.Count != 0)
        {
            var current = pending.Dequeue();
            if (current is AdornerDecorator decorator && decorator.Child is UIElement child &&
                child.IsVisible && decorator.AdornerLayer is AdornerLayer candidate)
            {
                double area = child.RenderSize.Width * child.RenderSize.Height;
                if (area > bestArea)
                {
                    target = child;
                    layer = candidate;
                    bestArea = area;
                }
            }
            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < count; i++)
                pending.Enqueue(VisualTreeHelper.GetChild(current, i));
        }
        return target != null && layer != null;
    }

    internal static void HideNowPlaying()
    {
        var overlay = nowPlaying;
        var layer = nowPlayingLayer;
        nowPlaying = null;
        nowPlayingLayer = null;
        if (overlay == null)
            return;
        try
        {
            overlay.Stop();
            layer?.Remove(overlay);
        }
        catch (Exception ex)
        {
            error_log.Report("Background music notification cleanup: ", ex);
        }
    }

    private sealed class NowPlayingAdorner : Adorner
    {
        private readonly int discStyle;

        private readonly VisualCollection children;
        private readonly Border card;
        private readonly RotateTransform rotation = new();
        private readonly ScaleTransform notificationScale = new();
        private readonly DispatcherTimer timer;
        private readonly Image disc;
        private readonly TextBlock heading;
        private readonly TextBlock title;
        private readonly TextBlock requestedBy;
        private NativeTheme.Palette palette;
        private bool stopped;

        internal NowPlayingAdorner(UIElement target, string track, string contributor, NativeTheme.Palette theme)
            : base(target)
        {
            children = new VisualCollection(this);
            IsHitTestVisible = false;
            Focusable = false;
            ClipToBounds = true;
            palette = theme;
            discStyle = NowPlayingDiscImages.pick_style(Settings.Instance.bgm_disc_style);

            heading = new TextBlock
            {
                Text = "[NOW PLAYING]",
                FontFamily = new FontFamily("Times New Roman"),
                FontSize = 32,
                LayoutTransform = new ScaleTransform(0.9, 1.9),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            title = new TextBlock
            {
                Text = track,
                FontSize = 18,
                FontFamily = new FontFamily("Times New Roman"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 6, 0, 0)
            };
            requestedBy = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(contributor) ? string.Empty : "REQUESTED BY    [" + contributor + "]",
                FontFamily = new FontFamily("Times New Roman"),
                FontSize = 16,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 15, 0, 0),
                Visibility = string.IsNullOrWhiteSpace(contributor) ? Visibility.Collapsed : Visibility.Visible
            };
            disc = new Image
            {
                Width = 90,
                Height = 90,
                Stretch = Stretch.Uniform,
                RenderTransform = rotation,
                RenderTransformOrigin = new Point(0.5, 0.5),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(disc, BitmapScalingMode.NearestNeighbor);

            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            top.Children.Add(heading);
            Grid.SetColumn(disc, 1);
            top.Children.Add(disc);

            var content = new StackPanel();
            content.Children.Add(top);
            content.Children.Add(title);
            content.Children.Add(requestedBy);
            card = new Border
            {
                MaxWidth = 410,
                LayoutTransform = notificationScale,
                Padding = new Thickness(16, 10, 16, 14),
                BorderThickness = new Thickness(3),
                Child = content,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true
            };
            children.Add(card);
            ApplySize();
            ApplyPalette(theme);
            timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            timer.Tick += (_, _) =>
            {
                try
                {
                    ApplySize();
                    var current = NativeTheme.current(Settings.Instance);
                    if (!current.Equals(palette))
                        ApplyPalette(current);
                }
                catch (Exception ex)
                {
                    error_log.Report("Background music notification palette: ", ex);
                    if (ReferenceEquals(nowPlaying, this))
                        HideNowPlaying();
                }
            };
        }

        private void ApplySize()
        {
            double value = Math.Clamp(Settings.Instance.bgm_popup_size, 50, 100) / 100.0;
            if (notificationScale.ScaleX != value)
                notificationScale.ScaleX = notificationScale.ScaleY = value;
        }

        private void ApplyPalette(NativeTheme.Palette theme)
        {
            palette = theme;
            card.Background = new SolidColorBrush(theme.Window);
            card.BorderBrush = new SolidColorBrush(theme.Border);
            heading.Foreground = title.Foreground = requestedBy.Foreground = new SolidColorBrush(theme.Text);
            disc.Source = NowPlayingDiscImages.Get(discStyle, theme);
        }

        internal void Start()
        {
            timer.Start();
            rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360,
                TimeSpan.FromSeconds(3)) { RepeatBehavior = RepeatBehavior.Forever });
            var fade = new DoubleAnimationUsingKeyFrames();
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200))));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4))));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(5))));
            fade.Completed += (_, _) =>
            {
                if (ReferenceEquals(nowPlaying, this))
                    HideNowPlaying();
            };
            card.BeginAnimation(OpacityProperty, fade);
        }

        internal void Stop()
        {
            if (stopped)
                return;
            stopped = true;
            timer.Stop();
            rotation.BeginAnimation(RotateTransform.AngleProperty, null);
            card.BeginAnimation(OpacityProperty, null);
            children.Clear();
        }

        protected override int VisualChildrenCount => children?.Count ?? 0;
        protected override Visual GetVisualChild(int index) => children[index];
        protected override HitTestResult HitTestCore(PointHitTestParameters parameters) => null;

        protected override Size MeasureOverride(Size constraint)
        {
            if (children.Count != 0)
                card.Measure(new Size(Math.Max(0, Math.Min(410 * notificationScale.ScaleX, AdornedElement.RenderSize.Width - 16)),
                    double.PositiveInfinity));
            return AdornedElement.RenderSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (children.Count != 0)
            {
                double width = Math.Max(0, Math.Min(410 * notificationScale.ScaleX, finalSize.Width - 16));
                double height = Math.Min(card.DesiredSize.Height, Math.Max(0, finalSize.Height - 16));
                card.Arrange(new Rect(8, Math.Max(0, finalSize.Height - height - 8), width, height));
            }
            return finalSize;
        }
    }
}
