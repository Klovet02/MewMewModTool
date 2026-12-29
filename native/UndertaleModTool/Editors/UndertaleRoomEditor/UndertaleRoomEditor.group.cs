using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    private readonly List<UndertaleRoom.GameObject> groupSelection = new();
    private readonly Dictionary<FrameworkElement, (RoomSelectionBounds Bounds, AdornerLayer Layer)> groupBounds = new();
    private bool groupSelecting;
    private RoomGroupEdit groupDrag;
    private Canvas groupDragCanvas;
    private Point groupMouseStart;
    private UndertaleRoom.GameObject groupAnchor;
    private static readonly DependencyPropertyKey GroupSelectionSnapshotPropertyKey = DependencyProperty.RegisterReadOnly(
        "GroupSelectionSnapshot", typeof(UndertaleRoom.GameObject[]), typeof(UndertaleRoomEditor), new PropertyMetadata(null));
    internal static readonly DependencyProperty GroupSelectionSnapshotProperty = GroupSelectionSnapshotPropertyKey.DependencyProperty;

    private readonly ConditionalWeakTable<UndertaleObject, RoomGroupEdit> groupUndo = new();

    private RoomGroupEdit capture_group() =>
        groupSelection.Count < 2 ? null : RoomGroupEdit.capture_room_transform(DataContext as UndertaleRoom, groupSelection);

    private void push_group_undo(RoomGroupEdit edit)
    {
        var marker = new UndertaleRoom.GameObject();
        groupUndo.Add(marker, edit);
        undoStack.Push((edit.Room, marker, 0, 0, 0f, 0f, null));
    }

    private bool undo_group()
    {
        finish_room_rotation();
        finish_group_drag();
        while (undoStack.TryPeek(out var snapshot) && groupUndo.TryGetValue(snapshot.Instance, out var edit))
        {
            undoStack.Pop();
            groupUndo.Remove(snapshot.Instance);
            if (!ReferenceEquals(DataContext, edit.Room))
                continue;
            if (edit.Deleted)
            {
                if (edit.Layer != null && !edit.Room.Layers.Contains(edit.Layer))
                    continue;
                if (edit.Entries.Any(entry => edit.Room.GameObjects.Any(current => current.InstanceID == entry.Instance.InstanceID)))
                    continue;
                clear_group_selection();
                edit.restore_group_placements(roomObjDict);
            }
            else
            {
                var entries = edit.Entries.Where(entry => !entry.Instance.Nonexistent && edit.Room.GameObjects.Any(current => ReferenceEquals(current, entry.Instance)) &&
                    (entry.Instance.X != entry.X || entry.Instance.Y != entry.Y || (edit.Rotated && !entry.Instance.Rotation.Equals(entry.Rotation)))).ToArray();
                if (entries.Length == 0)
                    continue;
                clear_group_selection();
                foreach (var entry in entries)
                {
                    entry.Instance.X = entry.X;
                    entry.Instance.Y = entry.Y;
                    if (edit.Rotated)
                        entry.Instance.Rotation = entry.Rotation;
                }
            }
            OnAssetUpdated();
            return true;
        }
        return false;
    }

    internal bool handle_elements_group_key(KeyEventArgs e)
    {
        if (read_only_preview || e.Handled || is_text_editing_focus(Keyboard.FocusedElement as DependencyObject))
            return false;
        if (rotationDrag != null)
        {
            if (e.Key == Key.Escape)
                finish_room_rotation(cancel: true);
            else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
                finish_room_rotation();
            else
            {
                e.Handled = true;
                return true;
            }
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                return true;
            }
        }
        if (e.Key == Key.Escape && mainWindow.Data is UndertaleData data && copied.TryGetValue(data, out var clipboard) && clipboard.CutRoom != null)
        {
            clipboard.CutRoom = null;
            clipboard.Value = null;
            e.Handled = true;
            return true;
        }
        if (handle_group_key(e))
            return true;
        if (toggle_grid_key(e) || nudge_selected(e.Key))
        {
            e.Handled = true;
            return true;
        }
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Command_Undo(this, null);
            e.Handled = true;
            return true;
        }
        return false;
    }

    private bool nudge_selected(Key key)
    {
        if (groupSelection.Count > 1 || DataContext is not UndertaleRoom room || Keyboard.Modifiers != ModifierKeys.None ||
            (key != Key.Left && key != Key.Right && key != Key.Up && key != Key.Down))
            return false;
        DependencyObject focused = Keyboard.FocusedElement as DependencyObject;
        if (is_text_editing_focus(focused) || is_descendant_of(focused, ObjectEditor) ||
            is_descendant_of(focused, ActiveLayerOnlyButton.Parent))
            return false;
        int deltaX = key == Key.Left ? -1 : key == Key.Right ? 1 : 0;
        int deltaY = key == Key.Up ? -1 : key == Key.Down ? 1 : 0;
        if (ObjectEditor.Content is UndertaleRoom.GameObject instance && room.GameObjects.Contains(instance))
        {
            if ((deltaX < 0 && instance.X == int.MinValue) || (deltaX > 0 && instance.X == int.MaxValue) ||
                (deltaY < 0 && instance.Y == int.MinValue) || (deltaY > 0 && instance.Y == int.MaxValue))
                return false;
            undoStack.Push((room, instance, instance.X, instance.Y, instance.ScaleX, instance.ScaleY, null));
            instance.X += deltaX;
            instance.Y += deltaY;
            OnAssetUpdated();
            return true;
        }
        if (ObjectEditor.Content is UndertaleRoom.SpriteInstance sprite && RoomLayerSelection.find_owner(room, sprite) != null)
        {
            if ((deltaX < 0 && sprite.X == int.MinValue) || (deltaX > 0 && sprite.X == int.MaxValue) ||
                (deltaY < 0 && sprite.Y == int.MinValue) || (deltaY > 0 && sprite.Y == int.MaxValue))
                return false;
            undoStack.Push((room, sprite, sprite.X, sprite.Y, sprite.ScaleX, sprite.ScaleY, null));
            sprite.X += deltaX;
            sprite.Y += deltaY;
            OnAssetUpdated();
            return true;
        }
        return false;
    }

    private bool handle_group_key(KeyEventArgs e)
    {
        if (groupSelection.Count < 2)
            return false;
        if (e.Key == Key.Escape)
        {
            clear_group_selection();
            e.Handled = true;
            return true;
        }
        if (e.Key != Key.Delete || Keyboard.Modifiers != ModifierKeys.None)
            return false;
        e.Handled = true;
        if (e.IsRepeat)
            return true;
        finish_group_drag();
        var edit = capture_group();
        if (edit == null || (edit.Layer != null && !edit.Layer.IsVisible) ||
            ((ActiveLayerOnly || SoloLayerActive) && !ReferenceEquals(edit.Layer, ActiveRoomLayer)))
            return true;
        clear_group_selection();
        try
        {
            foreach (var entry in edit.Entries)
                DeleteItem(entry.Instance);
            edit.Deleted = true;
            push_group_undo(edit);
        }
        catch (Exception ex)
        {
            edit.restore_group_placements(roomObjDict);
            error_log.Report(nameof(handle_group_key) + ": ", ex);
        }
        selectedObject = null;
        OnAssetUpdated();
        return true;
    }

    private static bool is_text_editing_focus(DependencyObject focused)
    {
        DependencyObject current = focused;
        while (current != null)
        {
            if (current is TextBoxBase || current is PasswordBox)
                return true;
            string typeName = current.GetType().FullName ?? "";
            if (typeName.Contains("ICSharpCode.AvalonEdit.TextEditor", StringComparison.Ordinal))
                return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void clear_group_selection()
    {
        finish_room_rotation();
        restore_rotation_cursor();
        finish_group_drag();
        groupSelection.Clear();
        if (GetValue(GroupSelectionSnapshotProperty) != null)
            ClearValue(GroupSelectionSnapshotPropertyKey);
        foreach (var entry in groupBounds.Values)
            entry.Layer.Remove(entry.Bounds);
        groupBounds.Clear();
    }

    private void handle_group_mouse_down(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || e.ChangedButton != MouseButton.Left || DataContext is not UndertaleRoom room)
            return;
        var canvas = GetRoomCanvas();
        if (canvas == null || !is_descendant_of(e.OriginalSource as DependencyObject, canvas))
            return;
        UndertaleRoom.GameObject clicked = null;
        for (DependencyObject current = e.OriginalSource as DependencyObject; current != null && !ReferenceEquals(current, canvas); current = VisualTreeHelper.GetParent(current))
        {
            if (current is Rectangle rectangle && rectangle.DataContext is UndertaleRoom.GameObject instance)
            {
                clicked = instance;
                break;
            }
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && clicked != null && !clicked.Nonexistent && room.GameObjects.Contains(clicked))
        {
            if (room.GameObjects.Count(instance => instance.InstanceID == clicked.InstanceID) != 1 ||
                room.Layers.Where(candidate => candidate.InstancesData?.Instances != null)
                    .SelectMany(candidate => candidate.InstancesData.Instances)
                    .Count(instance => instance.InstanceID == clicked.InstanceID) > 1)
            {
                e.Handled = true;
                return;
            }
            var previous = ObjectEditor.Content as UndertaleRoom.GameObject;
            if (groupSelection.Count == 0 && previous != null && room.GameObjects.Contains(previous) && !previous.Nonexistent &&
                ReferenceEquals(RoomLayerSelection.find_owner(room, previous), RoomLayerSelection.find_owner(room, clicked)))
                groupSelection.Add(previous);
            if (groupSelection.Count > 0 && !ReferenceEquals(RoomLayerSelection.find_owner(room, groupSelection[0]), RoomLayerSelection.find_owner(room, clicked)))
                clear_group_selection();
            if (!groupSelection.Remove(clicked))
                groupSelection.Add(clicked);
            var primary = groupSelection.LastOrDefault() ?? clicked;
            groupSelecting = true;
            try
            {
                SelectObject(primary, true, false);
                if (!ReferenceEquals(ObjectEditor.Content, primary))
                    UpdateObjectEditor(primary);
            }
            finally
            {
                groupSelecting = false;
            }
            if (groupSelection.Count < 2 || RoomGroupEdit.capture_room_transform(room, groupSelection) == null)
                clear_group_selection();
            else
                SetValue(GroupSelectionSnapshotPropertyKey, groupSelection.ToArray());
            refresh_group_bounds();
            e.Handled = true;
            return;
        }
        if (groupSelection.Count > 1 && clicked != null && groupSelection.Contains(clicked) &&
            Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1)
        {
            var edit = capture_group();
            if (edit != null && canvas.CaptureMouse())
            {
                groupDrag = edit;
                groupDragCanvas = canvas;
                groupMouseStart = e.GetPosition(canvas);
                groupAnchor = clicked;
                e.Handled = true;
                return;
            }
        }
        clear_group_selection();
    }

    private bool update_group_drag(MouseEventArgs e)
    {
        var edit = groupDrag;
        var canvas = groupDragCanvas;
        if (edit == null || canvas == null) return false;
        if (!ReferenceEquals(edit.Room, DataContext))
        {
            finish_group_drag();
            return true;
        }
        Point pos = e.GetPosition(canvas);
        Vector delta = pos - groupMouseStart;
        var anchor = edit.Entries.First(entry => ReferenceEquals(entry.Instance, groupAnchor));
        double dx = Math.Round(delta.X), dy = Math.Round(delta.Y);
        if (Settings.Instance.SnapToGrid)
        {
            double gx = Math.Max(1, Math.Round(edit.Room.GridWidth)), gy = Math.Max(1, Math.Round(edit.Room.GridHeight));
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                gx = Math.Max(1, Math.Floor(gx / 2));
                gy = Math.Max(1, Math.Floor(gy / 2));
            }
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) gx = gy = 1;
            if (dx != 0) dx = Math.Round((anchor.X + dx) / gx, MidpointRounding.AwayFromZero) * gx - anchor.X;
            if (dy != 0) dy = Math.Round((anchor.Y + dy) / gy, MidpointRounding.AwayFromZero) * gy - anchor.Y;
        }
        dx = Math.Clamp(dx, edit.Entries.Max(entry => (double)int.MinValue - entry.X), edit.Entries.Min(entry => (double)int.MaxValue - entry.X));
        dy = Math.Clamp(dy, edit.Entries.Max(entry => (double)int.MinValue - entry.Y), edit.Entries.Min(entry => (double)int.MaxValue - entry.Y));
        foreach (var entry in edit.Entries)
        {
            entry.Instance.X = (int)(entry.X + dx);
            entry.Instance.Y = (int)(entry.Y + dy);
        }
        if (e.LeftButton != MouseButtonState.Pressed) finish_group_drag();
        e.Handled = true;
        return true;
    }

    private void finish_group_drag()
    {
        var edit = groupDrag;
        if (edit == null) return;
        var canvas = groupDragCanvas;
        groupDrag = null;
        groupDragCanvas = null;
        groupAnchor = null;
        if (canvas?.IsMouseCaptured == true) canvas.ReleaseMouseCapture();
        if (edit.Entries.Any(entry => entry.Instance.X != entry.X || entry.Instance.Y != entry.Y))
        {
            push_group_undo(edit);
            OnAssetUpdated();
        }
    }

    private void refresh_group_bounds()
    {
        if (groupSelection.Count < 2 || !this.IsVisible || !this.IsLoaded) return;
        if (this.DataContext is not UndertaleRoom room || groupSelection.Any(instance => !room.GameObjects.Contains(instance)))
        { clear_group_selection(); return; }
        var layerForGroup = RoomLayerSelection.find_owner(room, groupSelection[0]);
        if (layerForGroup != null && (!layerForGroup.IsVisible || ((ActiveLayerOnly || SoloLayerActive) && !ReferenceEquals(layerForGroup, ActiveRoomLayer))))
        { clear_group_selection(); return; }
        var canvas = GetRoomCanvas();
        if (canvas == null) return;
        if (currStoryboard != null)
        {
            currStoryboard.Stop(this);
            currStoryboard.Remove(this);
            currStoryboard = null;
        }
        foreach (var item in groupBounds.ToArray())
        {
            if (item.Key.DataContext is not UndertaleRoom.GameObject selected || !groupSelection.Contains(selected) ||
                !item.Key.IsVisible || !item.Key.IsHitTestVisible || !is_descendant_of(item.Key, canvas) ||
                !ReferenceEquals(AdornerLayer.GetAdornerLayer(item.Key), item.Value.Layer))
            { item.Value.Layer.Remove(item.Value.Bounds); groupBounds.Remove(item.Key); }
        }
        if (groupBounds.Count == groupSelection.Count) return;
        foreach (var rectangle in MainWindow.FindVisualChildren<System.Windows.Shapes.Rectangle>(canvas))
        {
            if (rectangle.DataContext is not UndertaleRoom.GameObject instance || !groupSelection.Contains(instance) ||
                !rectangle.IsVisible || !rectangle.IsHitTestVisible || groupBounds.ContainsKey(rectangle) ||
                AdornerLayer.GetAdornerLayer(rectangle) is not AdornerLayer layer) continue;
            var bounds = new RoomSelectionBounds(rectangle);
            layer.Add(bounds);
            groupBounds[rectangle] = (bounds, layer);
        }
    }

    private static bool is_descendant_of(DependencyObject node, DependencyObject ancestor)
    {
        while (node != null)
        {
            if (ReferenceEquals(node, ancestor))
                return true;
            try
            {
                node = VisualTreeHelper.GetParent(node);
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    private sealed class RoomSelectionBounds : Adorner
    {
        private static readonly Pen Contrast = new(Brushes.Black, 3.5);
        private static readonly Pen Outline = new(Brushes.DarkCyan, 2.5);
        private Matrix renderTransform = Matrix.Identity;

        internal RoomSelectionBounds(System.Windows.Shapes.Rectangle rectangle) : base(rectangle)
        {
            IsHitTestVisible = false;
            IsClipEnabled = true;
        }

        public override GeneralTransform GetDesiredTransform(GeneralTransform transform)
        {
            if (transform != null && transform.TryTransform(new Point(), out Point origin) &&
                transform.TryTransform(new Point(1, 0), out Point x) &&
                transform.TryTransform(new Point(0, 1), out Point y))
            {
                renderTransform = new Matrix(x.X - origin.X, x.Y - origin.Y,
                    y.X - origin.X, y.Y - origin.Y, 0, 0);
            }
            return base.GetDesiredTransform(transform);
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            Size size = AdornedElement.RenderSize;
            if (size.Width <= 0 || size.Height <= 0 || !renderTransform.HasInverse)
                return;

            var inverse = renderTransform;
            inverse.Invert();
            var geometryTransform = new MatrixTransform(renderTransform);
            drawingContext.PushTransform(new MatrixTransform(inverse));
            try
            {
                var bounds = new RectangleGeometry(new Rect(new Point(), size)) { Transform = geometryTransform };
                drawingContext.DrawGeometry(null, Contrast, bounds);
                drawingContext.DrawGeometry(null, Outline, bounds);

                double scaleX = renderTransform.Transform(new Vector(1, 0)).Length;
                double scaleY = renderTransform.Transform(new Vector(0, 1)).Length;
                double markerWidth = Math.Min(4, Math.Min(size.Width / 3, 6 / scaleX));
                double markerHeight = Math.Min(4, Math.Min(size.Height / 3, 6 / scaleY));
                double insetX = markerWidth / 2;
                double insetY = markerHeight / 2;
                double[] xs = { insetX, size.Width / 2, size.Width - insetX };
                double[] ys = { insetY, size.Height / 2, size.Height - insetY };
                for (int y = 0; y < 3; y++)
                    for (int x = 0; x < 3; x++)
                    {
                        if (x == 1 && y == 1)
                            continue;
                        var marker = new RectangleGeometry(new Rect(xs[x] - insetX, ys[y] - insetY,
                            markerWidth, markerHeight)) { Transform = geometryTransform };
                        drawingContext.DrawGeometry(Brushes.White, Contrast, marker);
                    }
            }
            finally
            {
                drawingContext.Pop();
            }
        }
    }
}
