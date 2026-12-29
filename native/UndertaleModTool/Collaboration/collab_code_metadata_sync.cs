using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationCodeMetadataSync
    {
        private static readonly HashSet<string> ObjectFields = new(StringComparer.Ordinal)
        {
            "$GMObject", "%Name", "resourceType", "resourceVersion", "name", "parent",
            "eventList", "spriteId", "spriteMaskId", "parentObjectId", "visible", "solid",
            "persistent", "managed", "properties", "overriddenProperties",
            "physicsObject", "physicsSensor", "physicsShape", "physicsDensity",
            "physicsRestitution", "physicsGroup", "physicsLinearDamping",
            "physicsAngularDamping", "physicsFriction", "physicsStartAwake",
            "physicsKinematic", "physicsShapePoints"
        };

        private static readonly HashSet<string> EventFields = new(StringComparer.Ordinal)
        {
            "$GMEvent", "%Name", "resourceType", "resourceVersion", "eventType",
            "eventNum", "collisionObjectId", "isDnD", "name"
        };

        private static readonly HashSet<string> ScriptFields = new(StringComparer.Ordinal)
        {
            "$GMScript", "%Name", "resourceType", "resourceVersion", "name",
            "parent", "isDnD", "isCompatibility"
        };

        internal static string ScriptNameForMetadataPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            string[] parts = path.Split('/');
            if (parts.Length != 3 || parts[0] != "scripts" ||
                !parts[2].EndsWith(".yy", StringComparison.Ordinal))
                return null;
            string name = DecodeName(parts[1]);
            return path == "scripts/" + GmlExport.EscapeSegment(name) +
                "/" + GmlExport.EscapeSegment(name) + ".yy"
                ? name : null;
        }

        internal static bool IsCodeMetadataPath(string path) =>
            CollaborationNewGmlImport.ObjectNameForMetadataPath(path) != null ||
            ScriptNameForMetadataPath(path) != null;

        private static string DecodeName(string encoded)
        {
            var chars = new System.Text.StringBuilder();
            for (int i = 0; i < encoded.Length; i++)
            {
                if (encoded[i] != '~')
                {
                    chars.Append(encoded[i]);
                    continue;
                }
                if (i + 4 >= encoded.Length ||
                    !ushort.TryParse(encoded.Substring(i + 1, 4),
                        NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort value))
                    throw new InvalidOperationException("Invalid GameMaker resource segment: " + encoded);
                chars.Append((char)value);
                i += 4;
            }
            return chars.ToString();
        }

        private static void CheckFields(JsonElement json, HashSet<string> allowed, string label)
        {
            if (json.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Invalid " + label + " metadata object.");
            foreach (JsonProperty property in json.EnumerateObject())
                if (!allowed.Contains(property.Name))
                    throw new InvalidOperationException(
                        label + " contains unsupported metadata field '" + property.Name + "'.");
        }

        private static JsonElement Required(JsonElement json, string field)
        {
            if (!json.TryGetProperty(field, out JsonElement value))
                throw new InvalidOperationException("GameMaker metadata is missing " + field + ".");
            return value;
        }

        private static string Text(JsonElement json, string key)
        {
            JsonElement value = Required(json, key);
            if (value.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException("Invalid metadata text field " + key + ".");
            return value.GetString();
        }

        private static bool Bool(JsonElement json, string key)
        {
            JsonElement value = Required(json, key);
            if (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False)
                throw new InvalidOperationException("Invalid metadata boolean " + key + ".");
            return value.GetBoolean();
        }

        private static float Number(JsonElement json, string key)
        {
            JsonElement value = Required(json, key);
            if (value.ValueKind != JsonValueKind.Number ||
                !value.TryGetSingle(out float number) || !float.IsFinite(number))
                throw new InvalidOperationException("Invalid metadata number " + key + ".");
            return number;
        }

        private static uint Unsigned(JsonElement json, string key)
        {
            JsonElement value = Required(json, key);
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetUInt32(out uint number))
                throw new InvalidOperationException("Invalid metadata integer " + key + ".");
            return number;
        }

        private static string Reference(JsonElement json, string field)
        {
            JsonElement value = Required(json, field);
            if (value.ValueKind == JsonValueKind.Null)
                return null;
            if (value.ValueKind != JsonValueKind.Object ||
                !value.TryGetProperty("name", out JsonElement name) ||
                name.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(name.GetString()))
                throw new InvalidOperationException("Invalid metadata resource reference " + field + ".");
            return name.GetString();
        }

        private static T find<T>(string name, Func<string, T> find, string type, string owner)
            where T : class
        {
            if (name == null)
                return null;
            return find(name) ??
                throw new InvalidOperationException(
                    "Import " + type + " '" + name + "' before applying " + owner + " metadata.");
        }

        private static JsonDocument Parse(string source, string path)
        {
            if (string.IsNullOrWhiteSpace(source))
                throw new InvalidOperationException("Empty GameMaker resource metadata: " + path);
            try
            {
                return JsonDocument.Parse(source, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 256
                });
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException("Invalid GameMaker resource metadata: " + path, ex);
            }
        }

        private static IEnumerable<CollaborationNewGmlImport.CodeChange> MetadataChanges(
            IReadOnlyList<CollaborationNewGmlImport.CodeChange> changes)
        {
            var supplied = new HashSet<string>(
                changes.Where(change => IsCodeMetadataPath(change.Path))
                    .Select(change => change.Path), StringComparer.Ordinal);
            foreach (var change in changes)
                if (IsCodeMetadataPath(change.Path))
                    yield return change;
            foreach (var item in changes.Where(change => change.NewResource &&
                CollaborationNewGmlImport.ObjectNameForPath(change.Path) != null &&
                change.ObjectMetadata != null))
            {
                string name = CollaborationNewGmlImport.ObjectNameForPath(item.Path);
                string segment = GmlExport.EscapeSegment(name);
                string path = "objects/" + segment + "/" + segment + ".yy";
                if (supplied.Add(path))
                    yield return new CollaborationNewGmlImport.CodeChange(
                        path, null, null, true, item.ObjectMetadata);
            }
        }

        internal static void Apply(UndertaleData data,
            IReadOnlyList<CollaborationNewGmlImport.CodeChange> changes)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var change in MetadataChanges(changes))
            {
                string objectName = CollaborationNewGmlImport.ObjectNameForMetadataPath(change.Path);
                string scriptName = ScriptNameForMetadataPath(change.Path);
                if (objectName == null && scriptName == null)
                    continue;
                if (!seen.Add(change.Path))
                    throw new InvalidOperationException("Duplicate metadata selected: " + change.Path);
                using JsonDocument doc = Parse(change.ObjectMetadata, change.Path);
                if (objectName != null)
                    ApplyObject(data, objectName, doc.RootElement);
                else
                    VerifyScript(data, scriptName, doc.RootElement);
            }
        }

        private static void VerifyScript(UndertaleData data, string name, JsonElement json)
        {
            CheckFields(json, ScriptFields, "Script " + name);
            if (Text(json, "resourceType") != "GMScript" || Text(json, "name") != name)
                throw new InvalidOperationException("Script metadata identity mismatch: " + name);
            if (Bool(json, "isDnD") || Bool(json, "isCompatibility"))
                throw new InvalidOperationException(
                    "Script " + name + " uses drag-and-drop/compatibility metadata not representable in the WIN.");
            if (!IncomingInventory.HasScript(data, name))
                throw new InvalidOperationException(
                    "Script metadata has no corresponding WIN code resource: " + name +
                    ". Include its GML in the selected bundle.");
        }

        private static void ApplyObject(UndertaleData data, string name, JsonElement json)
        {
            CheckFields(json, ObjectFields, "Object " + name);
            if (Text(json, "resourceType") != "GMObject" || Text(json, "name") != name)
                throw new InvalidOperationException("Object metadata identity mismatch: " + name);
            var obj = data.GameObjects.ByName(name) ??
                throw new InvalidOperationException("Object metadata has no WIN object: " + name);
            JsonElement properties = Required(json, "properties");
            JsonElement overrides = Required(json, "overriddenProperties");
            if (properties.ValueKind != JsonValueKind.Array ||
                overrides.ValueKind != JsonValueKind.Array ||
                properties.GetArrayLength() != 0 || overrides.GetArrayLength() != 0)
                throw new InvalidOperationException(
                    "Object " + name + " has custom variables/overrides unsupported by WIN import.");

            UndertaleSprite sprite = find(Reference(json, "spriteId"),
                value => data.Sprites.ByName(value), "sprite", name);
            UndertaleSprite mask = find(Reference(json, "spriteMaskId"),
                value => data.Sprites.ByName(value), "mask sprite", name);
            UndertaleGameObject parent = find(Reference(json, "parentObjectId"),
                value => data.GameObjects.ByName(value), "parent object", name);
            if (ReferenceEquals(parent, obj))
                throw new InvalidOperationException("Object cannot parent itself: " + name);

            uint shape = Unsigned(json, "physicsShape");
            if (shape > 2)
                throw new InvalidOperationException("Unsupported physics shape for " + name + ": " + shape);
            var vertices = new List<UndertaleGameObject.UndertalePhysicsVertex>();
            JsonElement points = Required(json, "physicsShapePoints");
            if (points.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Invalid physicsShapePoints for " + name);
            foreach (JsonElement point in points.EnumerateArray())
            {
                if (point.ValueKind != JsonValueKind.Object ||
                    point.EnumerateObject().Count() != 2)
                    throw new InvalidOperationException("Invalid physics vertex for " + name);
                vertices.Add(new UndertaleGameObject.UndertalePhysicsVertex
                {
                    X = Number(point, "x"),
                    Y = Number(point, "y")
                });
            }

            var expected = ReadEvents(data, name, Required(json, "eventList"));
            foreach (var entry in expected)
            {
                var list = obj.Events[(int)entry.Type];
                var matching = list.Where(e => e.EventSubtype == entry.Subtype).ToArray();
                if (matching.Length != 1 || matching[0].Actions.Count != 1 ||
                    matching[0].Actions[0].CodeId == null)
                    throw new InvalidOperationException(
                        "Object " + name + " declares event " + entry.Path +
                        " without a compiled event. Include the event GML in the selected bundle.");
            }

            obj.Sprite = sprite;
            obj.TextureMaskId = mask;
            obj.ParentId = parent;
            obj.Visible = Bool(json, "visible");
            obj.Solid = Bool(json, "solid");
            obj.Persistent = Bool(json, "persistent");
            obj.Managed = Bool(json, "managed");
            obj.UsesPhysics = Bool(json, "physicsObject");
            obj.IsSensor = Bool(json, "physicsSensor");
            obj.CollisionShape = (CollisionShapeFlags)shape;
            obj.Density = Number(json, "physicsDensity");
            obj.Restitution = Number(json, "physicsRestitution");
            obj.Group = Unsigned(json, "physicsGroup");
            obj.LinearDamping = Number(json, "physicsLinearDamping");
            obj.AngularDamping = Number(json, "physicsAngularDamping");
            obj.Friction = Number(json, "physicsFriction");
            obj.Awake = Bool(json, "physicsStartAwake");
            obj.Kinematic = Bool(json, "physicsKinematic");
            obj.PhysicsVertices.Clear();
            foreach (var vertex in vertices)
                obj.PhysicsVertices.Add(vertex);

            var wanted = expected.Select(e => (e.Type, e.Subtype)).ToHashSet();
            for (int type = 0; type < obj.Events.Count; type++)
            {
                var list = obj.Events[type];
                for (int i = list.Count - 1; i >= 0; i--)
                    if (!wanted.Contains(((EventType)type, list[i].EventSubtype)))
                        list.RemoveAt(i);
            }
        }

        private sealed record EventSpec(EventType Type, uint Subtype, string Path);

        private static EventSpec[] ReadEvents(UndertaleData data, string name, JsonElement json)
        {
            if (json.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Invalid eventList for " + name);
            var result = new List<EventSpec>();
            var unique = new HashSet<(EventType, uint)>();
            foreach (JsonElement item in json.EnumerateArray())
            {
                CheckFields(item, EventFields, "Event of " + name);
                if (Text(item, "resourceType") != "GMEvent" || Bool(item, "isDnD"))
                    throw new InvalidOperationException("Unsupported event metadata for " + name);
                uint typeId = Unsigned(item, "eventType");
                if (!Enum.IsDefined(typeof(EventType), (EventType)typeId) ||
                    typeId >= (uint)UndertaleGameObject.EventTypeCount)
                    throw new InvalidOperationException("Unsupported event type " + typeId + " for " + name);
                EventType type = (EventType)typeId;
                uint subtype = Unsigned(item, "eventNum");
                string collision = Reference(item, "collisionObjectId");
                if (type == EventType.Collision)
                {
                    if (collision == null)
                        throw new InvalidOperationException("Missing collision target for " + name);
                    int index = data.GameObjects.IndexOfName(collision);
                    if (index < 0)
                        throw new InvalidOperationException(
                            "Import collision target " + collision + " before " + name);
                    subtype = (uint)index;
                }
                else if (collision != null)
                    throw new InvalidOperationException("Unexpected collision target in " + name);

                string path = type == EventType.Collision
                    ? GmlExport.CollisionEventPath(name, collision, 0)
                    : GmlExport.EventPath(name, type.ToString(), checked((int)subtype));
                if (!unique.Add((type, subtype)))
                    throw new InvalidOperationException("Duplicate event " + path + " in " + name);
                result.Add(new EventSpec(type, subtype, path));
            }
            return result.ToArray();
        }

        internal static void Verify(UndertaleData data,
            IReadOnlyList<CollaborationNewGmlImport.CodeChange> changes)
        {
            foreach (var change in MetadataChanges(changes))
            {
                if (IsCodeMetadataPath(change.Path))
                {
                    using JsonDocument doc = Parse(change.ObjectMetadata, change.Path);
                    string owner = CollaborationNewGmlImport.ObjectNameForMetadataPath(change.Path);
                    if (owner == null)
                    {
                        VerifyScript(data, ScriptNameForMetadataPath(change.Path), doc.RootElement);
                        continue;
                    }
                    UndertaleGameObject obj = data.GameObjects.ByName(owner) ??
                        throw new InvalidOperationException("Serialized WIN lost object " + owner);
                    JsonElement json = doc.RootElement;
                    if (obj.Visible != Bool(json, "visible") ||
                        obj.Solid != Bool(json, "solid") ||
                        obj.Persistent != Bool(json, "persistent") ||
                        obj.Managed != Bool(json, "managed") ||
                        obj.UsesPhysics != Bool(json, "physicsObject") ||
                        obj.IsSensor != Bool(json, "physicsSensor") ||
                        obj.CollisionShape != (CollisionShapeFlags)Unsigned(json, "physicsShape") ||
                        obj.Density != Number(json, "physicsDensity") ||
                        obj.Restitution != Number(json, "physicsRestitution") ||
                        obj.Group != Unsigned(json, "physicsGroup") ||
                        obj.LinearDamping != Number(json, "physicsLinearDamping") ||
                        obj.AngularDamping != Number(json, "physicsAngularDamping") ||
                        obj.Friction != Number(json, "physicsFriction") ||
                        obj.Awake != Bool(json, "physicsStartAwake") ||
                        obj.Kinematic != Bool(json, "physicsKinematic") ||
                        obj.Sprite?.Name?.Content != Reference(json, "spriteId") ||
                        obj.TextureMaskId?.Name?.Content != Reference(json, "spriteMaskId") ||
                        obj.ParentId?.Name?.Content != Reference(json, "parentObjectId"))
                        throw new InvalidOperationException(
                            "Serialized WIN does not preserve object metadata: " + owner);
                    var expected = ReadEvents(data, owner, Required(json, "eventList"))
                        .Select(e => (e.Type, e.Subtype)).ToHashSet();
                    var actual = new HashSet<(EventType, uint)>();
                    for (int type = 0; type < obj.Events.Count; type++)
                        foreach (var evt in obj.Events[type])
                            if (!actual.Add(((EventType)type, evt.EventSubtype)))
                                throw new InvalidOperationException("Duplicate serialized event in " + owner);
                    if (!actual.SetEquals(expected))
                        throw new InvalidOperationException(
                            "Serialized WIN event list does not match incoming object metadata: " + owner);
                    JsonElement points = Required(json, "physicsShapePoints");
                    if (points.ValueKind != JsonValueKind.Array ||
                        obj.PhysicsVertices.Count != points.GetArrayLength())
                        throw new InvalidOperationException(
                            "Serialized WIN physics vertices do not match incoming metadata: " + owner);
                    int pointIndex = 0;
                    foreach (JsonElement point in points.EnumerateArray())
                    {
                        var vertex = obj.PhysicsVertices[pointIndex++];
                        if (vertex.X != Number(point, "x") ||
                            vertex.Y != Number(point, "y"))
                            throw new InvalidOperationException(
                                "Serialized WIN physics vertex mismatch: " + owner);
                    }
                }
            }
        }
    }
}
