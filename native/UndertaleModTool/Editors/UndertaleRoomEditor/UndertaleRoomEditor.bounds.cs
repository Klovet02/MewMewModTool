using System;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Shapes;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    private RoomSelectionBounds selectionBounds;
    private AdornerLayer selectionBoundsLayer;
    private bool selectionBoundsTracking;
    private EventHandler selectionBoundsLayoutHandler;

    private void selection_bounds_click(object sender, RoutedEventArgs e)
    {
        Settings.Instance.ShowRoomInstanceBounds = SelectionBoundsButton.IsChecked == true;
        update_selection_bounds_tracking();
        Settings.Save();
    }

    private void update_selection_bounds_tracking()
    {
        bool enabled = Settings.Instance.ShowRoomInstanceBounds;
        if (SelectionBoundsButton != null && SelectionBoundsButton.IsChecked != enabled)
            SelectionBoundsButton.IsChecked = enabled;
        if (!enabled || !IsLoaded || !IsVisible)
        {
            stop_selection_bounds_tracking();
            return;
        }
        if (!selectionBoundsTracking)
        {
            selectionBoundsTracking = true;
            selectionBoundsLayoutHandler ??= (_, _) => refresh_selection_bounds();
            LayoutUpdated += selectionBoundsLayoutHandler;
        }
        refresh_selection_bounds();
    }

    private void stop_selection_bounds_tracking()
    {
        if (selectionBoundsTracking)
        {
            LayoutUpdated -= selectionBoundsLayoutHandler;
            selectionBoundsTracking = false;
        }
        clear_selection_bounds();
    }

    private void clear_selection_bounds()
    {
        if (selectionBounds != null)
            selectionBoundsLayer?.Remove(selectionBounds);
        selectionBounds = null;
        selectionBoundsLayer = null;
    }

    private void refresh_selection_bounds()
    {
        if (groupSelection.Count > 1)
        {
            clear_selection_bounds();
            return;
        }
        if (!selectionBoundsTracking || RoomGraphicsScroll == null)
            return;
        if (!Settings.Instance.ShowRoomInstanceBounds ||
            !IsLoaded || !IsVisible)
        {
            stop_selection_bounds_tracking();
            return;
        }

        try
        {
            var selected = selectedObject is UndertaleRoom.GameObject or UndertaleRoom.SpriteInstance
                ? selectedObject
                : ObjectEditor.Content is UndertaleRoom.GameObject or UndertaleRoom.SpriteInstance
                    ? ObjectEditor.Content
                    : null;
            var previous = selectionBounds?.AdornedElement as System.Windows.Shapes.Rectangle;
            if (selected != null && previous != null && ReferenceEquals(previous.DataContext, selected) &&
                previous.IsDescendantOf(RoomGraphicsScroll) &&
                ReferenceEquals(AdornerLayer.GetAdornerLayer(previous), selectionBoundsLayer))
            {
                var visibility = previous.IsVisible && previous.IsHitTestVisible
                    ? Visibility.Visible : Visibility.Collapsed;
                if (selectionBounds.Visibility != visibility)
                    selectionBounds.Visibility = visibility;
                return;
            }

            clear_selection_bounds();
            if (selected == null ||
                selected is UndertaleRoom.GameObject instance && RoomInstanceAppearance.find_sprite_tex(instance) == null ||
                selected is UndertaleRoom.SpriteInstance { Sprite: null } ||
                GetRoomCanvas() is not DependencyObject canvas)
                return;
            var rectangle = MainWindow.FindVisualChildren<System.Windows.Shapes.Rectangle>(canvas)
                .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, selected));
            if (rectangle == null || AdornerLayer.GetAdornerLayer(rectangle) is not AdornerLayer layer)
                return;

            var bounds = new RoomSelectionBounds(rectangle)
            {
                Visibility = rectangle.IsVisible && rectangle.IsHitTestVisible
                    ? Visibility.Visible : Visibility.Collapsed
            };
            layer.Add(bounds);
            selectionBoundsLayer = layer;
            selectionBounds = bounds;
        }
        catch (Exception ex)
        {
            clear_selection_bounds();
            error_log.Report(nameof(refresh_selection_bounds) + ": ", ex);
        }
    }
}
