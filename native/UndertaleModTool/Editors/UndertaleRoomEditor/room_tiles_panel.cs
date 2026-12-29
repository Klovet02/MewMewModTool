using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using UndertaleModLib;
using UndertaleModLib.Models;
using static UndertaleModLib.Models.UndertaleRoom;

namespace UndertaleModTool;

public sealed class tile_brush_entry
{
    public string name { get; set; } = string.Empty;
    public string tileset { get; set; } = string.Empty;
    public uint width { get; set; } = 1;
    public uint height { get; set; } = 1;
    public uint[][] cells { get; set; } = Array.Empty<uint[]>();
}

public sealed class tile_library_entry
{
    public string name { get; set; } = string.Empty;
    public string tileset { get; set; } = string.Empty;
    public List<tile_brush_entry> brushes { get; set; } = new();
}

internal enum room_tile_tool
{
    none,
    pencil,
    eraser,
    pick,
    fill,
    line,
    rect
}

internal sealed class room_tiles_panel : DockPanel
{
    private enum palette_mode_kind { full, used, nearby }

    private static readonly DependencyProperty is_active_prop = DependencyProperty.RegisterAttached(
        "is_active", typeof(bool), typeof(room_tiles_panel), new PropertyMetadata(false));

    private static readonly CachedTileDataLoader tile_loader = new();
    private static readonly List<WeakReference<room_tiles_panel>> instances = new();
    private static readonly Style panel_button_style = create_panel_button_style();
    private static readonly Style dark_slider_style = create_dark_slider_style();
    private static readonly Style dark_expander_style = create_dark_expander_style();

    internal static UndertaleRoomEditor active_editor { get; private set; }
    internal static Layer active_layer { get; private set; }
    internal static room_tile_tool active_tool { get; private set; } = room_tile_tool.none;
    internal static Layer.LayerTilesData brush_data { get; private set; } = new()
    {
        TilesX = 1,
        TilesY = 1,
        TileData = new[] { new uint[] { 0 } }
    };
    internal static int brush_size { get; private set; } = 1;
    internal static bool brush_empty { get; private set; } = true;
    internal static bool is_panel_open { get; private set; }
    internal static event Action state_changed;
    internal static event Action brush_changed;
    internal static event Action<bool> panel_open_changed;

    private static WriteableBitmap cached_brush_ghost;
    private static BitmapSource[,] cached_brush_cells;
    private static Layer.LayerTilesData cached_brush_source;
    private static int cached_brush_version;
    private static int brush_version = 1;

    private readonly MainWindow owner;
    private readonly TextBlock header_text;
    private readonly TextBlock empty_text;
    private readonly DockPanel body_panel;
    private readonly Image preview_image;
    private readonly Slider size_slider;
    private readonly TextBoxDark size_box;
    private readonly Dictionary<room_tile_tool, ButtonDark> tool_buttons = new();
    private readonly CheckBox tiling_box;
    private readonly CheckBox grid_box;
    private readonly CheckBox near_on_pick_box;
    private readonly ButtonDark full_button;
    private readonly ButtonDark used_button;
    private readonly ButtonDark nearby_button;
    private readonly Image fit_icon;
    private readonly Image reset_zoom_icon;
    private readonly ScrollViewer sheet_scroll;
    private readonly Canvas sheet_canvas;
    private readonly TileLayerImage sheet_image;
    private readonly Rectangle sheet_grid_rect;
    private readonly Rectangle sheet_cursor;
    private readonly ScrollViewer filtered_scroll;
    private readonly CheckBox brushes_all_box;
    private readonly StackPanel brushes_list;
    private readonly CheckBox libraries_all_box;
    private readonly StackPanel libraries_list;
    private readonly Dictionary<uint, Border> filtered_cells = new();
    private readonly Brush dark_checker_brush;

    private palette_mode_kind palette_mode = palette_mode_kind.full;
    private Layer.LayerTilesData palette_data;
    private UndertaleBackground current_tileset;
    private uint selected_tile_id;
    private double sheet_zoom = 1.0;
    private bool picking_sheet;
    private int pick_start_x;
    private int pick_start_y;
    private ScrollViewer panning_scroll;
    private Point pan_start;
    private bool syncing_ui;

