using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class RoomDefinitionEvents
{
    internal sealed class DefinitionEvent
    {
        public string Label { get; set; }
        internal int EventTypeIndex;
        internal UndertaleCode Code;
        internal bool InstanceCreationCode;
        internal bool InstancePreCreateCode;
        public override string ToString() => Label;
    }

    internal static List<DefinitionEvent> make_def_event_rows(
        UndertaleGameObject definition, UndertaleRoom.GameObject instance, UndertaleData data,
        Func<int, UndertaleGameObject.Event, UndertaleData, string> event_label)
    {
        var rows = new List<DefinitionEvent>();
        if (definition?.Events != null)
        {
            for (int i = 0; i < definition.Events.Count; i++)
            {
                var eventsOfType = definition.Events[i];
                if (eventsOfType == null)
                    continue;
                foreach (var evt in eventsOfType)
                {
                    if (evt == null)
                        continue;
                    string name = event_label(i, evt, data);
                    var code = evt.Actions?.Select(action => action?.CodeId)
                        .FirstOrDefault(value => value != null);
                    rows.Add(new DefinitionEvent
                    {
                        Label = name,
                        Code = code,
                        EventTypeIndex = i
                    });
                }
            }
        }
        if (instance != null)
        {
            rows.Insert(0, new DefinitionEvent
            {
                Label = "Instance PreCreate Code",
                EventTypeIndex = (int)EventType.Create,
                Code = instance.PreCreateCode,
                InstancePreCreateCode = true
            });
            rows.Insert(0, new DefinitionEvent
            {
                Label = "Instance Creation Code",
                EventTypeIndex = (int)EventType.Create,
                Code = instance.CreationCode,
                InstanceCreationCode = true
            });
        }
        return rows;
    }
}
