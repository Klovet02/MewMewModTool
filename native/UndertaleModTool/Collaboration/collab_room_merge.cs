using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using UndertaleModLib;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using static UndertaleModTool.Collaboration.CollaborationRoomInstances;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationRoomMerge
    {
        internal enum Side { Mine, Incoming, Manual }
        internal sealed record Choice(Side Side, string Source = null, ulong[] Order = null);
        internal sealed record Conflict(string Path, JsonNode Base, JsonNode Mine, JsonNode Incoming,
            string GmlPreview, bool CanEditGml, bool CanEditOrder);
        internal sealed record Review(Snapshot Merged, IReadOnlyList<Conflict> Conflicts,
            IReadOnlyList<string> Unsupported)
        {
            internal bool Clean => Merged != null && Conflicts.Count == 0 && Unsupported.Count == 0;
        }
        internal sealed record Local(Snapshot Snapshot, IReadOnlySet<string> UnverifiedSources);
        private sealed record Slot(string Name, string File, string Source);
        private sealed record Placement(Instance Instance, uint? Layer, Slot PreCreate, Slot Creation);
        private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value, Options);
        private static bool Same(JsonNode a, JsonNode b) => JsonNode.DeepEquals(a, b);
        private static string Text(string source) => source.Replace("\r\n", "\n").TrimEnd('\r', '\n') + "\n";

        internal static Local CaptureLocal(UndertaleData data, string root, Snapshot baseline, Snapshot workspace = null, bool captureDefinition = false)
        {
            var room = data.Rooms.ByName(baseline.Name) ?? throw new InvalidDataException(baseline.Name);
            var state = Capture(room);
            var context = new GlobalDecompileContext(data);
            var index = new Mewsrc.SourceIndex(data);
            var compatibility = gml_bridge_enums.Load(root);
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            var unverified = new HashSet<string>(StringComparer.Ordinal);
            void Add(UndertaleCode code, string path)
            {
                if (code == null) return;
                string name = code.Name.Content;
                if (code.ParentEntry != null) throw new InvalidDataException(name);
                string raw = new Underanalyzer.Decompiler.DecompileContext(context, code, data.ToolInfo.DecompilerSettings).DecompileToString();
                Mewsrc.require_decompiled(raw, name);
                var resolved = Mewsrc.ResolveDecompiled(name, raw, index);
                if (!resolved.Provenance.EndsWith("-verified", StringComparison.Ordinal)) unverified.Add(name);
                if (!sources.TryAdd(name, compatibility.ProjectForWorkspace(resolved.Source))) throw new InvalidDataException(name);
            }
            Add(room.CreationCodeId, "RoomCreationCode.gml");
            for (int j = 0; j < room.GameObjects.Count; j++)
            {
                var instance = room.GameObjects[j];
                Add(instance.PreCreateCode, state.Instances[j].PreCreateFile);
                Add(instance.CreationCode, state.Instances[j].CreationFile);
            }
            string projection = baseline.NonInstanceProjection;
            if (captureDefinition)
            {
                var actual = new JsonObject { ["mmmtRoomDefinition"] = CaptureDefinition(data, room) };
                projection = actual.ToJsonString();
            }
            else if (Definition(baseline) != null)
            {
                var definition = CaptureDefinition(data, room);
                if (!Same(definition, Definition(baseline)))
                {
                    if (workspace == null || !Same(definition, Definition(workspace)))
                        throw new InvalidOperationException("Your version of this resource conflicts with Incoming. Resolve the conflict first: " + baseline.Name);
                    projection = workspace.NonInstanceProjection;
                }
            }
            return new Local(new Snapshot(baseline.Name, state, projection, sources), unverified);
        }

        internal static Review Preview(Snapshot baseline, Snapshot mine, Snapshot incoming,
            IReadOnlyDictionary<string, Choice> choices = null, IReadOnlySet<string> unverifiedMine = null,
            bool allowUnusedChoices = false)
        {
            if (baseline?.State == null || mine?.State == null || incoming?.State == null ||
                baseline.Name != mine.Name || baseline.Name != incoming.Name)
                throw new InvalidDataException();
            var conflicts = new List<Conflict>();
            var unsupported = new List<string>();
            var used = new HashSet<string>(StringComparer.Ordinal);
            string prefix = "rooms/" + baseline.Name;
            JsonNode merge(string path, JsonNode b, JsonNode m, JsonNode i, string preview = null, bool gml = false, bool order = false)
            {
                if (choices != null && choices.TryGetValue(path, out var choice))
                {
                    used.Add(path);
                    if (choice.Side == Side.Mine) return m?.DeepClone();
                    if (choice.Side == Side.Incoming) return i?.DeepClone();
                    if (choice.Side == Side.Manual && order && choice.Order != null) return Node(choice.Order);
                    if (choice.Side == Side.Manual && gml && choice.Source != null)
                    {
                        if (!GmlMerge.IsValidCandidate(choice.Source))
                            throw new InvalidDataException(path);
                        return JsonValue.Create(Text(choice.Source));
                    }
                    throw new InvalidDataException(path);
                }
                conflicts.Add(new Conflict(path, b?.DeepClone(), m?.DeepClone(), i?.DeepClone(), preview, gml, order));
                return m?.DeepClone();
            }
            JsonNode Merge(string path, JsonNode b, JsonNode m, JsonNode i)
            {
                if (Same(m, i) || Same(b, i)) return m?.DeepClone();
                if (Same(b, m)) return i?.DeepClone();
                if (b is JsonObject bo && m is JsonObject mo && i is JsonObject io)
                {
                    var result = new JsonObject();
                    foreach (string key in bo.Select(x => x.Key).Union(mo.Select(x => x.Key)).Union(io.Select(x => x.Key)))
                        result[key] = Merge(path + "/" + key, bo[key], mo[key], io[key]);
                    return result;
                }
                return merge(path, b, m, i);
            }
            Slot MakeSlot(Snapshot s, string name, string file) => name == null ? null : new Slot(name, file, Text(s.Sources[name]));
            Slot MergeSlot(string path, Slot b, Slot m, Slot i)
            {
                if (m == i || b == i) return m;
                if (b == m) return i;
                if (b != null && m != null && b.Name == m.Name && b.File == m.File && unverifiedMine?.Contains(m.Name) == true &&
                    Mewsrc.BuildSignature(b.Source) == Mewsrc.BuildSignature(m.Source)) return i;
                if (b != null && m != null && i != null && b.Name == m.Name && m.Name == i.Name && b.File == m.File && m.File == i.File)
                {
                    var result = unverifiedMine?.Contains(m.Name) == true ? null : GmlMerge.Preview(b.Source, m.Source, i.Source);
                    if (result?.Clean == true) return m with { Source = result.MergedSource };
                    var source = merge(path + "/source", Node(b.Source), Node(m.Source), Node(i.Source), result?.ConflictPreview, true);
                    return m with { Source = source.GetValue<string>() };
                }
                return merge(path, Node(b), Node(m), Node(i))?.Deserialize<Slot>(Options);
            }
            Dictionary<ulong, Placement> Placements(Snapshot s)
            {
                var membership = s.State.Layers.SelectMany(l => l.Keys.Where(id => !MissingKey(id)).Select(id => (id, l.LayerId))).ToDictionary(p => p.id, p => p.LayerId);
                return s.State.Instances.ToDictionary(p => p.Key, p => new Placement(
                    p with { PreCreateCodeName = null, PreCreateFile = null, CreationCodeName = null, CreationFile = null },
                    membership.TryGetValue(p.Key, out uint id) ? id : (uint?)null,
                    MakeSlot(s, p.PreCreateCodeName, p.PreCreateFile), MakeSlot(s, p.CreationCodeName, p.CreationFile)));
            }
            var bs = Placements(baseline); var ms = Placements(mine); var ins = Placements(incoming);
            var merged = new Dictionary<ulong, Placement>();
            var duplicateIds = baseline.State.Instances.Concat(mine.State.Instances).Concat(incoming.State.Instances)
                .Where(p => p.Occurrence != 0).Select(p => p.InstanceId).ToHashSet();
            foreach (uint id in duplicateIds.OrderBy(x => x))
            {
                Placement[] Group(Dictionary<ulong, Placement> placements) => placements.Where(p => (uint)p.Key == id)
                    .OrderBy(p => p.Key).Select(p => p.Value).ToArray();
                var b = Node(Group(bs)); var m = Node(Group(ms)); var i = Node(Group(ins));
                var chosen = Same(m, i) || Same(b, i) ? m : Same(b, m) ? i : merge(prefix + "/instances/" + id, b, m, i);
                foreach (var placement in chosen.Deserialize<Placement[]>(Options))
                    merged.Add(placement.Instance.Key, placement);
            }
            foreach (ulong id in bs.Keys.Union(ms.Keys).Union(ins.Keys).Where(k => !duplicateIds.Contains((uint)k)).OrderBy(x => x))
            {
                bs.TryGetValue(id, out var b); ms.TryGetValue(id, out var m); ins.TryGetValue(id, out var i);
                string path = prefix + "/instances/" + id;
                Placement p;
                if (m == i || b == i) p = m;
                else if (b == m) p = i;
                else if (b == null || m == null || i == null)
                    p = merge(path, Node(b), Node(m), Node(i))?.Deserialize<Placement>(Options);
                else
                    p = new Placement(Merge(path + "/properties", Node(b.Instance), Node(m.Instance), Node(i.Instance)).Deserialize<Instance>(Options),
                        Merge(path + "/layer", Node(b.Layer), Node(m.Layer), Node(i.Layer))?.GetValue<uint>(),
                        MergeSlot(path + "/preCreate", b.PreCreate, m.PreCreate, i.PreCreate),
                        MergeSlot(path + "/creation", b.Creation, m.Creation, i.Creation));
                if (p != null) merged.Add(id, p);
            }
            ulong[] Order(string path, ulong[] b, ulong[] m, ulong[] i, IEnumerable<ulong> required, bool requireAll = true)
            {
                if (b == null && m == null && i == null) return null;
                var ids = required.ToHashSet();
                ulong[] Filter(ulong[] a) => a?.Where(ids.Contains).ToArray();
                JsonNode bn = Node(Filter(b)), mn = Node(Filter(m)), inn = Node(Filter(i));
                bool Valid(ulong[] order) => order == null ? !requireAll : order.Distinct().Count() == order.Length &&
                    order.All(ids.Contains) && (!requireAll || ids.SetEquals(order));
                bool automatic = Same(mn, inn) || Same(bn, inn) || Same(bn, mn);
                var candidate = Same(mn, inn) || Same(bn, inn) ? mn : Same(bn, mn) ? inn : null;
                ulong[] value = candidate?.Deserialize<ulong[]>(Options);
                if (automatic && Valid(value)) return value;
                if (automatic && requireAll && value != null)
                {
                    var other = (ReferenceEquals(candidate, mn) ? inn : mn)?.Deserialize<ulong[]>(Options);
                    if (Valid(other) && other.Where(value.Contains).SequenceEqual(value)) return other;
                }
                var selected = merge(path, bn, mn, inn, order: true)?.Deserialize<ulong[]>(Options);
                if (!Valid(selected))
                {
                    if (conflicts.All(c => c.Path != path))
                    {
                        if (allowUnusedChoices) conflicts.Add(new Conflict(path, bn, mn, inn, null, false, true));
                        else unsupported.Add(path);
                    }
                    return null;
                }
                return selected;
            }
            var bp = JsonNode.Parse(baseline.NonInstanceProjection);
            var mp = JsonNode.Parse(mine.NonInstanceProjection);
            var ip = JsonNode.Parse(incoming.NonInstanceProjection);
            Snapshot selectedDefinition = mine;
            if (Definition(baseline) != null && Definition(mine) != null && Definition(incoming) != null)
            {
                if (Same(mp, ip) || Same(bp, ip)) selectedDefinition = mine;
                else if (Same(bp, mp)) selectedDefinition = incoming;
                else
                {
                    var chosen = merge(prefix + "/definition", bp, mp, ip);
                    selectedDefinition = Same(chosen, ip) ? incoming : mine;
                }
            }
            else if (!Same(bp, mp) || !Same(bp, ip)) unsupported.Add(prefix + "/definition");
            var layers = new List<Layer>();
            foreach (var l in selectedDefinition.State.Layers)
            {
                var members = merged.Where(p => p.Value.Layer == l.LayerId).Select(p => p.Key);
                var b = baseline.State.Layers.SingleOrDefault(x => x.LayerId == l.LayerId);
                var m = mine.State.Layers.SingleOrDefault(x => x.LayerId == l.LayerId);
                var i = incoming.State.Layers.SingleOrDefault(x => x.LayerId == l.LayerId);
                var missing = Merge(prefix + "/layers/" + l.LayerId + "/missingInstanceReferences",
                    Node(b?.Keys.Where(MissingKey).ToArray() ?? Array.Empty<ulong>()),
                    Node(m?.Keys.Where(MissingKey).ToArray() ?? Array.Empty<ulong>()),
                    Node(i?.Keys.Where(MissingKey).ToArray() ?? Array.Empty<ulong>())).Deserialize<ulong[]>(Options);
                members = members.Concat(missing);
                var order = Order(prefix + "/layers/" + l.LayerId + "/instances", b?.Keys ?? Array.Empty<ulong>(),
                    m?.Keys ?? Array.Empty<ulong>(), i?.Keys ?? Array.Empty<ulong>(), members);
                if (order != null) layers.Add(l.WithKeys(order));
            }
            if (merged.Values.Any(p => p.Layer.HasValue && layers.All(l => l.LayerId != p.Layer.Value)) && conflicts.Count == 0)
                unsupported.Add(prefix + "/layers");
            var roomSlot = MergeSlot(prefix + "/creation", MakeSlot(baseline, baseline.State.RoomCreationCodeName, "RoomCreationCode.gml"),
                MakeSlot(mine, mine.State.RoomCreationCodeName, "RoomCreationCode.gml"), MakeSlot(incoming, incoming.State.RoomCreationCodeName, "RoomCreationCode.gml"));
            var instanceOrder = Order(prefix + "/instances/order", baseline.State.Instances.Select(x => x.Key).ToArray(),
                mine.State.Instances.Select(x => x.Key).ToArray(), incoming.State.Instances.Select(x => x.Key).ToArray(), merged.Keys);
            uint[] creationOrder;
            var nativeIds = merged.Values.Select(p => p.Instance.InstanceId).ToHashSet();
            if (duplicateIds.Count != 0 || new[] { baseline.State.CreationOrder, mine.State.CreationOrder, incoming.State.CreationOrder }
                .Any(o => o != null && o.Distinct().Count() != o.Length))
            {
                uint[] FilterNative(uint[] order) => order?.Where(nativeIds.Contains).ToArray();
                creationOrder = Merge(prefix + "/creationOrder", Node(FilterNative(baseline.State.CreationOrder)),
                    Node(FilterNative(mine.State.CreationOrder)), Node(FilterNative(incoming.State.CreationOrder)))?.Deserialize<uint[]>(Options);
            }
            else
                creationOrder = Order(prefix + "/creationOrder", baseline.State.CreationOrder?.Select(id => (ulong)id).ToArray(),
                    mine.State.CreationOrder?.Select(id => (ulong)id).ToArray(), incoming.State.CreationOrder?.Select(id => (ulong)id).ToArray(),
                    nativeIds.Select(id => (ulong)id), requireAll: false)?.Select(id => (uint)id).ToArray();
            if (!allowUnusedChoices && choices != null && choices.Keys.Any(k => !used.Contains(k))) throw new InvalidDataException();
            if (conflicts.Count != 0 || unsupported.Count != 0 || instanceOrder == null) return new Review(null, conflicts, unsupported);
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            void Add(Slot slot) { if (slot != null && !sources.TryAdd(slot.Name, slot.Source)) throw new InvalidDataException(slot.Name); }
            Add(roomSlot);
            var placements = instanceOrder.Select(id =>
            {
                var p = merged[id]; Add(p.PreCreate); Add(p.Creation);
                return p.Instance with { PreCreateCodeName = p.PreCreate?.Name, PreCreateFile = p.PreCreate?.File,
                    CreationCodeName = p.Creation?.Name, CreationFile = p.Creation?.File };
            }).ToArray();
            if (merged.Values.Any(p => p.Layer.HasValue && layers.All(l => l.LayerId != p.Layer.Value))) throw new InvalidDataException(prefix);
            if (placements.GroupBy(p => p.InstanceId).Any(g => !g.Select(p => p.Occurrence)
                .SequenceEqual(Enumerable.Range(0, g.Count()).Select(n => (uint)n))))
                return new Review(null, conflicts, new[] { prefix + "/instances/order" });
            var state = new State(1, roomSlot?.Name, placements, layers.ToArray(), creationOrder);
            return new Review(new Snapshot(baseline.Name, state, selectedDefinition.NonInstanceProjection, sources), conflicts, unsupported);
        }
    }
}
