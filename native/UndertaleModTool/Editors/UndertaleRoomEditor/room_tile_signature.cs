using System;
using System.Linq;
using UndertaleModLib.Models;
using static UndertaleModLib.Models.UndertaleRoom;

namespace UndertaleModTool;

internal sealed class room_tile_signature
{
    private readonly UndertaleBackground background;
    private readonly uint width, height, tile_width, tile_height, border_x, border_y, columns, count;
    private readonly uint[] ids;
    private readonly uint[][] cells;

    internal room_tile_signature(Layer.LayerTilesData layer)
    {
        background = layer.Background;
        width = layer.TilesX;
        height = layer.TilesY;
        tile_width = background.GMS2TileWidth;
        tile_height = background.GMS2TileHeight;
        border_x = background.GMS2OutputBorderX;
        border_y = background.GMS2OutputBorderY;
        columns = background.GMS2TileColumns;
        count = background.GMS2TileCount;
        ids = background.GMS2TileIds.Select(id => id.ID).ToArray();
        cells = layer.TileData.Select(row => (uint[])row.Clone()).ToArray();
    }

    internal bool matches(Layer.LayerTilesData layer)
    {
        if (!ReferenceEquals(background, layer.Background) ||
            width != layer.TilesX || height != layer.TilesY ||
            tile_width != background.GMS2TileWidth || tile_height != background.GMS2TileHeight ||
            border_x != background.GMS2OutputBorderX || border_y != background.GMS2OutputBorderY ||
            columns != background.GMS2TileColumns || count != background.GMS2TileCount ||
            layer.TileData == null || layer.TileData.Length != cells.Length ||
            background.GMS2TileIds == null || background.GMS2TileIds.Count != ids.Length)
            return false;
        for (int i = 0; i < ids.Length; i++)
            if (ids[i] != background.GMS2TileIds[i].ID)
                return false;
        for (int i = 0; i < cells.Length; i++)
            if (layer.TileData[i] == null || !cells[i].AsSpan().SequenceEqual(layer.TileData[i]))
                return false;
        return true;
    }
}
