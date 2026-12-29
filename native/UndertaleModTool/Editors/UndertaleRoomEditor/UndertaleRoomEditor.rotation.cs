using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    private (UndertaleRoom Room, RoomGroupEdit Group, UndertaleRoom.SpriteInstance Sprite, float Rotation)? rotationDrag;
    private Canvas rotationCanvas;
    private Point rotationPivot;
    private double rotationLastAngle, rotationDelta;
    private UndertaleObject rotationTarget;
    private Rectangle rotationRectangle;
    private Cursor originalRotationCursor;
    private bool rotationCursorActive;

    private void set_rotation_cursor(Cursor cursor = null)
    {
        if (!rotationCursorActive)
            originalRotationCursor = Cursor;
        SetCurrentValue(CursorProperty, cursor ?? RoomRotationCursor.Value);
        rotationCursorActive = true;
    }

    private void restore_rotation_cursor()
    {
        if (!rotationCursorActive)
            return;
        SetCurrentValue(CursorProperty, originalRotationCursor);
        rotationCursorActive = false;
    }

    private static readonly Lazy<Cursor> RoomRotationCursor = new(() =>
    {
        try
        {
            using var packed = new MemoryStream(Convert.FromBase64String("H4sIAAAAAAAC/+1W30uTURg+c4IQuBxGhcISgjDRmyBButjyphvvuujKC6P+gKAuWhdrXniXYhB6I+RNC4wkKYdhpDFn5hRRh1GT5ubmsP3edN/8frw9JyeYqbgfMYK94+H7djjved73nOd9z8dYGVOxujrGqvB7WcXYWcZYPYAhZgBUv98Yn/CXEVEJJZRwQsAagXVeOhkMAWVAP3DzH3FeBuwGg+F9IBDYgRE3u90eqKmpuTI3Nzfb0dERycTjAq4Wiru9vf0R1qfh4WG5qanpzsLCwmeHw2Gdmpp6NjY21mq1Ws9vbGwIPB6v15tGjB7wPywE98TExINkMkmhUIhGRkY6j5s7OTl5H/yJmZkZS2bPXgO389jziunpaf/q6urP0dFRXTa+KytfvxuNRnfmPC5ly41cKs1ms2O3PWcfu8vl8m5vb1NDQ4OINd5m6z8/P/+Ja6y8vHwox3OrTSQSCrQSBH9Ptv4+ny+1uLj4LR/tIIcep9P5MXMVarLxhaZr8SzLV7/Qz7Xq6mof+J8Xo1ehbtLIJQ3+d8XgD4fDKdSjBP43xeCPx+Mi+hSvwSdF4FeJokgWi4Xz38ijD1Xl4ufxeIy8eaB/x3Plbmtru57pYSlgHDDyu+gkvpubm4lYLMZ97+bCPTv7pVWWZdra2qKlpSXq6+uj5ubmvTuX11TFUb42m+0Vz723t3c919zRO07x8zto6Guk0Wh+HOXX3d39gse9trYmHRfjSRAMBmMH+aPRKGm12sYDGjkD3BscHAwrikLQvdTV1XUuXw273e7x/dz8TmhpaaF9mgjodLr0wMAA8bPmFolEQnjXFqKGnMvLt/a4U6kU8dy4SZKkIBaZ7/OeYSyJsc5C1zHOW8SeR/1+fyW+cy4iv6fQpE0QBIco7nwAb78ky/Wlb+MS/lMcbtHTRI/VmKEm5YKNJL1gEmgXafxLk6KnPyDpySSZlArJJKkEktRRUtRmUrg/w1pMfyjNLyNn/eG+EAAA"));
            using var gzip = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionMode.Decompress);
            using var cursor = new MemoryStream();
            gzip.CopyTo(cursor);
            cursor.Position = 0;
            return new Cursor(cursor);
        }
        catch
        {
            return Cursors.Cross;
        }
    });

    private System.Windows.Shapes.Rectangle get_rotation_rectangle(Canvas canvas, UndertaleObject instance)
    {
        if (groupSelection.Count > 1)
            return groupBounds.Keys.OfType<System.Windows.Shapes.Rectangle>()
                .FirstOrDefault(r => ReferenceEquals(r.DataContext, instance));
        if (!ReferenceEquals(rotationTarget, instance) || rotationRectangle == null ||
            !ReferenceEquals(rotationRectangle.DataContext, instance) || !rotationRectangle.IsDescendantOf(canvas) ||
            !rotationRectangle.IsVisible || !rotationRectangle.IsHitTestVisible)
        {
            rotationTarget = instance;
            rotationRectangle = MainWindow.FindVisualChildren<System.Windows.Shapes.Rectangle>(canvas)
                .FirstOrDefault(r => ReferenceEquals(r.DataContext, instance) && r.IsVisible && r.IsHitTestVisible);
        }
        return rotationRectangle;
    }

    private bool get_rot_hit(MouseEventArgs e, out Canvas canvas,
        out UndertaleObject[] selection, out Point pivot)
    {
        canvas = null;
        selection = null;
        pivot = default;
        if (Keyboard.Modifiers != ModifierKeys.None || RoomGraphicsScroll == null ||
            DataContext is not UndertaleRoom room ||
            GetRoomCanvas() is not Canvas roomCanvas ||
            !is_descendant_of(e.OriginalSource as DependencyObject, roomCanvas)) return false;
        var selected = selectedObject;
        if (selected is not (UndertaleRoom.GameObject or UndertaleRoom.SpriteInstance)) return false;
        selection = groupSelection.Count > 1 ? groupSelection.Cast<UndertaleObject>().ToArray() : new[] { selected };
        var layer = RoomLayerSelection.find_owner(room, selected);
        if (layer != null && (!layer.IsVisible || ((ActiveLayerOnly || SoloLayerActive) && !ReferenceEquals(layer, ActiveRoomLayer))))
            return false;
        var bounds = Rect.Empty;
        bool near = false;
        Point spritePivot = default;
        Point mouse = e.GetPosition(RoomGraphicsScroll);
        foreach (var instance in selection)
        {
            if (instance is UndertaleRoom.GameObject game && (game.Nonexistent || !room.GameObjects.Contains(game))) return false;
            if (instance is UndertaleRoom.SpriteInstance sprite &&
                (sprite.Sprite == null || RoomLayerSelection.find_owner(room, sprite)?.AssetsData?.Sprites?.Contains(sprite) != true)) return false;
            var rectangle = get_rotation_rectangle(roomCanvas, instance);
            if (rectangle == null || !rectangle.IsVisible || !rectangle.IsHitTestVisible ||
                rectangle.RenderSize.Width <= 0 || rectangle.RenderSize.Height <= 0) return false;
            var local = new Rect(rectangle.RenderSize);
            if (!rectangle.IsDescendantOf(roomCanvas) || !rectangle.IsDescendantOf(RoomGraphicsScroll)) return false;
            var screen = rectangle.TransformToAncestor(RoomGraphicsScroll);
            if (screen.Inverse == null || !screen.Inverse.TryTransform(mouse, out Point localMouse)) return false;
            if (local.Contains(localMouse)) return false;
            Point[] corners = { screen.Transform(local.TopLeft), screen.Transform(local.TopRight),
                screen.Transform(local.BottomRight), screen.Transform(local.BottomLeft) };
            for (int i = 0; i < corners.Length; i++)
            {
                Point a = corners[i], b = corners[(i + 1) % corners.Length];
                Vector segment = b - a;
                double length = segment.LengthSquared;
                if (length <= 0) continue;
                double t = Math.Clamp(Vector.Multiply(mouse - a, segment) / length, 0, 1);
                double distance = (mouse - (a + segment * t)).Length;
                if (distance >= 2 && distance <= 12) near = true;
            }
            var toCanvas = rectangle.TransformToAncestor(roomCanvas);
            bounds.Union(toCanvas.TransformBounds(local));
            if (instance is UndertaleRoom.SpriteInstance graphic)
            {
                Point origin = new(-graphic.SpriteXOffset, -graphic.SpriteYOffset);
                if (rectangle.RenderTransform is System.Windows.Media.TransformGroup transforms &&
                    transforms.Children.OfType<System.Windows.Media.RotateTransform>().FirstOrDefault() is System.Windows.Media.RotateTransform visualRotation)
                    origin = new Point(visualRotation.CenterX, visualRotation.CenterY);
                spritePivot = toCanvas.Transform(origin);
            }
        }
        if (!near) return false;
        pivot = selection.Length == 1 ? selected switch
        {
            UndertaleRoom.GameObject game => new Point(game.X, game.Y),
            UndertaleRoom.SpriteInstance => spritePivot,
            _ => default
        } : new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        if ((e.GetPosition(roomCanvas) - pivot).LengthSquared < 0.0001) return false;
        canvas = roomCanvas;
        return true;
    }

    private bool begin_room_rot(MouseButtonEventArgs e)
    {
        if (e.Handled || e.ClickCount != 1 || e.ChangedButton != MouseButton.Left ||
            !get_rot_hit(e, out Canvas canvas, out var selection, out Point pivot)) return false;
        var room = DataContext as UndertaleRoom;
        var sprite = selection.Length == 1 ? selection[0] as UndertaleRoom.SpriteInstance : null;
        RoomGroupEdit edit = null;
        if (sprite != null)
        {
            if (!float.IsFinite(sprite.Rotation)) return false;
        }
        else
        {
            edit = RoomGroupEdit.capture_room_transform(room, selection.OfType<UndertaleRoom.GameObject>().ToArray());
            if (edit == null || edit.Entries.Any(entry => !float.IsFinite(entry.Rotation))) return false;
            edit.Rotated = true;
        }
        if (!canvas.CaptureMouse()) return false;
        rotationDrag = (room, edit, sprite, sprite?.Rotation ?? 0);
        rotationCanvas = canvas;
        rotationPivot = pivot;
        Vector start = e.GetPosition(canvas) - pivot;
        rotationLastAngle = Math.Atan2(start.Y, start.X);
        rotationDelta = 0;
        set_rotation_cursor();
        e.Handled = true;
        return true;
    }

    private bool update_room_rotation(MouseEventArgs e)
    {
        var canvas = rotationCanvas;
        if (rotationDrag is not { } drag || canvas == null) return false;
        var edit = drag.Group;
        if (!ReferenceEquals(drag.Room, DataContext) ||
            edit != null && edit.Entries.Any(entry => !drag.Room.GameObjects.Contains(entry.Instance)) ||
            drag.Sprite != null && RoomLayerSelection.find_owner(drag.Room, drag.Sprite)?.AssetsData?.Sprites?.Contains(drag.Sprite) != true)
        {
            finish_room_rotation(cancel: true);
            return true;
        }
        Vector vector = e.GetPosition(canvas) - rotationPivot;
        if (vector.LengthSquared > 0.0001)
        {
            double angle = Math.Atan2(vector.Y, vector.X);
            rotationDelta += Math.IEEERemainder(angle - rotationLastAngle, Math.PI * 2);
            rotationLastAngle = angle;
            if (drag.Sprite != null)
                drag.Sprite.Rotation = (float)(drag.Rotation - rotationDelta * 180 / Math.PI);
            else
            {
                double sin = Math.Sin(rotationDelta), cos = Math.Cos(rotationDelta);
                foreach (var entry in edit.Entries)
                {
                    if (edit.Entries.Length > 1)
                    {
                        Vector offset = new Point(entry.X, entry.Y) - rotationPivot;
                        entry.Instance.X = (int)Math.Clamp(Math.Round(rotationPivot.X + offset.X * cos - offset.Y * sin), int.MinValue, int.MaxValue);
                        entry.Instance.Y = (int)Math.Clamp(Math.Round(rotationPivot.Y + offset.X * sin + offset.Y * cos), int.MinValue, int.MaxValue);
                    }
                    entry.Instance.Rotation = (float)(entry.Rotation - rotationDelta * 180 / Math.PI);
                }
            }
        }
        if (e.LeftButton != MouseButtonState.Pressed) finish_room_rotation();
        e.Handled = true;
        return true;
    }

    private void finish_room_rotation(bool cancel = false)
    {
        if (rotationDrag is not { } drag) return;
        var edit = drag.Group;
        var canvas = rotationCanvas;
        rotationDrag = null;
        rotationCanvas = null;
        if (cancel)
        {
            if (drag.Sprite != null)
                drag.Sprite.Rotation = drag.Rotation;
            else
            {
                foreach (var entry in edit.Entries)
                {
                    entry.Instance.X = entry.X;
                    entry.Instance.Y = entry.Y;
                    entry.Instance.Rotation = entry.Rotation;
                }
            }
        }
        if (canvas?.IsMouseCaptured == true) canvas.ReleaseMouseCapture();
        restore_rotation_cursor();
        if (!cancel && drag.Sprite is { } sprite && !sprite.Rotation.Equals(drag.Rotation))
        {
            undoStack.Push((drag.Room, sprite, sprite.X, sprite.Y, sprite.ScaleX, sprite.ScaleY, drag.Rotation));
            OnAssetUpdated();
        }
        else if (!cancel && edit != null && edit.Entries.Any(entry => entry.Instance.X != entry.X || entry.Instance.Y != entry.Y || entry.Instance.Rotation != entry.Rotation))
        {
            push_group_undo(edit);
            OnAssetUpdated();
        }
    }
}
