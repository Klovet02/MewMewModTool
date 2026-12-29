using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Input;
using System.Linq;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    public static readonly DependencyProperty ActiveRoomLayerProperty = DependencyProperty.Register(
        nameof(ActiveRoomLayer), typeof(UndertaleRoom.Layer), typeof(UndertaleRoomEditor));
    public UndertaleRoom.Layer ActiveRoomLayer
    {
        get => (UndertaleRoom.Layer)GetValue(ActiveRoomLayerProperty);
        set => SetValue(ActiveRoomLayerProperty, value);
    }

    public static readonly DependencyProperty ActiveLayerOnlyProperty = DependencyProperty.Register(
        nameof(ActiveLayerOnly), typeof(bool), typeof(UndertaleRoomEditor));
    public bool ActiveLayerOnly
    {
        get => (bool)GetValue(ActiveLayerOnlyProperty);
        set => SetValue(ActiveLayerOnlyProperty, value);
    }

    public static readonly DependencyProperty SoloLayerActiveProperty = DependencyProperty.Register(
        nameof(SoloLayerActive), typeof(bool), typeof(UndertaleRoomEditor));
    public bool SoloLayerActive
    {
        get => (bool)GetValue(SoloLayerActiveProperty);
        set => SetValue(SoloLayerActiveProperty, value);
    }

    private UndertaleRoom active_layer_room;

    internal void select_room_element(UndertaleModLib.UndertaleObject element)
    {
        if (RoomLayerSelection.find_owner(DataContext as UndertaleRoom, element) == null)
            return;
        SelectObject(element, false, false);
        if (!ReferenceEquals(RoomObjectsTree.SelectedItem, element))
            UpdateObjectEditor(element);
    }

    private void layer_eye_down(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: UndertaleRoom.Layer layer } &&
            RoomLayerSelection.toggle_visibility(DataContext as UndertaleRoom, layer))
            OnAssetUpdated();
        e.Handled = true;
    }

    private void handle_layer_tile_edit_mouse_down(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: UndertaleRoom.Layer layer } && layer.TilesData != null)
        {
            sync_active_tile_layer(layer, activatePencil: true);
            mainWindow?.show_room_tiles();
            e.Handled = true;
        }
    }

    private void open_tile_editor(UndertaleRoom.Layer layer)
    {
        if (DataContext is not UndertaleRoom room || !room.Layers.Contains(layer) || layer.TilesData == null)
            return;
        var tiles = layer.TilesData;
        var background = tiles.Background;
        Window owner = Window.GetWindow(this);
        if (background == null)
        {
            owner.ShowMessage("Set a tileset on this tile layer before editing it.", "Edit Tiles");
            return;
        }
        if (background.GMS2TileWidth == 0 || background.GMS2TileHeight == 0)
        {
            owner.ShowWarning("This tileset has an invalid tile size (0 pixels).", "Edit Tiles");
            return;
        }
        if (tiles.TileData == null)
            tiles.TileData = Array.Empty<uint[]>();
        if (tiles.TilesX == 0)
            tiles.TilesX = Math.Max(1u, (uint)Math.Ceiling(room.Width / (double)background.GMS2TileWidth));
        if (tiles.TilesY == 0)
            tiles.TilesY = Math.Max(1u, (uint)Math.Ceiling(room.Height / (double)background.GMS2TileHeight));
        if (tiles.TileData == null || tiles.TileData.Length != tiles.TilesY || tiles.TileData.Any(row => row == null || row.Length != tiles.TilesX))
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
        try
        {
            var tileEditor = new UndertaleTileEditor(layer) { Owner = owner };
            try
            {
                tileEditor.RoomPreview = GetTileEditorPreview(layer);
            }
            catch (Exception ex)
            {
                error_log.Report(nameof(open_tile_editor) + ": ", ex);
            }
            tileEditor.ShowDialog();
            tiles.TileDataUpdated();
            OnAssetUpdated();
        }
        catch (Exception ex)
        {
            owner.ShowError("Mew Mew could not open the tile editor.\n\n" + ex.Message, "Edit Tiles");
        }
    }

    private void solo_layer_click(object sender, RoutedEventArgs e)
    {
        Settings.Instance.SoloLayer = SoloLayerButton.IsChecked == true;
        update_active_layer();
        Settings.Save();
    }

    private void update_active_layer()
    {
        var room = DataContext as UndertaleRoom;
        if (!ReferenceEquals(room, active_layer_room))
        {
            active_layer_room = room;
            ActiveRoomLayer = null;
        }
        var selected = RoomLayerSelection.find_owner(room, RoomObjectsTree.SelectedItem);
        if (selected != null)
            ActiveRoomLayer = selected;
        else if (room?.Layers?.Contains(ActiveRoomLayer) != true)
            ActiveRoomLayer = null;
        SoloLayerActive = RoomLayerSelection.solo_active(Settings.Instance.SoloLayer, IsLoaded && IsVisible, selected);
        SoloLayerButton.IsEnabled = selected != null;
        SoloLayerButton.Opacity = selected != null ? 1.0 : 0.45;
        SoloLayerButton.ToolTip = selected != null ? "Temporarily hide all unselected layers." : "Select a layer first.";
        SoloLayerButton.IsChecked = SoloLayerActive;
    }
}

public sealed class RoomLayerHitTestConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        RoomLayerSelection.permits(values[0] as UndertaleRoom.Layer, values[1] as UndertaleRoom.Layer, values[2] is true || values[3] is true);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class RoomSoloOpacityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        RoomLayerSelection.permits(values[0] as UndertaleRoom.Layer, values[1] as UndertaleRoom.Layer, values[2] is true) ? 1d : 0d;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class RoomToolbarIconConverter : IValueConverter
{
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        asset_browser_ui.GetGameMakerUiIcon((string)parameter,
            value is SolidColorBrush brush ? brush.Color : NativeTheme.current(Settings.Instance).Control);
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => Binding.DoNothing;
}

public sealed class LayerTypeIconConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        string key = values[0]?.ToString() switch
        {
            "Instances" => "LayerInstances",
            "Assets" => "LayerAssets",
            "Background" => "LayerBackground",
            "Path" or "Paths" => "LayerPath",
            "Tiles" or "Tile" or "Tilemap" => "LayerTiles",
            "Effect" or "Effects" => "LayerEffect",
            _ => "LayerAny"
        };
        return asset_browser_ui.GetGameMakerUiIcon(key,
            values[1] is SolidColorBrush brush ? brush.Color : NativeTheme.current(Settings.Instance).Control);
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) =>
        targetTypes.Select(_ => Binding.DoNothing).ToArray();
}
