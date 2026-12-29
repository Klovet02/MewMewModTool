using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace UndertaleModTool;

public partial class UndertaleTileEditor
{
    private enum PaletteMode { Full, Used, Nearby }
    private PaletteMode paletteMode = PaletteMode.Full;
    private uint selectedTileId;
    private readonly Dictionary<uint, Border> tileCells = new();
    private bool paletteRefreshQueued;

    private void init_palette_modes()
    {
        Loaded += (_, _) => clean_palette();
        FullPaletteButton.Click += (_, _) => set_palette_mode(PaletteMode.Full, 0);
        UsedPaletteButton.Click += (_, _) => set_palette_mode(PaletteMode.Used, 0);
        NearbyPaletteButton.Click += (_, _) => set_palette_mode(PaletteMode.Nearby, current_brush_tile());
        update_mode_buttons();
    }

    private void clean_palette()
    {
        var bg = PaletteTilesData.Background;
        if (bg == null || bg.GMS2TileWidth == 0 || bg.GMS2TileCount == 0)
            return;
        uint columns = (uint)Math.Max(1, Math.Floor(palette_available_width(bg.GMS2TileWidth) / bg.GMS2TileWidth));
        columns = Math.Min(columns, bg.GMS2TileCount);
        if (columns != PaletteColumns) PaletteColumns = columns;
    }

    private double palette_available_width(uint tileWidth)
    {
        double available = PaletteScroll.ViewportWidth;
        if (double.IsNaN(available) || available < tileWidth * 2)
            available = Math.Max(320, Math.Min(640, ActualWidth * 0.48));
        return Math.Max(tileWidth, available - 24);
    }

    private void update_mode_buttons()
    {
        update_mode_button(FullPaletteButton, paletteMode == PaletteMode.Full);
        update_mode_button(UsedPaletteButton, paletteMode == PaletteMode.Used);
        update_mode_button(NearbyPaletteButton, paletteMode == PaletteMode.Nearby);
    }

    private static void update_mode_button(Button button, bool active)
    {
        button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        button.BorderThickness = new Thickness(active ? 2 : 1);
        button.SetResourceReference(Control.BackgroundProperty, active ? SystemColors.HighlightBrushKey : SystemColors.ControlBrushKey);
        button.SetResourceReference(Control.ForegroundProperty, active ? SystemColors.HighlightTextBrushKey : SystemColors.ControlTextBrushKey);
    }

    private void set_palette_mode(PaletteMode mode, uint centerTileId)
    {
        paletteMode = mode;
        PaletteScroll.Visibility = mode == PaletteMode.Full ? Visibility.Visible : Visibility.Collapsed;
        FilteredPaletteScroll.Visibility = mode == PaletteMode.Full ? Visibility.Collapsed : Visibility.Visible;
        if (mode == PaletteMode.Full)
        {
            FilteredPaletteScroll.Content = null;
            tileCells.Clear();
            FindPaletteCursor();
        }
        else
        {
            PaletteCursorVisibility = Visibility.Hidden;
            make_filtered_palette(centerTileId);
        }
        update_mode_buttons();
    }