    internal room_tiles_panel(MainWindow owner)
    {
        this.owner = owner;
        LastChildFill = true;
        instances.Add(new WeakReference<room_tiles_panel>(this));
        dark_checker_brush = create_checker_brush(Color.FromRgb(56, 56, 62), Color.FromRgb(74, 74, 82));

        header_text = new TextBlock
        {
            Text = "Tiles",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 6, 8, 4),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        header_text.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        SetDock(header_text, Dock.Top);
        Children.Add(header_text);

        empty_text = new TextBlock
        {
            Text = "Select a tile layer to edit tiles.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.72,
            Margin = new Thickness(8)
        };
        empty_text.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        SetDock(empty_text, Dock.Top);
        Children.Add(empty_text);

        body_panel = new DockPanel { LastChildFill = true, Visibility = Visibility.Collapsed };

        var preview_bar = new DockPanel { Margin = new Thickness(6, 0, 6, 6) };
        var preview_border = new Border
        {
            Width = 44,
            Height = 44,
            Background = dark_checker_brush,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 8, 0),
            ClipToBounds = true
        };
        preview_border.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        preview_image = new Image
        {
            Stretch = Stretch.Uniform,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(preview_image, BitmapScalingMode.NearestNeighbor);
        preview_border.Child = preview_image;
        SetDock(preview_border, Dock.Left);
        preview_bar.Children.Add(preview_border);

        var size_panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var size_row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
        size_box = new TextBoxDark { Width = 38, Text = "1", VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
        SetDock(size_box, Dock.Right);
        size_row.Children.Add(size_box);
        var size_label = new TextBlock { Text = "Size", VerticalAlignment = VerticalAlignment.Center };
        size_label.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        size_row.Children.Add(size_label);
        size_slider = new Slider
        {
            Minimum = 1,
            Maximum = 16,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            Value = 1,
            Style = dark_slider_style
        };
        size_panel.Children.Add(size_row);
        size_panel.Children.Add(size_slider);
        preview_bar.Children.Add(size_panel);
        SetDock(preview_bar, Dock.Top);
        body_panel.Children.Add(preview_bar);

        size_slider.ValueChanged += (_, _) =>
        {
            if (syncing_ui)
                return;
            set_size((int)Math.Round(size_slider.Value));
        };
        size_box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            if (int.TryParse(size_box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                set_size(parsed);
            else
                sync_size_controls();
        };
        size_box.LostFocus += (_, _) =>
        {
            if (int.TryParse(size_box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                set_size(parsed);
            else
                sync_size_controls();
        };

        var tools_panel = new WrapPanel { Margin = new Thickness(6, 0, 6, 3) };
        add_tool_button(tools_panel, room_tile_tool.none, "M 3,2 L 3,13 L 6.3,9.7 L 8.7,14.2 L 10.5,13.2 L 8.1,8.8 L 12.2,8.8 Z", true, "Select (Esc)");
        add_tool_button(tools_panel, room_tile_tool.pencil, "M 2.5,13.5 L 3.3,10.2 L 10.8,2.7 C 11.4,2.1 12.2,2.1 12.8,2.7 L 13.3,3.2 C 13.9,3.8 13.9,4.6 13.3,5.2 L 5.8,12.7 Z M 9.5,4 L 12,6.5", false, "Pencil");
        add_tool_button(tools_panel, room_tile_tool.eraser, "M 2.5,10.2 L 8.6,4.1 C 9.2,3.5 10.2,3.5 10.8,4.1 L 13.3,6.6 C 13.9,7.2 13.9,8.2 13.3,8.8 L 9.1,13 L 5.2,13 Z M 5.2,13 L 13,13 M 6.2,6.6 L 10.4,10.8", false, "Eraser (or RMB)");
        add_tool_button(tools_panel, room_tile_tool.pick, "M 3,13 L 5.2,12.5 L 11,6.7 L 9.3,5 L 3.5,10.8 Z M 8.8,4.2 L 11.8,7.2 M 10.8,3.2 C 11.6,2.4 12.8,2.4 13.4,3.1 C 14,3.7 13.9,4.9 13.1,5.6 L 11.8,6.7 L 9.3,4.2 Z", false, "Pick single or multi-tile brush (Alt+LMB)");
        add_tool_button(tools_panel, room_tile_tool.fill, "M 6.5,2.5 L 10.8,6.8 L 6,11.6 C 5.4,12.2 4.4,12.2 3.8,11.6 L 2.4,10.2 C 1.8,9.6 1.8,8.6 2.4,8 Z M 4.2,7.2 L 11.6,7.2 M 12.8,9.2 C 13.8,10.8 14,12.4 12.8,12.8 C 11.6,12.4 11.8,10.8 12.8,9.2 Z", false, "Flood fill (Shift for global, Ctrl+LMB)");
        add_tool_button(tools_panel, room_tile_tool.line, "M 3,13 L 13,3 M 2,12 L 4,12 L 4,14 L 2,14 Z M 12,2 L 14,2 L 14,4 L 12,4 Z", false, "Line");
        add_tool_button(tools_panel, room_tile_tool.rect, "M 2.5,3.5 L 13.5,3.5 L 13.5,12.5 L 2.5,12.5 Z", false, "Rectangle (Shift for outline)");
        SetDock(tools_panel, Dock.Top);
        body_panel.Children.Add(tools_panel);

        var transform_panel = new WrapPanel { Margin = new Thickness(6, 0, 6, 6) };
        transform_panel.Children.Add(make_icon_button("M 8,2 L 8,14 M 2.5,4.5 L 6,8 L 2.5,11.5 Z M 13.5,4.5 L 10,8 L 13.5,11.5 Z", false, "Mirror brush horizontally (X)", mirror_brush));
        transform_panel.Children.Add(make_icon_button("M 2,8 L 14,8 M 4.5,2.5 L 8,6 L 11.5,2.5 Z M 4.5,13.5 L 8,10 L 11.5,13.5 Z", false, "Flip brush vertically (Y)", flip_brush));
        transform_panel.Children.Add(make_icon_button("M 8,12.5 A 4.5,4.5 0 1 0 3.5,8 M 1.3,5.8 L 3.5,8.4 L 5.7,5.8", false, "Rotate brush 90° counter-clockwise (Q)", rotate_brush_ccw));
        transform_panel.Children.Add(make_icon_button("M 8,12.5 A 4.5,4.5 0 1 1 12.5,8 M 10.3,5.8 L 12.5,8.4 L 14.7,5.8", false, "Rotate brush 90° clockwise (R)", rotate_brush_cw));
        tiling_box = new CheckBox
        {
            Content = "Tiling",
            IsChecked = TileEditorSettings.instance.BrushTiling,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 2, 4, 2),
            ToolTip = "Enable tiling behavior for multi-tile brushes (B)"
        };
        grid_box = new CheckBox
        {
            Content = "Grid",
            IsChecked = TileEditorSettings.instance.ShowGridBool,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 2, 2, 2),
            ToolTip = "Show tile grid overlay (G)"
        };
        tiling_box.Click += (_, _) =>
        {
            TileEditorSettings.instance.BrushTiling = tiling_box.IsChecked == true;
            state_changed?.Invoke();
        };
        grid_box.Click += (_, _) =>
        {
            bool show = grid_box.IsChecked == true;
            TileEditorSettings.instance.ShowGridBool = show;
            sheet_grid_rect.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            state_changed?.Invoke();
        };
        transform_panel.Children.Add(tiling_box);
        transform_panel.Children.Add(grid_box);
        SetDock(transform_panel, Dock.Top);
        body_panel.Children.Add(transform_panel);

        var tabs = new TabControlDark
        {
            Margin = new Thickness(4, 0, 4, 4),
            BorderThickness = new Thickness(1)
        };
        tabs.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        tabs.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        var tab_template = TryFindResource("MewMewEditorTab") as ControlTemplate;

        var tiles_tab_body = new DockPanel { LastChildFill = true };
        var top_bar = new WrapPanel { Margin = new Thickness(4, 4, 4, 4) };
        full_button = make_compact_button("Full", "Show the complete tileset sheet", () => set_palette_mode(palette_mode_kind.full));
        used_button = make_compact_button("Used", "Show only tile IDs used in this layer", () => set_palette_mode(palette_mode_kind.used));
        nearby_button = make_compact_button("Nearby", "Show tile IDs near the current brush", () => set_palette_mode(palette_mode_kind.nearby));
        top_bar.Children.Add(full_button);
        top_bar.Children.Add(used_button);
        top_bar.Children.Add(nearby_button);

        fit_icon = new Image { Width = 16, Height = 16, Stretch = Stretch.Uniform };
        var fit_btn = make_image_button(fit_icon, "Fit tileset width to panel", fit_sheet_width);
        reset_zoom_icon = new Image { Width = 16, Height = 16, Stretch = Stretch.Uniform };
        var reset_btn = make_image_button(reset_zoom_icon, "Reset tileset zoom (1:1)", () =>
        {
            reset_sheet_pan(sheet_scroll);
            reset_sheet_pan(filtered_scroll);
            set_sheet_zoom(1.0);
        });
        fit_btn.Margin = new Thickness(4, 0, 3, 2);
        top_bar.Children.Add(fit_btn);
        top_bar.Children.Add(reset_btn);

        near_on_pick_box = new CheckBox
        {
            Content = "Near on pick",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 2, 2, 2),
            ToolTip = "While using Used, switch to Nearby after picking a tile"
        };
        top_bar.Children.Add(near_on_pick_box);
        SetDock(top_bar, Dock.Top);
        tiles_tab_body.Children.Add(top_bar);

        sheet_image = new TileLayerImage { Stretch = Stretch.None, CheckTransparency = false };
        RenderOptions.SetBitmapScalingMode(sheet_image, BitmapScalingMode.NearestNeighbor);
        sheet_grid_rect = new Rectangle { IsHitTestVisible = false };
        sheet_cursor = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(255, 70, 175)),
            StrokeThickness = 2,
            Fill = new SolidColorBrush(Color.FromArgb(40, 230, 0, 140)),
            Visibility = Visibility.Hidden,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true
        };
        Panel.SetZIndex(sheet_cursor, 50);

        sheet_canvas = new Canvas
        {
            Background = dark_checker_brush,
            SnapsToDevicePixels = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        RenderOptions.SetBitmapScalingMode(sheet_canvas, BitmapScalingMode.NearestNeighbor);
        sheet_canvas.Children.Add(sheet_image);
        sheet_canvas.Children.Add(sheet_grid_rect);
        sheet_canvas.Children.Add(sheet_cursor);
        sheet_canvas.MouseLeftButtonDown += on_sheet_mouse_down;
        sheet_canvas.MouseMove += on_sheet_mouse_move;
        sheet_canvas.MouseLeftButtonUp += on_sheet_mouse_up;

        sheet_scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            CanContentScroll = false,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
            Content = sheet_canvas,
            Background = new SolidColorBrush(Color.FromRgb(32, 32, 36))
        };

