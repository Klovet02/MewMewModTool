using UndertaleModLib;
using UndertaleModLib.Models;
using Xunit;

namespace UndertaleModLibTests;

public class NativeSearchQueriesTest
{
    [Fact]
    public void canceled_room_search_returns_without_throwing()
    {
        using var data = UndertaleData.CreateNew();
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_probe") };
        data.GameObjects.Add(obj);
        var room = new UndertaleRoom { Name = data.Strings.MakeString("room_probe") };
        data.Rooms.Add(room);
        room.GameObjects.Add(new UndertaleRoom.GameObject { ObjectDefinition = obj, InstanceID = 100001 });
        Assert.Single(NativeSearchQueries.find_rooms(data, "obj_probe"));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Empty(NativeSearchQueries.find_rooms(data, "obj_probe", stop.Token));
    }

    [Fact]
    public void canceled_sprite_search_returns_without_throwing()
    {
        using var data = UndertaleData.CreateNew();
        var sprite = new UndertaleSprite { Name = data.Strings.MakeString("spr_probe") };
        data.Sprites.Add(sprite);
        data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString("obj_probe"), Sprite = sprite });
        Assert.Single(NativeSearchQueries.find_sprites(data, "spr_probe", false, true));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Empty(NativeSearchQueries.find_sprites(data, "spr_probe", false, true, stop.Token));
    }

    [Fact]
    public void room_search_preserves_query_order()
    {
        using var data = UndertaleData.CreateNew();
        var first = new UndertaleGameObject { Name = data.Strings.MakeString("obj_first") };
        var second = new UndertaleGameObject { Name = data.Strings.MakeString("obj_second") };
        data.GameObjects.Add(first);
        data.GameObjects.Add(second);
        var room = new UndertaleRoom { Name = data.Strings.MakeString("room_probe") };
        data.Rooms.Add(room);
        room.GameObjects.Add(new UndertaleRoom.GameObject { ObjectDefinition = first, InstanceID = 100001 });
        room.GameObjects.Add(new UndertaleRoom.GameObject { ObjectDefinition = second, InstanceID = 100002 });
        var hits = NativeSearchQueries.find_rooms(data, "obj_second\nobj_first");
        Assert.Equal(2, hits.Count);
        Assert.StartsWith("obj_second", hits[0].Match);
        Assert.StartsWith("obj_first", hits[1].Match);
    }
}
