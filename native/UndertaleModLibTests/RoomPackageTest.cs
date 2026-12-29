using System;
using System.IO;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModLib.Project;
using Xunit;

namespace UndertaleModLibTests;

public class RoomPackageTest
{
    private static UndertaleData fixture(bool with_object = true)
    {
        var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var sequences = new UndertaleChunkSEQN();
        data.FORM.Chunks["SEQN"] = sequences;
        data.FORM.ChunksTypeDict[sequences.GetType()] = sequences;
        var effects = new UndertaleChunkFEDS();
        data.FORM.Chunks["FEDS"] = effects;
        data.FORM.ChunksTypeDict[effects.GetType()] = effects;
        if (with_object)
            data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString("obj_package") });
        return data;
    }

    private static UndertaleRoom donor(UndertaleData data, string name = "room_package_test")
    {
        var room = new UndertaleRoom
        {
            Name = data.Strings.MakeString(name),
            Caption = data.Strings.MakeString(""),
            Flags = UndertaleRoom.RoomEntryFlags.IsGMS2 | UndertaleRoom.RoomEntryFlags.EnableViews
        };
        var code = UndertaleCode.CreateEmptyEntry(data, "gml_RoomCC_" + name + "_Create");
        var instance_code = UndertaleCode.CreateEmptyEntry(data, "gml_RoomCC_inst_package_Create");
        var group = new CompileGroup(data);
        group.QueueCodeReplace(code, "global.package_value = 2;");
        group.QueueCodeReplace(instance_code, "image_speed = 0;");
        Assert.True(group.Compile().Successful);
        room.CreationCodeId = code;
        var instance = new UndertaleRoom.GameObject
        {
            InstanceID = 123456, X = 30, Y = 40, ObjectDefinition = data.GameObjects[0], CreationCode = instance_code
        };
        room.GameObjects.Add(instance);
        var layer_data = new UndertaleRoom.Layer.LayerInstancesData();
        layer_data.Instances.Add(instance);
        room.Layers.Add(new UndertaleRoom.Layer
        {
            LayerId = 8000, LayerName = data.Strings.MakeString("Instances"),
            LayerType = UndertaleRoom.LayerType.Instances, Data = layer_data
        });
        room.Layers.Add(new UndertaleRoom.Layer
        {
            LayerId = 8001, LayerDepth = 100, LayerName = data.Strings.MakeString("Background"),
            LayerType = UndertaleRoom.LayerType.Background, Data = new UndertaleRoom.Layer.LayerBackgroundData { Color = 0xFF012345 }
        });
        data.Rooms.Add(room);
        data.GeneralInfo.RoomOrder.Add(new(room));
        return room;
    }

    [Fact]
    public void package_roundtrip_clears_legacy_slots_retains_layers_views_ids_and_gml()
    {
        using var source = fixture();
        using var destination = fixture();
        var room = donor(source);
        Assert.Equal(8, room.Backgrounds.Count);
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            room_package.export(source, room, folder);
            string package = Path.Combine(folder, room.Name.Content);
            var imported = room_package.import(destination, package, _ => true);
            Assert.Empty(imported.Backgrounds);
            Assert.Equal(8, imported.Views.Count);
            Assert.Equal(2, imported.Layers.Count);
            Assert.Equal(room.GameObjects[0].InstanceID, imported.GameObjects[0].InstanceID);
            Assert.Same(destination.GameObjects[0], imported.GameObjects[0].ObjectDefinition);
            Assert.Same(imported.GameObjects[0], imported.Layers[0].InstancesData.Instances[0]);
            Assert.NotNull(imported.CreationCodeId);
            Assert.NotNull(imported.GameObjects[0].CreationCode);
            Assert.Equal(0xFF012345u, imported.Layers[1].BackgroundData.Color);
            using var output = new MemoryStream();
            UndertaleIO.Write(output, destination);
            output.Position = 0;
            using var reopened = UndertaleIO.Read(output);
            Assert.Empty(reopened.Rooms[0].Backgrounds);
            Assert.Equal(8, reopened.Rooms[0].Views.Count);
            Assert.Equal(2, reopened.Rooms[0].Layers.Count);
            Assert.NotNull(reopened.Rooms[0].GameObjects[0].CreationCode);
            room.Width = 999;
            Directory.Delete(package, true);
            room_package.export(source, room, folder);
            Assert.Null(room_package.import(destination, package, _ => false));
            Assert.NotEqual(999u, imported.Width);
            Assert.Same(imported, room_package.import(destination, package, _ => true));
            Assert.Equal(999u, imported.Width);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void package_roundtrip_retains_tile_ids_tile_grid_and_sprite_layers()
    {
        using var source = fixture();
        using var destination = fixture();
        foreach (var data in new[] { source, destination })
        {
            data.Sprites.Add(new UndertaleSprite { Name = data.Strings.MakeString("spr_package") });
            var tileset = new UndertaleBackground
            {
                Name = data.Strings.MakeString("tiles_package"), GMS2TileCount = 2, GMS2TileColumns = 2
            };
            tileset.GMS2TileIds.Add(new() { ID = 0 });
            tileset.GMS2TileIds.Add(new() { ID = 1 });
            data.Backgrounds.Add(tileset);
        }
        var room = donor(source);
        room.Layers.Add(new UndertaleRoom.Layer
        {
            LayerId = 8002, LayerName = source.Strings.MakeString("Tiles"),
            LayerType = UndertaleRoom.LayerType.Tiles, Data = new UndertaleRoom.Layer.LayerTilesData
            {
                Background = source.Backgrounds[0], TilesX = 2, TilesY = 2, TileData = [[0, 1], [1, 0]]
            }
        });
        room.Layers.Add(new UndertaleRoom.Layer
        {
            LayerId = 8003, LayerName = source.Strings.MakeString("Assets"), LayerType = UndertaleRoom.LayerType.Assets,
            Data = new UndertaleRoom.Layer.LayerAssetsData
            {
                LegacyTiles = [new() { spriteMode = true, SpriteDefinition = source.Sprites[0], InstanceID = 70000, Width = 8, Height = 8 }],
                Sprites = [new() { Name = source.Strings.MakeString("sprite_instance"), Sprite = source.Sprites[0], Rotation = 30, X = 40 }],
                Sequences = []
            }
        });
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            room_package.export(source, room, folder);
            var imported = room_package.import(destination, Path.Combine(folder, room.Name.Content), _ => true);
            Assert.Equal(8002u, imported.Layers[2].LayerId);
            Assert.Same(destination.Backgrounds[0], imported.Layers[2].TilesData.Background);
            Assert.Equal(new uint[] { 0, 1 }, imported.Layers[2].TilesData.TileData[0]);
            Assert.Equal(70000u, imported.Layers[3].AssetsData.LegacyTiles[0].InstanceID);
            Assert.Same(destination.Sprites[0], imported.Layers[3].AssetsData.Sprites[0].Sprite);
            Assert.Equal(30f, imported.Layers[3].AssetsData.Sprites[0].Rotation);
            using var output = new MemoryStream();
            UndertaleIO.Write(output, destination);
            output.Position = 0;
            using var reopened = UndertaleIO.Read(output);
            Assert.Equal(70000u, reopened.Rooms[0].Layers[3].AssetsData.LegacyTiles[0].InstanceID);
            Assert.Equal(1u, reopened.Rooms[0].Layers[2].TilesData.TileData[1][0]);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void missing_dependency_and_conflicting_ids_do_not_modify_destination()
    {
        using var source = fixture();
        using var destination = fixture(false);
        var room = donor(source);
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            room_package.export(source, room, folder);
            string package = Path.Combine(folder, room.Name.Content);
            int codeCount = destination.Code.Count, strings = destination.Strings.Count;
            Assert.ThrowsAny<Exception>(() => room_package.import(destination, package, _ => true));
            Assert.Empty(destination.Rooms);
            Assert.Equal(codeCount, destination.Code.Count);
            Assert.Equal(strings, destination.Strings.Count);
            destination.GameObjects.Add(new UndertaleGameObject { Name = destination.Strings.MakeString("obj_package") });
            var other = new UndertaleRoom { Name = destination.Strings.MakeString("other"), Flags = UndertaleRoom.RoomEntryFlags.IsGMS2 };
            other.Backgrounds.Clear();
            other.GameObjects.Add(new UndertaleRoom.GameObject { InstanceID = room.GameObjects[0].InstanceID });
            destination.Rooms.Add(other);
            Assert.Throws<InvalidDataException>(() => room_package.import(destination, package, _ => true));
            Assert.Single(destination.Rooms);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void failed_gml_rolls_back_room_and_new_entries()
    {
        using var source = fixture();
        using var destination = fixture();
        var room = donor(source);
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            room_package.export(source, room, folder);
            string package = Path.Combine(folder, room.Name.Content);
            File.WriteAllText(Path.Combine(package, "Code", room.CreationCodeId.Name.Content + ".gml"), "if (");
            int codeCount = destination.Code.Count, strings = destination.Strings.Count;
            Assert.ThrowsAny<Exception>(() => room_package.import(destination, package, _ => true));
            Assert.Empty(destination.Rooms);
            Assert.Empty(destination.GeneralInfo.RoomOrder);
            Assert.Equal(codeCount, destination.Code.Count);
            Assert.Equal(strings, destination.Strings.Count);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
