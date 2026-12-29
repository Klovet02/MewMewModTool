using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using Underanalyzer.Decompiler;
using static UndertaleModTool.Collaboration.AssetRenameSourceValidation;

namespace UndertaleModTool.Collaboration
{
    internal sealed class rename_source_sync
    {
        private const string HistoryPath = ".mmmt-bridge/asset-rename-source-history.json";
        private sealed record History(int Version, AssetRename.Target[] Aliases);
        private readonly AssetRename.Target[] aliases;
        private readonly SourceChange[] changes;
        internal IReadOnlyList<SourceChange> Changes => changes;
        private readonly Dictionary<string, string> replacements;
        private readonly Dictionary<string, string> codeRoots;
        private readonly UndertaleData data;
        private readonly string root;
        private readonly string historyBefore;

        private rename_source_sync(UndertaleData data, string root, AssetRename.Target[] aliases, string historyBefore,
            Dictionary<string, string> replacements, SourceChange[] changes, Dictionary<string, string> codeRoots)
        {
            this.data = data;
            this.root = root;
            this.aliases = aliases;
            this.historyBefore = historyBefore;
            this.replacements = replacements;
            this.changes = changes;
            this.codeRoots = codeRoots;
        }

        internal static AssetRename.Target[] sync_aliases(IEnumerable<AssetRename.Target> history,
            IEnumerable<AssetRename.Target> effective, IEnumerable<AssetRename.Target> projected,
            IEnumerable<AssetRename.Slot> inventory, Func<string, bool> hasAuthoredReference = null)
        {
            var current = inventory.ToArray();
            var bySlot = current.ToDictionary(slot => (slot.Kind, slot.Index));
            var next = effective.ToDictionary(target => (target.Kind, target.Index));
            var previous = projected.ToDictionary(target => (target.Kind, target.Index));
            var aliases = new List<AssetRename.Target>();
            foreach (var alias in history)
            {
                var key = (alias.Kind, alias.Index);
                if (next.TryGetValue(key, out var target) && (alias.To == target.From || alias.To == target.To ||
                    (previous.TryGetValue(key, out var prior) && alias.To == prior.To)))
                    aliases.Add(alias with { To = target.To });
                else if (bySlot.TryGetValue(key, out var slot) && slot.Name == alias.To)
                    aliases.Add(alias);
            }
            foreach (var target in next.Values)
            {
                if (!bySlot.TryGetValue((target.Kind, target.Index), out var slot) || slot.Name != target.To)
                    throw new InvalidDataException("Resource rename no longer matches the WIN: " + target.To);
                aliases.Add(target);
                if (previous.TryGetValue((target.Kind, target.Index), out var prior) && prior.To != target.To)
                    aliases.Add(target with { From = prior.To });
            }
            if (hasAuthoredReference != null && aliases.Any(alias => alias.From != alias.To &&
                current.Any(slot => slot.Name == alias.From) && hasAuthoredReference(alias.From)))
                throw new InvalidOperationException("A former resource name has been reused while authored references remain. Resolve the ambiguous references before exporting.");
            var result = aliases.Where(alias => alias.From != alias.To && !current.Any(slot => slot.Name == alias.From))
                .Distinct().OrderBy(alias => alias.Kind).ThenBy(alias => alias.Index).ThenBy(alias => alias.From, StringComparer.Ordinal).ToArray();
            if (result.GroupBy(alias => alias.From, StringComparer.Ordinal).Any(group => group.Count() != 1))
                throw new InvalidDataException("Conflicting resource rename source aliases.");
            return result;
        }

