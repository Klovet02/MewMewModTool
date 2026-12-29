using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationNewGmlImport
    {
        internal sealed record CodeChange(string Path, string CodeName, string Source, bool NewResource,
            string ObjectMetadata = null);

        internal static string CodeNameForMissing(UndertaleData data, string relativePath)
        {
            string[] parts = relativePath.Split('/');
            if (parts.Length == 3 && parts[0] == "scripts" &&
                parts[2].EndsWith(".gml", StringComparison.OrdinalIgnoreCase))
            {
                string name = DecodeSegment(parts[1]);
                if (!string.Equals(relativePath, GmlExport.ScriptPath(name),
                        StringComparison.Ordinal))
                    throw new InvalidOperationException("Invalid incoming script resource path: " + relativePath);
                if (name.StartsWith("__mmmt_global_init_", StringComparison.Ordinal))
                    throw new InvalidDataException(relativePath);
                if (IncomingInventory.HasScript(data, name))
                    throw new InvalidOperationException(
                        "The WIN already contains compiled code for " + name +
                        ", but its Script resource is not safely mapped. " +
                        "Refusing to create a duplicate function.");
                return (data.IsVersionAtLeast(2, 3) ? "gml_GlobalScript_" : "gml_Script_") + name;
            }
            if (get_obj_code_name(data, relativePath, out string objectCodeName))
                return objectCodeName;

            throw new InvalidOperationException(
                "Incoming code does not map to an importable script or object event: " + relativePath);
        }

        internal static string ObjectNameForPath(string relativePath)
        {
            string[] parts = relativePath.Split('/');
            if (parts.Length != 3 || parts[0] != "objects" ||
                !parts[2].EndsWith(".gml", StringComparison.Ordinal))
                return null;
            return DecodeSegment(parts[1]);
        }

        internal static string ObjectNameForMetadataPath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath) ||
                !relativePath.StartsWith("objects/", StringComparison.Ordinal))
                return null;
            string[] parts = relativePath.Split('/');
            if (parts.Length != 3)
                return null;
            string name = DecodeSegment(parts[1]);
            string segment = GmlExport.EscapeSegment(name);
            return string.Equals(relativePath, "objects/" + segment + "/" + segment + ".yy",
                StringComparison.Ordinal) ? name : null;
        }

        private static bool get_obj_code_name(UndertaleData data, string path, out string codeName)
        {
            codeName = null;
            string owner = ObjectNameForPath(path);
            if (owner == null)
                return false;
            string[] parts = path.Split('/');
            string file = parts[2].Substring(0, parts[2].Length - 4);
            string prefix = "gml_Object_" + owner + "_";
            if (file.StartsWith("Collision_", StringComparison.Ordinal))
            {
                string target = DecodeSegment(file.Substring("Collision_".Length));
                if (!string.Equals(path,
                        GmlExport.CollisionEventPath(owner, target, 0),
                        StringComparison.Ordinal))
                    return false;
                codeName = prefix + "Collision_" + target;
                return true;
            }

            int separator = file.LastIndexOf('_');
            if (separator <= 0 ||
                !int.TryParse(file.Substring(separator + 1),
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int subtype) ||
                subtype < 0 ||
                !Enum.TryParse<EventType>(file.Substring(0, separator), false, out var type) ||
                !Enum.IsDefined(type) ||
                !string.Equals(path, GmlExport.EventPath(
                    owner, type.ToString(), subtype), StringComparison.Ordinal))
                return false;
            codeName = prefix + type + "_" + subtype;
            return true;
        }

        private static string ReadReference(JsonElement json, string property)
        {
            if (!json.TryGetProperty(property, out JsonElement value) ||
                value.ValueKind == JsonValueKind.Null)
                return null;
            if (value.ValueKind != JsonValueKind.Object ||
                !value.TryGetProperty("name", out JsonElement name) ||
                name.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(name.GetString()))
                throw new InvalidOperationException("Invalid object resource reference: " + property);
            return name.GetString();
        }

        private static bool ReadBool(JsonElement json, string property, bool fallback)
        {
            if (!json.TryGetProperty(property, out JsonElement value))
                return fallback;
            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new InvalidOperationException("Invalid object metadata field: " + property)
            };
        }

        private static void CreateIncomingObjects(UndertaleData data, IReadOnlyList<CodeChange> changes)
        {
            var byOwner = changes.Where(c => c.NewResource)
                .Select(c => (Name: ObjectNameForPath(c.Path) ??
                    ObjectNameForMetadataPath(c.Path), c.Path, c.ObjectMetadata))
                .Where(x => x.Name != null)
                .GroupBy(x => x.Name, StringComparer.Ordinal)
                .ToArray();
            var created = new Dictionary<string, (UndertaleGameObject Object, JsonDocument Metadata)>(
                StringComparer.Ordinal);
            try
            {
                foreach (var owner in byOwner)
                {
                    if (data.GameObjects.ByName(owner.Key) != null)
                        continue;
                    string[] metadataSources = owner.Select(x => x.ObjectMetadata)
                        .Distinct(StringComparer.Ordinal).ToArray();
                    if (metadataSources.Length != 1)
                        throw new InvalidOperationException(
                            "New object " + owner.Key + " contains conflicting .yy definitions.");
                    if (metadataSources[0] == null)
                    {
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(metadataSources[0]))
                        throw new InvalidOperationException("New object " + owner.Key +
                            " has an empty GameMaker resource definition.");
                    JsonDocument document = JsonDocument.Parse(metadataSources[0],
                        new JsonDocumentOptions
                        {
                            AllowTrailingCommas = true,
                            CommentHandling = JsonCommentHandling.Disallow,
                            MaxDepth = 256
                        });
                    JsonElement json = document.RootElement;
                    if (!json.TryGetProperty("resourceType", out JsonElement kind) ||
                        kind.GetString() != "GMObject" ||
                        !json.TryGetProperty("name", out JsonElement name) ||
                        name.GetString() != owner.Key)
                        throw new InvalidOperationException("Incoming object metadata has a different identity: " + owner.Key);
                    if (owner.Any(x => ObjectNameForMetadataPath(x.Path) != null) &&
                        (!json.TryGetProperty("eventList", out JsonElement metadataEvents) ||
                         metadataEvents.ValueKind != JsonValueKind.Array))
                        throw new InvalidOperationException("Invalid event list for " + owner.Key);
                    if (json.TryGetProperty("eventList", out JsonElement eventList) &&
                        eventList.ValueKind == JsonValueKind.Array)
                    {
                        var incomingPaths = new HashSet<string>(StringComparer.Ordinal);
                        foreach (CodeChange change in changes.Where(c =>
                            ObjectNameForPath(c.Path) == owner.Key))
                            incomingPaths.Add(change.Path);
                        foreach (JsonElement evt in eventList.EnumerateArray())
                        {
                            if (!evt.TryGetProperty("eventType", out JsonElement evType) ||
                                !evt.TryGetProperty("eventNum", out JsonElement evNum))
                                throw new InvalidOperationException("Invalid event list for " + owner.Key);
                            EventType type = (EventType)evType.GetUInt32();
                            string path = type == EventType.Collision
                                ? GmlExport.CollisionEventPath(owner.Key,
                                    ReadReference(evt, "collisionObjectId"), 0)
                                : GmlExport.EventPath(owner.Key,
                                    type.ToString(), evNum.GetInt32());
                            if (!incomingPaths.Contains(path))
                                throw new InvalidOperationException(
                                    "New object " + owner.Key + " is missing incoming event " + path +
                                    ". Select every event GML file for this object together.");
                        }
                    }
                    var obj = new UndertaleGameObject
                    {
                        Name = data.Strings.MakeString(owner.Key),
                        Visible = ReadBool(json, "visible", true),
                        Solid = ReadBool(json, "solid", false),
                        Persistent = ReadBool(json, "persistent", false),
                        Awake = ReadBool(json, "physicsStartAwake", true),
                        Managed = ReadBool(json, "managed", false)
                    };
                    data.GameObjects.Add(obj);
                    created.Add(owner.Key, (obj, document));
                }
                foreach (var entry in created)
                {
                    JsonElement json = entry.Value.Metadata.RootElement;
                    string sprite = ReadReference(json, "spriteId");
                    string mask = ReadReference(json, "spriteMaskId");
                    string parent = ReadReference(json, "parentObjectId");
                    if (sprite != null)
                        entry.Value.Object.Sprite = data.Sprites.ByName(sprite) ??
                            throw new InvalidOperationException("Import sprite " + sprite + " before object " + entry.Key);
                    if (mask != null)
                        entry.Value.Object.TextureMaskId = data.Sprites.ByName(mask) ??
                            throw new InvalidOperationException("Import mask sprite " + mask + " before object " + entry.Key);
                    if (parent != null)
                        entry.Value.Object.ParentId = data.GameObjects.ByName(parent) ??
                            throw new InvalidOperationException("Import parent object " + parent + " before object " + entry.Key);
                }
            }
            finally
            {
                foreach (var value in created.Values)
                    value.Metadata.Dispose();
            }
        }

        internal static UndertaleModLib.Compiler.ResourceTransaction CaptureTransaction(UndertaleData data,
            IReadOnlyList<CodeChange> changes, ResourceTransaction transaction = null)
        {
            var roots = changes.Where(change => change.CodeName != null && !change.NewResource)
                .Select(change => data.Code.ByName(change.CodeName)).Where(code => code != null)
                .Select(code =>
                {
                    while (code.ParentEntry != null)
                        code = code.ParentEntry;
                    return code;
                }).ToArray();
            Mewsrc.verify_protected_records(data, retain_unmodified_stale: true,
                required_current_roots: roots.Select(code => code.Name.Content).ToHashSet(StringComparer.Ordinal));
            transaction ??= new ResourceTransaction();
            var compiler = CompilerResourceTransaction.capture(data, roots);
            transaction.Record(() =>
            {
                var original = new InvalidOperationException();
                Exception failure = compiler.Rollback(original);
                if (!ReferenceEquals(failure, original))
                    throw failure;
            });
            transaction.RecordList(data.GameObjects);
            var owners = changes.Select(change => ObjectNameForPath(change.Path) ??
                ObjectNameForMetadataPath(change.Path)).Where(name => name != null)
                .Distinct(StringComparer.Ordinal);
            foreach (string owner in owners)
            {
                UndertaleGameObject obj = data.GameObjects.ByName(owner);
                if (obj != null)
                    CaptureObject(transaction, obj);
            }
            return compiler;
        }

        private static void CaptureObject(ResourceTransaction transaction,
            UndertaleGameObject obj)
        {
            var sprite = obj.Sprite;
            var textureMaskId = obj.TextureMaskId;
            var parentId = obj.ParentId;
            var visible = obj.Visible;
            var solid = obj.Solid;
            var persistent = obj.Persistent;
            var managed = obj.Managed;
            var usesPhysics = obj.UsesPhysics;
            var isSensor = obj.IsSensor;
            var collisionShape = obj.CollisionShape;
            var density = obj.Density;
            var restitution = obj.Restitution;
            var group = obj.Group;
            var linearDamping = obj.LinearDamping;
            var angularDamping = obj.AngularDamping;
            var friction = obj.Friction;
            var awake = obj.Awake;
            var kinematic = obj.Kinematic;
            transaction.Record(() =>
            {
                obj.Sprite = sprite;
                obj.TextureMaskId = textureMaskId;
                obj.ParentId = parentId;
                obj.Visible = visible;
                obj.Solid = solid;
                obj.Persistent = persistent;
                obj.Managed = managed;
                obj.UsesPhysics = usesPhysics;
                obj.IsSensor = isSensor;
                obj.CollisionShape = collisionShape;
                obj.Density = density;
                obj.Restitution = restitution;
                obj.Group = group;
                obj.LinearDamping = linearDamping;
                obj.AngularDamping = angularDamping;
                obj.Friction = friction;
                obj.Awake = awake;
                obj.Kinematic = kinematic;
            });
            transaction.RecordList(obj.PhysicsVertices);
            foreach (var events in obj.Events)
            {
                transaction.RecordList(events);
                foreach (var evt in events)
                {
                    transaction.RecordList(evt.Actions);
                    foreach (var action in evt.Actions)
                    {
                        var code = action.CodeId;
                        transaction.Record(() => action.CodeId = code);
                    }
                }
            }
        }

        internal static void Import(UndertaleData data, IReadOnlyList<CodeChange> changes)
        {
            CreateIncomingObjects(data, changes);
            CodeChange[] codeChanges = changes.Where(change =>
                !CollaborationCodeMetadataSync.IsCodeMetadataPath(change.Path)).ToArray();
            if (codeChanges.Length != 0)
            {
                var import = new CodeImportGroup(data)
                {
                    AutoCreateAssets = true,
                    PreserveAuthoredSource = false,
                    MainThreadAction = action => action()
                };
                foreach (CodeChange change in codeChanges)
                {
                    if (change.NewResource && data.Code.ByName(change.CodeName) != null)
                        throw new InvalidOperationException(
                            "New incoming resource collides with existing WIN code: " + change.CodeName);
                    import.QueueReplace(change.CodeName, change.Source);
                }

                CompileResult result = import.Import();
                if (!result.Successful)
                    throw new InvalidOperationException(result.PrintAllErrors(false));

                foreach (CodeChange change in codeChanges.Where(x => x.NewResource &&
                    x.Path.StartsWith("scripts/", StringComparison.Ordinal)))
                {
                    string name = DecodeSegment(change.Path.Split('/')[1]);
                    if (data.Scripts.ByName(name) != null)
                        continue;
                    UndertaleCode code = data.Code.ByName(change.CodeName);
                    if (code == null)
                        throw new InvalidOperationException("Imported script code is missing: " + name);
                    data.Scripts.Add(new UndertaleScript
                    {
                        Name = data.Strings.MakeString(name),
                        Code = code
                    });
                }
            }
            CollaborationCodeMetadataSync.Apply(data, changes);
        }

        private static string DecodeSegment(string value)
        {
            var result = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] != '~')
                {
                    result.Append(value[i]);
                    continue;
                }
                if (i + 4 >= value.Length ||
                    !ushort.TryParse(value.Substring(i + 1, 4),
                        System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out ushort scalar))
                    throw new InvalidOperationException("Malformed encoded resource name: " + value);
                result.Append((char)scalar);
                i += 4;
            }
            return result.ToString();
        }
    }
}
