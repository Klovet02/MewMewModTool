using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Reflection;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModLib.Project;
using UndertaleModLib.Util;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationRoomInstances
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private static readonly JsonDocumentOptions DocumentOptions = new() { AllowTrailingCommas = true };
        internal sealed record Instance(uint InstanceId, string ObjectName, int X, int Y,
            float ScaleX, float ScaleY, float Rotation, uint Colour, int ImageIndex, float ImageSpeed,
            bool Nonexistent, string PreCreateCodeName, string PreCreateFile, string CreationCodeName, string CreationFile,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] uint Occurrence = 0)
        {
            [JsonIgnore] internal ulong Key => ((ulong)Occurrence << 32) | InstanceId;
        }
        internal sealed record Layer(uint LayerId, string Name, uint[] InstanceIds,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint[] InstanceOccurrences = null,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool[] MissingInstanceReferences = null)
        {
            [JsonIgnore] internal ulong[] Keys => InstanceIds.Select((id, index) =>
                ((ulong)(MissingInstanceReferences?[index] == true ? uint.MaxValue : (InstanceOccurrences?[index] ?? 0)) << 32) | id).ToArray();
            internal Layer WithKeys(ulong[] keys) => this with
            {
                InstanceIds = keys.Select(k => (uint)k).ToArray(),
                InstanceOccurrences = keys.Any(k => (k >> 32) != 0 && !MissingKey(k)) ?
                    keys.Select(k => MissingKey(k) ? 0u : (uint)(k >> 32)).ToArray() : null,
                MissingInstanceReferences = keys.Any(MissingKey) ? keys.Select(MissingKey).ToArray() : null
            };
        }
        internal sealed record State(int Version, string RoomCreationCodeName, Instance[] Instances, Layer[] Layers, uint[] CreationOrder);
        internal sealed record Snapshot(string Name, State State, string NonInstanceProjection,
            IReadOnlyDictionary<string, string> Sources);
        internal sealed record Change(Snapshot Before, Snapshot After);

        internal static bool MissingKey(ulong key) => (key >> 32) == uint.MaxValue;
        internal static string InstanceName(ulong key) => "inst_" + ((uint)key).ToString("X8") +
            ((key >> 32) == 0 ? "" : "_occ" + (key >> 32));
        internal static string SlotFile(ulong key, bool pre) =>
            (pre ? "InstancePreCreateCode_" : "InstanceCreationCode_") + InstanceName(key) + ".gml";
        private static Dictionary<UndertaleRoom.GameObject, ulong> RoomInstanceKeys(UndertaleRoom room)
        {
            var keys = new Dictionary<UndertaleRoom.GameObject, ulong>(ReferenceEqualityComparer.Instance);
            var occurrences = new Dictionary<uint, uint>();
            foreach (var inst in room.GameObjects)
            {
                if (inst == null) throw new InvalidDataException(room.Name.Content);
                occurrences.TryGetValue(inst.InstanceID, out uint occurrence);
                keys.Add(inst, ((ulong)occurrence << 32) | inst.InstanceID);
                occurrences[inst.InstanceID] = checked(occurrence + 1);
            }
            return keys;
        }
        private static string Name(UndertaleCode code) => code?.Name?.Content;
        private static string Comparable(string source) => source.Replace("\r\n", "\n").TrimEnd('\r', '\n');
        private static string Signature(State state) => JsonSerializer.Serialize(state, JsonOptions);
        private static IEnumerable<(string Name, string File)> Slots(State state)
        {
            if (state == null) yield break;
            if (state.RoomCreationCodeName != null)
                yield return (state.RoomCreationCodeName, "RoomCreationCode.gml");
            foreach (var inst in state.Instances)
            {
                if (inst.PreCreateCodeName != null)
                    yield return (inst.PreCreateCodeName, inst.PreCreateFile);
                if (inst.CreationCodeName != null)
                    yield return (inst.CreationCodeName, inst.CreationFile);
            }
        }

        internal static Snapshot Read(string root, string name, bool allowLegacy = false, bool allowMissing = false)
        {
            string prefix = "rooms/" + name + "/";
            string metadata = baseline_check.SafePath(root, prefix + name + ".yy");
            if (allowMissing && !File.Exists(metadata))
            {
                string dir = Path.GetDirectoryName(metadata);
                if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) throw new InvalidDataException(metadata);
                return new Snapshot(name, null, null, new Dictionary<string, string>());
            }
            var json = JsonNode.Parse(File.ReadAllText(metadata), documentOptions: DocumentOptions) as JsonObject;
            if (json == null || (string)json["name"] != name || (string)json["resourceType"] != "GMRoom")
                throw new InvalidDataException(prefix + name + ".yy");
            JsonObject native = json["mmmtInstanceState"] as JsonObject;
            if (native == null && (!allowLegacy || json.ContainsKey("mmmtInstanceState")))
                throw new InvalidDataException(prefix + name + ".yy");
            var state = native?.Deserialize<State>(JsonOptions);
            if (native != null && (state == null || state.Version != 1 || state.Instances == null || state.Layers == null ||
                state.Instances.Any(i => i == null || i.InstanceId == uint.MaxValue ||
                    !float.IsFinite(i.ScaleX) || !float.IsFinite(i.ScaleY) || !float.IsFinite(i.Rotation) || !float.IsFinite(i.ImageSpeed) ||
                    (i.PreCreateCodeName == null ? i.PreCreateFile != null : i.PreCreateFile != SlotFile(i.Key, true)) ||
                    (i.CreationCodeName == null ? i.CreationFile != null : i.CreationFile != SlotFile(i.Key, false))) ||
                state.Layers.Any(l => l == null || l.InstanceIds == null ||
                    (l.InstanceOccurrences != null && l.InstanceOccurrences.Length != l.InstanceIds.Length) ||
                    (l.MissingInstanceReferences != null && l.MissingInstanceReferences.Length != l.InstanceIds.Length))))
                throw new InvalidDataException(metadata);
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            if (state != null)
            {
                var keys = state.Instances.Select(i => i.Key).ToHashSet();
                var ids = state.Instances.Select(i => i.InstanceId).ToHashSet();
                var members = state.Layers.SelectMany(l => l.Keys).ToArray();
                if (keys.Count != state.Instances.Length || state.Instances.GroupBy(i => i.InstanceId).Any(g =>
                    !g.Select(i => i.Occurrence).SequenceEqual(Enumerable.Range(0, g.Count()).Select(n => (uint)n))) ||
                    state.Layers.Select(l => l.LayerId).Distinct().Count() != state.Layers.Length ||
                    members.Where(key => !MissingKey(key)).Distinct().Count() != members.Count(key => !MissingKey(key)) ||
                    members.Any(key => MissingKey(key) ? ids.Contains((uint)key) : !keys.Contains(key)) ||
                    (state.CreationOrder != null && state.CreationOrder.Any(id => !ids.Contains(id))))
                    throw new InvalidDataException(metadata);
                var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var slot in Slots(state))
                {
                    if (string.IsNullOrWhiteSpace(slot.Name) || !files.Add(slot.File) ||
                        !sources.TryAdd(slot.Name, File.ReadAllText(baseline_check.SafePath(root, prefix + slot.File))))
                        throw new InvalidDataException(metadata);
                }
                foreach (string path in Directory.EnumerateFiles(Path.GetDirectoryName(metadata), "*.gml"))
                    if (!files.Contains(Path.GetFileName(path)))
                        throw new InvalidDataException(path);
            }
            json.Remove("mmmtInstanceState");
            json.Remove("instanceCreationOrder");
            json.Remove("creationCodeFile");
            if (json["layers"] is JsonArray layers)
                foreach (var layer in layers.OfType<JsonObject>())
                    if ((string)layer["resourceType"] == "GMRInstanceLayer")
                        layer.Remove("instances");
            return new Snapshot(name, state, json.ToJsonString(), sources);
        }

        internal static IReadOnlyDictionary<string, string> plan_files(Snapshot snapshot, string template)
        {
            var room = JsonNode.Parse(template, documentOptions: DocumentOptions) as JsonObject;
            if (room == null || (string)room["name"] != snapshot.Name || room["layers"] is not JsonArray layers)
                throw new InvalidDataException(snapshot.Name);
            var state = snapshot.State;
            string prefix = "rooms/" + snapshot.Name + "/";
            string RoomPath(ulong key) => InstanceName(key);
            JsonObject Ref(string name, string path) => new() { ["name"] = name, ["path"] = path };
            var instances = state.Instances.ToDictionary(i => i.Key);
            var instanceLayers = layers.OfType<JsonObject>().Where(l => (string)l["resourceType"] == "GMRInstanceLayer").ToArray();
            var nativeLayers = state.Layers.Where(l => l.Name != null).ToArray();
            if (instanceLayers.Length != nativeLayers.Length) throw new InvalidDataException(snapshot.Name);
            for (int j = 0; j < instanceLayers.Length; j++)
            {
                var layer = instanceLayers[j]; var native = nativeLayers[j];
                if ((string)layer["name"] != native.Name) throw new InvalidDataException(snapshot.Name);
                var entries = new JsonArray();
                foreach (ulong id in native.Keys)
                {
                    if (MissingKey(id)) continue;
                    var inst = instances[id];
                    if (inst.Nonexistent) continue;
                    string name = RoomPath(id);
                    entries.Add(new JsonObject
                    {
                        ["$GMRInstance"] = "v4", ["%Name"] = name, ["colour"] = inst.Colour,
                        ["frozen"] = false, ["hasCreationCode"] = inst.PreCreateCodeName != null || inst.CreationCodeName != null,
                        ["ignore"] = false, ["imageIndex"] = inst.ImageIndex, ["imageSpeed"] = inst.ImageSpeed,
                        ["inheritCode"] = false, ["inheritedItemId"] = null, ["inheritItemSettings"] = false,
                        ["isDnd"] = false, ["name"] = name,
                        ["objectId"] = string.IsNullOrWhiteSpace(inst.ObjectName) ? null : Ref(inst.ObjectName, "objects/" + inst.ObjectName + "/" + inst.ObjectName + ".yy"),
                        ["properties"] = new JsonArray(), ["resourceType"] = "GMRInstance", ["resourceVersion"] = "2.0",
                        ["rotation"] = inst.Rotation, ["scaleX"] = inst.ScaleX, ["scaleY"] = inst.ScaleY,
                        ["x"] = (double)inst.X, ["y"] = (double)inst.Y
                    });
                }
                layer["instances"] = entries;
            }
            var order = new JsonArray();
            foreach (ulong id in state.CreationOrder?.Length > 0 ? state.CreationOrder.Select(i => (ulong)i) : state.Instances.Select(i => i.Key))
                order.Add(Ref(RoomPath(id), prefix + snapshot.Name + ".yy"));
            room["instanceCreationOrder"] = order;
            room["creationCodeFile"] = state.RoomCreationCodeName == null ? "" : "RoomCreationCode.gml";
            room["mmmtInstanceState"] = JsonSerializer.SerializeToNode(state, JsonOptions);
            var files = Slots(state).ToDictionary(slot => prefix + slot.File, slot => snapshot.Sources[slot.Name], StringComparer.Ordinal);
            files.Add(prefix + snapshot.Name + ".yy", room.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return files;
        }

        internal static JsonObject Definition(Snapshot snapshot) => snapshot.NonInstanceProjection == null ? null :
            JsonNode.Parse(snapshot.NonInstanceProjection)["mmmtRoomDefinition"] as JsonObject;

        internal static JsonObject CaptureDefinition(UndertaleData data, UndertaleRoom room)
        {
            var projectionRoom = room;
            if (room.InstanceCreationOrderIDs != null && room.GameObjects.Select(i => i.InstanceID).Distinct().Count() != room.GameObjects.Count)
            {
                projectionRoom = (UndertaleRoom)typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(room, null);
                projectionRoom.InstanceCreationOrderIDs = null;
            }
            var asset = ((IProjectAsset)projectionRoom).GenerateSerializableProjectAsset(null);
            var native = JsonSerializer.SerializeToNode(asset, asset.GetType()) as JsonObject;
            native["BackgroundColor"] = room.BackgroundColor | 0xFF000000u;
            native["GameObjects"] = new JsonArray();
            native["CreationCodeEntry"] = null;
            native["InstanceCreationOrderIDs"] = null;
            foreach (var layer in (native["Layers"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                if (layer.ContainsKey("InstanceIndices")) layer["InstanceIndices"] = new JsonArray();
            return new JsonObject
            {
                ["version"] = 1,
                ["roomIndex"] = data.Rooms.IndexOf(room),
                ["roomOrderIndex"] = data.GeneralInfo.RoomOrder.Select(r => r.Resource).ToList().IndexOf(room),
                ["native"] = native,
                ["tileIds"] = JsonSerializer.SerializeToNode(room.Tiles.Select(t => t.InstanceID).ToArray()),
                ["layers"] = JsonSerializer.SerializeToNode(room.Layers.Select(l => new
                {
                    id = l.LayerId,
                    tileIds = l.AssetsData?.LegacyTiles?.Select(t => t.InstanceID).ToArray(),
                    particleIds = l.AssetsData?.ParticleSystems?.Select(t => t.InstanceID).ToArray(),
                    effectEnabled = l.EffectEnabled,
                    effectType = l.EffectType?.Content,
                    effectProperties = l.EffectProperties?.Select(e => new { kind = (int)e.Kind, name = e.Name?.Content, value = e.Value?.Content }).ToArray()
                }).ToArray())
            };
        }

        private static void ApplyDefinition(UndertaleData data, UndertaleRoom room, JsonObject definition,
            ResourceTransaction transaction)
        {
            if (definition == null || (int?)definition["version"] != 1 || definition["native"] is not JsonObject native ||
                (string)native["DataName"] != room.Name.Content || (int?)definition["roomIndex"] != data.Rooms.IndexOf(room) ||
                native["GameObjects"] is not JsonArray { Count: 0 } || native["CreationCodeEntry"] != null ||
                native["InstanceCreationOrderIDs"] != null ||
                (native["Layers"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Any(l =>
                    l.ContainsKey("InstanceIndices") && l["InstanceIndices"] is not JsonArray { Count: 0 }))
                throw new InvalidDataException(room.Name.Content);
            var model = ((IProjectAsset)new UndertaleRoom { Name = room.Name }).GenerateSerializableProjectAsset(null);
            var asset = (ISerializableProjectAsset)native.Deserialize(model.GetType());
            var fresh = new UndertaleRoom { Name = room.Name };
            int index = data.Rooms.IndexOf(room);
            uint lastObj = data.GeneralInfo.LastObj, lastTile = data.GeneralInfo.LastTile;
            int lastParticle = data.LastParticleSystemInstanceID;
            string scratch = Path.Combine(Path.GetTempPath(), "mmmt-room-" + Guid.NewGuid().ToString("N"));
            transaction.Record(() => { data.GeneralInfo.LastTile = lastTile; data.LastParticleSystemInstanceID = lastParticle; });
            try
            {
                data.Rooms[index] = fresh;
                var context = new ProjectContext(data, Path.Combine(scratch, "input.win"), Path.Combine(scratch, "output.win"),
                    Path.Combine(scratch, "project.json"), "Collaboration");
                asset.PreImport(context);
                if (!ReferenceEquals(asset.Import(context), fresh)) throw new InvalidDataException(room.Name.Content);
            }
            finally
            {
                data.Rooms[index] = room;
                data.GeneralInfo.LastObj = lastObj;
                data.GeneralInfo.LastTile = lastTile;
                data.LastParticleSystemInstanceID = lastParticle;
                if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
            }
            uint[] tileIds = definition["tileIds"].Deserialize<uint[]>();
            if (tileIds.Length != fresh.Tiles.Count) throw new InvalidDataException(room.Name.Content);
            for (int i = 0; i < tileIds.Length; i++) fresh.Tiles[i].InstanceID = tileIds[i];
            var layerDefs = definition["layers"].AsArray();
            if (layerDefs.Count != fresh.Layers.Count) throw new InvalidDataException(room.Name.Content);
            UndertaleString Str(JsonNode value) => value == null ? null : data.Strings.MakeString(value.GetValue<string>());
            for (int i = 0; i < fresh.Layers.Count; i++)
            {
                var layer = fresh.Layers[i]; var entry = layerDefs[i];
                if ((uint)entry["id"] != layer.LayerId) throw new InvalidDataException(room.Name.Content);
                layer.ParentRoom = room;
                var ids = entry["tileIds"]?.Deserialize<uint[]>();
                if (ids != null)
                {
                    if (layer.AssetsData?.LegacyTiles?.Count != ids.Length) throw new InvalidDataException(room.Name.Content);
                    for (int j = 0; j < ids.Length; j++) layer.AssetsData.LegacyTiles[j].InstanceID = ids[j];
                }
                var particles = entry["particleIds"]?.Deserialize<int[]>();
                if (particles != null)
                {
                    if (layer.AssetsData?.ParticleSystems?.Count != particles.Length) throw new InvalidDataException(room.Name.Content);
                    for (int j = 0; j < particles.Length; j++) layer.AssetsData.ParticleSystems[j].InstanceID = particles[j];
                }
                layer.EffectEnabled = (bool)entry["effectEnabled"];
                layer.EffectType = Str(entry["effectType"]);
                if (entry["effectProperties"] is JsonArray effects)
                {
                    layer.EffectProperties = new();
                    foreach (var e in effects)
                        layer.EffectProperties.Add(new UndertaleRoom.EffectProperty { Kind = (UndertaleRoom.EffectProperty.PropertyType)(int)e["kind"],
                            Name = Str(e["name"]), Value = Str(e["value"]) });
                }
                else layer.EffectProperties = null;
            }
            foreach (string name in new[] { "Caption", "Width", "Height", "Speed", "Persistent", "BackgroundColor", "DrawBackgroundColor",
                "Flags", "World", "Top", "Left", "Right", "Bottom", "GravityX", "GravityY", "MetersPerPixel",
                "Backgrounds", "Views", "Tiles", "Layers", "Sequences" })
            {
                var property = typeof(UndertaleRoom).GetProperty(name);
                object old = property.GetValue(room);
                transaction.Record(() => property.SetValue(room, old));
                property.SetValue(room, property.GetValue(fresh));
            }
            int roomOrderIndex = (int)definition["roomOrderIndex"];
            int previousOrder = data.GeneralInfo.RoomOrder.Select(r => r.Resource).ToList().IndexOf(room);
            if (roomOrderIndex != previousOrder)
            {
                transaction.RecordList(data.GeneralInfo.RoomOrder);
                if (previousOrder >= 0) data.GeneralInfo.RoomOrder.RemoveAt(previousOrder);
                if (roomOrderIndex >= 0)
                {
                    if (roomOrderIndex > data.GeneralInfo.RoomOrder.Count) throw new InvalidDataException(room.Name.Content);
                    data.GeneralInfo.RoomOrder.Insert(roomOrderIndex, new(room));
                }
            }
            if (!JsonNode.DeepEquals(CaptureDefinition(data, room), definition)) throw new InvalidDataException(room.Name.Content);
        }

        internal static State Capture(UndertaleRoom room)
        {
            var keys = RoomInstanceKeys(room);
            return new State(1, Name(room.CreationCodeId),
                room.GameObjects.Select(i => new Instance(i.InstanceID, i.ObjectDefinition?.Name?.Content,
                    i.X, i.Y, i.ScaleX, i.ScaleY, i.Rotation, i.Color, i.ImageIndex, i.ImageSpeed, i.Nonexistent,
                    Name(i.PreCreateCode), i.PreCreateCode == null ? null : SlotFile(keys[i], true),
                    Name(i.CreationCode), i.CreationCode == null ? null : SlotFile(keys[i], false), (uint)(keys[i] >> 32))).ToArray(),
                room.Layers.Where(l => l.LayerType == UndertaleRoom.LayerType.Instances && l.InstancesData != null)
                    .Select(l => new Layer(l.LayerId, l.LayerName?.Content, Array.Empty<uint>())
                        .WithKeys(l.InstancesData.Instances.Select(i =>
                        {
                            if (keys.TryGetValue(i, out ulong key)) return key;
                            if (!i.Nonexistent) throw new InvalidDataException(room.Name.Content);
                            return ((ulong)uint.MaxValue << 32) | i.InstanceID;
                        }).ToArray())).ToArray(),
                room.InstanceCreationOrderIDs?.InstanceIDs?.ToArray());
        }

        internal static void VerifyState(UndertaleData data, IEnumerable<Snapshot> snapshots, string workspaceRoot = null)
        {
            var context = workspaceRoot == null ? null : new GlobalDecompileContext(data);
            var index = workspaceRoot == null ? null : new Mewsrc.SourceIndex(data);
            var compatibility = workspaceRoot == null ? null : gml_bridge_enums.Load(workspaceRoot);
            foreach (var snapshot in snapshots)
            {
                var room = data.Rooms.ByName(snapshot.Name);
                if (room == null || Signature(Capture(room)) != Signature(snapshot.State) ||
                    (Definition(snapshot) is JsonObject definition && !JsonNode.DeepEquals(CaptureDefinition(data, room), definition)))
                    throw new InvalidDataException(snapshot.Name);
                if (compatibility != null)
                    foreach (var slot in Slots(snapshot.State))
                    {
                        var code = data.Code.ByName(slot.Name) ?? throw new InvalidDataException(slot.Name);
                        string raw = new Underanalyzer.Decompiler.DecompileContext(context, code, data.ToolInfo.DecompilerSettings).DecompileToString();
                        Mewsrc.require_decompiled(raw, slot.Name);
                        var source = Mewsrc.ResolveDecompiled(slot.Name, raw, index).Source;
                        if (Comparable(compatibility.ProjectForWorkspace(source)) != Comparable(snapshot.Sources[slot.Name]))
                            throw new InvalidDataException(slot.Name);
                    }
            }
        }

        internal static IReadOnlySet<string> ReserveNewRooms(UndertaleData data, IReadOnlyList<Change> changes,
            ResourceTransaction transaction)
        {
            var reserved = new HashSet<string>(StringComparer.Ordinal);
            var additions = changes.Where(c => c.Before.State == null && data.Rooms.ByName(c.After.Name) == null)
                .OrderBy(c => (int)Definition(c.After)["roomIndex"]).ToArray();
            if (additions.Length == 0) return reserved;
            transaction.RecordCount(data.Strings);
            transaction.RecordList(data.Rooms);
            foreach (var change in additions)
            {
                var definition = Definition(change.After);
                if (definition == null || (int)definition["roomIndex"] != data.Rooms.Count || !reserved.Add(change.After.Name))
                    throw new InvalidDataException(change.After.Name);
                var room = new UndertaleRoom { Name = data.Strings.MakeString(change.After.Name) };
                if (data.IsGameMaker2())
                {
                    room.Caption = null;
                    room.Backgrounds.Clear();
                    room.Flags |= data.IsVersionAtLeast(2024, 13) ? UndertaleRoom.RoomEntryFlags.IsGM2024_13 : UndertaleRoom.RoomEntryFlags.IsGMS2;
                    if (data.IsVersionAtLeast(2024, 13)) room.InstanceCreationOrderIDs ??= new();
                    else if (data.IsVersionAtLeast(2, 3)) room.Flags |= UndertaleRoom.RoomEntryFlags.IsGMS2_3;
                }
                else room.Caption = data.Strings.MakeString("");
                data.Rooms.Add(room);
            }
            return reserved;
        }

        internal static IReadOnlyList<UndertaleRoom> Apply(UndertaleData data, string workspaceRoot,
            IReadOnlyList<Change> changes, ResourceTransaction transaction, bool preserveAuthored,
            IReadOnlySet<string> reservedRooms = null)
        {
            var rooms = changes.ToDictionary(c => c.After.Name, c => data.Rooms.ByName(c.After.Name), StringComparer.Ordinal);
            var selected = rooms.Values.ToHashSet();
            var beforeCodes = new Dictionary<string, string>(StringComparer.Ordinal);
            var afterCodes = new Dictionary<string, string>(StringComparer.Ordinal);
            var beforeNames = new HashSet<string>(StringComparer.Ordinal);
            var ids = data.Rooms.Where(r => !selected.Contains(r)).SelectMany(r => r.GameObjects)
                .Select(i => i.InstanceID).ToHashSet();
            var context = new GlobalDecompileContext(data);
            var index = new Mewsrc.SourceIndex(data);
            var compatibility = gml_bridge_enums.Load(workspaceRoot);
            string Source(UndertaleCode code, string path)
            {
                string raw = new Underanalyzer.Decompiler.DecompileContext(context, code, data.ToolInfo.DecompilerSettings).DecompileToString();
                Mewsrc.require_decompiled(raw, Name(code));
                return compatibility.ProjectForWorkspace(Mewsrc.ResolveDecompiled(Name(code), raw, index).Source);
            }
            bool Matches(UndertaleRoom room, Snapshot snapshot)
            {
                if (room == null) return snapshot.State == null && snapshot.NonInstanceProjection == null;
                if (snapshot.State == null || Signature(Capture(room)) != Signature(snapshot.State)) return false;
                if (Definition(snapshot) is JsonObject definition && !JsonNode.DeepEquals(CaptureDefinition(data, room), definition)) return false;
                foreach (var slot in Slots(snapshot.State))
                {
                    var code = data.Code.ByName(slot.Name);
                    if (code == null || code.ParentEntry != null || Comparable(Source(code, slot.File)) != Comparable(snapshot.Sources[slot.Name]))
                        return false;
                }
                return true;
            }
            var active = new List<Change>();
            foreach (var change in changes)
            {
                var before = change.Before;
                var after = change.After;
                if (before.Name != after.Name || after.State == null ||
                    (Definition(after) == null && (before.NonInstanceProjection == null || !JsonNode.DeepEquals(JsonNode.Parse(before.NonInstanceProjection), JsonNode.Parse(after.NonInstanceProjection)))))
                    throw new InvalidDataException(after.Name + ".yy");
                var room = rooms[after.Name];
                bool reserved = reservedRooms?.Contains(after.Name) == true;
                if (reserved && (before.State != null || room == null || room.GameObjects.Count != 0 || room.CreationCodeId != null))
                    throw new InvalidDataException(after.Name);
                bool alreadyMatches = !reserved && Matches(room, after);
                if (!alreadyMatches && !reserved && (!Matches(room, before) || (room != null && Definition(after) != null && Definition(before) == null)))
                    throw new InvalidOperationException("Your version of this resource conflicts with Incoming. Resolve the conflict first: " + after.Name);
                if (room != null) foreach (var s in Slots(Capture(room))) beforeNames.Add(s.Name);
                foreach (var pair in before.Sources) if (!beforeCodes.TryAdd(pair.Key, pair.Value)) throw new InvalidDataException(pair.Key);
                foreach (var pair in after.Sources) if (!afterCodes.TryAdd(pair.Key, pair.Value)) throw new InvalidDataException(pair.Key);
                foreach (var instanceGroup in after.State.Instances.GroupBy(i => i.InstanceId))
                {
                    if (!ids.Add(instanceGroup.Key) || instanceGroup.Any(i => i.ObjectName != null && data.GameObjects.ByName(i.ObjectName) == null))
                        throw new InvalidDataException(after.Name + ": " + instanceGroup.Key);
                }
                var currentLayers = room == null ? Array.Empty<Layer>() : Capture(room).Layers;
                if (Definition(after) == null && !currentLayers.Select(l => (l.LayerId, l.Name)).SequenceEqual(after.State.Layers.Select(l => (l.LayerId, l.Name))))
                    throw new InvalidDataException(after.Name + ".yy");
                if (!alreadyMatches) active.Add(change);
            }
            if (active.Count == 0) return Array.Empty<UndertaleRoom>();
            var outsideCodes = data.Rooms.Where(r => !selected.Contains(r)).SelectMany(r =>
                r.GameObjects.SelectMany(i => new[] { Name(i.PreCreateCode), Name(i.CreationCode) }).Append(Name(r.CreationCodeId)))
                .Where(n => n != null).ToHashSet(StringComparer.Ordinal);
            outsideCodes.UnionWith(data.GameObjects.Where(o => o?.Events != null).SelectMany(o => o.Events.Where(e => e != null).SelectMany(e => e))
                .Where(e => e?.Actions != null).SelectMany(e => e.Actions).Where(a => a?.CodeId != null).Select(a => Name(a.CodeId)));
            if (data.Scripts != null) outsideCodes.UnionWith(data.Scripts.Where(s => s?.Code != null).Select(s => Name(s.Code)));
            if (data.GlobalInitScripts != null) outsideCodes.UnionWith(data.GlobalInitScripts.Where(s => s?.Code != null).Select(s => Name(s.Code)));
            var pending = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in afterCodes)
            {
                var code = data.Code.ByName(pair.Key);
                if (outsideCodes.Contains(pair.Key) || (code != null && (!beforeNames.Contains(pair.Key) || code.ParentEntry != null)))
                    throw new InvalidOperationException("New incoming resource collides with existing WIN code: " + pair.Key);
                if (code != null && Comparable(Source(code, pair.Key)) == Comparable(pair.Value)) continue;
                var slot = changes.SelectMany(c => Slots(c.After.State).Select(s => (Room: c.After.Name, Code: s.Name, s.File)))
                    .Single(s => s.Code == pair.Key);
                string path = "rooms/" + slot.Room + "/" + slot.File;
                pending.Add(pair.Key, GmlTernaryAnalysis.Normalize(compatibility.PrepareStandalone(pair.Value, path)));
            }
            var existing = pending.Keys.Select(n => data.Code.ByName(n)).Where(c => c != null).ToArray();
            Mewsrc.verify_protected_records(data, retain_unmodified_stale: true,
                required_current_roots: existing.Select(code => code.Name.Content).ToHashSet(StringComparer.Ordinal));
            var compiler = CompilerResourceTransaction.capture(data, existing);
            transaction.Record(() =>
            {
                var original = new InvalidOperationException();
                Exception failure = compiler.Rollback(original);
                if (!ReferenceEquals(failure, original))
                    throw failure;
            });
            if (active.Any(c => rooms[c.After.Name] == null))
            {
                transaction.RecordList(data.Rooms);
                foreach (var change in active.Where(c => rooms[c.After.Name] == null).OrderBy(c => (int)Definition(c.After)["roomIndex"]))
                {
                    if ((int)Definition(change.After)["roomIndex"] != data.Rooms.Count) throw new InvalidDataException(change.After.Name);
                    var added = new UndertaleRoom { Name = data.Strings.MakeString(change.After.Name) };
                    data.Rooms.Add(added); rooms[change.After.Name] = added;
                }
            }
            var group = new CompileGroup(data);
            foreach (var pair in pending)
            {
                var code = data.Code.ByName(pair.Key) ?? UndertaleCode.CreateEmptyEntry(data, pair.Key);
                group.QueueCodeReplace(code, pair.Value, false);
            }
            if (pending.Count != 0)
            {
                var result = group.Compile();
                if (!result.Successful) throw new InvalidOperationException(result.PrintAllErrors(false));
            }
            uint lastObj = data.GeneralInfo.LastObj;
            transaction.Record(() => data.GeneralInfo.LastObj = lastObj);
            var allLiveIds = data.Rooms.SelectMany(r => r.GameObjects).Select(i => i.InstanceID).Concat(ids).ToArray();
            if (allLiveIds.Length != 0) data.GeneralInfo.LastObj = Math.Max(lastObj, checked(allLiveIds.Max() + 1));
            foreach (var change in active)
            {
                var room = rooms[change.After.Name];
                var state = change.After.State;
                var definition = Definition(change.After);
                if (definition != null && !JsonNode.DeepEquals(CaptureDefinition(data, room), definition))
                    ApplyDefinition(data, room, definition, transaction);
                var roomCode = room.CreationCodeId;
                var oldOrder = room.InstanceCreationOrderIDs;
                transaction.Record(() => { room.CreationCodeId = roomCode; room.InstanceCreationOrderIDs = oldOrder; });
                transaction.RecordList(room.GameObjects);
                foreach (var layer in room.Layers.Where(l => l.LayerType == UndertaleRoom.LayerType.Instances && l.InstancesData != null))
                    transaction.RecordList(layer.InstancesData.Instances);
                var previousKeys = RoomInstanceKeys(room);
                var previous = previousKeys.ToDictionary(p => p.Value, p => p.Key);
                var previousState = Capture(room).Instances.ToDictionary(i => i.Key);
                var placements = state.Instances.ToDictionary(i => i.Key, i =>
                    previousState.TryGetValue(i.Key, out var prior) && prior == i ? previous[i.Key] : new UndertaleRoom.GameObject
                    {
                        InstanceID = i.InstanceId, ObjectDefinition = i.ObjectName == null ? null : data.GameObjects.ByName(i.ObjectName),
                        X = i.X, Y = i.Y, ScaleX = i.ScaleX, ScaleY = i.ScaleY, Rotation = i.Rotation,
                        Color = i.Colour, ImageIndex = i.ImageIndex, ImageSpeed = i.ImageSpeed, Nonexistent = i.Nonexistent,
                        PreCreateCode = i.PreCreateCodeName == null ? null : data.Code.ByName(i.PreCreateCodeName),
                        CreationCode = i.CreationCodeName == null ? null : data.Code.ByName(i.CreationCodeName)
                    });
                var ordered = state.Instances.Select(i => placements[i.Key]).ToArray();
                if (!room.GameObjects.SequenceEqual(ordered, ReferenceEqualityComparer.Instance))
                {
                    room.GameObjects.Clear();
                    foreach (var i in ordered) room.GameObjects.Add(i);
                }
                foreach (var layer in state.Layers)
                {
                    var instances = room.Layers.Single(l => l.LayerId == layer.LayerId).InstancesData.Instances;
                    var orderedLayer = layer.Keys.Select(id => MissingKey(id) ?
                        new UndertaleRoom.GameObject { InstanceID = (uint)id, Nonexistent = true } : placements[id]).ToArray();
                    if (!instances.SequenceEqual(orderedLayer, ReferenceEqualityComparer.Instance))
                    {
                        instances.Clear();
                        foreach (var i in orderedLayer) instances.Add(i);
                    }
                }
                if (!((oldOrder == null && state.CreationOrder == null) ||
                    (oldOrder != null && state.CreationOrder != null && oldOrder.InstanceIDs.SequenceEqual(state.CreationOrder))))
                {
                    room.InstanceCreationOrderIDs = state.CreationOrder == null ? null : new UndertaleRoom.InstanceIDList();
                    if (state.CreationOrder != null)
                        foreach (uint id in state.CreationOrder) room.InstanceCreationOrderIDs.InstanceIDs.Add(id);
                }
                room.CreationCodeId = state.RoomCreationCodeName == null ? null : data.Code.ByName(state.RoomCreationCodeName);
                if (Signature(Capture(room)) != Signature(state) ||
                    (definition != null && !JsonNode.DeepEquals(CaptureDefinition(data, room), definition))) throw new InvalidDataException(change.After.Name);
            }
            var allLayers = data.Rooms.SelectMany(r => r.Layers.Select(l => (Room: r, Layer: l))).ToLookup(x => x.Layer.LayerId);
            foreach (var change in active)
            {
                var room = rooms[change.After.Name];
                var oldIds = Definition(change.Before)?["layers"]?.AsArray().Select(l => (uint)l["id"]).ToHashSet() ?? new HashSet<uint>();
                if (Definition(change.After) != null && room.Layers.Any(l => !oldIds.Contains(l.LayerId) && allLayers[l.LayerId].Count() != 1))
                    throw new InvalidDataException(room.Name.Content);
            }
            IEnumerable<uint> TileIds(UndertaleRoom r) => r.Tiles.Concat(r.Layers
                .Where(l => l.AssetsData?.LegacyTiles != null).SelectMany(l => l.AssetsData.LegacyTiles)).Select(t => t.InstanceID);
            IEnumerable<int> ParticleIds(UndertaleRoom r) => r.Layers.Where(l => l.AssetsData?.ParticleSystems != null)
                .SelectMany(l => l.AssetsData.ParticleSystems).Select(p => p.InstanceID);
            var tileIds = data.Rooms.SelectMany(TileIds).ToLookup(id => id);
            var particleIds = data.Rooms.SelectMany(ParticleIds).ToLookup(id => id);
            foreach (var change in active.Where(c => Definition(c.After) != null))
            {
                var room = rooms[change.After.Name];
                var before = Definition(change.Before);
                var layers = before?["layers"]?.AsArray() ?? new JsonArray();
                var oldTiles = (before?["tileIds"]?.Deserialize<uint[]>() ?? Array.Empty<uint>()).Concat(layers
                    .SelectMany(l => l["tileIds"]?.Deserialize<uint[]>() ?? Array.Empty<uint>())).ToHashSet();
                var oldParticles = layers.SelectMany(l => l["particleIds"]?.Deserialize<int[]>() ?? Array.Empty<int>()).ToHashSet();
                if (TileIds(room).Any(id => !oldTiles.Contains(id) && (id == uint.MaxValue || tileIds[id].Count() != 1)) ||
                    ParticleIds(room).Any(id => !oldParticles.Contains(id) && (id == int.MaxValue || particleIds[id].Count() != 1)))
                    throw new InvalidDataException(room.Name.Content);
            }
            if (tileIds.Count != 0 && tileIds.Max(g => g.Key) < uint.MaxValue)
            {
                uint lastTile = data.GeneralInfo.LastTile;
                transaction.Record(() => data.GeneralInfo.LastTile = lastTile);
                data.GeneralInfo.LastTile = Math.Max(lastTile, tileIds.Max(g => g.Key) + 1);
            }
            if (particleIds.Count != 0 && particleIds.Max(g => g.Key) < int.MaxValue)
            {
                int lastParticle = data.LastParticleSystemInstanceID;
                transaction.Record(() => data.LastParticleSystemInstanceID = lastParticle);
                data.LastParticleSystemInstanceID = Math.Max(lastParticle, particleIds.Max(g => g.Key) + 1);
            }
            if (pending.Count != 0)
            {
                var post = new GlobalDecompileContext(data);
                var recorded = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var pair in pending)
                {
                    string raw = new Underanalyzer.Decompiler.DecompileContext(post, data.Code.ByName(pair.Key), data.ToolInfo.DecompilerSettings).DecompileToString();
                    Mewsrc.require_decompiled(raw, pair.Key);
                    Mewsrc.store(data, pair.Key, raw, pair.Value, compiler);
                    recorded.Add(pair.Key, raw);
                }
                var verifyIndex = new Mewsrc.SourceIndex(data);
                foreach (var pair in pending)
                {
                    var saved = Mewsrc.ResolveDecompiled(pair.Key, recorded[pair.Key], verifyIndex);
                    if (saved.CodeName != pair.Key || saved.Source != pair.Value || !saved.Provenance.StartsWith("mewsrc:2", StringComparison.Ordinal))
                        throw new InvalidDataException(pair.Key);
                }
            }
            Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
            return active.Select(c => rooms[c.After.Name]).ToArray();
        }
    }
}