        internal static rename_source_sync Prepare(UndertaleData data, string root,
            IReadOnlyList<AssetRename.Target> effective, IReadOnlyList<AssetRename.Target> projected,
            ISet<string> currentRoots = null)
        {
            string historyFile = baseline_check.SafePath(root, HistoryPath);
            string historyText = File.Exists(historyFile) ? File.ReadAllText(historyFile) : null;
            History history = historyText == null ? new History(1, Array.Empty<AssetRename.Target>()) :
                JsonSerializer.Deserialize<History>(historyText);
            if (history?.Version != 1 || history.Aliases == null || history.Aliases.Length > 4096 || history.Aliases.Any(alias =>
                !Enum.IsDefined(alias.Kind) || alias.Index < 0 || !ValidIdentifier(alias.From) || !ValidIdentifier(alias.To)))
                throw new InvalidDataException(HistoryPath);
            bool HasAuthoredReference(string name) => data.Strings.Select(ReadRecord).Any(record => record != null &&
                RewriteIdentifiers(record.Source, word => word == name ? name + "_renamed" : word) != record.Source);
            var aliases = sync_aliases(history.Aliases, effective, projected, AssetRename.Inventory(data), HasAuthoredReference);
            if (aliases.Any(alias => data.ByName(alias.From) != null && HasAuthoredReference(alias.From)))
                throw new InvalidOperationException("A former resource name has been reused while authored references remain. Resolve the ambiguous references before exporting.");
            var replacements = aliases.Where(alias => data.ByName(alias.From) == null)
                .ToDictionary(alias => alias.From, alias => alias.To, StringComparer.Ordinal);
            var changes = PrepareChanges(data, replacements, currentRoots);
            var rootNames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in replacements.Count == 0 ? Array.Empty<UndertaleCode>() : data.Code.ToArray())
            {
                var code = entry;
                while (code.ParentEntry != null) code = code.ParentEntry;
                if (!rootNames.TryAdd(entry.Name.Content, code.Name.Content) && rootNames[entry.Name.Content] != code.Name.Content)
                    rootNames[entry.Name.Content] = null;
            }
            return new rename_source_sync(data, root, aliases, historyText, replacements, changes.ToArray(), rootNames);
        }

        private static bool ValidIdentifier(string name) => name != null && Regex.IsMatch(name, @"\A[A-Za-z_][A-Za-z0-9_]*\z");

        internal IDisposable Begin()
        {
            var transaction = new UndertaleModLib.Compiler.ResourceTransaction { tool_info = data.ToolInfo };
            try
            {
                ApplyChanges(data, changes, transaction);
                return new SourceScope(transaction);
            }
            catch (Exception error)
            {
                Exception failure = transaction.Rollback(error);
                if (ReferenceEquals(failure, error))
                    throw;
                throw failure;
            }
        }

        private sealed class SourceScope : IDisposable
        {
            private readonly UndertaleModLib.Compiler.ResourceTransaction transaction;
            internal SourceScope(UndertaleModLib.Compiler.ResourceTransaction transaction) => this.transaction = transaction;
            public void Dispose()
            {
                var reason = new InvalidOperationException("Resource rename source scope rollback");
                var failure = transaction.Rollback(reason);
                if (!ReferenceEquals(reason, failure))
                    throw failure;
            }
        }

        private sealed class RestoreScope : IDisposable
        {
            private readonly (UndertaleString Value, string Original)[] records;
            internal RestoreScope((UndertaleString Value, string Original)[] records) => this.records = records;
            public void Dispose()
            {
                foreach (var record in records) record.Value.Content = record.Original;
            }
        }

        private sealed record Plan(string Key, string Path, string CodeName, string InlineSource);

