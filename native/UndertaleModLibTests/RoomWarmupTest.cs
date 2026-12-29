using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;
using static UndertaleModLib.Models.UndertaleRoom;

namespace UndertaleModLibTests;

public class RoomWarmupTest
{
    private static Layer.LayerTilesData layer()
    {
        var background = new UndertaleBackground { GMS2TileWidth = 16, GMS2TileHeight = 16 };
        background.GMS2TileIds.Add(new UndertaleBackground.TileID { ID = 0 });
        background.GMS2TileIds.Add(new UndertaleBackground.TileID { ID = 1 });
        return new Layer.LayerTilesData
        {
            Background = background,
            TilesX = 2,
            TilesY = 2,
            TileData = new uint[][] { new uint[] { 0, 1 }, new uint[] { 1, 0 } }
        };
    }

    [Fact]
    public void room_warmup_detects_in_place_tile_edits()
    {
        var tiles = layer();
        var stamp = new room_tile_signature(tiles);
        Assert.True(stamp.matches(tiles));
        tiles.TileData[0][1] = 0x10000001;
        Assert.False(stamp.matches(tiles));
        tiles.TileData[0][1] = 1;
        Assert.True(stamp.matches(tiles));
    }

    [Fact]
    public void room_warmup_rejects_resized_layers()
    {
        var tiles = layer();
        var stamp = new room_tile_signature(tiles);
        tiles.TilesX = 3;
        Assert.False(stamp.matches(tiles));
    }

    [Fact]
    public void room_warmup_detects_tileset_metadata_changes()
    {
        var tiles = layer();
        var stamp = new room_tile_signature(tiles);
        tiles.Background.GMS2OutputBorderX++;
        Assert.False(stamp.matches(tiles));
        tiles.Background.GMS2OutputBorderX--;
        tiles.Background.GMS2TileIds[1].ID = 2;
        Assert.False(stamp.matches(tiles));
    }

    [Fact]
    public void room_warmup_rejects_replaced_tilesets()
    {
        var tiles = layer();
        var stamp = new room_tile_signature(tiles);
        tiles.Background = layer().Background;
        Assert.False(stamp.matches(tiles));
    }
}
