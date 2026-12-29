using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;
using static UndertaleModLib.Models.UndertaleRoom;

namespace UndertaleModLibTests;

public class RoomLayerSelectionTest
{
    [Fact]
    public void visibility_toggle_changes_only_a_layer_in_the_current_room()
    {
        var room = new UndertaleRoom();
        var first = new Layer();
        var second = new Layer();
        var foreign = new Layer();
        room.Layers.Add(first);
        room.Layers.Add(second);
        Assert.True(RoomLayerSelection.toggle_visibility(room, first));
        Assert.False(first.IsVisible);
        Assert.True(second.IsVisible);
        Assert.False(RoomLayerSelection.toggle_visibility(room, foreign));
        Assert.True(foreign.IsVisible);
        Assert.True(RoomLayerSelection.toggle_visibility(room, first));
        Assert.True(first.IsVisible);
    }

    [Fact]
    public void solo_only_applies_to_a_visible_room_with_a_selected_layer()
    {
        var layer = new Layer();
        Assert.True(RoomLayerSelection.solo_active(true, true, layer));
        Assert.False(RoomLayerSelection.solo_active(false, true, layer));
        Assert.False(RoomLayerSelection.solo_active(true, false, layer));
        Assert.False(RoomLayerSelection.solo_active(true, true, null));
        Assert.True(layer.IsVisible);
    }

    [Fact]
    public void active_layer_resolves_instances_and_rejects_foreign_layers()
    {
        var room = new UndertaleRoom();
        var layer = new Layer { Data = new Layer.LayerInstancesData() };
        var other = new Layer();
        var instance = new GameObject();
        room.Layers.Add(layer);
        room.Layers.Add(other);
        layer.InstancesData.Instances.Add(instance);
        Assert.Same(layer, RoomLayerSelection.find_owner(room, instance));
        Assert.Same(other, RoomLayerSelection.find_owner(room, other));
        Assert.Null(RoomLayerSelection.find_owner(room, new Layer()));
        Assert.False(RoomLayerSelection.permits(other, layer, true));
        Assert.True(RoomLayerSelection.permits(layer, layer, true));
        Assert.True(RoomLayerSelection.permits(other, null, true));
        Assert.True(RoomLayerSelection.permits(other, layer, false));
    }
    [Fact]
    public void script_added_moved_and_deleted_instances_resolve_against_live_layers()
    {
        var room = new UndertaleRoom();
        var first = new Layer { Data = new Layer.LayerInstancesData() };
        var second = new Layer { Data = new Layer.LayerInstancesData() };
        room.Layers.Add(first);
        room.Layers.Add(second);
        var instance = new GameObject { InstanceID = 189885 };
        Assert.Null(RoomLayerSelection.find_owner(room, instance));
        first.InstancesData.Instances.Add(instance);
        Assert.Same(first, RoomLayerSelection.find_owner(room, instance));
        Assert.Same(first, RoomLayerSelection.find_owner(room, instance, first));
        first.InstancesData.Instances.Remove(instance);
        second.InstancesData.Instances.Add(instance);
        Assert.Same(second, RoomLayerSelection.find_owner(room, instance, first));
        room.Layers.Remove(second);
        Assert.Null(RoomLayerSelection.find_owner(room, instance, second));
        first.InstancesData.Instances.Add(new GameObject { InstanceID = instance.InstanceID });
        Assert.Null(RoomLayerSelection.find_owner(room, instance, first));
    }

    [Fact]
    public void script_added_moved_and_deleted_sprite_tile_and_particle_resolve_against_live_layers()
    {
        var room = new UndertaleRoom();
        var first = new Layer { Data = new Layer.LayerAssetsData { Sprites = new(), LegacyTiles = new(), ParticleSystems = new() } };
        var second = new Layer { Data = new Layer.LayerAssetsData { Sprites = new(), LegacyTiles = new(), ParticleSystems = new() } };
        room.Layers.Add(first);
        room.Layers.Add(second);
        var sprite = new SpriteInstance();
        var tile = new Tile();
        var particle = new ParticleSystemInstance();
        first.AssetsData.Sprites.Add(sprite);
        first.AssetsData.LegacyTiles.Add(tile);
        first.AssetsData.ParticleSystems ??= new();
        first.AssetsData.ParticleSystems.Add(particle);
        Assert.Same(first, RoomLayerSelection.find_owner(room, sprite));
        Assert.Same(first, RoomLayerSelection.find_owner(room, tile));
        Assert.Same(first, RoomLayerSelection.find_owner(room, particle));
        first.AssetsData.Sprites.Remove(sprite);
        first.AssetsData.LegacyTiles.Remove(tile);
        first.AssetsData.ParticleSystems.Remove(particle);
        second.AssetsData.Sprites.Add(sprite);
        second.AssetsData.LegacyTiles.Add(tile);
        second.AssetsData.ParticleSystems ??= new();
        second.AssetsData.ParticleSystems.Add(particle);
        Assert.Same(second, RoomLayerSelection.find_owner(room, sprite, first));
        Assert.Same(second, RoomLayerSelection.find_owner(room, tile, first));
        Assert.Same(second, RoomLayerSelection.find_owner(room, particle, first));
        second.AssetsData.Sprites.Remove(sprite);
        second.AssetsData.LegacyTiles.Remove(tile);
        second.AssetsData.ParticleSystems.Remove(particle);
        Assert.Null(RoomLayerSelection.find_owner(room, sprite, second));
        Assert.Null(RoomLayerSelection.find_owner(room, tile, second));
        Assert.Null(RoomLayerSelection.find_owner(room, particle, second));
    }
}
