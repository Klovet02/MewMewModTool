using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;
using static UndertaleModLib.Models.UndertaleRoom;

namespace UndertaleModLibTests;

public class RoomElementRowsTest
{
    [Fact]
    public void selected_layer_rows_keep_original_asset_order_and_filter_by_name_or_id()
    {
        var tile = new Tile { InstanceID = 123 };
        var sprite = new SpriteInstance { Name = new UndertaleString("spr_sample") };
        var sequence = new SequenceInstance();
        var particle = new ParticleSystemInstance { Name = new UndertaleString("particle") };
        var layer = new Layer { Data = new Layer.LayerAssetsData
        {
            LegacyTiles = new UndertalePointerList<Tile> { tile },
            Sprites = new UndertalePointerList<SpriteInstance> { sprite },
            Sequences = new UndertalePointerList<SequenceInstance> { sequence },
            ParticleSystems = new UndertalePointerList<ParticleSystemInstance> { particle }
        } };
        Assert.Equal(new object[] { tile, sprite, sequence, particle }, RoomElementRows.sources(layer).SelectMany(source => source.Cast<object>()));
        Assert.True(RoomElementRows.matches(tile, " 123 "));
        Assert.True(RoomElementRows.matches(sprite, "SAMPLE"));
        Assert.False(RoomElementRows.matches(particle, "sample"));
        var instance = new GameObject { InstanceID = 456, ObjectDefinition = new UndertaleGameObject { Name = new UndertaleString("obj_example") } };
        layer.Data = new Layer.LayerInstancesData();
        layer.InstancesData.Instances.Add(instance);
        Assert.Same(instance, Assert.Single(RoomElementRows.sources(layer).SelectMany(source => source.Cast<object>())));
        Assert.Equal("obj_example [456]", RoomElementRows.element_text(instance));
    }
}