    private void make_filtered_palette(uint centerTileId)
    {
        var background = PaletteTilesData.Background;
        if (background == null || PaletteLayerImage.Source is not BitmapSource source ||
            background.GMS2TileWidth == 0 || background.GMS2TileHeight == 0)
            return;
        var logicalIds = TilePaletteSelection.logical_ids(background.GMS2TileIds.Select(x => x.ID), (int)background.GMS2ItemsPerTileCount);
        var logicalIndex = new Dictionary<uint, int>();
        for (int i = 0; i < logicalIds.Count; i++)
            logicalIndex.TryAdd(logicalIds[i], i);
        var shown = paletteMode == PaletteMode.Used ? TilePaletteSelection.used(logicalIds, TilesData.TileData) :
            TilePaletteSelection.nearby(logicalIds, centerTileId, selectedTileId, current_brush_tile());
        int columns = (int)Math.Max(1u, PaletteColumns);
        int tileWidth = (int)background.GMS2TileWidth;
        int tileHeight = (int)background.GMS2TileHeight;
        int visibleColumns = Math.Min(Math.Max(1, shown.Count), Math.Max(1, (int)Math.Floor(palette_available_width(background.GMS2TileWidth) / tileWidth)));
        int rows = Math.Max(1, (int)Math.Ceiling(shown.Count / (double)visibleColumns));
        var grid = new UniformGrid
        {
            Columns = visibleColumns, Rows = rows, Width = visibleColumns * tileWidth, Height = rows * tileHeight,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Background = create_checker_brush(), SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(grid, BitmapScalingMode.NearestNeighbor);
        tileCells.Clear();
        foreach (uint id in shown)
        {
            int index = logicalIndex[id];
            int sx = index % columns * tileWidth;
            int sy = index / columns * tileHeight;
            if (sx + tileWidth > source.PixelWidth || sy + tileHeight > source.PixelHeight)
                continue;
            var image = new Image
            {
                Source = new CroppedBitmap(source, new Int32Rect(sx, sy, tileWidth, tileHeight)),
                Width = tileWidth, Height = tileHeight, Stretch = Stretch.None,
                IsHitTestVisible = false, SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            var cell = new Border
            {
                Width = tileWidth, Height = tileHeight, BorderThickness = new Thickness(1),
                BorderBrush = Brushes.DimGray, Background = grid.Background, Child = image,
                Cursor = Cursors.Hand, Tag = id, ToolTip = "Tile ID " + id
            };
            cell.MouseLeftButtonDown += (_, e) => { select_filtered_tile(id); e.Handled = true; };
            tileCells[id] = cell;
            grid.Children.Add(cell);
        }
        FilteredPaletteScroll.Content = grid;
        uint current = current_brush_tile();
        set_filtered_selection(current != 0 ? current : selectedTileId);
        FilteredPaletteScroll.ScrollToHome();
    }

    private void select_filtered_tile(uint id)
    {
        BrushTilesData.TilesX = 1;
        BrushTilesData.TilesY = 1;
        BrushTilesData.TileData = new[] { new[] { id } };
        UpdateBrush();
        RefreshBrush++;
        selectedTileId = id;
        set_filtered_selection(id);
        if (paletteMode == PaletteMode.Used && NearOnPickBox.IsChecked == true)
            set_palette_mode(PaletteMode.Nearby, id);
    }

    private uint current_brush_tile()
    {
        foreach (var row in BrushTilesData.TileData ?? Array.Empty<uint[]>())
            if (row != null)
                foreach (uint raw in row)
                    if ((raw & TILE_INDEX) != 0) return raw & TILE_INDEX;
        return selectedTileId;
    }

    private void set_filtered_selection(uint id)
    {
        foreach (var pair in tileCells)
        {
            bool active = pair.Key == (id & TILE_INDEX);
            pair.Value.BorderBrush = active ? Brushes.Red : Brushes.DimGray;
            pair.Value.BorderThickness = new Thickness(active ? 2 : 1);
        }
        if ((id & TILE_INDEX) != 0) selectedTileId = id & TILE_INDEX;
    }

    private void refresh_palette_after_room_mouse_up(MouseButtonEventArgs e)
    {
        if (paletteMode != PaletteMode.Used || !TilesScroll.IsMouseOver) return;
        bool pickRequested = e.ChangedButton == MouseButton.Middle ||
            e.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        if (pickRequested && NearOnPickBox.IsChecked == true && current_brush_tile() != 0)
            set_palette_mode(PaletteMode.Nearby, current_brush_tile());
        else
            make_filtered_palette(0);
    }

    private void queue_filtered_palette_refresh()
    {
        if (paletteMode == PaletteMode.Full || paletteRefreshQueued || !IsLoaded) return;
        paletteRefreshQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            paletteRefreshQueued = false;
            if (IsLoaded && paletteMode != PaletteMode.Full)
                make_filtered_palette(current_brush_tile());
        }), DispatcherPriority.ContextIdle);
    }

    private static Brush create_checker_brush()
    {
        var light = new SolidColorBrush(Color.FromRgb(232, 232, 232));
        var white = new SolidColorBrush(Color.FromRgb(250, 250, 250));
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(white, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        var checks = new GeometryGroup();
        checks.Children.Add(new RectangleGeometry(new Rect(0, 0, 8, 8)));
        checks.Children.Add(new RectangleGeometry(new Rect(8, 8, 8, 8)));
        drawing.Children.Add(new GeometryDrawing(light, null, checks));
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 16, 16), Stretch = Stretch.None
        };
        brush.Freeze();
        return brush;
    }
}
