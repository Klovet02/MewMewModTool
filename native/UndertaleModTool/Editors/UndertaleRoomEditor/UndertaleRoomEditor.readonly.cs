using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    internal bool read_only_preview;
    private bool readonly_hooks_attached;
    private bool readonly_refresh_queued;

    internal void enable_read_only_preview()
    {
        read_only_preview = true;
        if (RoomToolbarHint != null)
            RoomToolbarHint.Text = "";
        if (MoveButtonsPanel?.Parent is UIElement move_border)
            move_border.Visibility = Visibility.Collapsed;
        else if (MoveButtonsPanel != null)
            MoveButtonsPanel.Visibility = Visibility.Collapsed;
        if (readonly_hooks_attached)
        {
            queue_object_editor_readonly();
            return;
        }
        readonly_hooks_attached = true;
        RoomObjectsTree.ContextMenuOpening += (_, e) =>
        {
            if (read_only_preview)
                e.Handled = true;
        };
        RoomObjectsTree.SelectedItemChanged += (_, _) =>
        {
            if (read_only_preview)
                queue_object_editor_readonly();
        };
        ObjectEditor.SizeChanged += (_, _) =>
        {
            if (read_only_preview)
                queue_object_editor_readonly();
        };
        ObjectEditor.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler((_, _) =>
        {
            if (read_only_preview)
                queue_object_editor_readonly();
        }), true);
        ObjectEditor.AddHandler(Expander.ExpandedEvent, new RoutedEventHandler((_, _) =>
        {
            if (read_only_preview)
                queue_object_editor_readonly();
        }), true);
        ObjectEditor.PreviewTextInput += (_, e) =>
        {
            if (read_only_preview)
                e.Handled = true;
        };
        ObjectEditor.PreviewKeyDown += (_, e) =>
        {
            if (!read_only_preview)
                return;
            if (e.Key is Key.Back or Key.Delete or Key.Space or Key.Enter)
            {
                if (e.OriginalSource is TextBox tb && tb.IsReadOnly)
                    return;
                e.Handled = true;
            }
        };
        ObjectEditor.PreviewDragOver += (_, e) =>
        {
            if (read_only_preview)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
            }
        };
        ObjectEditor.PreviewDrop += (_, e) =>
        {
            if (read_only_preview)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
            }
        };
        Loaded += (_, _) =>
        {
            if (read_only_preview)
                queue_object_editor_readonly();
        };
        queue_object_editor_readonly();
    }

    private void queue_object_editor_readonly()
    {
        if (readonly_refresh_queued)
            return;
        readonly_refresh_queued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            readonly_refresh_queued = false;
            if (read_only_preview)
                apply_object_editor_readonly();
        }), DispatcherPriority.Loaded);
    }

    private void apply_object_editor_readonly()
    {
        if (ObjectEditor == null)
            return;
        walk_readonly_visual(ObjectEditor);
    }

    private static void walk_readonly_visual(DependencyObject root)
    {
        if (root == null)
            return;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            switch (child)
            {
                case TextBox tb:
                    if (!tb.IsReadOnly)
                        tb.IsReadOnly = true;
                    continue;
                case ComboBox cb:
                    cb.IsHitTestVisible = false;
                    cb.Focusable = false;
                    continue;
                case CheckBox chk:
                    chk.IsHitTestVisible = false;
                    chk.Focusable = false;
                    continue;
                case RadioButton rb:
                    rb.IsHitTestVisible = false;
                    rb.Focusable = false;
                    continue;
                case Slider sl:
                    sl.IsHitTestVisible = false;
                    sl.Focusable = false;
                    continue;
                case ButtonBase btn:
                    if (btn.IsEnabled)
                        btn.IsEnabled = false;
                    continue;
            }
            walk_readonly_visual(child);
        }
    }

    internal bool focus_instance(uint instance_id)
    {
        if (DataContext is not UndertaleRoom room)
            return false;
        var instance = room.GameObjects?.FirstOrDefault(g => g != null && g.InstanceID == instance_id);
        if (instance == null)
            return false;
        selectedObject = instance;
        ObjectEditor.Content = instance;
        if (read_only_preview)
            queue_object_editor_readonly();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ReferenceEquals(DataContext, room))
                return;
            try
            {
                SelectObject(instance, focus: false);
            }
            catch
            {
            }
            scroll_to_point(instance.X, instance.Y);
        }), DispatcherPriority.ContextIdle);
        return true;
    }

    private void scroll_to_point(double x, double y)
    {
        var scroll = RoomGraphicsScroll;
        var graphics = RoomGraphics;
        if (scroll == null || graphics == null || scroll.ViewportWidth <= 0 || scroll.ViewportHeight <= 0)
            return;
        double zoom = graphics.LayoutTransform is MatrixTransform mt ? mt.Matrix.M11 : 1.0;
        if (!double.IsFinite(zoom) || zoom <= 0)
            zoom = 1.0;
        if (zoom < 0.75)
        {
            zoom = 1.0;
            roomFitPending = false;
            var transform = new MatrixTransform(zoom, 0, 0, zoom, 0, 0);
            graphics.LayoutTransform = transform;
            scroll.Opacity = 1;
            scroll.IsHitTestVisible = true;
            scroll.UpdateLayout();
        }
        double target_x = Math.Max(0, x * zoom - scroll.ViewportWidth / 2.0);
        double target_y = Math.Max(0, y * zoom - scroll.ViewportHeight / 2.0);
        scroll.ScrollToHorizontalOffset(target_x);
        scroll.ScrollToVerticalOffset(target_y);
        refresh_selection_bounds();
        refresh_mouse_coordinates();
    }
}
