using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    private bool roomFitPending = true;

    private void fit_room_click(object sender, RoutedEventArgs e) => set_room_zoom(true);
    private void reset_zoom_click(object sender, RoutedEventArgs e) => set_room_zoom(false);

    private void refresh_mouse_coordinates()
    {
        if (MouseCoordinates == null)
            return;
        var canvas = GetRoomCanvas();
        var scroll = RoomGraphicsScroll;
        string text = string.Empty;
        if (canvas != null && canvas.IsLoaded && scroll.IsMouseOver &&
            scroll.InputHitTest(Mouse.GetPosition(scroll)) is Visual hit &&
            (ReferenceEquals(hit, canvas) || canvas.IsAncestorOf(hit)))
        {
            Point point = Mouse.GetPosition(canvas);
            if (new Rect(canvas.RenderSize).Contains(point))
                text = $"X: {Math.Floor(point.X):0}    Y: {Math.Floor(point.Y):0}";
        }
        if (MouseCoordinates.Text != text)
            MouseCoordinates.Text = text;
    }

    private void set_room_zoom(bool fit)
    {
        bool entering = RoomGraphicsScroll.Opacity == 0;
        if (entering && DataContext is UndertaleRoom emptyRoom && (emptyRoom.Width == 0 || emptyRoom.Height == 0))
        {
            roomFitPending = false;
            RoomGraphicsScroll.Opacity = 1;
            RoomGraphicsScroll.IsHitTestVisible = true;
            return;
        }
        if (DataContext is not UndertaleRoom room ||
            RoomGraphics is not ItemsControl graphics ||
            GetRoomCanvas() is not Canvas canvas ||
            RoomGraphicsScroll is not ScrollViewer scroll ||
            room.Width == 0 || room.Height == 0 || scroll.ViewportWidth <= 0 || scroll.ViewportHeight <= 0)
            return;
        double zoom = fit ? Math.Min(scroll.ViewportWidth / room.Width, scroll.ViewportHeight / room.Height) : 1;
        if (!double.IsFinite(zoom) || zoom <= 0)
            return;
        zoom = Math.Clamp(zoom, 0.001, 1000);
        var center = new Point(scroll.ViewportWidth / 2, scroll.ViewportHeight / 2);
        Point roomCenter = fit ? default : scroll.TranslatePoint(center, canvas);
        canvas.Margin = new Thickness(0);
        var transform = new MatrixTransform(zoom, 0, 0, zoom, 0, 0);
        roomFitPending = false;
        graphics.LayoutTransform = transform;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ReferenceEquals(DataContext, room) ||
                !ReferenceEquals(graphics.LayoutTransform, transform))
                return;
            scroll.ScrollToHorizontalOffset(fit ? 0 : Math.Max(0, roomCenter.X * zoom - scroll.ViewportWidth / 2));
            scroll.ScrollToVerticalOffset(fit ? 0 : Math.Max(0, roomCenter.Y * zoom - scroll.ViewportHeight / 2));
            if (entering)
            {
                scroll.UpdateLayout();
                if (ReferenceEquals(DataContext, room) && ReferenceEquals(graphics.LayoutTransform, transform) && !roomFitPending)
                {
                    scroll.Opacity = 1;
                    scroll.IsHitTestVisible = true;
                    refresh_selection_bounds();
                }
            }
            refresh_mouse_coordinates();
        }), entering ? System.Windows.Threading.DispatcherPriority.Render : System.Windows.Threading.DispatcherPriority.ContextIdle);
    }
}
