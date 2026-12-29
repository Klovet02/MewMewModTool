using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    private Canvas paintCanvas;
    private UndertaleResource paintResource;
    private UndertaleRoom paintRoom;
    private UndertaleRoom.Layer paintLayer;
    private readonly HashSet<Point> paintedCells = new();
    private Point? lastPaintCell;
    private Point last_paint_position;
    private readonly List<UndertaleObject> painted_objects = new();
    private readonly ConditionalWeakTable<UndertaleObject, List<UndertaleObject>> paint_undo = new();

    private bool begin_room_paint(MouseButtonEventArgs e)
    {
        if (e.Handled || e.ChangedButton != MouseButton.Left || Keyboard.Modifiers != ModifierKeys.Alt ||
            DataContext is not UndertaleRoom room ||
            GetRoomCanvas() is not Canvas canvas ||
            !is_descendant_of(e.OriginalSource as DependencyObject, RoomGraphics) ||
            !new Rect(canvas.RenderSize).Contains(e.GetPosition(canvas)))
            return false;
        UndertaleResource asset = gm_dock_layout.get_room_paint_resource(mainWindow);
        UndertaleRoom.Layer layer = RoomLayerSelection.find_owner(room, ObjectEditor.Content);
        bool layered = room.Flags.HasFlag(UndertaleRoom.RoomEntryFlags.IsGMS2) ||
            room.Flags.HasFlag(UndertaleRoom.RoomEntryFlags.IsGM2024_13);
        if (!(asset is UndertaleGameObject && (!layered || layer?.InstancesData != null) ||
              asset is UndertaleSprite && layered && layer?.AssetsData != null))
            return false;
        if (layered && layer?.IsVisible != true)
            return false;
        RoomGraphicsScroll.Focus();
        if (!RoomGraphicsScroll.CaptureMouse())
            return false;
        clear_group_selection();
        paintCanvas = canvas;
        paintResource = asset;
        paintRoom = room;
        paintLayer = layer;
        paintedCells.Clear();
        painted_objects.Clear();
        lastPaintCell = null;
        paint_room_at(e.GetPosition(canvas));
        e.Handled = true;
        return true;
    }

    private void end_room_paint()
    {
        var room = paintRoom;
        if (room == null)
            return;
        var layer = paintLayer;
        paintCanvas = null;
        paintResource = null;
        paintRoom = null;
        paintLayer = null;
        paintedCells.Clear();
        lastPaintCell = null;
        if (ReferenceEquals(Mouse.Captured, RoomGraphicsScroll))
            RoomGraphicsScroll.ReleaseMouseCapture();
        if (painted_objects.Count > 0)
        {
            var marker = new UndertaleRoom.GameObject();
            paint_undo.Add(marker, new List<UndertaleObject>(painted_objects));
            undoStack.Push((room, marker, 0, 0, 0f, 0f, null));
            if (ReferenceEquals(DataContext, room))
            {
                OnAssetUpdated();
                if (IsLoaded && IsVisible && (layer == null || ReferenceEquals(RoomLayerSelection.find_owner(room, ObjectEditor.Content), layer)))
                    SelectObject(painted_objects[^1], focus: false);
            }
        }
        painted_objects.Clear();
    }

    private bool undo_paint()
    {
        if (!undoStack.TryPeek(out var snapshot) || !paint_undo.TryGetValue(snapshot.Instance, out var entries))
            return false;
        undoStack.Pop();
        paint_undo.Remove(snapshot.Instance);
        if (DataContext is not UndertaleRoom room || !ReferenceEquals(room, snapshot.Room))
            return true;
        clear_group_selection();
        foreach (var entry in entries)
        {
            if (entry is UndertaleRoom.GameObject game && room.GameObjects.Contains(game))
            {
                DeleteItem(game);
                room.InstanceCreationOrderIDs?.InstanceIDs?.Remove(game.InstanceID);
            }
            else if (entry is UndertaleRoom.SpriteInstance sprite && RoomLayerSelection.find_owner(room, sprite) != null)
                DeleteItem(sprite);
        }
        OnAssetUpdated();
        return true;
    }

    private void paint_room_at(Point position)
    {
        var room = paintRoom;
        var canvas = paintCanvas;
        var asset = paintResource;
        if (room == null || canvas == null || asset == null ||
            !ReferenceEquals(DataContext, room) ||
            paintLayer != null && (!room.Layers.Contains(paintLayer) || !paintLayer.IsVisible ||
                asset is UndertaleGameObject && paintLayer.InstancesData == null ||
                asset is UndertaleSprite && paintLayer.AssetsData == null))
        {
            end_room_paint();
            return;
        }
        if (!new Rect(canvas.RenderSize).Contains(position) || position.X >= canvas.RenderSize.Width || position.Y >= canvas.RenderSize.Height)
        {
            lastPaintCell = null;
            return;
        }
        double width = Math.Max(1, (double)room.GridWidth), height = Math.Max(1, (double)room.GridHeight);
        Point cell = new(Math.Floor(position.X / width), Math.Floor(position.Y / height));
        Point previous = lastPaintCell ?? cell;
        Point start = lastPaintCell.HasValue ? last_paint_position : position;
        lastPaintCell = cell;
        last_paint_position = position;
        double dx = position.X - start.X, dy = position.Y - start.Y;
        int sx = Math.Sign(dx), sy = Math.Sign(dy);
        double tx = sx == 0 ? double.PositiveInfinity :
            ((previous.X + (sx > 0 ? 1 : 0)) * width - start.X) / dx;
        double ty = sy == 0 ? double.PositiveInfinity :
            ((previous.Y + (sy > 0 ? 1 : 0)) * height - start.Y) / dy;
        double step_x = sx == 0 ? double.PositiveInfinity : width / Math.Abs(dx);
        double step_y = sy == 0 ? double.PositiveInfinity : height / Math.Abs(dy);
        Point next = previous;
        while (true)
        {
            if (paintedCells.Add(next))
            {
                Point target = new(next.X * width, next.Y * height);
                if (!Settings.Instance.SnapToGrid && next == cell)
                    target = position;
                try
                {
                    var placed = Canvas_Drop(asset, target, painting: true, paint_layer: paintLayer);
                    if (placed != null)
                    {
                        painted_objects.Add(placed);
                        if (painted_objects.Count == 1)
                            OnAssetUpdated();
                    }
                    if (!ReferenceEquals(paintRoom, room))
                        break;
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(paint_room_at) + ": ", ex);
                    end_room_paint();
                    break;
                }
            }
            if (next == cell)
                break;
            if (next.X == cell.X)
                tx = double.PositiveInfinity;
            if (next.Y == cell.Y)
                ty = double.PositiveInfinity;
            double crossing = Math.Min(tx, ty);
            if (tx == crossing)
            {
                next.X += sx;
                tx += step_x;
            }
            if (ty == crossing)
            {
                next.Y += sy;
                ty += step_y;
            }
        }
    }
}
