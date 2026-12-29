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
using System.Windows.Media.Imaging;
using UndertaleModLib;
using UndertaleModLib.Models;
using static UndertaleModLib.Models.UndertaleRoom;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    public static readonly DependencyProperty RoomTilesPanelOpenProperty = DependencyProperty.Register(
        nameof(RoomTilesPanelOpen), typeof(bool), typeof(UndertaleRoomEditor), new PropertyMetadata(false));

    public bool RoomTilesPanelOpen
    {
        get => (bool)GetValue(RoomTilesPanelOpenProperty);
        set => SetValue(RoomTilesPanelOpenProperty, value);
    }

    private sealed record TileUndoRecord(UndertaleRoom Room, Layer Layer, Dictionary<(int X, int Y), uint> Cells);

    private readonly ConditionalWeakTable<UndertaleObject, TileUndoRecord> tile_undo_map = new();
    private readonly Stack<TileUndoRecord> tile_redo_stack = new();
    private Dictionary<(int X, int Y), uint> active_tile_changes;
    private Layer active_tile_stroke_layer;
    private room_tile_tool active_tile_stroke_tool;
    private bool active_tile_stroke_erase;
    private int tile_start_x;
    private int tile_start_y;
    private int tile_last_x;
    private int tile_last_y;
    private int tile_hover_x = -1;
    private int tile_hover_y = -1;
    private bool tile_hover_valid;
    private WriteableBitmap live_tile_bitmap;
    private Layer live_tile_layer;
    private byte[] live_tile_buf;
    private tile_preview_adorner tile_adorner;
    private AdornerLayer tile_adorner_layer;
    private UIElement tile_adorner_target;
    private bool tile_hooks_attached;

    private void init_inline_tiles()
    {
        if (tile_hooks_attached)
            return;
        tile_hooks_attached = true;
        RoomTilesPanelOpen = room_tiles_panel.is_panel_open;
        RoomGraphicsScroll.PreviewMouseDown += on_tile_preview_mouse_down;
        RoomGraphicsScroll.PreviewMouseMove += on_tile_preview_mouse_move;
        RoomGraphicsScroll.PreviewMouseUp += on_tile_preview_mouse_up;
        RoomGraphicsScroll.MouseLeave += (_, _) =>
        {
            tile_hover_valid = false;
            update_tile_brush_preview();
        };
        PreviewKeyDown += on_tile_preview_key_down;
        PreviewKeyUp += on_tile_preview_key_up;
        Loaded += (_, _) =>
        {
            room_tiles_panel.state_changed -= on_tile_panel_state_changed;
            room_tiles_panel.state_changed += on_tile_panel_state_changed;
            room_tiles_panel.brush_changed -= on_tile_panel_brush_changed;
            room_tiles_panel.brush_changed += on_tile_panel_brush_changed;
            room_tiles_panel.panel_open_changed -= on_tile_panel_open_changed;
            room_tiles_panel.panel_open_changed += on_tile_panel_open_changed;
            RoomTilesPanelOpen = room_tiles_panel.is_panel_open;
        };
        Unloaded += (_, _) =>
        {
            room_tiles_panel.state_changed -= on_tile_panel_state_changed;
            room_tiles_panel.brush_changed -= on_tile_panel_brush_changed;
            room_tiles_panel.panel_open_changed -= on_tile_panel_open_changed;
            clear_tile_adorner();
        };
        room_tiles_panel.state_changed += on_tile_panel_state_changed;
        room_tiles_panel.brush_changed += on_tile_panel_brush_changed;
        room_tiles_panel.panel_open_changed += on_tile_panel_open_changed;
    }

    private void on_tile_panel_open_changed(bool open)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => on_tile_panel_open_changed(open));
            return;
        }
        RoomTilesPanelOpen = open;
    }

    private void on_tile_panel_state_changed()
    {
        if (!ReferenceEquals(room_tiles_panel.active_editor, this))
        {
            clear_tile_adorner();
            return;
        }
        if (currStoryboard != null && room_tiles_panel.active_tool != room_tile_tool.none && get_active_inline_tile_layer() != null)
        {
            currStoryboard.Stop(this);
            currStoryboard.Remove(this);
            currStoryboard = null;
        }
        update_tile_brush_preview();
    }

    private void on_tile_panel_brush_changed()
    {
        if (!ReferenceEquals(room_tiles_panel.active_editor, this))
            return;
        update_tile_brush_preview();
    }

    private void sync_active_tile_layer(Layer layer, bool activatePencil = false)
    {
        init_inline_tiles();
        if (layer?.TilesData != null)
        {
            init_tile_dims(layer);
            room_tiles_panel.sync_active_tile_layer(this, layer, activatePencil);
            if (!ReferenceEquals(live_tile_layer, layer))
            {
                live_tile_bitmap = null;
                live_tile_layer = null;
            }
        }
        else if (ReferenceEquals(room_tiles_panel.active_editor, this))
        {
            room_tiles_panel.sync_active_tile_layer(this, null, false);
            clear_tile_adorner();
        }
        update_tile_brush_preview();
    }

    private void init_tile_dims(Layer layer)
    {
        if (DataContext is not UndertaleRoom room || layer?.TilesData?.Background is not { GMS2TileWidth: > 0, GMS2TileHeight: > 0 } bg)
            return;
        var tiles = layer.TilesData;
        if (tiles.TilesX == 0)
            tiles.TilesX = Math.Max(1u, (uint)Math.Ceiling(room.Width / (double)bg.GMS2TileWidth));
        if (tiles.TilesY == 0)
            tiles.TilesY = Math.Max(1u, (uint)Math.Ceiling(room.Height / (double)bg.GMS2TileHeight));
        if (tiles.TileData == null || tiles.TileData.Length != tiles.TilesY ||
            tiles.TileData.Any(row => row == null || row.Length != tiles.TilesX))
        {
            uint[][] old = tiles.TileData ?? Array.Empty<uint[]>();
            var resized = new uint[tiles.TilesY][];
            for (int y = 0; y < resized.Length; y++)
            {
                resized[y] = new uint[tiles.TilesX];
                if (y < old.Length && old[y] != null)
                    Array.Copy(old[y], resized[y], Math.Min(old[y].Length, resized[y].Length));
            }
            tiles.TileData = resized;
        }
    }

    private Layer get_active_inline_tile_layer()
    {
        if (DataContext is not UndertaleRoom room)
            return null;
        var layer = room_tiles_panel.active_layer;
        if (layer == null || !ReferenceEquals(room_tiles_panel.active_editor, this) || !room.Layers.Contains(layer))
            return null;
        if (!layer.IsVisible || layer.TilesData?.Background is not { GMS2TileWidth: > 0, GMS2TileHeight: > 0 })
            return null;
        return layer;
    }

    private bool point_to_room_tile(Point pos, Layer layer, out int tx, out int ty)
    {
        tx = 0;
        ty = 0;
        var tiles = layer?.TilesData;
        var bg = tiles?.Background;
        if (tiles == null || bg == null || bg.GMS2TileWidth == 0 || bg.GMS2TileHeight == 0)
            return false;
        double lx = pos.X - layer.XOffset;
        double ly = pos.Y - layer.YOffset;
        tx = (int)Math.Floor(lx / bg.GMS2TileWidth);
        ty = (int)Math.Floor(ly / bg.GMS2TileHeight);
        return tx >= 0 && ty >= 0 && tx < tiles.TilesX && ty < tiles.TilesY;
    }

    private TileLayerImage find_layer_tile_image(Layer layer)
    {
        if (layer?.TilesData == null || !ObjElemDict.TryGetValue(layer, out var element))
            return null;
        return element as TileLayerImage ?? MainWindow.FindVisualChild<TileLayerImage>(element);
    }

    private WriteableBitmap init_live_tile_bmp(Layer layer)
    {
        var tiles = layer?.TilesData;
        var bg = tiles?.Background;
        if (tiles == null || bg == null)
            return null;
        int w = (int)(tiles.TilesX * bg.GMS2TileWidth);
        int h = (int)(tiles.TilesY * bg.GMS2TileHeight);
        if (live_tile_bitmap == null || !ReferenceEquals(live_tile_layer, layer) ||
            live_tile_bitmap.PixelWidth != w || live_tile_bitmap.PixelHeight != h)
        {
            live_tile_bitmap = room_tiles_panel.render_tiles_bitmap(bg, tiles.TileData, (int)tiles.TilesX, (int)tiles.TilesY, mainWindow?.Data);
            live_tile_layer = layer;
            live_tile_buf = new byte[bg.GMS2TileWidth * bg.GMS2TileHeight * 4];
        }
        if (live_tile_bitmap != null && find_layer_tile_image(layer) is TileLayerImage img && !ReferenceEquals(img.Source, live_tile_bitmap))
            img.Source = live_tile_bitmap;
        return live_tile_bitmap;
    }

    private void on_tile_preview_key_down(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift &&
            active_tile_stroke_layer != null && active_tile_stroke_tool == room_tile_tool.rect)
        {
            tile_adorner?.InvalidateVisual();
            return;
        }
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox)
            return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z)
        {
            if (undo_tile_edit())
            {
                e.Handled = true;
                return;
            }
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y ||
                 Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z)
        {
            if (redo_tile_edit())
            {
                e.Handled = true;
                return;
            }
        }
        if (get_active_inline_tile_layer() == null)
            return;
        if (room_tiles_panel.active_tool == room_tile_tool.none || Keyboard.Modifiers != ModifierKeys.None)
            return;
        switch (e.Key)
        {
            case Key.X:
                room_tiles_panel.mirror_brush();
                e.Handled = true;
                break;
            case Key.Y:
                room_tiles_panel.flip_brush();
                e.Handled = true;
                break;
            case Key.Q:
                room_tiles_panel.rotate_brush_ccw();
                e.Handled = true;
                break;
            case Key.R:
                room_tiles_panel.rotate_brush_cw();
                e.Handled = true;
                break;
            case Key.B:
                TileEditorSettings.instance.BrushTiling = !TileEditorSettings.instance.BrushTiling;
                room_tiles_panel.sync_active_tile_layer(this, room_tiles_panel.active_layer, false);
                e.Handled = true;
                break;
            case Key.Escape:
                room_tiles_panel.set_tool(room_tile_tool.none);
                e.Handled = true;
                break;
        }
    }

    private void on_tile_preview_key_up(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift &&
            active_tile_stroke_layer != null && active_tile_stroke_tool == room_tile_tool.rect)
            tile_adorner?.InvalidateVisual();
    }

    private void on_tile_preview_mouse_down(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle)
            return;
        if (room_tiles_panel.active_tool == room_tile_tool.none)
            return;
        var layer = get_active_inline_tile_layer();
        if (layer == null || GetRoomCanvas() is not Canvas canvas)
            return;
        if (!is_descendant_of(e.OriginalSource as DependencyObject, RoomGraphics))
            return;
        if (!point_to_room_tile(e.GetPosition(canvas), layer, out int tx, out int ty))
            return;

        bool isRight = e.ChangedButton == MouseButton.Right;
        bool isLeft = e.ChangedButton == MouseButton.Left;
        if (!isLeft && !isRight)
            return;

        init_tile_dims(layer);
        var tiles = layer.TilesData;
        var tool = room_tiles_panel.active_tool;
        bool erase = isRight || tool == room_tile_tool.eraser;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);

        Focus();
        tile_start_x = tx;
        tile_start_y = ty;
        tile_last_x = tx;
        tile_last_y = ty;
        tile_hover_x = tx;
        tile_hover_y = ty;
        tile_hover_valid = true;

        if (isLeft && (alt || tool == room_tile_tool.pick))
        {
            active_tile_stroke_layer = layer;
            active_tile_stroke_tool = room_tile_tool.pick;
            active_tile_stroke_erase = false;
            active_tile_changes = null;
            RoomGraphicsScroll.CaptureMouse();
            pick_room_tile_region(layer, tx, ty, tx, ty);
            e.Handled = true;
            update_tile_brush_preview();
            return;
        }

        if (ctrl || tool == room_tile_tool.fill)
        {
            active_tile_changes = new();
            active_tile_stroke_layer = layer;
            fill_tile_region(tiles, tx, ty, shift, erase);
            commit_tile_stroke();
            e.Handled = true;
            update_tile_brush_preview();
            return;
        }

        active_tile_stroke_layer = layer;
        active_tile_stroke_tool = tool;
        active_tile_stroke_erase = erase;
        active_tile_changes = new();
        RoomGraphicsScroll.CaptureMouse();

        if (tool is room_tile_tool.pencil or room_tile_tool.eraser)
            paint_tile_cell(tiles, tx, ty, tx, ty, erase);

        e.Handled = true;
        update_tile_brush_preview();
    }

    private void on_tile_preview_mouse_move(object sender, MouseEventArgs e)
    {
        var layer = get_active_inline_tile_layer();
        if (layer == null || room_tiles_panel.active_tool == room_tile_tool.none || GetRoomCanvas() is not Canvas canvas)
        {
            if (tile_hover_valid)
            {
                tile_hover_valid = false;
                update_tile_brush_preview();
            }
            return;
        }
        bool inBounds = point_to_room_tile(e.GetPosition(canvas), layer, out int tx, out int ty);
        tile_hover_valid = inBounds;
        if (inBounds)
        {
            tile_hover_x = tx;
            tile_hover_y = ty;
            if (MouseCoordinates != null)
                MouseCoordinates.Text = $"Tile ({tx}, {ty})";
        }

        if (active_tile_stroke_layer != null && ReferenceEquals(active_tile_stroke_layer, layer))
        {
            int cx = Math.Clamp(tx, 0, (int)layer.TilesData.TilesX - 1);
            int cy = Math.Clamp(ty, 0, (int)layer.TilesData.TilesY - 1);
            if (active_tile_stroke_tool == room_tile_tool.pick)
            {
                pick_room_tile_region(layer, tile_start_x, tile_start_y, cx, cy);
                e.Handled = true;
            }
            else if (active_tile_stroke_tool is room_tile_tool.pencil or room_tile_tool.eraser)
            {
                if (cx != tile_last_x || cy != tile_last_y)
                {
                    int ox = TileEditorSettings.instance.BrushTiling ? tile_start_x : cx;
                    int oy = TileEditorSettings.instance.BrushTiling ? tile_start_y : cy;
                    draw_tile_line(layer.TilesData, tile_last_x, tile_last_y, cx, cy, ox, oy, active_tile_stroke_erase);
                    tile_last_x = cx;
                    tile_last_y = cy;
                }
                e.Handled = true;
            }
        }
        update_tile_brush_preview();
    }

    private void on_tile_preview_mouse_up(object sender, MouseButtonEventArgs e)
    {
        if (active_tile_stroke_layer == null)
            return;
        var layer = active_tile_stroke_layer;
        var tool = active_tile_stroke_tool;
        bool erase = active_tile_stroke_erase;
        if (ReferenceEquals(Mouse.Captured, RoomGraphicsScroll))
            RoomGraphicsScroll.ReleaseMouseCapture();

        if (GetRoomCanvas() is Canvas canvas && layer.TilesData != null)
        {
            point_to_room_tile(e.GetPosition(canvas), layer, out int tx, out int ty);
            int cx = Math.Clamp(tx, 0, (int)layer.TilesData.TilesX - 1);
            int cy = Math.Clamp(ty, 0, (int)layer.TilesData.TilesY - 1);
            if (tool == room_tile_tool.line)
                draw_tile_line(layer.TilesData, tile_start_x, tile_start_y, cx, cy, tile_start_x, tile_start_y, erase);
            else if (tool == room_tile_tool.rect)
                draw_tile_rect(layer.TilesData, tile_start_x, tile_start_y, cx, cy, tile_start_x, tile_start_y, erase,
                    Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        }

        if (tool == room_tile_tool.pick)
        {
            active_tile_stroke_layer = null;
            active_tile_changes = null;
            room_tiles_panel.set_tool(room_tile_tool.pencil);
        }
        else
        {
            commit_tile_stroke();
        }
        e.Handled = true;
        update_tile_brush_preview();
    }

    private void pick_room_tile_region(Layer layer, int x1, int y1, int x2, int y2)
    {
        var tiles = layer.TilesData;
        if (tiles?.TileData == null)
            return;
        int minX = Math.Clamp(Math.Min(x1, x2), 0, (int)tiles.TilesX - 1);
        int minY = Math.Clamp(Math.Min(y1, y2), 0, (int)tiles.TilesY - 1);
        int maxX = Math.Clamp(Math.Max(x1, x2), 0, (int)tiles.TilesX - 1);
        int maxY = Math.Clamp(Math.Max(y1, y2), 0, (int)tiles.TilesY - 1);
        int w = maxX - minX + 1;
        int h = maxY - minY + 1;
        var cells = new uint[h][];
        for (int y = 0; y < h; y++)
        {
            cells[y] = new uint[w];
            for (int x = 0; x < w; x++)
                cells[y][x] = tiles.TileData[minY + y][minX + x];
        }
        room_tiles_panel.set_rect_brush(cells, tiles.Background);
    }

    private void commit_tile_stroke()
    {
        var layer = active_tile_stroke_layer;
        var changes = active_tile_changes;
        active_tile_stroke_layer = null;
        active_tile_changes = null;
        if (layer?.TilesData == null || changes == null || changes.Count == 0 || DataContext is not UndertaleRoom room)
            return;
        var marker = new UndertaleRoom.GameObject();
        tile_undo_map.Add(marker, new TileUndoRecord(room, layer, changes));
        undoStack.Push((room, marker, 0, 0, 0f, 0f, null));
        tile_redo_stack.Clear();
        layer.TilesData.TileDataUpdated();
        room_tiles_panel.refresh_all_used_palettes();
        OnAssetUpdated();
    }

    internal bool undo_tile_edit()
    {
        if (!undoStack.TryPeek(out var snapshot) || !tile_undo_map.TryGetValue(snapshot.Instance, out var record))
            return false;
        undoStack.Pop();
        tile_undo_map.Remove(snapshot.Instance);
        if (DataContext is not UndertaleRoom room || !ReferenceEquals(room, record.Room) || !room.Layers.Contains(record.Layer))
            return true;
        var redo = apply_tile_record(record);
        tile_redo_stack.Push(new TileUndoRecord(room, record.Layer, redo));
        record.Layer.TilesData.TileDataUpdated();
        room_tiles_panel.refresh_all_used_palettes();
        tile_adorner?.InvalidateVisual();
        OnAssetUpdated();
        return true;
    }

    internal bool redo_tile_edit()
    {
        while (tile_redo_stack.Count > 0)
        {
            var record = tile_redo_stack.Pop();
            if (DataContext is not UndertaleRoom room || !ReferenceEquals(room, record.Room) || !room.Layers.Contains(record.Layer))
                continue;
            var undo = apply_tile_record(record);
            var marker = new UndertaleRoom.GameObject();
            tile_undo_map.Add(marker, new TileUndoRecord(room, record.Layer, undo));
            undoStack.Push((room, marker, 0, 0, 0f, 0f, null));
            record.Layer.TilesData.TileDataUpdated();
            room_tiles_panel.refresh_all_used_palettes();
            tile_adorner?.InvalidateVisual();
            OnAssetUpdated();
            return true;
        }
        return false;
    }

    private Dictionary<(int X, int Y), uint> apply_tile_record(TileUndoRecord record)
    {
        var tiles = record.Layer.TilesData;
        var wb = init_live_tile_bmp(record.Layer);
        var inverse = new Dictionary<(int X, int Y), uint>(record.Cells.Count);
        foreach (var pair in record.Cells)
        {
            int x = pair.Key.X;
            int y = pair.Key.Y;
            if (y < 0 || y >= tiles.TilesY || x < 0 || x >= tiles.TilesX)
                continue;
            inverse[(x, y)] = tiles.TileData[y][x];
            tiles.TileData[y][x] = pair.Value;
            if (wb != null)
                room_tiles_panel.write_tile_to_bitmap(tiles.Background, pair.Value, wb, x, y, live_tile_buf, mainWindow?.Data);
        }
        return inverse;
    }

    private void set_tile_raw(Layer.LayerTilesData tiles, int x, int y, uint value)
    {
        if (x < 0 || y < 0 || x >= tiles.TilesX || y >= tiles.TilesY)
            return;
        uint existing = tiles.TileData[y][x];
        if (existing == value)
            return;
        if (active_tile_changes != null && !active_tile_changes.ContainsKey((x, y)))
            active_tile_changes[(x, y)] = existing;
        tiles.TileData[y][x] = value;
        var layer = active_tile_stroke_layer ?? room_tiles_panel.active_layer;
        if (layer != null)
        {
            var wb = init_live_tile_bmp(layer);
            if (wb != null)
                room_tiles_panel.write_tile_to_bitmap(tiles.Background, value, wb, x, y, live_tile_buf, mainWindow?.Data);
        }
    }

    private static int tile_mod(int left, int right)
    {
        int r = left % right;
        return r < 0 ? r + right : r;
    }

    private void paint_tile_cell(Layer.LayerTilesData tiles, int x, int y, int ox, int oy, bool erase)
    {
        var brush = room_tiles_panel.brush_data;
        int size = room_tiles_panel.brush_size;
        bool multi = brush != null && (brush.TilesX > 1 || brush.TilesY > 1);
        int spanX = multi ? (int)brush.TilesX : size;
        int spanY = multi ? (int)brush.TilesY : size;
        int maxX = Math.Min(x + spanX, (int)tiles.TilesX);
        int maxY = Math.Min(y + spanY, (int)tiles.TilesY);
        for (int ty = Math.Max(y, 0); ty < maxY; ty++)
        {
            for (int tx = Math.Max(x, 0); tx < maxX; tx++)
            {
                if (erase)
                {
                    set_tile_raw(tiles, tx, ty, 0);
                }
                else if (brush?.TileData != null && brush.TilesX > 0 && brush.TilesY > 0)
                {
                    int bx = tile_mod(tx - ox, (int)brush.TilesX);
                    int by = tile_mod(ty - oy, (int)brush.TilesY);
                    uint tile = brush.TileData[by][bx];
                    if ((tile & UndertaleTileEditor.TILE_INDEX) != 0 || room_tiles_panel.brush_empty)
                        set_tile_raw(tiles, tx, ty, tile);
                }
            }
        }
    }

    private void fill_tile_region(Layer.LayerTilesData tiles, int x, int y, bool global, bool erase)
    {
        if (x < 0 || y < 0 || x >= tiles.TilesX || y >= tiles.TilesY)
            return;
        var data = tiles.TileData;
        var brush = room_tiles_panel.brush_data;
        uint replace = data[y][x];

        void apply_at(int fx, int fy)
        {
            if (erase)
            {
                set_tile_raw(tiles, fx, fy, 0);
                return;
            }
            if (brush?.TileData == null || brush.TilesX == 0 || brush.TilesY == 0)
                return;
            int bx = tile_mod(fx - x, (int)brush.TilesX);
            int by = tile_mod(fy - y, (int)brush.TilesY);
            uint tile = brush.TileData[by][bx];
            if ((tile & UndertaleTileEditor.TILE_INDEX) != 0 || room_tiles_panel.brush_empty)
                set_tile_raw(tiles, fx, fy, tile);
        }

        if (global)
        {
            for (int fy = 0; fy < tiles.TilesY; fy++)
                for (int fx = 0; fx < tiles.TilesX; fx++)
                    if (data[fy][fx] == replace)
                        apply_at(fx, fy);
            return;
        }

        var stack = new Stack<(int X, int Y)>();
        var visited = new HashSet<(int X, int Y)>();
        stack.Push((x, y));
        while (stack.Count > 0)
        {
            var pt = stack.Pop();
            if (!visited.Add(pt))
                continue;
            if (data[pt.Y][pt.X] != replace)
                continue;
            apply_at(pt.X, pt.Y);
            if (data[pt.Y][pt.X] == replace)
                continue;
            if (pt.X > 0) stack.Push((pt.X - 1, pt.Y));
            if (pt.Y > 0) stack.Push((pt.X, pt.Y - 1));
            if (pt.X < tiles.TilesX - 1) stack.Push((pt.X + 1, pt.Y));
            if (pt.Y < tiles.TilesY - 1) stack.Push((pt.X, pt.Y + 1));
        }
    }

    private void draw_tile_line(Layer.LayerTilesData tiles, int x1, int y1, int x2, int y2, int ox, int oy, bool erase)
    {
        int dx = Math.Abs(x2 - x1);
        int sx = x1 < x2 ? 1 : -1;
        int dy = -Math.Abs(y2 - y1);
        int sy = y1 < y2 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            int ax = TileEditorSettings.instance.BrushTiling ? ox : x1;
            int ay = TileEditorSettings.instance.BrushTiling ? oy : y1;
            paint_tile_cell(tiles, x1, y1, ax, ay, erase);
            if (x1 == x2 && y1 == y2)
                break;
            int e2 = 2 * err;
            if (e2 >= dy) { if (x1 == x2) break; err += dy; x1 += sx; }
            if (e2 <= dx) { if (y1 == y2) break; err += dx; y1 += sy; }
        }
    }

    private void draw_tile_rect(Layer.LayerTilesData tiles, int x1, int y1, int x2, int y2, int ox, int oy, bool erase, bool outline)
    {
        int minX = Math.Clamp(Math.Min(x1, x2), 0, (int)tiles.TilesX - 1);
        int minY = Math.Clamp(Math.Min(y1, y2), 0, (int)tiles.TilesY - 1);
        int maxX = Math.Clamp(Math.Max(x1, x2), 0, (int)tiles.TilesX - 1);
        int maxY = Math.Clamp(Math.Max(y1, y2), 0, (int)tiles.TilesY - 1);
        var brush = room_tiles_panel.brush_data;
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                if (outline && y != minY && y != maxY && x != minX && x != maxX)
                    continue;
                if (erase)
                {
                    set_tile_raw(tiles, x, y, 0);
                }
                else if (brush?.TileData != null && brush.TilesX > 0 && brush.TilesY > 0)
                {
                    int bx = tile_mod(x - ox, (int)brush.TilesX);
                    int by = tile_mod(y - oy, (int)brush.TilesY);
                    uint tile = brush.TileData[by][bx];
                    if ((tile & UndertaleTileEditor.TILE_INDEX) != 0 || room_tiles_panel.brush_empty)
                        set_tile_raw(tiles, x, y, tile);
                }
            }
        }
    }

    private void update_tile_brush_preview()
    {
        var layer = get_active_inline_tile_layer();
        var canvas = GetRoomCanvas();
        if (layer == null || room_tiles_panel.active_tool == room_tile_tool.none || !tile_hover_valid || canvas == null)
        {
            clear_tile_adorner();
            return;
        }
        var adornerLayer = AdornerLayer.GetAdornerLayer(canvas);
        if (adornerLayer == null)
            return;
        if (tile_adorner == null || !ReferenceEquals(tile_adorner_layer, adornerLayer) || !ReferenceEquals(tile_adorner_target, canvas))
        {
            clear_tile_adorner();
            tile_adorner = new tile_preview_adorner(canvas, this);
            tile_adorner_layer = adornerLayer;
            tile_adorner_target = canvas;
            adornerLayer.Add(tile_adorner);
        }
        tile_adorner.InvalidateVisual();
    }

    private void clear_tile_adorner()
    {
        if (tile_adorner != null)
            tile_adorner_layer?.Remove(tile_adorner);
        tile_adorner = null;
        tile_adorner_layer = null;
        tile_adorner_target = null;
    }

    private void collect_line_preview_cells(Layer.LayerTilesData tiles, int x1, int y1, int x2, int y2, Dictionary<(int X, int Y), (int Bx, int By)> output)
    {
        var brush = room_tiles_panel.brush_data;
        bool multi = brush != null && (brush.TilesX > 1 || brush.TilesY > 1);
        int spanX = multi ? (int)brush.TilesX : room_tiles_panel.brush_size;
        int spanY = multi ? (int)brush.TilesY : room_tiles_panel.brush_size;
        int bw = Math.Max(1, (int)(brush?.TilesX ?? 1));
        int bh = Math.Max(1, (int)(brush?.TilesY ?? 1));
        int ox = x1;
        int oy = y1;
        int dx = Math.Abs(x2 - x1);
        int sx = x1 < x2 ? 1 : -1;
        int dy = -Math.Abs(y2 - y1);
        int sy = y1 < y2 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            int ax = TileEditorSettings.instance.BrushTiling ? ox : x1;
            int ay = TileEditorSettings.instance.BrushTiling ? oy : y1;
            int maxX = Math.Min(x1 + spanX, (int)tiles.TilesX);
            int maxY = Math.Min(y1 + spanY, (int)tiles.TilesY);
            for (int ty = Math.Max(y1, 0); ty < maxY; ty++)
                for (int tx = Math.Max(x1, 0); tx < maxX; tx++)
                    output[(tx, ty)] = (tile_mod(tx - ax, bw), tile_mod(ty - ay, bh));
            if (x1 == x2 && y1 == y2)
                break;
            int e2 = 2 * err;
            if (e2 >= dy) { if (x1 == x2) break; err += dy; x1 += sx; }
            if (e2 <= dx) { if (y1 == y2) break; err += dx; y1 += sy; }
        }
    }

    private void collect_rect_preview_cells(Layer.LayerTilesData tiles, int x1, int y1, int x2, int y2, bool outline, Dictionary<(int X, int Y), (int Bx, int By)> output)
    {
        var brush = room_tiles_panel.brush_data;
        int bw = Math.Max(1, (int)(brush?.TilesX ?? 1));
        int bh = Math.Max(1, (int)(brush?.TilesY ?? 1));
        int minX = Math.Clamp(Math.Min(x1, x2), 0, (int)tiles.TilesX - 1);
        int minY = Math.Clamp(Math.Min(y1, y2), 0, (int)tiles.TilesY - 1);
        int maxX = Math.Clamp(Math.Max(x1, x2), 0, (int)tiles.TilesX - 1);
        int maxY = Math.Clamp(Math.Max(y1, y2), 0, (int)tiles.TilesY - 1);
        for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                if (outline && y != minY && y != maxY && x != minX && x != maxX)
                    continue;
                output[(x, y)] = (tile_mod(x - x1, bw), tile_mod(y - y1, bh));
            }
    }

    private sealed class tile_preview_adorner : Adorner
    {
        private readonly UndertaleRoomEditor editor;

        internal tile_preview_adorner(UIElement adornedElement, UndertaleRoomEditor editor) : base(adornedElement)
        {
            this.editor = editor;
            IsHitTestVisible = false;
        }

        private void draw_preview_cells(DrawingContext dc, Layer layer, Layer.LayerTilesData tiles, Dictionary<(int X, int Y), (int Bx, int By)> cells, bool erase)
        {
            var bg = tiles.Background;
            double tw = bg.GMS2TileWidth;
            double th = bg.GMS2TileHeight;
            double ox = layer.XOffset;
            double oy = layer.YOffset;
            var stroke = new Pen(new SolidColorBrush(erase ? Color.FromRgb(255, 95, 95) : Color.FromRgb(255, 70, 175)), 1.0);
            if (erase)
            {
                var eraseFill = new SolidColorBrush(Color.FromArgb(110, 255, 60, 60));
                foreach (var cell in cells.Keys)
                    dc.DrawRectangle(eraseFill, stroke, new Rect(ox + cell.X * tw, oy + cell.Y * th, tw, th));
                return;
            }
            var brush = room_tiles_panel.brush_data;
            var cellBitmaps = !room_tiles_panel.brush_empty ? room_tiles_panel.get_brush_cell_bitmaps(mainWindow?.Data) : null;
            var fill = new SolidColorBrush(Color.FromArgb(40, 230, 0, 140));
            if (cellBitmaps != null && brush?.TileData != null)
            {
                dc.PushOpacity(0.5);
                foreach (var pair in cells)
                {
                    int bx = pair.Value.Bx;
                    int by = pair.Value.By;
                    if (by >= 0 && by < cellBitmaps.GetLength(0) && bx >= 0 && bx < cellBitmaps.GetLength(1) && cellBitmaps[by, bx] != null)
                        dc.DrawImage(cellBitmaps[by, bx], new Rect(ox + pair.Key.X * tw, oy + pair.Key.Y * th, tw, th));
                }
                dc.Pop();
            }
            foreach (var cell in cells.Keys)
                dc.DrawRectangle(fill, stroke, new Rect(ox + cell.X * tw, oy + cell.Y * th, tw, th));
        }

        protected override void OnRender(DrawingContext dc)
        {
            var layer = editor.get_active_inline_tile_layer();
            var tiles = layer?.TilesData;
            var bg = tiles?.Background;
            if (layer == null || tiles == null || bg == null || !editor.tile_hover_valid)
                return;
            double tw = bg.GMS2TileWidth;
            double th = bg.GMS2TileHeight;
            double ox = layer.XOffset;
            double oy = layer.YOffset;
            var tool = room_tiles_panel.active_tool;

            if (editor.active_tile_stroke_layer != null && editor.active_tile_stroke_tool == room_tile_tool.pick)
            {
                int minX = Math.Clamp(Math.Min(editor.tile_start_x, editor.tile_hover_x), 0, (int)tiles.TilesX - 1);
                int minY = Math.Clamp(Math.Min(editor.tile_start_y, editor.tile_hover_y), 0, (int)tiles.TilesY - 1);
                int maxX = Math.Clamp(Math.Max(editor.tile_start_x, editor.tile_hover_x), 0, (int)tiles.TilesX - 1);
                int maxY = Math.Clamp(Math.Max(editor.tile_start_y, editor.tile_hover_y), 0, (int)tiles.TilesY - 1);
                dc.DrawRectangle(
                    new SolidColorBrush(Color.FromArgb(45, 70, 165, 255)),
                    new Pen(new SolidColorBrush(Color.FromRgb(90, 185, 255)), 1.5),
                    new Rect(ox + minX * tw, oy + minY * th, (maxX - minX + 1) * tw, (maxY - minY + 1) * th));
                return;
            }
            if (editor.active_tile_stroke_layer != null && editor.active_tile_stroke_tool == room_tile_tool.rect)
            {
                var cells = new Dictionary<(int X, int Y), (int Bx, int By)>();
                editor.collect_rect_preview_cells(tiles, editor.tile_start_x, editor.tile_start_y,
                    editor.tile_hover_x, editor.tile_hover_y, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), cells);
                draw_preview_cells(dc, layer, tiles, cells, editor.active_tile_stroke_erase);
                int minX = Math.Clamp(Math.Min(editor.tile_start_x, editor.tile_hover_x), 0, (int)tiles.TilesX - 1);
                int minY = Math.Clamp(Math.Min(editor.tile_start_y, editor.tile_hover_y), 0, (int)tiles.TilesY - 1);
                int maxX = Math.Clamp(Math.Max(editor.tile_start_x, editor.tile_hover_x), 0, (int)tiles.TilesX - 1);
                int maxY = Math.Clamp(Math.Max(editor.tile_start_y, editor.tile_hover_y), 0, (int)tiles.TilesY - 1);
                var outlinePen = new Pen(new SolidColorBrush(editor.active_tile_stroke_erase ? Color.FromRgb(255, 95, 95) : Color.FromRgb(255, 70, 175)), 1.5);
                dc.DrawRectangle(null, outlinePen, new Rect(ox + minX * tw, oy + minY * th, (maxX - minX + 1) * tw, (maxY - minY + 1) * th));
                return;
            }
            if (editor.active_tile_stroke_layer != null && editor.active_tile_stroke_tool == room_tile_tool.line)
            {
                var cells = new Dictionary<(int X, int Y), (int Bx, int By)>();
                editor.collect_line_preview_cells(tiles, editor.tile_start_x, editor.tile_start_y, editor.tile_hover_x, editor.tile_hover_y, cells);
                draw_preview_cells(dc, layer, tiles, cells, editor.active_tile_stroke_erase);
                return;
            }
            if (editor.active_tile_stroke_layer != null &&
                editor.active_tile_stroke_tool is room_tile_tool.pencil or room_tile_tool.eraser &&
                editor.active_tile_changes is { Count: > 0 } strokeCells)
            {
                var strokeBrush = room_tiles_panel.brush_data;
                int bw = Math.Max(1, (int)(strokeBrush?.TilesX ?? 1));
                int bh = Math.Max(1, (int)(strokeBrush?.TilesY ?? 1));
                var cells = new Dictionary<(int X, int Y), (int Bx, int By)>(strokeCells.Count + 1);
                foreach (var pt in strokeCells.Keys)
                {
                    int ax = TileEditorSettings.instance.BrushTiling ? editor.tile_start_x : pt.X;
                    int ay = TileEditorSettings.instance.BrushTiling ? editor.tile_start_y : pt.Y;
                    cells[pt] = (tile_mod(pt.X - ax, bw), tile_mod(pt.Y - ay, bh));
                }
                draw_preview_cells(dc, layer, tiles, cells, editor.active_tile_stroke_erase);
                return;
            }

            var fill = new SolidColorBrush(Color.FromArgb(45, 230, 0, 140));
            var stroke = new Pen(new SolidColorBrush(tool == room_tile_tool.eraser ? Color.FromRgb(255, 95, 95) : tool == room_tile_tool.pick ? Color.FromRgb(90, 185, 255) : Color.FromRgb(255, 70, 175)), 1.5);
            var brush = room_tiles_panel.brush_data;
            bool multi = brush != null && (brush.TilesX > 1 || brush.TilesY > 1);
            int spanX = tool is room_tile_tool.fill or room_tile_tool.pick ? 1 : (multi ? (int)brush.TilesX : room_tiles_panel.brush_size);
            int spanY = tool is room_tile_tool.fill or room_tile_tool.pick ? 1 : (multi ? (int)brush.TilesY : room_tiles_panel.brush_size);
            var rect = new Rect(ox + editor.tile_hover_x * tw, oy + editor.tile_hover_y * th, spanX * tw, spanY * th);
            if (tool != room_tile_tool.eraser && tool != room_tile_tool.pick && tool != room_tile_tool.fill &&
                brush != null && !room_tiles_panel.brush_empty)
            {
                var ghost = room_tiles_panel.get_brush_ghost_bitmap(mainWindow?.Data);
                if (ghost != null)
                {
                    dc.PushOpacity(0.5);
                    if (multi)
                        dc.DrawImage(ghost, rect);
                    else
                        for (int dy = 0; dy < spanY; dy++)
                            for (int dx = 0; dx < spanX; dx++)
                                dc.DrawImage(ghost, new Rect(ox + (editor.tile_hover_x + dx) * tw, oy + (editor.tile_hover_y + dy) * th, tw, th));
                    dc.Pop();
                }
            }
            var hoverFill = tool == room_tile_tool.eraser
                ? new SolidColorBrush(Color.FromArgb(65, 255, 60, 60))
                : tool == room_tile_tool.pick
                    ? new SolidColorBrush(Color.FromArgb(40, 70, 165, 255))
                    : fill;
            dc.DrawRectangle(hoverFill, stroke, rect);
        }
    }
}
