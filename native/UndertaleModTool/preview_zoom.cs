using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace UndertaleModTool;

internal static class preview_zoom
{
    internal static Action init(ScrollViewer scroll, Canvas content, double initial_zoom,
        Action<double> changed, Func<bool> editing)
    {
        var viewport = new Canvas
        {
            Background = Brushes.Transparent,
            ClipToBounds = true
        };
        scroll.Content = null;
        scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        scroll.Focusable = true;
        scroll.Content = viewport;
        var transform = new ScaleTransform(initial_zoom, initial_zoom);
        content.LayoutTransform = Transform.Identity;
        content.RenderTransform = transform;
        viewport.Children.Add(content);
        double zoom = initial_zoom;
        double camera_x = 0, camera_y = 0;
        double pan_x = 0, pan_y = 0;
        Point pan_start = default;
        bool panning = false;

        void update_view()
        {
            Canvas.SetLeft(content, viewport.ActualWidth / 2 + (camera_x - content.Width / 2) * zoom);
            Canvas.SetTop(content, viewport.ActualHeight / 2 + (camera_y - content.Height / 2) * zoom);
        }

        void resize()
        {
            viewport.Width = Math.Max(1, scroll.ActualWidth);
            viewport.Height = Math.Max(1, scroll.ActualHeight);
            update_view();
        }

        void set_zoom(double value)
        {
            zoom = Math.Clamp(value, 0.25, 128);
            transform.ScaleX = zoom;
            transform.ScaleY = zoom;
            changed(zoom);
            update_view();
        }

        scroll.SizeChanged += (_, _) => resize();
        scroll.Loaded += (_, _) => resize();
        viewport.SizeChanged += (_, _) => update_view();
        content.SizeChanged += (_, _) => update_view();
        scroll.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            if (!editing() && !panning)
                set_zoom(zoom + e.Delta / 240.0);
        };
        scroll.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || editing())
                return;
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                camera_x = camera_y = 0;
                if (viewport.ActualWidth > 0 && viewport.ActualHeight > 0 && content.Width > 0 && content.Height > 0)
                    set_zoom(Math.Min(viewport.ActualWidth / content.Width, viewport.ActualHeight / content.Height));
                else
                    set_zoom(initial_zoom);
                e.Handled = true;
                return;
            }
            scroll.Focus();
            if (!viewport.CaptureMouse())
                return;
            panning = true;
            pan_start = e.GetPosition(viewport);
            pan_x = camera_x;
            pan_y = camera_y;
            e.Handled = true;
        };
        scroll.PreviewMouseMove += (_, e) =>
        {
            if (!panning)
                return;
            if (e.MiddleButton != MouseButtonState.Pressed)
            {
                panning = false;
                if (ReferenceEquals(Mouse.Captured, viewport))
                    viewport.ReleaseMouseCapture();
                return;
            }
            Point position = e.GetPosition(viewport);
            camera_x = pan_x + (position.X - pan_start.X) / zoom;
            camera_y = pan_y + (position.Y - pan_start.Y) / zoom;
            update_view();
            e.Handled = true;
        };
        scroll.PreviewMouseUp += (_, e) =>
        {
            if (!panning || e.ChangedButton != MouseButton.Middle)
                return;
            panning = false;
            if (ReferenceEquals(Mouse.Captured, viewport))
                viewport.ReleaseMouseCapture();
            e.Handled = true;
        };
        viewport.LostMouseCapture += (_, _) => panning = false;
        scroll.Unloaded += (_, _) =>
        {
            panning = false;
            if (ReferenceEquals(Mouse.Captured, viewport))
                viewport.ReleaseMouseCapture();
        };
        return () =>
        {
            camera_x = camera_y = 0;
            if (viewport.ActualWidth > 0 && viewport.ActualHeight > 0 && content.Width > 0 && content.Height > 0)
                set_zoom(Math.Min(viewport.ActualWidth / content.Width, viewport.ActualHeight / content.Height));
            else
                update_view();
        };
    }
}
