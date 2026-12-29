using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool.Collaboration
{
    internal static class GmlResourceInventory
    {
        internal sealed record CodeResource(string Key, string RelativePath, string CodeName,
                                            UndertaleCode Code);

        internal static IReadOnlyList<CodeResource> Enumerate(UndertaleData data)
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data));
            var result = new List<CodeResource>();
            var byKey = new Dictionary<string, CodeResource>(StringComparer.Ordinal);
            void Add(string key, string path, UndertaleCode code, bool allowExactAlias = false)
            {
                if (code == null)
                    return;
                string codeName = code.Name?.Content;
                if (string.IsNullOrEmpty(codeName))
                    throw new InvalidOperationException("Code resource lacks a name: " + key);

                if (byKey.TryGetValue(key, out var existing))
                {
                    if (allowExactAlias &&
                        ReferenceEquals(existing.Code, code) &&
                        string.Equals(existing.RelativePath, path, StringComparison.Ordinal) &&
                        string.Equals(existing.CodeName, codeName, StringComparison.Ordinal))
                        return;

                    throw new InvalidOperationException(
                        "Conflicting duplicate code resource: " + key +
                        " (" + existing.CodeName + " vs " + codeName + ")");
                }

                var resource = new CodeResource(key, path, codeName, code);
                byKey.Add(key, resource);
                result.Add(resource);
            }

            if (data.Scripts != null)
            {
                foreach (var script in data.Scripts)
                {
                    string name = script?.Name?.Content;
                    if (string.IsNullOrEmpty(name) || script.ProjectExportable != true)
                        continue;
                    Add("script:" + name, GmlExport.ScriptPath(name), script.Code,
                        allowExactAlias: true);
                }
            }

            if (data.GameObjects != null)
            {
                foreach (var obj in data.GameObjects)
                {
                    string objectName = obj?.Name?.Content;
                    if (string.IsNullOrEmpty(objectName) || obj.Events == null)
                        continue;
                    for (int typeIndex = 0; typeIndex < obj.Events.Count; typeIndex++)
                    {
                        var eventList = obj.Events[typeIndex];
                        if (eventList == null)
                            continue;
                        foreach (var evt in eventList)
                        {
                            if (evt?.Actions == null)
                                continue;
                            uint subtype = evt.EventSubtype;
                            string type = ((EventType)typeIndex).ToString();
                            string key = "object:" + objectName + ":event:" + type + ":" + subtype;
                            string collisionName = null;
                            if ((EventType)typeIndex == EventType.Collision &&
                                data.GameObjects != null && subtype < data.GameObjects.Count)
                                collisionName = data.GameObjects[(int)subtype]?.Name?.Content;
                            string relativePath = (EventType)typeIndex == EventType.Collision
                                ? GmlExport.CollisionEventPath(
                                    objectName, collisionName, subtype)
                                : GmlExport.EventPath(objectName, type,
                                    checked((int)subtype));
                            var action = evt.Actions.FirstOrDefault(x => x?.CodeId != null);
                            if (action?.CodeId != null)
                                Add(key, relativePath, action.CodeId);
                        }
                    }
                }
            }

            return result.OrderBy(e => e.Key, StringComparer.Ordinal).ToArray();
        }
    }
}