        private IEnumerable<Plan> ProjectedSources(JsonElement manifest)
        {
            string Text(JsonElement element, string key) => element.TryGetProperty(key, out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            IEnumerable<JsonElement> Items(JsonElement element, string key) =>
                element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array
                    ? value.EnumerateArray().ToArray() : Array.Empty<JsonElement>();
            foreach (var script in Items(manifest, "Scripts"))
            {
                string name = Text(script, "Name");
                yield return new Plan("script:" + name, "scripts/" + name + "/" + name + ".gml", Text(script, "CodeName"), null);
            }
            foreach (var obj in Items(manifest, "Objects"))
            {
                string name = Text(obj, "Name");
                foreach (var evt in Items(obj, "Events"))
                {
                    string inline = Text(evt, "ProjectedSource");
                    yield return new Plan("object:" + name, inline != null ? null : "objects/" + name + "/" + Text(evt, "FileName"), Text(evt, "CodeName"), inline);
                }
            }
            foreach (var room in Items(manifest, "Rooms"))
            {
                string name = Text(room, "Name"), prefix = "rooms/" + name + "/";
                yield return new Plan("room:" + name, prefix + "RoomCreationCode.gml", Text(room, "CreationCodeName"), null);
                foreach (var inst in Items(room, "Instances"))
                {
                    string gmName = Text(inst, "GmName"), pre = Text(inst, "PreCreateCodeName"), creation = Text(inst, "CreationCodeName");
                    bool separated = manifest.TryGetProperty("Version", out var version) && version.GetInt32() >= 14;
                    if (pre != null && separated)
                        yield return new Plan("room:" + name, prefix + "InstancePreCreateCode_" + gmName + ".gml", pre, null);
                    if (creation != null || (pre != null && !separated))
                        yield return new Plan("room:" + name, prefix + "InstanceCreationCode_" + gmName + ".gml", separated ? creation : pre ?? creation, null);
                }
            }
        }

        private string RootName(string codeName) => codeName == null ? null : codeRoots.GetValueOrDefault(codeName) ?? codeName;

        private bool RetiredResourcePath(string relative)
        {
            string[] parts = relative.Split('/');
            return parts.Length >= 3 && aliases.Any(alias => alias.From == parts[1] && AssetRenameTracking.Folder(alias.Kind) == parts[0]);
        }

        private bool StaleText(string relative, string text)
        {
            if (relative.EndsWith(".gml", StringComparison.OrdinalIgnoreCase))
                return RewriteIdentifiers(text, replacements) != text;
            if (!relative.EndsWith(".yy", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (var alias in aliases)
            {
                string path = AssetRenameTracking.Folder(alias.Kind) + "/" + alias.From + "/";
                if (text.Contains("\"" + path, StringComparison.Ordinal) ||
                    text.Contains("\"" + path.Replace("/", "\\/") , StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static string ResourceKey(string relative)
        {
            string[] parts = relative.Split('/');
            if (parts.Length < 3) return null;
            string kind = parts[0] switch { "scripts" => "script", "objects" => "object", "rooms" => "room", "extensions" => "extension", _ => null };
            return kind == null ? null : kind + ":" + parts[1];
        }

        private static IEnumerable<string> ManagedTextFiles(string directory)
        {
            foreach (string family in new[] { "scripts", "objects", "rooms", "extensions" })
            {
                string start = baseline_check.SafePath(directory, family);
                if (!Directory.Exists(start)) continue;
                var pending = new Stack<string>();
                pending.Push(start);
                while (pending.Count > 0)
                {
                    string folder = pending.Pop();
                    foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
                    {
                        if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0) throw new IOException("Unsafe rename source path: " + entry);
                        if (Directory.Exists(entry)) pending.Push(entry);
                        else if (entry.EndsWith(".gml", StringComparison.OrdinalIgnoreCase) || entry.EndsWith(".yy", StringComparison.OrdinalIgnoreCase))
                            yield return Path.GetRelativePath(directory, entry).Replace('\\', '/');
                    }
                }
            }
        }

        private Dictionary<string, int> Counts(string source)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            var final = replacements.Values.ToHashSet(StringComparer.Ordinal);
            RewriteIdentifiers(source, word => { if (final.Contains(word)) result[word] = result.GetValueOrDefault(word) + 1; return word; });
            return result;
        }

        private bool matches_plan(Plan projection, SourceChange change, string directory)
        {
            string source = projection.InlineSource;
            if (source == null && projection.Path != null)
            {
                string file = baseline_check.SafePath(directory, projection.Path);
                if (!File.Exists(file)) return false;
                source = File.ReadAllText(file);
            }
            if (source == null || RewriteIdentifiers(source, replacements) != source) return false;
            var actual = Counts(source);
            return Counts(change.Source).All(pair => actual.GetValueOrDefault(pair.Key) >= pair.Value);
        }

        internal IDisposable prep_plan(string directory, IEnumerable<string> groupedPaths = null)
        {
            if (replacements.Count == 0 && aliases.Length == 0) return new RestoreScope(Array.Empty<(UndertaleString, string)>());
            string manifestPath = baseline_check.SafePath(directory, ".mmmt-bridge/manifest.json");
            if (!File.Exists(manifestPath)) return new RestoreScope(Array.Empty<(UndertaleString, string)>());
            string baseline = baseline_check.SafePath(directory, ".mmmt-bridge/baseline");
            string previous = File.ReadAllText(manifestPath);
            using var manifest = JsonDocument.Parse(previous);
            var affected = new HashSet<string>(StringComparer.Ordinal);
            var changed = changes.ToDictionary(change => change.CodeName, StringComparer.Ordinal);
            foreach (var projection in ProjectedSources(manifest.RootElement))
                if (RootName(projection.CodeName) is string name && changed.TryGetValue(name, out var change) &&
                    (!matches_plan(projection, change, baseline) || !matches_plan(projection, change, directory)))
                    affected.Add(projection.Key);
            var baselinePaths = ManagedTextFiles(baseline).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var livePaths = ManagedTextFiles(directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string path in baselinePaths.Concat(livePaths).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (RetiredResourcePath(path)) continue;
                string key = ResourceKey(path);
                if (key == null) continue;
                string old = baseline_check.SafePath(baseline, path), live = baseline_check.SafePath(directory, path);
                if ((File.Exists(old) && StaleText(path, File.ReadAllText(old))) || (File.Exists(live) && StaleText(path, File.ReadAllText(live))))
                    affected.Add(key);
            }
            if (affected.Count == 0) return new RestoreScope(Array.Empty<(UndertaleString, string)>());
            var grouped = (groupedPaths ?? Array.Empty<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string path in baselinePaths.Concat(livePaths).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!affected.Contains(ResourceKey(path))) continue;
                if (grouped.Contains(path)) throw new InvalidOperationException("Remove the existing change group before reconciling renamed resource references: " + path);
                string old = baseline_check.SafePath(baseline, path), live = baseline_check.SafePath(directory, path);
                if (!File.Exists(old) || !File.Exists(live) || File.ReadAllText(old) != File.ReadAllText(live))
                    throw new InvalidOperationException("Resolve workspace edits before reconciling renamed resource references: " + path);
            }
            var node = System.Text.Json.Nodes.JsonNode.Parse(previous).AsObject();
            if (node["ResourceFingerprints"] is not System.Text.Json.Nodes.JsonObject fingerprints)
                return new RestoreScope(Array.Empty<(UndertaleString, string)>());
            bool removed = false;
            foreach (string key in affected) removed |= fingerprints.Remove(key);
            if (!removed) return new RestoreScope(Array.Empty<(UndertaleString, string)>());
            string invalidated = node.ToJsonString();
            AtomicFileWrite.WriteText(manifestPath, invalidated);
            return new ManifestScope(manifestPath, previous, invalidated);
        }

        private sealed class ManifestScope : IDisposable
        {
            private readonly string path, previous, invalidated;
            internal ManifestScope(string path, string previous, string invalidated)
            { this.path = path; this.previous = previous; this.invalidated = invalidated; }
            public void Dispose()
            {
                if (File.Exists(path) && File.ReadAllText(path) == invalidated) AtomicFileWrite.WriteText(path, previous);
            }
        }

        internal void check_plan(string directory)
        {
            if (replacements.Count == 0 && aliases.Length == 0) return;
            string manifestPath = baseline_check.SafePath(directory, ".mmmt-bridge/manifest.json");
            string baseline = baseline_check.SafePath(directory, ".mmmt-bridge/baseline");
            using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var changed = changes.ToDictionary(change => change.CodeName, StringComparer.Ordinal);
            foreach (var projection in ProjectedSources(manifest.RootElement))
            {
                if (RootName(projection.CodeName) is not string name || !changed.TryGetValue(name, out var change)) continue;
                if (!matches_plan(projection, change, baseline) || !matches_plan(projection, change, directory))
                    throw new InvalidOperationException("Renamed resource references were not fully exported: " + (projection.Path ?? projection.CodeName));
            }
            foreach (string folder in new[] { directory, baseline })
                foreach (string path in ManagedTextFiles(folder))
                    if (!RetiredResourcePath(path) && StaleText(path, File.ReadAllText(baseline_check.SafePath(folder, path))))
                        throw new InvalidOperationException("Unresolved renamed resource reference: " + path);
        }

        internal void Complete()
        {
            if (aliases.Length == 0 && historyBefore == null) return;
            string path = baseline_check.SafePath(root, HistoryPath);
            string existing = File.Exists(path) ? File.ReadAllText(path) : null;
            if (existing != historyBefore) throw new IOException("Resource rename source history changed during export.");
            string next = JsonSerializer.Serialize(new History(1, aliases));
            if (next != existing) AtomicFileWrite.WriteText(path, next);
        }
    }
}