        filtered_scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            CanContentScroll = false,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(Color.FromRgb(32, 32, 36))
        };

        attach_sheet_pan(sheet_scroll);
        attach_sheet_pan(filtered_scroll);

        var sheet_host = new Grid();
        sheet_host.PreviewMouseWheel += on_sheet_wheel;
        sheet_host.Children.Add(sheet_scroll);
        sheet_host.Children.Add(filtered_scroll);
        tiles_tab_body.Children.Add(sheet_host);
        tabs.Items.Add(make_tab_item("Tiles", tiles_tab_body, tab_template));

        var brushes_body = new DockPanel { LastChildFill = true };
        var brushes_bar = new WrapPanel { Margin = new Thickness(4) };
        var save_brush_btn = make_compact_button("Save Brush", "Save current brush", save_current_brush);
        brushes_all_box = new CheckBox
        {
            Content = "All tilesets",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 2, 2, 2)
        };
        brushes_all_box.Click += (_, _) => refresh_brushes();
        brushes_bar.Children.Add(save_brush_btn);
        brushes_bar.Children.Add(brushes_all_box);
        SetDock(brushes_bar, Dock.Top);
        brushes_body.Children.Add(brushes_bar);
        brushes_list = new StackPanel { Margin = new Thickness(4) };
        brushes_body.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = brushes_list
        });
        tabs.Items.Add(make_tab_item("Brushes", brushes_body, tab_template));

        var libraries_body = new DockPanel { LastChildFill = true };
        var libraries_bar = new WrapPanel { Margin = new Thickness(4) };
        var new_lib_btn = make_compact_button("New Library", "Create a brush library", create_library);
        libraries_all_box = new CheckBox
        {
            Content = "All tilesets",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 2, 2, 2)
        };
        libraries_all_box.Click += (_, _) => refresh_libraries();
        libraries_bar.Children.Add(new_lib_btn);
        libraries_bar.Children.Add(libraries_all_box);
        SetDock(libraries_bar, Dock.Top);
        libraries_body.Children.Add(libraries_bar);
        libraries_list = new StackPanel { Margin = new Thickness(4) };
        libraries_body.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = libraries_list
        });
        tabs.Items.Add(make_tab_item("Libraries", libraries_body, tab_template));

        body_panel.PreviewMouseWheel += on_panel_wheel;
        body_panel.PreviewKeyDown += on_panel_key_down;
        body_panel.Children.Add(tabs);
        Children.Add(body_panel);

        Loaded += (_, _) =>
        {
            state_changed -= refresh_state;
            state_changed += refresh_state;
            brush_changed -= refresh_brush;
            brush_changed += refresh_brush;
            refresh_zoom_icons();
            refresh_state();
            refresh_brush();
        };
        Unloaded += (_, _) =>
        {
            state_changed -= refresh_state;
            brush_changed -= refresh_brush;
        };

        refresh_zoom_icons();
        update_mode_buttons();
        update_tool_buttons();
        refresh_state();
        refresh_brush();
    }

    internal static void notify_panel_open(bool open)
    {
        if (is_panel_open == open)
            return;
        is_panel_open = open;
        panel_open_changed?.Invoke(open);
    }

    private void refresh_zoom_icons()
    {
        var bg = NativeTheme.current(Settings.Instance).Control;
        fit_icon.Source = asset_browser_ui.GetGameMakerUiIcon("RoomFit", bg);
        reset_zoom_icon.Source = asset_browser_ui.GetGameMakerUiIcon("RoomZoomReset", bg);
    }

    internal static WriteableBitmap get_brush_ghost_bitmap(UndertaleData project)
    {
        if (brush_data?.Background == null || brush_data.TileData == null || brush_empty ||
            brush_data.TilesX == 0 || brush_data.TilesY == 0)
            return null;
        if (cached_brush_ghost != null && ReferenceEquals(cached_brush_source, brush_data) && cached_brush_version == brush_version)
            return cached_brush_ghost;
        cached_brush_ghost = render_tiles_bitmap(brush_data.Background, brush_data.TileData,
            (int)brush_data.TilesX, (int)brush_data.TilesY, project);
        cached_brush_cells = null;
        cached_brush_source = brush_data;
        cached_brush_version = brush_version;
        return cached_brush_ghost;
    }

    internal static BitmapSource[,] get_brush_cell_bitmaps(UndertaleData project)
    {
        var ghost = get_brush_ghost_bitmap(project);
        if (ghost == null || brush_data?.Background == null)
            return null;
        if (cached_brush_cells != null && ReferenceEquals(cached_brush_source, brush_data) && cached_brush_version == brush_version)
            return cached_brush_cells;
        int w = (int)brush_data.TilesX;
        int h = (int)brush_data.TilesY;
        int tw = (int)brush_data.Background.GMS2TileWidth;
        int th = (int)brush_data.Background.GMS2TileHeight;
        var cells = new BitmapSource[h, w];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if ((brush_data.TileData[y][x] & UndertaleTileEditor.TILE_INDEX) == 0)
                    continue;
                int sx = x * tw;
                int sy = y * th;
                if (sx + tw <= ghost.PixelWidth && sy + th <= ghost.PixelHeight)
                    cells[y, x] = new CroppedBitmap(ghost, new Int32Rect(sx, sy, tw, th));
            }
        cached_brush_cells = cells;
        return cached_brush_cells;
    }

    private static void invalidate_brush_cache()
    {
        brush_version++;
        cached_brush_ghost = null;
        cached_brush_cells = null;
        cached_brush_source = null;
    }

    internal static void sync_active_tile_layer(UndertaleRoomEditor editor, Layer layer, bool activatePencil = false)
    {
        active_editor = editor;
        active_layer = layer;
        if (layer?.TilesData?.Background is { GMS2TileWidth: > 0, GMS2TileHeight: > 0 } bg)
        {
            if (!ReferenceEquals(brush_data.Background, bg))
            {
                brush_data = new Layer.LayerTilesData
                {
                    Background = bg,
                    TilesX = 1,
                    TilesY = 1,
                    TileData = new[] { new uint[] { 0 } }
                };
                invalidate_brush_cache();
                update_brush_empty();
            }
            if (activatePencil && active_tool == room_tile_tool.none)
                active_tool = room_tile_tool.pencil;
        }
        else if (layer == null)
        {
            active_tool = room_tile_tool.none;
        }
        state_changed?.Invoke();
        brush_changed?.Invoke();
    }

    internal static void set_tool(room_tile_tool tool)
    {
        if (active_tool == tool)
            return;
        active_tool = tool;
        state_changed?.Invoke();
    }

    internal static void set_size(int size)
    {
        int clamped = Math.Clamp(size, 1, 16);
        if (brush_size == clamped)
            return;
        brush_size = clamped;
        brush_changed?.Invoke();
    }

    internal static void set_single_brush(uint tileId, UndertaleBackground background = null)
    {
        var bg = background ?? brush_data.Background ?? active_layer?.TilesData?.Background;
        brush_data = new Layer.LayerTilesData
        {
            Background = bg,
            TilesX = 1,
            TilesY = 1,
            TileData = new[] { new[] { tileId } }
        };
        invalidate_brush_cache();
        update_brush_empty();
        if (active_tool == room_tile_tool.none || active_tool == room_tile_tool.eraser)
            active_tool = room_tile_tool.pencil;
        brush_changed?.Invoke();
        state_changed?.Invoke();
    }

    internal static void set_rect_brush(uint[][] cells, UndertaleBackground background = null)
    {
        if (cells == null || cells.Length == 0 || cells[0] == null || cells[0].Length == 0)
            return;
        int h = cells.Length;
        int w = cells[0].Length;
        var clone = new uint[h][];
        for (int y = 0; y < h; y++)
        {
            clone[y] = new uint[w];
            if (cells[y] != null)
                Array.Copy(cells[y], clone[y], Math.Min(w, cells[y].Length));
        }
        var bg = background ?? brush_data.Background ?? active_layer?.TilesData?.Background;
        brush_data = new Layer.LayerTilesData
        {
            Background = bg,
            TilesX = (uint)w,
            TilesY = (uint)h,
            TileData = clone
        };
        invalidate_brush_cache();
        update_brush_empty();
        brush_changed?.Invoke();
    }

    internal static void mirror_brush()
    {
        var cells = brush_data?.TileData;
        if (cells == null || cells.Length == 0)
            return;
        for (int y = 0; y < brush_data.TilesY; y++)
        {
            Array.Reverse(cells[y]);
            for (int x = 0; x < brush_data.TilesX; x++)
            {
                if ((cells[y][x] & UndertaleTileEditor.TILE_ROTATE) != 0)
                    cells[y][x] ^= UndertaleTileEditor.TILE_FLIP_V;
                else
                    cells[y][x] ^= UndertaleTileEditor.TILE_FLIP_H;
            }
        }
        invalidate_brush_cache();
        brush_changed?.Invoke();
    }

    internal static void flip_brush()
    {
        var cells = brush_data?.TileData;
        if (cells == null || cells.Length == 0)
            return;
        Array.Reverse(cells);
        for (int y = 0; y < brush_data.TilesY; y++)
        {
            for (int x = 0; x < brush_data.TilesX; x++)
            {
                if ((cells[y][x] & UndertaleTileEditor.TILE_ROTATE) != 0)
                    cells[y][x] ^= UndertaleTileEditor.TILE_FLIP_H;
                else
                    cells[y][x] ^= UndertaleTileEditor.TILE_FLIP_V;
            }
        }
        invalidate_brush_cache();
        brush_changed?.Invoke();
    }

    internal static void rotate_brush_cw()
    {
        var cells = brush_data?.TileData;
        if (cells == null || cells.Length == 0)
            return;
        int w = (int)brush_data.TilesX;
        int h = (int)brush_data.TilesY;
        var next = new uint[w][];
        for (int i = 0; i < w; i++)
            next[i] = new uint[h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                uint tile = cells[y][x];
                uint flags = UndertaleTileEditor.ROTATION_CW[tile >> 28] << 28;
                next[x][h - y - 1] = (tile & UndertaleTileEditor.TILE_INDEX) | flags;
            }
        }
        brush_data = new Layer.LayerTilesData
        {
            Background = brush_data.Background,
            TilesX = (uint)h,
            TilesY = (uint)w,
            TileData = next
        };
        invalidate_brush_cache();
        brush_changed?.Invoke();
    }

    internal static void rotate_brush_ccw()
    {
        var cells = brush_data?.TileData;
        if (cells == null || cells.Length == 0)
            return;
        int w = (int)brush_data.TilesX;
        int h = (int)brush_data.TilesY;
        var next = new uint[w][];
        for (int i = 0; i < w; i++)
            next[i] = new uint[h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                uint tile = cells[y][x];
                uint flags = UndertaleTileEditor.ROTATION_CCW[tile >> 28] << 28;
                next[w - x - 1][y] = (tile & UndertaleTileEditor.TILE_INDEX) | flags;
            }
        }
        brush_data = new Layer.LayerTilesData
        {
            Background = brush_data.Background,
            TilesX = (uint)h,
            TilesY = (uint)w,
            TileData = next
        };
        invalidate_brush_cache();
        brush_changed?.Invoke();
    }

    internal static void refresh_all_used_palettes()
    {
        for (int i = instances.Count - 1; i >= 0; i--)
        {
            if (instances[i].TryGetTarget(out var panel))
                panel.refresh_used_if_active();
            else
                instances.RemoveAt(i);
        }
    }

    internal static void init_tileset_cache(Layer.LayerTilesData tilesData, UndertaleData project)
    {
        if (tilesData?.Background?.Texture == null || tilesData.Background.GMS2TileWidth == 0 || tilesData.Background.GMS2TileHeight == 0)
            return;
        tile_loader.convert(new object[] { tilesData, 1 }, "cache", false, project);
    }

    internal static WriteableBitmap render_tiles_bitmap(UndertaleBackground tileset, uint[][] cells, int width, int height, UndertaleData project)
    {
        if (tileset?.Texture == null || width <= 0 || height <= 0 || tileset.GMS2TileWidth == 0 || tileset.GMS2TileHeight == 0)
            return null;
        int tw = (int)tileset.GMS2TileWidth;
        int th = (int)tileset.GMS2TileHeight;
        var dummy = new Layer.LayerTilesData { Background = tileset, TilesX = 1, TilesY = 1, TileData = new[] { new uint[] { 0 } } };
        init_tileset_cache(dummy, project);
        var wb = new WriteableBitmap(width * tw, height * th, 96, 96, PixelFormats.Bgra32, null);
        var pixelBuf = new byte[tw * th * 4];
        for (int y = 0; y < height; y++)
        {
            if (cells == null || y >= cells.Length || cells[y] == null)
                continue;
            for (int x = 0; x < width; x++)
            {
                if (x >= cells[y].Length)
                    continue;
                write_tile_to_bitmap(tileset, cells[y][x], wb, x, y, pixelBuf, project);
            }
        }
        return wb;
    }

    internal static void write_tile_to_bitmap(UndertaleBackground tileset, uint tile, WriteableBitmap wb, int x, int y, byte[] buf, UndertaleData project)
    {
        int tw = (int)tileset.GMS2TileWidth;
        int th = (int)tileset.GMS2TileHeight;
        if (x < 0 || y < 0 || (x + 1) * tw > wb.PixelWidth || (y + 1) * th > wb.PixelHeight)
            return;
        uint id = tile & UndertaleTileEditor.TILE_INDEX;
        if (id == 0)
        {
            Array.Clear(buf, 0, buf.Length);
            wb.WritePixels(new Int32Rect(0, 0, tw, th), buf, tw * 4, x * tw, y * th);
            return;
        }
        string texName = tileset.Texture?.Name?.Content;
        if (texName is null or "PageItem Unknown Index")
            texName = ((project?.TexturePageItems.IndexOf(tileset.Texture) ?? -1) + 1).ToString();
        if (!CachedTileDataLoader.TileCache.TryGetValue(new(texName, id), out var tileBmp))
        {
            Array.Clear(buf, 0, buf.Length);
            wb.WritePixels(new Int32Rect(0, 0, tw, th), buf, tw * 4, x * tw, y * th);
            return;
        }
        uint flags = tile >> 28;
        if (flags == 0)
        {
            copy_gdi_to_bgra(tileBmp, buf, tw, th);
        }
        else
        {
            using var clone = (System.Drawing.Bitmap)tileBmp.Clone();
            switch (flags)
            {
                case 1: clone.RotateFlip(System.Drawing.RotateFlipType.RotateNoneFlipX); break;
                case 2: clone.RotateFlip(System.Drawing.RotateFlipType.RotateNoneFlipY); break;
                case 3: clone.RotateFlip(System.Drawing.RotateFlipType.RotateNoneFlipXY); break;
                case 4: clone.RotateFlip(System.Drawing.RotateFlipType.Rotate90FlipNone); break;
                case 5: clone.RotateFlip(System.Drawing.RotateFlipType.Rotate90FlipY); break;
                case 6: clone.RotateFlip(System.Drawing.RotateFlipType.Rotate90FlipX); break;
                case 7: clone.RotateFlip(System.Drawing.RotateFlipType.Rotate90FlipXY); break;
            }
            copy_gdi_to_bgra(clone, buf, tw, th);
        }
        wb.WritePixels(new Int32Rect(0, 0, tw, th), buf, tw * 4, x * tw, y * th);
    }

    private static void copy_gdi_to_bgra(System.Drawing.Bitmap bitmap, byte[] dst, int tw, int th)
    {
        var rect = new System.Drawing.Rectangle(0, 0, Math.Min(tw, bitmap.Width), Math.Min(th, bitmap.Height));
        var data = bitmap.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            int stride = tw * 4;
            for (int row = 0; row < rect.Height; row++)
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + row * data.Stride, dst, row * stride, rect.Width * 4);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static void update_brush_empty()
    {
        brush_empty = true;
        if (brush_data?.TileData == null)
            return;
        for (int y = 0; y < brush_data.TilesY; y++)
        {
            for (int x = 0; x < brush_data.TilesX; x++)
            {
                if ((brush_data.TileData[y][x] & UndertaleTileEditor.TILE_INDEX) != 0)
                {
                    brush_empty = false;
                    return;
                }
            }
        }
    }

    private static TabItemDark make_tab_item(string header, UIElement content, ControlTemplate template)
    {
        var item = new TabItemDark
        {
            Header = header,
            Content = content,
            Padding = new Thickness(9, 4, 9, 4)
        };
        if (template != null)
            item.Template = template;
        return item;
    }

    private void add_tool_button(Panel panel, room_tile_tool tool, string pathData, bool filled, string tip)
    {
        var btn = make_icon_button(pathData, filled, tip, () => set_tool(tool));
        tool_buttons[tool] = btn;
        panel.Children.Add(btn);
    }

    private static ButtonDark make_icon_button(string pathData, bool filled, string tip, Action onClick)
    {
        var icon = new Path
        {
            Data = Geometry.Parse(pathData),
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var fgBinding = new Binding(nameof(Control.Foreground))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
        };
        icon.SetBinding(Shape.StrokeProperty, fgBinding);
        if (filled)
            icon.SetBinding(Shape.FillProperty, fgBinding);
        var btn = new ButtonDark
        {
            Content = icon,
            Width = 26,
            Height = 24,
            Padding = new Thickness(2),
            Margin = new Thickness(0, 0, 3, 3),
            Style = panel_button_style,
            ToolTip = tip
        };
        btn.ClearValue(Control.ForegroundProperty);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    internal static ButtonDark make_image_button(Image image, string tip, Action onClick)
    {
        var btn = new ButtonDark
        {
            Content = image,
            Width = 26,
            Height = 24,
            Padding = new Thickness(2),
            Margin = new Thickness(0, 0, 3, 2),
            Style = panel_button_style,
            ToolTip = tip
        };
        btn.ClearValue(Control.ForegroundProperty);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    internal static ButtonDark make_compact_button(string label, string tip, Action onClick)
    {
        var btn = new ButtonDark
        {
            Content = label,
            MinWidth = 28,
            Height = 24,
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(0, 0, 3, 2),
            Style = panel_button_style,
            ToolTip = tip
        };
        btn.ClearValue(Control.ForegroundProperty);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Style create_panel_button_style()
    {
        var template = new ControlTemplate(typeof(ButtonDark));
        var chrome = new FrameworkElementFactory(typeof(Border), "Chrome");
        chrome.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        chrome.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        chrome.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter), "Content");
        presenter.SetValue(ContentPresenter.ContentSourceProperty, "Content");
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        chrome.AppendChild(presenter);
        template.VisualTree = chrome;

        var hoverInactive = new MultiTrigger();
        hoverInactive.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
        hoverInactive.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        hoverInactive.Conditions.Add(new Condition(is_active_prop, false));
        hoverInactive.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlLightBrushKey), "Chrome"));
        hoverInactive.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey), "Chrome"));
        template.Triggers.Add(hoverInactive);

        var hoverActive = new MultiTrigger();
        hoverActive.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
        hoverActive.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        hoverActive.Conditions.Add(new Condition(is_active_prop, true));
        hoverActive.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey), "Chrome"));
        hoverActive.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(SystemColors.ControlTextBrushKey), "Chrome"));
        template.Triggers.Add(hoverActive);

        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Border.OpacityProperty, 0.85, "Chrome"));
        template.Triggers.Add(pressed);

        var focused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey), "Chrome"));
        template.Triggers.Add(focused);

        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5, "Chrome"));
        template.Triggers.Add(disabled);

        var style = new Style(typeof(ButtonDark));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlBrushKey)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.ActiveBorderBrushKey)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Normal));

        var activeTrigger = new Trigger { Property = is_active_prop, Value = true };
        activeTrigger.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
        activeTrigger.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
        activeTrigger.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
        activeTrigger.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        style.Triggers.Add(activeTrigger);

        var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabledTrigger.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.GrayTextBrushKey)));
        style.Triggers.Add(disabledTrigger);

        return style;
    }

    private static Style create_dark_slider_style()
    {
        const string xaml = """
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                             TargetType="{x:Type Slider}">
                <Grid MinHeight="18">
                    <Border Height="4" VerticalAlignment="Center" CornerRadius="2" BorderThickness="1"
                            Background="{DynamicResource {x:Static SystemColors.ControlBrushKey}}"
                            BorderBrush="{DynamicResource {x:Static SystemColors.ActiveBorderBrushKey}}"/>
                    <Track x:Name="PART_Track">
                        <Track.DecreaseRepeatButton>
                            <RepeatButton Command="{x:Static Slider.DecreaseLarge}" Focusable="False">
                                <RepeatButton.Template>
                                    <ControlTemplate TargetType="{x:Type RepeatButton}">
                                        <Border Height="4" VerticalAlignment="Center" CornerRadius="2,0,0,2"
                                                Background="{DynamicResource {x:Static SystemColors.HighlightBrushKey}}"/>
                                    </ControlTemplate>
                                </RepeatButton.Template>
                            </RepeatButton>
                        </Track.DecreaseRepeatButton>
                        <Track.IncreaseRepeatButton>
                            <RepeatButton Command="{x:Static Slider.IncreaseLarge}" Focusable="False">
                                <RepeatButton.Template>
                                    <ControlTemplate TargetType="{x:Type RepeatButton}">
                                        <Border Background="Transparent"/>
                                    </ControlTemplate>
                                </RepeatButton.Template>
                            </RepeatButton>
                        </Track.IncreaseRepeatButton>
                        <Track.Thumb>
                            <Thumb Focusable="False">
                                <Thumb.Template>
                                    <ControlTemplate TargetType="{x:Type Thumb}">
                                        <Border x:Name="ThumbBody" Width="12" Height="12" CornerRadius="6" BorderThickness="1.5"
                                                Background="{DynamicResource {x:Static SystemColors.ControlLightBrushKey}}"
                                                BorderBrush="{DynamicResource {x:Static SystemColors.HighlightBrushKey}}"/>
                                        <ControlTemplate.Triggers>
                                            <Trigger Property="IsMouseOver" Value="True">
                                                <Setter TargetName="ThumbBody" Property="Background"
                                                        Value="{DynamicResource {x:Static SystemColors.HighlightBrushKey}}"/>
                                            </Trigger>
                                            <Trigger Property="IsDragging" Value="True">
                                                <Setter TargetName="ThumbBody" Property="Background"
                                                        Value="{DynamicResource {x:Static SystemColors.HighlightBrushKey}}"/>
                                            </Trigger>
                                        </ControlTemplate.Triggers>
                                    </ControlTemplate>
                                </Thumb.Template>
                            </Thumb>
                        </Track.Thumb>
                    </Track>
                </Grid>
            </ControlTemplate>
            """;
        var template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        var style = new Style(typeof(Slider));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(UIElement.SnapsToDevicePixelsProperty, true));
        return style;
    }

    private static Style create_dark_expander_style()
    {
        var template = new ControlTemplate(typeof(Expander));
        var dock = new FrameworkElementFactory(typeof(DockPanel));
        var headerBtn = new FrameworkElementFactory(typeof(ToggleButton), "HeaderSite");
        headerBtn.SetValue(DockPanel.DockProperty, Dock.Top);
        headerBtn.SetValue(ToggleButton.IsCheckedProperty, new TemplateBindingExtension(Expander.IsExpandedProperty));
        headerBtn.SetValue(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.ControlTextBrushKey));
        headerBtn.SetValue(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlLightBrushKey));
        headerBtn.SetValue(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.ActiveBorderBrushKey));
        headerBtn.SetValue(Control.BorderThicknessProperty, new Thickness(1));
        headerBtn.SetValue(Control.PaddingProperty, new Thickness(6, 4, 6, 4));
        headerBtn.SetValue(FrameworkElement.CursorProperty, Cursors.Hand);
        var hTpl = new ControlTemplate(typeof(ToggleButton));
        var hBd = new FrameworkElementFactory(typeof(Border), "Hd");
        hBd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        hBd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        hBd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        hBd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var hRow = new FrameworkElementFactory(typeof(DockPanel));
        var arrow = new FrameworkElementFactory(typeof(Path), "Arrow");
        arrow.SetValue(DockPanel.DockProperty, Dock.Left);
        arrow.SetValue(Path.DataProperty, Geometry.Parse("M 0,0 L 5,4 L 0,8 Z"));
        arrow.SetValue(Shape.FillProperty, new DynamicResourceExtension(SystemColors.ControlTextBrushKey));
        arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
        arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        arrow.SetValue(UIElement.RenderTransformOriginProperty, new Point(0.5, 0.5));
        hRow.AppendChild(arrow);
        var hContent = new FrameworkElementFactory(typeof(ContentPresenter));
        hContent.SetValue(ContentPresenter.ContentProperty, new Binding(nameof(Expander.Header)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Expander), 1) });
        hContent.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        hRow.AppendChild(hContent);
        hBd.AppendChild(hRow);
        hTpl.VisualTree = hBd;
        var expandedArrow = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        expandedArrow.Setters.Add(new Setter(Path.DataProperty, Geometry.Parse("M 0,1 L 8,1 L 4,6 Z"), "Arrow"));
        hTpl.Triggers.Add(expandedArrow);
        headerBtn.SetValue(Control.TemplateProperty, hTpl);
        dock.AppendChild(headerBtn);

        var bodyBd = new FrameworkElementFactory(typeof(Border), "ExpandSite");
        bodyBd.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        bodyBd.SetValue(Border.BorderBrushProperty, new DynamicResourceExtension(SystemColors.ActiveBorderBrushKey));
        bodyBd.SetValue(Border.BorderThicknessProperty, new Thickness(1, 0, 1, 1));
        bodyBd.SetValue(Border.PaddingProperty, new Thickness(4));
        var bodyContent = new FrameworkElementFactory(typeof(ContentPresenter));
        bodyContent.SetValue(ContentPresenter.ContentSourceProperty, "Content");
        bodyBd.AppendChild(bodyContent);
        dock.AppendChild(bodyBd);
        template.VisualTree = dock;

        var expandedBody = new Trigger { Property = Expander.IsExpandedProperty, Value = true };
        expandedBody.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "ExpandSite"));
        template.Triggers.Add(expandedBody);

        var style = new Style(typeof(Expander));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        return style;
    }

    private void update_tool_buttons()
    {
        foreach (var pair in tool_buttons)
            pair.Value.SetValue(is_active_prop, pair.Key == active_tool);
    }

    private void update_mode_buttons()
    {
        full_button.SetValue(is_active_prop, palette_mode == palette_mode_kind.full);
        used_button.SetValue(is_active_prop, palette_mode == palette_mode_kind.used);
        nearby_button.SetValue(is_active_prop, palette_mode == palette_mode_kind.nearby);
    }

    private void sync_size_controls()
    {
        syncing_ui = true;
        size_slider.Value = brush_size;
        size_box.Text = brush_size.ToString(CultureInfo.InvariantCulture);
        syncing_ui = false;
    }

    private void refresh_state()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(refresh_state);
            return;
        }
        update_tool_buttons();
        tiling_box.IsChecked = TileEditorSettings.instance.BrushTiling;
        grid_box.IsChecked = TileEditorSettings.instance.ShowGridBool;
        sheet_grid_rect.Visibility = TileEditorSettings.instance.ShowGridBool ? Visibility.Visible : Visibility.Collapsed;

        var layer = active_layer;
        if (layer?.TilesData == null)
        {
            header_text.Text = "Tiles";
            empty_text.Text = "Select a tile layer to edit tiles.";
            empty_text.Visibility = Visibility.Visible;
            body_panel.Visibility = Visibility.Collapsed;
            current_tileset = null;
            return;
        }
        string layerName = layer.LayerName?.Content ?? "Tiles";
        header_text.Text = "Tiles - " + layerName;
        var bg = layer.TilesData.Background;
        if (bg == null || bg.GMS2TileWidth == 0 || bg.GMS2TileHeight == 0)
        {
            empty_text.Text = "Set a tileset on this tile layer.";
            empty_text.Visibility = Visibility.Visible;
            body_panel.Visibility = Visibility.Collapsed;
            current_tileset = null;
            return;
        }
        empty_text.Visibility = Visibility.Collapsed;
        body_panel.Visibility = Visibility.Visible;

        if (!ReferenceEquals(current_tileset, bg))
        {
            current_tileset = bg;
            make_palette();
            refresh_brushes();
            refresh_libraries();
        }
        else if (palette_mode != palette_mode_kind.full)
        {
            make_filtered_palette();
        }
        sync_sheet_cursor();
    }

    private void refresh_brush()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(refresh_brush);
            return;
        }
        sync_size_controls();
        if (brush_data?.Background != null && brush_data.TilesX > 0 && brush_data.TilesY > 0 && !brush_empty)
            preview_image.Source = get_brush_ghost_bitmap(owner?.Data);
        else
            preview_image.Source = null;

        uint first = first_brush_tile();
        if (first != 0)
            selected_tile_id = first;
        sync_sheet_cursor();
        if (palette_mode == palette_mode_kind.nearby)
            make_filtered_palette();
        else if (palette_mode == palette_mode_kind.used)
            update_filtered_highlight();
    }

    private void refresh_used_if_active()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(refresh_used_if_active);
            return;
        }
        if (IsLoaded && palette_mode == palette_mode_kind.used)
            make_filtered_palette();
    }

    private void make_palette()
    {
        if (current_tileset == null)
            return;
        uint cols = Math.Max(1u, UndertaleTileEditor.GetPaletteColumns(current_tileset));
        palette_data = new Layer.LayerTilesData
        {
            Background = current_tileset,
            TilesX = cols
        };
        populate_sheet();
        if (palette_mode != palette_mode_kind.full)
            make_filtered_palette();
    }

    private void populate_sheet()
    {
        if (palette_data?.Background == null)
            return;
        var bg = palette_data.Background;
        uint cols = Math.Max(1u, palette_data.TilesX);
        uint rows = (uint)Math.Max(1, Math.Ceiling(bg.GMS2TileCount / (double)cols));
        palette_data.TilesX = cols;
        palette_data.TilesY = rows;

        int i = 0;
        int itemsPerTile = (int)Math.Max(1u, bg.GMS2ItemsPerTileCount);
        int count = (int)bg.GMS2TileCount * itemsPerTile;
        var data = new uint[rows][];
        for (int y = 0; y < rows; y++)
        {
            data[y] = new uint[cols];
            for (int x = 0; x < cols; x++)
            {
                data[y][x] = i < count && i < bg.GMS2TileIds.Count ? bg.GMS2TileIds[i].ID : 0;
                i += itemsPerTile;
            }
        }
        palette_data.TileData = data;

        double w = cols * bg.GMS2TileWidth;
        double h = rows * bg.GMS2TileHeight;
        sheet_canvas.Width = w;
        sheet_canvas.Height = h;
        sheet_image.Width = w;
        sheet_image.Height = h;
        sheet_image.LayerTilesData = palette_data;
        sheet_image.Source = tile_loader.convert(new object[] { palette_data, cols }, null, false, owner?.Data) as ImageSource;

        sheet_grid_rect.Width = w;
        sheet_grid_rect.Height = h;
        sheet_grid_rect.Fill = create_grid_brush(bg.GMS2TileWidth, bg.GMS2TileHeight);
        sheet_grid_rect.Visibility = TileEditorSettings.instance.ShowGridBool ? Visibility.Visible : Visibility.Collapsed;
        reset_sheet_pan(sheet_scroll);
        apply_sheet_zoom();
        sync_sheet_cursor();
    }

    private void set_sheet_zoom(double zoom, Point? anchorInScroll = null, ScrollViewer targetScroll = null)
    {
        double clamped = Math.Clamp(zoom, 0.25, 16.0);
        if (Math.Abs(clamped - sheet_zoom) < 0.0001)
            return;
        double oldZoom = sheet_zoom;
        sheet_zoom = clamped;
        ScrollViewer scroll = targetScroll ?? (palette_mode == palette_mode_kind.full ? sheet_scroll : filtered_scroll);
        if (anchorInScroll is Point p && scroll != null)
        {
            Thickness margin = (scroll.Content as FrameworkElement)?.Margin ?? default;
            double contentX = (scroll.HorizontalOffset + p.X - margin.Left) / oldZoom;
            double contentY = (scroll.VerticalOffset + p.Y - margin.Top) / oldZoom;
            apply_sheet_zoom();
            scroll.UpdateLayout();
            scroll.ScrollToHorizontalOffset(Math.Max(0, contentX * sheet_zoom + margin.Left - p.X));
            scroll.ScrollToVerticalOffset(Math.Max(0, contentY * sheet_zoom + margin.Top - p.Y));
            return;
        }
        apply_sheet_zoom();
    }

    private void fit_sheet_width()
    {
        if (sheet_canvas.Width <= 0 || sheet_scroll.ViewportWidth <= 0)
            return;
        reset_sheet_pan(sheet_scroll);
        reset_sheet_pan(filtered_scroll);
        set_sheet_zoom(Math.Max(0.25, (sheet_scroll.ViewportWidth - 8) / sheet_canvas.Width));
    }

    private void on_panel_key_down(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox)
            return;
        if (active_editor == null)
            return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z)
        {
            if (active_editor.undo_tile_edit())
                e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y ||
                 Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z)
        {
            if (active_editor.redo_tile_edit())
                e.Handled = true;
        }
    }

    private void apply_sheet_zoom()
    {
        sheet_canvas.LayoutTransform = new ScaleTransform(sheet_zoom, sheet_zoom);
        if (filtered_scroll.Content is FrameworkElement filtered)
            filtered.LayoutTransform = new ScaleTransform(sheet_zoom, sheet_zoom);
    }

    private static void reset_sheet_pan(ScrollViewer scroll)
    {
        if (scroll?.Content is FrameworkElement content && content.Margin != default)
            content.Margin = new Thickness(0);
    }

    internal static void pan_axis(double delta, double offset, double scrollable, ref double marginStart, ref double marginEnd, out double newOffset)
    {
        newOffset = offset;
        if (delta > 0)
        {
            if (marginEnd > 0)
            {
                double take = Math.Min(marginEnd, delta);
                marginEnd -= take;
                delta -= take;
            }
            if (delta > 0 && newOffset > 0)
            {
                double take = Math.Min(newOffset, delta);
                newOffset -= take;
                delta -= take;
            }
            if (delta > 0)
                marginStart += delta;
        }
        else if (delta < 0)
        {
            double rem = -delta;
            if (marginStart > 0)
            {
                double take = Math.Min(marginStart, rem);
                marginStart -= take;
                rem -= take;
            }
            if (rem > 0 && newOffset < scrollable)
            {
                double take = Math.Min(scrollable - newOffset, rem);
                newOffset += take;
                rem -= take;
            }
            if (rem > 0)
            {
                marginEnd += rem;
                newOffset += rem;
            }
        }
    }

    private void attach_sheet_pan(ScrollViewer scroll)
    {
        scroll.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle)
                return;
            panning_scroll = scroll;
            pan_start = e.GetPosition(scroll);
            scroll.CaptureMouse();
            scroll.Cursor = Cursors.SizeAll;
            e.Handled = true;
        };
        scroll.PreviewMouseMove += (_, e) =>
        {
            if (!ReferenceEquals(panning_scroll, scroll))
                return;
            if (e.MiddleButton != MouseButtonState.Pressed)
            {
                end_sheet_pan(scroll);
                return;
            }
            Point current = e.GetPosition(scroll);
            double dx = current.X - pan_start.X;
            double dy = current.Y - pan_start.Y;
            pan_start = current;
            if (scroll.Content is FrameworkElement content)
            {
                Thickness margin = content.Margin;
                double left = margin.Left, right = margin.Right, top = margin.Top, bottom = margin.Bottom;
                pan_axis(dx, scroll.HorizontalOffset, scroll.ScrollableWidth, ref left, ref right, out double newX);
                pan_axis(dy, scroll.VerticalOffset, scroll.ScrollableHeight, ref top, ref bottom, out double newY);
                bool grew = right > margin.Right || bottom > margin.Bottom || left > margin.Left || top > margin.Top;
                if (left != margin.Left || right != margin.Right || top != margin.Top || bottom != margin.Bottom)
                    content.Margin = new Thickness(left, top, right, bottom);
                if (grew)
                    scroll.UpdateLayout();
                scroll.ScrollToHorizontalOffset(Math.Max(0, newX));
                scroll.ScrollToVerticalOffset(Math.Max(0, newY));
            }
            else
            {
                scroll.ScrollToHorizontalOffset(Math.Max(0, scroll.HorizontalOffset - dx));
                scroll.ScrollToVerticalOffset(Math.Max(0, scroll.VerticalOffset - dy));
            }
            e.Handled = true;
        };
        scroll.PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || !ReferenceEquals(panning_scroll, scroll))
                return;
            end_sheet_pan(scroll);
            e.Handled = true;
        };
        scroll.LostMouseCapture += (_, _) =>
        {
            if (ReferenceEquals(panning_scroll, scroll))
                end_sheet_pan(scroll);
        };
    }

    private void end_sheet_pan(ScrollViewer scroll)
    {
        panning_scroll = null;
        if (scroll != null)
        {
            scroll.ClearValue(CursorProperty);
            if (ReferenceEquals(Mouse.Captured, scroll))
                scroll.ReleaseMouseCapture();
        }
    }

    private void on_panel_wheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            return;
        set_size(brush_size + (e.Delta > 0 ? 1 : -1));
        e.Handled = true;
    }

    private void on_sheet_wheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            set_size(brush_size + (e.Delta > 0 ? 1 : -1));
            e.Handled = true;
            return;
        }
        ScrollViewer scroll = palette_mode == palette_mode_kind.full ? sheet_scroll : filtered_scroll;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && scroll.IsVisible)
        {
            scroll.ScrollToHorizontalOffset(Math.Max(0, scroll.HorizontalOffset - e.Delta));
            e.Handled = true;
            return;
        }
        double pow = Math.Pow(2, 1.0 / 8.0);
        double factor = e.Delta >= 0 ? pow : 1.0 / pow;
        set_sheet_zoom(sheet_zoom * factor, e.GetPosition(scroll), scroll);
        e.Handled = true;
    }

    private bool point_to_sheet_cell(Point p, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (palette_data?.Background == null || palette_data.Background.GMS2TileWidth == 0 || palette_data.Background.GMS2TileHeight == 0)
            return false;
        x = (int)Math.Floor(p.X / palette_data.Background.GMS2TileWidth);
        y = (int)Math.Floor(p.Y / palette_data.Background.GMS2TileHeight);
        return x >= 0 && y >= 0 && x < palette_data.TilesX && y < palette_data.TilesY;
    }

    private void on_sheet_mouse_down(object sender, MouseButtonEventArgs e)
    {
        if (!point_to_sheet_cell(e.GetPosition(sheet_canvas), out int x, out int y))
            return;
        picking_sheet = true;
        pick_start_x = x;
        pick_start_y = y;
        sheet_canvas.CaptureMouse();
        apply_sheet_pick(x, y);
        if (active_tool == room_tile_tool.none || active_tool == room_tile_tool.eraser)
            set_tool(room_tile_tool.pencil);
        e.Handled = true;
    }

    private void on_sheet_mouse_move(object sender, MouseEventArgs e)
    {
        if (!picking_sheet || !point_to_sheet_cell(e.GetPosition(sheet_canvas), out int x, out int y))
            return;
        apply_sheet_pick(x, y);
    }

    private void on_sheet_mouse_up(object sender, MouseButtonEventArgs e)
    {
        if (!picking_sheet)
            return;
        picking_sheet = false;
        if (ReferenceEquals(Mouse.Captured, sheet_canvas))
            sheet_canvas.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void apply_sheet_pick(int x, int y)
    {
        if (palette_data?.TileData == null || palette_data.Background == null)
            return;
        int x1 = Math.Clamp(Math.Min(pick_start_x, x), 0, (int)palette_data.TilesX - 1);
        int y1 = Math.Clamp(Math.Min(pick_start_y, y), 0, (int)palette_data.TilesY - 1);
        int x2 = Math.Clamp(Math.Max(pick_start_x, x), 0, (int)palette_data.TilesX - 1);
        int y2 = Math.Clamp(Math.Max(pick_start_y, y), 0, (int)palette_data.TilesY - 1);
        int w = x2 - x1 + 1;
        int h = y2 - y1 + 1;
        var cells = new uint[h][];
        for (int cy = 0; cy < h; cy++)
        {
            cells[cy] = new uint[w];
            for (int cx = 0; cx < w; cx++)
                cells[cy][cx] = palette_data.TileData[y1 + cy][x1 + cx];
        }
        set_rect_brush(cells, palette_data.Background);
        Canvas.SetLeft(sheet_cursor, x1 * palette_data.Background.GMS2TileWidth);
        Canvas.SetTop(sheet_cursor, y1 * palette_data.Background.GMS2TileHeight);
        sheet_cursor.Width = w * palette_data.Background.GMS2TileWidth;
        sheet_cursor.Height = h * palette_data.Background.GMS2TileHeight;
        sheet_cursor.Visibility = Visibility.Visible;
    }

    private void sync_sheet_cursor()
    {
        if (palette_data?.Background == null || palette_data.TileData == null || brush_data == null)
        {
            sheet_cursor.Visibility = Visibility.Hidden;
            return;
        }
        if (brush_data.TilesX > 1 || brush_data.TilesY > 1)
            return;
        uint id = first_brush_tile();
        if (id == 0)
        {
            sheet_cursor.Visibility = Visibility.Hidden;
            return;
        }
        for (int y = 0; y < palette_data.TilesY; y++)
        {
            for (int x = 0; x < palette_data.TilesX; x++)
            {
                if ((palette_data.TileData[y][x] & UndertaleTileEditor.TILE_INDEX) == id)
                {
                    Canvas.SetLeft(sheet_cursor, x * palette_data.Background.GMS2TileWidth);
                    Canvas.SetTop(sheet_cursor, y * palette_data.Background.GMS2TileHeight);
                    sheet_cursor.Width = palette_data.Background.GMS2TileWidth;
                    sheet_cursor.Height = palette_data.Background.GMS2TileHeight;
                    sheet_cursor.Visibility = Visibility.Visible;
                    return;
                }
            }
        }
        sheet_cursor.Visibility = Visibility.Hidden;
    }

    private void set_palette_mode(palette_mode_kind mode)
    {
        palette_mode = mode;
        sheet_scroll.Visibility = mode == palette_mode_kind.full ? Visibility.Visible : Visibility.Collapsed;
        filtered_scroll.Visibility = mode == palette_mode_kind.full ? Visibility.Collapsed : Visibility.Visible;
        if (mode == palette_mode_kind.full)
        {
            filtered_scroll.Content = null;
            filtered_cells.Clear();
            sync_sheet_cursor();
        }
        else
        {
            make_filtered_palette();
        }
        update_mode_buttons();
    }

    private void make_filtered_palette()
    {
        if (palette_data?.Background == null || active_layer?.TilesData == null ||
            sheet_image.Source is not BitmapSource source)
            return;
        var bg = palette_data.Background;
        var logicalIds = TilePaletteSelection.logical_ids(bg.GMS2TileIds.Select(x => x.ID), (int)bg.GMS2ItemsPerTileCount);
        var logicalIndex = new Dictionary<uint, int>();
        for (int i = 0; i < logicalIds.Count; i++)
            logicalIndex.TryAdd(logicalIds[i], i);

        var shown = palette_mode == palette_mode_kind.used
            ? TilePaletteSelection.used(logicalIds, active_layer.TilesData.TileData)
            : TilePaletteSelection.nearby(logicalIds, first_brush_tile(), selected_tile_id);

        int tw = (int)bg.GMS2TileWidth;
        int th = (int)bg.GMS2TileHeight;
        int cols = Math.Max(1, (int)palette_data.TilesX);
        double avail = Math.Max(tw, ActualWidth - 28);
        int visCols = Math.Min(Math.Max(1, shown.Count), Math.Max(1, (int)Math.Floor(avail / tw)));
        int rows = Math.Max(1, (int)Math.Ceiling(shown.Count / (double)visCols));

        var grid = new UniformGrid
        {
            Columns = visCols,
            Rows = rows,
            Width = visCols * tw,
            Height = rows * th,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = dark_checker_brush,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(grid, BitmapScalingMode.NearestNeighbor);
        filtered_cells.Clear();
        foreach (uint id in shown)
        {
            int idx = logicalIndex[id];
            int sx = idx % cols * tw;
            int sy = idx / cols * th;
            if (sx + tw > source.PixelWidth || sy + th > source.PixelHeight)
                continue;
            var img = new Image
            {
                Source = new CroppedBitmap(source, new Int32Rect(sx, sy, tw, th)),
                Width = tw,
                Height = th,
                Stretch = Stretch.None,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            var cell = new Border
            {
                Width = tw,
                Height = th,
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.DimGray,
                Background = Brushes.Transparent,
                Child = img,
                Cursor = Cursors.Hand,
                ToolTip = "Tile ID " + id
            };
            uint captured = id;
            cell.MouseLeftButtonDown += (_, e) =>
            {
                selected_tile_id = captured;
                set_single_brush(captured, bg);
                if (palette_mode == palette_mode_kind.used && near_on_pick_box.IsChecked == true)
                    set_palette_mode(palette_mode_kind.nearby);
                else
                    update_filtered_highlight();
                e.Handled = true;
            };
            filtered_cells[id] = cell;
            grid.Children.Add(cell);
        }
        filtered_scroll.Content = grid;
        update_filtered_highlight();
    }

    private void update_filtered_highlight()
    {
        uint current = first_brush_tile();
        foreach (var pair in filtered_cells)
        {
            bool active = pair.Key == current;
            pair.Value.BorderBrush = active ? Brushes.HotPink : Brushes.DimGray;
            pair.Value.BorderThickness = new Thickness(active ? 2 : 1);
        }
    }

    private static uint first_brush_tile()
    {
        if (brush_data?.TileData == null)
            return 0;
        foreach (var row in brush_data.TileData)
            if (row != null)
                foreach (uint raw in row)
                    if ((raw & UndertaleTileEditor.TILE_INDEX) != 0)
                        return raw & UndertaleTileEditor.TILE_INDEX;
        return 0;
    }

    private void save_current_brush()
    {
        if (brush_data?.Background == null || brush_data.TileData == null || brush_empty)
            return;
        string tilesetName = brush_data.Background.Name?.Content ?? string.Empty;
        string defaultName = $"{tilesetName} {brush_data.TilesX}x{brush_data.TilesY}";
        string name = prompt_name(Window.GetWindow(this), "Save Brush", "Brush name:", defaultName);
        if (string.IsNullOrWhiteSpace(name))
            return;
        Settings.Instance.tile_brushes ??= new();
        Settings.Instance.tile_brushes.Add(capture_brush(name.Trim(), tilesetName));
        Settings.Save();
        refresh_brushes();
    }

    private tile_brush_entry capture_brush(string name, string tilesetName)
    {
        var cells = new uint[brush_data.TilesY][];
        for (int y = 0; y < brush_data.TilesY; y++)
            cells[y] = (uint[])brush_data.TileData[y].Clone();
        return new tile_brush_entry
        {
            name = name,
            tileset = tilesetName,
            width = brush_data.TilesX,
            height = brush_data.TilesY,
            cells = cells
        };
    }

    private void refresh_brushes()
    {
        brushes_list.Children.Clear();
        var list = Settings.Instance.tile_brushes ?? new();
        string currentName = current_tileset?.Name?.Content ?? string.Empty;
        bool showAll = brushes_all_box.IsChecked == true;
        var filtered = list.Where(b => showAll || string.Equals(b.tileset, currentName, StringComparison.Ordinal)).ToList();
        if (filtered.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "No saved brushes yet.",
                Opacity = 0.72,
                Margin = new Thickness(4)
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
            brushes_list.Children.Add(empty);
            return;
        }
        var palette = NativeTheme.current(Settings.Instance);
        foreach (var entry in filtered)
        {
            var row = make_brush_row(entry, palette,
                onAddToLib: () => add_brush_to_library(entry),
                onRemove: () =>
                {
                    Settings.Instance.tile_brushes.Remove(entry);
                    Settings.Save();
                    refresh_brushes();
                });
            brushes_list.Children.Add(row);
        }
    }

    private void create_library()
    {
        string tilesetName = current_tileset?.Name?.Content ?? string.Empty;
        string name = prompt_name(Window.GetWindow(this), "New Library", "Library name:", tilesetName + " Library");
        if (string.IsNullOrWhiteSpace(name))
            return;
        Settings.Instance.tile_libraries ??= new();
        Settings.Instance.tile_libraries.Add(new tile_library_entry
        {
            name = name.Trim(),
            tileset = tilesetName,
            brushes = new()
        });
        Settings.Save();
        refresh_libraries();
    }

    private void add_brush_to_library(tile_brush_entry entry)
    {
        Settings.Instance.tile_libraries ??= new();
        if (Settings.Instance.tile_libraries.Count == 0)
        {
            create_library();
            if (Settings.Instance.tile_libraries.Count == 0)
                return;
        }
        var lib = Settings.Instance.tile_libraries[0];
        if (Settings.Instance.tile_libraries.Count > 1)
        {
            var menu = new ContextMenuDark();
            foreach (var candidate in Settings.Instance.tile_libraries)
            {
                var captured = candidate;
                var item = new MenuItem { Header = new TextBlock { Text = captured.name } };
                item.Click += (_, _) =>
                {
                    captured.brushes ??= new();
                    captured.brushes.Add(clone_brush(entry));
                    Settings.Save();
                    refresh_libraries();
                };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
            return;
        }
        lib.brushes ??= new();
        lib.brushes.Add(clone_brush(entry));
        Settings.Save();
        refresh_libraries();
    }

    private static tile_brush_entry clone_brush(tile_brush_entry entry)
    {
        var cells = new uint[entry.cells.Length][];
        for (int y = 0; y < entry.cells.Length; y++)
            cells[y] = entry.cells[y] != null ? (uint[])entry.cells[y].Clone() : Array.Empty<uint>();
        return new tile_brush_entry
        {
            name = entry.name,
            tileset = entry.tileset,
            width = entry.width,
            height = entry.height,
            cells = cells
        };
    }

    private void refresh_libraries()
    {
        libraries_list.Children.Clear();
        var libs = Settings.Instance.tile_libraries ?? new();
        string currentName = current_tileset?.Name?.Content ?? string.Empty;
        bool showAll = libraries_all_box.IsChecked == true;
        var filtered = libs.Where(l => showAll || string.Equals(l.tileset, currentName, StringComparison.Ordinal)).ToList();
        if (filtered.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "No saved libraries yet.",
                Opacity = 0.72,
                Margin = new Thickness(4)
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
            libraries_list.Children.Add(empty);
            return;
        }
        var palette = NativeTheme.current(Settings.Instance);
        foreach (var lib in filtered)
        {
            var stack = new StackPanel();
            var addCurrent = make_compact_button("+ Brush", "Add current brush to this library", () =>
            {
                if (brush_data?.Background == null || brush_empty)
                    return;
                string tsName = brush_data.Background.Name?.Content ?? string.Empty;
                string bName = $"{tsName} {brush_data.TilesX}x{brush_data.TilesY}";
                lib.brushes ??= new();
                lib.brushes.Add(capture_brush(bName, tsName));
                Settings.Save();
                refresh_libraries();
            });
            var deleteLib = make_compact_button("Delete", "Delete library", () =>
            {
                Settings.Instance.tile_libraries.Remove(lib);
                Settings.Save();
                refresh_libraries();
            });
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            SetDock(deleteLib, Dock.Right);
            SetDock(addCurrent, Dock.Right);
            header.Children.Add(deleteLib);
            header.Children.Add(addCurrent);
            var countText = new TextBlock { Text = $"{lib.brushes?.Count ?? 0} brushes", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
            countText.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
            header.Children.Add(countText);
            stack.Children.Add(header);

            foreach (var entry in lib.brushes ?? new List<tile_brush_entry>())
            {
                var captured = entry;
                stack.Children.Add(make_brush_row(captured, palette, null, () =>
                {
                    lib.brushes.Remove(captured);
                    Settings.Save();
                    refresh_libraries();
                }));
            }
            libraries_list.Children.Add(new Expander
            {
                Header = lib.name,
                IsExpanded = true,
                Style = dark_expander_style,
                Margin = new Thickness(0, 0, 0, 6),
                Content = stack
            });
        }
    }

    private UIElement make_brush_row(tile_brush_entry entry, NativeTheme.Palette palette, Action onAddToLib, Action onRemove)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var thumbBg = owner?.Data?.Backgrounds?.ByName(entry.tileset) ?? current_tileset;
        var thumbBorder = new Border
        {
            Width = 32,
            Height = 32,
            Background = dark_checker_brush,
            BorderBrush = new SolidColorBrush(palette.Border),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 6, 0),
            ClipToBounds = true
        };
        if (thumbBg != null && entry.width > 0 && entry.height > 0 && entry.cells?.Length > 0)
        {
            var img = new Image
            {
                Source = render_tiles_bitmap(thumbBg, entry.cells, (int)entry.width, (int)entry.height, owner?.Data),
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            thumbBorder.Child = img;
        }
        SetDock(thumbBorder, Dock.Left);
        row.Children.Add(thumbBorder);

        var removeBtn = make_compact_button("×", "Remove", onRemove);
        SetDock(removeBtn, Dock.Right);
        row.Children.Add(removeBtn);

        if (onAddToLib != null)
        {
            var libBtn = make_compact_button("+Lib", "Add to library", onAddToLib);
            SetDock(libBtn, Dock.Right);
            row.Children.Add(libBtn);
        }

        var loadBtn = make_compact_button("Load", "Use this brush", () =>
        {
            var bg = owner?.Data?.Backgrounds?.ByName(entry.tileset) ?? current_tileset;
            set_rect_brush(entry.cells, bg);
            if (active_tool == room_tile_tool.none || active_tool == room_tile_tool.eraser)
                set_tool(room_tile_tool.pencil);
        });
        SetDock(loadBtn, Dock.Right);
        row.Children.Add(loadBtn);

        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = entry.name, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        var dims = new TextBlock { Text = $"{entry.width}×{entry.height}", Opacity = 0.65, FontSize = 11 };
        dims.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        label.Children.Add(title);
        label.Children.Add(dims);
        row.Children.Add(label);
        return row;
    }

    private static string prompt_name(Window ownerWindow, string title, string label, string defaultText)
    {
        var dialog = new TextInputDialog(title, label, defaultText, "Cancel", "OK", false, false) { Owner = ownerWindow };
        return dialog.ShowDialog() == true ? dialog.InputText : null;
    }

    internal static Brush create_checker_brush(Color a, Color b)
    {
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(b), null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        var checks = new GeometryGroup();
        checks.Children.Add(new RectangleGeometry(new Rect(0, 0, 8, 8)));
        checks.Children.Add(new RectangleGeometry(new Rect(8, 8, 8, 8)));
        drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(a), null, checks));
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 16, 16),
            Stretch = Stretch.None
        };
        brush.Freeze();
        return brush;
    }

    private static Brush create_grid_brush(uint w, uint h)
    {
        var group = new GeometryGroup();
        group.Children.Add(new LineGeometry(new Point(0, 0), new Point(w, 0)));
        group.Children.Add(new LineGeometry(new Point(0, 0), new Point(0, h)));
        var brush = new DrawingBrush(new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromArgb(120, 190, 200, 220)), 1), group))
        {
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            Viewbox = new Rect(0, 0, w, h),
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, w, h),
            ViewportUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }
}

