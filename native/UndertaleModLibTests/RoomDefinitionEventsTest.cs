using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class RoomDefinitionEventsTest
{
    [Fact]
    public void donor_event_rows_keep_instance_slots_and_object_event_order()
    {
        using var data = UndertaleData.CreateNew();
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_sample") };
        data.GameObjects.Add(obj);
        var step = obj.EventHandlerFor(EventType.Step, 0u, data);
        var create = obj.EventHandlerFor(EventType.Create, 0u, data);
        obj.Events[(int)EventType.Create][0].Actions.Insert(0, new UndertaleGameObject.EventAction());
        obj.Events[(int)EventType.Create][0].Actions.Add(new UndertaleGameObject.EventAction { CodeId = step });
        obj.Events[(int)EventType.Alarm].Add(new UndertaleGameObject.Event { EventSubtype = 2 });
        var instance = new UndertaleRoom.GameObject { ObjectDefinition = obj, CreationCode = create };
        var rows = RoomDefinitionEvents.make_def_event_rows(obj, instance, data,
            (kind, evt, project) => ((EventType)kind).ToString() + " " + evt.EventSubtype);
        Assert.Equal(new[] { "Instance Creation Code", "Instance PreCreate Code", "Create 0", "Alarm 2", "Step 0" }, rows.Select(row => row.Label));
        Assert.True(rows[0].InstanceCreationCode);
        Assert.True(rows[1].InstancePreCreateCode);
        Assert.Same(create, rows[0].Code);
        Assert.Null(rows[1].Code);
        Assert.Same(create, rows[2].Code);
        Assert.Null(rows[3].Code);
        Assert.Same(step, rows[4].Code);
        Assert.Equal((int)EventType.Create, rows[0].EventTypeIndex);
        Assert.Equal((int)EventType.Create, rows[1].EventTypeIndex);
        Assert.Equal((int)EventType.Alarm, rows[3].EventTypeIndex);
        var definitionOnly = RoomDefinitionEvents.make_def_event_rows(obj, null, data,
            (kind, evt, project) => ((EventType)kind).ToString() + " " + evt.EventSubtype);
        Assert.Equal(rows.Skip(2).Select(row => row.Label), definitionOnly.Select(row => row.Label));
    }
}
