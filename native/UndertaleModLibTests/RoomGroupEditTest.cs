using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;
using static UndertaleModLib.Models.UndertaleRoom;

namespace UndertaleModLibTests;

public class RoomGroupEditTest
{
    [Fact]
    public void capture_and_restore_preserve_instance_orders()
    {
        var room = new UndertaleRoom();
        var layer = new Layer { Data = new Layer.LayerInstancesData() };
        room.Layers.Add(layer);
        var first = new GameObject { InstanceID = 1, X = 20, Y = -40, Rotation = 45 };
        var middle = new GameObject { InstanceID = 2 };
        var last = new GameObject { InstanceID = 3 };
        foreach (var instance in new[] { first, middle, last })
            room.GameObjects.Add(instance);
        foreach (var instance in new[] { last, middle, first })
            layer.InstancesData.Instances.Add(instance);
        var edit = RoomGroupEdit.capture_room_transform(room, new[] { first, last });
        Assert.NotNull(edit);
        Assert.Equal((20, -40, 45f, 0, 2), (edit.Entries[0].X, edit.Entries[0].Y, edit.Entries[0].Rotation, edit.Entries[0].RoomIndex, edit.Entries[0].LayerIndex));
        room.GameObjects.Remove(first);
        room.GameObjects.Remove(last);
        layer.InstancesData.Instances.Remove(first);
        layer.InstancesData.Instances.Remove(last);
        var index = new Dictionary<uint, Layer>();
        edit.restore_group_placements(index);
        Assert.Equal(new[] { first, middle, last }, room.GameObjects);
        Assert.Equal(new[] { last, middle, first }, layer.InstancesData.Instances);
        Assert.Same(layer, index[1]);
        Assert.Same(layer, index[3]);
    }

    [Fact]
    public void capture_rejects_duplicate_ids_and_foreign_layers()
    {
        var room = new UndertaleRoom();
        var firstLayer = new Layer { Data = new Layer.LayerInstancesData() };
        var secondLayer = new Layer { Data = new Layer.LayerInstancesData() };
        room.Layers.Add(firstLayer);
        room.Layers.Add(secondLayer);
        var first = new GameObject { InstanceID = 1 };
        var second = new GameObject { InstanceID = 2 };
        room.GameObjects.Add(first);
        room.GameObjects.Add(second);
        firstLayer.InstancesData.Instances.Add(first);
        secondLayer.InstancesData.Instances.Add(second);
        Assert.Null(RoomGroupEdit.capture_room_transform(room, new[] { first, second }));
        secondLayer.InstancesData.Instances.Remove(second);
        firstLayer.InstancesData.Instances.Add(second);
        Assert.NotNull(RoomGroupEdit.capture_room_transform(room, new[] { first, second }));
        second.InstanceID = 1;
        Assert.Null(RoomGroupEdit.capture_room_transform(room, new[] { first, second }));
        Assert.Null(RoomGroupEdit.capture_room_transform(room, new[] { first }));
        second.InstanceID = 2;
        second.Nonexistent = true;
        Assert.Null(RoomGroupEdit.capture_room_transform(room, new[] { first, second }));
    }
}
