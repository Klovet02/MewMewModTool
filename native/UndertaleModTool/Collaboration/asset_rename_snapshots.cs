using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UndertaleModLib;

namespace UndertaleModTool.Collaboration
{
    internal static class AssetRenameTracking
    {
        private sealed record Slot(AssetRename.Kind Kind, int Index, string Name);
        private sealed record Snapshot(string Root, Slot[] Slots);

        private sealed class State
        {
            internal string Path;
            internal string Root;
            internal Slot[] Baseline;
            internal Slot[] OpenedInventory;
            internal bool ExternalReplacement;
        }

        private static readonly ConditionalWeakTable<UndertaleData, State> States = new();

        internal static void Observe(UndertaleData data, string winPath)
        {
            if (data == null || string.IsNullOrWhiteSpace(winPath) ||
                !WinTracking.IsEnabled(winPath))
                return;
            string root = WinTracking.GetWorkspace(winPath);
            if (string.IsNullOrWhiteSpace(root))
                return;
            init(data, winPath, root);
        }

        internal static void ObserveExternalReplacement(UndertaleData data, string winPath, string root)
        {
            if (data == null || string.IsNullOrWhiteSpace(winPath) ||
                string.IsNullOrWhiteSpace(root))
                return;
            State state = init(data, winPath, root);
            state.ExternalReplacement = true;
        }

        internal static AssetRename.Target[] Pending(
            UndertaleData data, string winPath, string root,
            Func<string[], string> git) => Pending(data, winPath, root, git, out _);

        internal static AssetRename.Target[] Pending(
            UndertaleData data, string winPath, string root,
            Func<string[], string> git, out AssetRename.Target[] projected)
        {
            projected = Array.Empty<AssetRename.Target>();
            if (data == null || git == null || string.IsNullOrWhiteSpace(winPath))
                return Array.Empty<AssetRename.Target>();

            State state = init(data, winPath, root);
            Slot[] original = state.Baseline;
            if (state.ExternalReplacement &&
                !original.SequenceEqual(state.OpenedInventory) &&
                string.IsNullOrWhiteSpace(git(new[] { "status", "--porcelain=v1",
                    "--untracked-files=all", "--", RenameManifest.Path })))
            {
                var reconciled = AssetRename.sync_ext_baseline(
                    original.Select(slot => new AssetRename.Slot(
                        slot.Kind, slot.Index, slot.Name)),
                    state.OpenedInventory.Select(slot => new AssetRename.Slot(
                        slot.Kind, slot.Index, slot.Name)),
                    ReadTrackedNames(git));
                var replacement = reconciled.Select(slot => new Slot(slot.Kind,
                    slot.Index, slot.Name)).ToArray();
                if (!original.SequenceEqual(replacement))
                {
                    CollaborationExportLog.Write("Reconciled external WIN asset baseline against tracked resource names");
                    original = replacement;
                }
            }
            var pending = RenameManifest.ReadPending(root, git);
            if (pending.Length == 0 && File.Exists(Path.Combine(root, RenameManifest.Path)) &&
                string.IsNullOrWhiteSpace(git(new[] { "status", "--porcelain=v1", "--untracked-files=all", "--", RenameManifest.Path })))
            {
                var committed = RenameManifest.ReadLocal(root);
                original = original.Select(slot =>
                {
                    var target = committed.FirstOrDefault(rename => rename.Kind == slot.Kind &&
                        rename.Index == slot.Index && rename.From == slot.Name);
                    if (target == default)
                        return slot;
                    string folder = Folder(slot.Kind);
                    string from = folder + "/" + target.From + "/";
                    string to = folder + "/" + target.To + "/";
                    if (!string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--", from })) ||
                        (string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--", to + target.To + ".yy" })) &&
                         (slot.Kind != AssetRename.Kind.Script || string.IsNullOrWhiteSpace(git(new[]
                            { "ls-files", "--", to + target.To + ".gml" })))))
                        return slot;
                    return slot with { Name = target.To };
                }).ToArray();
            }
            var current = AssetRename.Inventory(data);
            if (File.Exists(Path.Combine(root, ".mmmt-bridge", "object-rename-baseline.json")))
            {
                var historical = IncludeLegacyObjects(root, Inventory(data));
                var priorByIndex = historical.ToDictionary(slot => slot.Index);
                var currentByIndex = current.Where(slot => slot.Kind == AssetRename.Kind.Object)
                    .ToDictionary(slot => slot.Index);
                var trackedObjects = ReadTrackedNames(git).Where(item => item.Kind == AssetRename.Kind.Object)
                    .Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
                original = original.Select(slot =>
                {
                    if (slot.Kind != AssetRename.Kind.Object ||
                        !priorByIndex.TryGetValue(slot.Index, out var prior) ||
                        !currentByIndex.TryGetValue(slot.Index, out var present) ||
                        prior.Name == present.Name || !trackedObjects.Contains(prior.Name) ||
                        trackedObjects.Contains(present.Name))
                        return slot;
                    return slot with { Name = prior.Name };
                }).ToArray();
            }
            var rebased = AssetRename.RebaseOrderedIndexDrift(
                original.Select(slot => new AssetRename.Slot(
                    slot.Kind, slot.Index, slot.Name)),
                current.Where(slot => slot.Kind != AssetRename.Kind.Script ||
                    data.Scripts[slot.Index].ProjectExportable == true));
            int rebasedCount = original.Where((slot, index) => slot.Index != rebased[index].Index).Count();
            if (rebasedCount > 0)
                CollaborationExportLog.Write("Reconciled " + rebasedCount + " resource indices by ordered name identity");
            original = original.Select((slot, index) =>
                slot with { Index = rebased[index].Index }).ToArray();
            var byIndex = current.ToDictionary(slot => (slot.Kind, slot.Index));
            original = original.Select(slot =>
            {
                if (slot.Kind != AssetRename.Kind.Script ||
                    !byIndex.TryGetValue((slot.Kind, slot.Index), out var present) ||
                    !string.Equals(slot.Name, present.Name, StringComparison.Ordinal))
                    return slot;
                string codeName = data.Scripts[slot.Index].Code?.Name?.Content;
                string prior = null;
                foreach (string prefix in new[] { "gml_GlobalScript_", "gml_Script_" })
                {
                    if (codeName?.StartsWith(prefix, StringComparison.Ordinal) == true)
                    {
                        prior = codeName[prefix.Length..];
                        break;
                    }
                }
                if (string.IsNullOrEmpty(prior) ||
                    string.Equals(prior, slot.Name, StringComparison.Ordinal) ||
                    (string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--",
                        "scripts/" + prior + "/" + prior + ".yy" })) &&
                     string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--",
                        "scripts/" + prior + "/" + prior + ".gml" }))) ||
                    !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--",
                        "scripts/" + slot.Name + "/" })))
                    return slot;
                return slot with { Name = prior };
            }).ToArray();
            if (pending.Length > 0)
            {
                bool reversed = pending.All(target => byIndex.TryGetValue((target.Kind, target.Index), out var slot) &&
                    string.Equals(slot.Name, target.From, StringComparison.Ordinal));
                if (!reversed)
                {
                    RenameManifest.check_plan(root, pending, git);
                    foreach (var target in pending)
                    {
                        if (!byIndex.TryGetValue((target.Kind, target.Index), out var slot) ||
                            (!string.Equals(slot.Name, target.To, StringComparison.Ordinal) &&
                             !AssetRename.CanContinuePendingRename(target, original.Select(item =>
                                new AssetRename.Slot(item.Kind, item.Index, item.Name)), current)))
                            throw new InvalidOperationException("Pending resource rename " + target.From + " → " + target.To +
                                " no longer matches the open data file. Commit or revert the pending rename before renaming it again.");
                    }
                    projected = pending;
                    CollaborationExportLog.Write("Verified " + pending.Length + " previously projected asset rename(s)");
                }
            }
            var requested = new List<AssetRename.Rename>();

            foreach (Slot old in original)
            {
                if (!byIndex.TryGetValue((old.Kind, old.Index), out var slot) ||
                    string.Equals(old.Name, slot.Name, StringComparison.Ordinal))
                    continue;
                if (old.Kind == AssetRename.Kind.Object && current.Any(other =>
                    other.Kind == old.Kind && other.Name == old.Name))
                    continue;
                if (pending.Any(target => target.Kind == old.Kind && target.Index == old.Index &&
                    target.From == old.Name && target.To == slot.Name))
                    continue;
                string folder = Folder(old.Kind);
                string oldMetadata = folder + "/" + old.Name + "/" + old.Name + ".yy";
                if (string.IsNullOrWhiteSpace(git(new[]
                    { "ls-files", "--", oldMetadata })) &&
                    (old.Kind != AssetRename.Kind.Script ||
                     string.IsNullOrWhiteSpace(git(new[]
                     { "ls-files", "--", folder + "/" + old.Name + "/" + old.Name + ".gml" }))))
                    continue;

                string newPath = Path.Combine(root, folder, slot.Name);
                if (File.Exists(newPath) ||
                    (Directory.Exists(newPath) &&
                     (old.Kind is not (AssetRename.Kind.Script or AssetRename.Kind.Object) ||
                      (File.GetAttributes(newPath) & FileAttributes.ReparsePoint) != 0 ||
                      !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--",
                          folder + "/" + slot.Name + "/" })))))
                {
                    CollaborationExportLog.Write("Asset rename destination conflict: " +
                        old.Kind + " index " + old.Index + ", " + old.Name + " -> " + slot.Name +
                        ", destination " + newPath);
                    throw RenameManifest.DestinationConflict(old.Name, slot.Name);
                }
                requested.Add(new(old.Kind, old.Name, slot.Name));
            }

            if (requested.Count == 0)
            {
                if (projected.Length > 0 && !RenameManifest.already_applied(RenameManifest.Serialize(projected), current, out _))
                    throw new InvalidDataException(RenameManifest.Path);
                return Array.Empty<AssetRename.Target>();
            }

            var baseline = original.Select(slot =>
                new AssetRename.Slot(slot.Kind, slot.Index, slot.Name))
                .ToArray();

            if (!AssetRename.make_plan(baseline,
                requested, out var planned, out var failure))
                throw new InvalidOperationException("Cannot plan resource renames: " + failure + ". " +
                    string.Join(", ", requested.Select(target => target.From + " → " + target.To)));
            if (pending.Length > 0 && projected.Length == 0)
                throw new InvalidOperationException("Finish reverting the pending resource renames before exporting new renames.");
            var effective = RenameManifest.MergePending(projected, planned);

            foreach (var target in planned)
            {
                if (!byIndex.TryGetValue((target.Kind, target.Index), out var slot) ||
                    !string.Equals(slot.Name, target.To, StringComparison.Ordinal) ||
                    current.Any(other =>
                        !(other.Kind == target.Kind && other.Index == target.Index) &&
                        string.Equals(other.Name, target.To, StringComparison.Ordinal)))
                    throw RenameManifest.DestinationConflict(target.From, target.To);
            }
            if (!RenameManifest.already_applied(RenameManifest.Serialize(effective), current, out _))
                throw new InvalidDataException(RenameManifest.Path);
            return planned;
        }

        internal static void record_plan(
            UndertaleData data, string winPath, string root,
            IReadOnlyList<AssetRename.Target> projected = null)
        {
            if (data == null || string.IsNullOrWhiteSpace(winPath))
                return;
            State state = init(data, winPath, root);
            var current = Inventory(data);
            var next = current.Select(slot =>
            {
                var target = projected?.FirstOrDefault(rename => rename.Kind == slot.Kind &&
                    rename.Index == slot.Index && rename.To == slot.Name) ?? default;
                return target == default ? slot : slot with { Name = target.From };
            }).ToArray();
            var snapshot = new Snapshot(Path.GetFullPath(root), next);
            string path = SnapshotPath(winPath, root);
            AtomicFileWrite.WriteText(path, JsonSerializer.Serialize(snapshot),
                new UTF8Encoding(false));
            state.Baseline = next;
            state.OpenedInventory = current;
            state.ExternalReplacement = false;
        }

        private static State init(UndertaleData data, string winPath, string root)
        {
            root = Path.GetFullPath(root);
            winPath = Path.GetFullPath(winPath);
            State state = States.GetValue(data, _ => new State());
            if (state.Baseline != null &&
                string.Equals(state.Path, winPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(state.Root, root, StringComparison.OrdinalIgnoreCase))
                return state;

            Slot[] opened = Inventory(data);
            Slot[] baseline = opened.Where(slot => slot.Kind != AssetRename.Kind.Object).ToArray();
            string file = SnapshotPath(winPath, root);
            if (File.Exists(file))
            {
                try
                {
                    Snapshot stored = JsonSerializer.Deserialize<Snapshot>(
                        File.ReadAllText(file));
                    if (stored?.Slots != null &&
                        string.Equals(stored.Root, root, StringComparison.OrdinalIgnoreCase) &&
                        stored.Slots.All(slot => slot != null &&
                            slot.Index >= 0 && !string.IsNullOrEmpty(slot.Name) &&
                            slot.Kind is AssetRename.Kind.Sprite or
                                AssetRename.Kind.Sound or
                                AssetRename.Kind.Shader or
                                AssetRename.Kind.Object or
                                AssetRename.Kind.Script) &&
                        stored.Slots.Select(slot => (slot.Kind, slot.Index)).Distinct().Count() ==
                            stored.Slots.Length)
                        baseline = stored.Slots;
                }
                catch (JsonException)
                {
                    throw new InvalidDataException();
                }
            }
            if (!baseline.Any(slot => slot.Kind == AssetRename.Kind.Object))
                baseline = baseline.Concat(IncludeLegacyObjects(root, opened)).ToArray();
            if (!baseline.Any(slot => slot.Kind == AssetRename.Kind.Script))
                baseline = IncludeLegacyScripts(data, root, baseline);
            state.Path = winPath;
            state.Root = root;
            state.Baseline = baseline;
            state.OpenedInventory = opened;
            state.ExternalReplacement = false;
            return state;
        }

        private static (AssetRename.Kind Kind, string Name)[] ReadTrackedNames(
            Func<string[], string> git)
        {
            var names = new HashSet<(AssetRename.Kind Kind, string Name)>();
            foreach (string path in git(new[] { "ls-files", "-z", "--",
                "sprites/", "sounds/", "shaders/", "scripts/", "objects/" })
                .Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = path.Split('/');
                if (parts.Length != 3 || string.IsNullOrEmpty(parts[1]))
                    continue;
                var kind = parts[0] switch
                {
                    "sprites" => AssetRename.Kind.Sprite,
                    "sounds" => AssetRename.Kind.Sound,
                    "shaders" => AssetRename.Kind.Shader,
                    "scripts" => AssetRename.Kind.Script,
                    "objects" => AssetRename.Kind.Object,
                    _ => (AssetRename.Kind)(-1)
                };
                if (!Enum.IsDefined(kind))
                    continue;
                if (string.Equals(parts[2], parts[1] + ".yy", StringComparison.Ordinal) ||
                    (kind == AssetRename.Kind.Script &&
                     string.Equals(parts[2], parts[1] + ".gml", StringComparison.Ordinal)))
                    names.Add((kind, parts[1]));
            }
            return names.ToArray();
        }

        private static Slot[] Inventory(UndertaleData data) =>
            AssetRename.Inventory(data)
                .Where(slot => slot.Kind is AssetRename.Kind.Sprite or
                    AssetRename.Kind.Sound or
                    AssetRename.Kind.Shader or AssetRename.Kind.Object ||
                    (slot.Kind == AssetRename.Kind.Script &&
                     data.Scripts[slot.Index].ProjectExportable == true))
                .Select(slot => new Slot(slot.Kind, slot.Index, slot.Name))
                .ToArray();

        private static Slot[] IncludeLegacyObjects(string root, Slot[] opened)
        {
            Slot[] current = opened.Where(slot => slot.Kind == AssetRename.Kind.Object).ToArray();
            string directory = Path.Combine(root, ".mmmt-bridge");
            string recovery = Path.Combine(directory, "object-rename-baseline.json");
            string manifest = Path.Combine(directory, "manifest.json");
            foreach (string path in new[] { recovery, manifest })
            {
                if (!File.Exists(path))
                    continue;
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
                    new FileInfo(path).Length > 128 * 1024 * 1024)
                    throw new InvalidDataException(path);
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                if (!document.RootElement.TryGetProperty("Objects", out var entries) ||
                    entries.ValueKind != JsonValueKind.Array)
                    continue;
                Slot[] prior = entries.EnumerateArray().Select(entry => new Slot(
                    AssetRename.Kind.Object, entry.GetProperty("WinIndex").GetInt32(),
                    entry.GetProperty("Name").GetString())).ToArray();
                var previous = AssetRename.RecoverObjectBaseline(
                    prior.Select(slot => new AssetRename.Slot(slot.Kind, slot.Index, slot.Name)),
                    current.Select(slot => new AssetRename.Slot(slot.Kind, slot.Index, slot.Name)));
                if (previous != null)
                    return previous.Select(slot => new Slot(slot.Kind, slot.Index, slot.Name)).ToArray();
                if (path == recovery)
                    throw new InvalidDataException(path);
            }
            return current;
        }

        private static Slot[] IncludeLegacyScripts(UndertaleData data, string root, Slot[] previous)
        {
            var oldNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            string manifest = Path.Combine(root, ".mmmt", "project.json");
            if (File.Exists(manifest))
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifest, Encoding.UTF8));
                if (document.RootElement.TryGetProperty("resources", out var entries))
                {
                    foreach (var entry in entries.EnumerateArray())
                    {
                        if (!entry.TryGetProperty("Key", out var key) ||
                            !entry.TryGetProperty("CodeName", out var code))
                            continue;
                        string identifier = key.GetString();
                        string codeName = code.GetString();
                        if (identifier?.StartsWith("script:", StringComparison.Ordinal) == true &&
                            !string.IsNullOrEmpty(codeName) && !ambiguous.Contains(codeName) &&
                            !oldNames.TryAdd(codeName, identifier["script:".Length..]))
                        {
                            oldNames.Remove(codeName);
                            ambiguous.Add(codeName);
                        }
                    }
                }
            }

            var added = new List<Slot>();
            foreach (Slot current in Inventory(data).Where(x =>
                x.Kind == AssetRename.Kind.Script))
            {
                string codeName = data.Scripts[current.Index].Code?.Name?.Content;
                string old = null;
                if (!string.IsNullOrEmpty(codeName) && !ambiguous.Contains(codeName))
                    oldNames.TryGetValue(codeName, out old);
                if ((string.IsNullOrEmpty(old) ||
                     string.Equals(old, current.Name, StringComparison.Ordinal)) &&
                    !string.IsNullOrEmpty(codeName))
                {
                    foreach (string prefix in new[] { "gml_GlobalScript_", "gml_Script_" })
                    {
                        if (codeName.StartsWith(prefix, StringComparison.Ordinal))
                        {
                            string candidate = codeName[prefix.Length..];
                            if (File.Exists(Path.Combine(root, "scripts", candidate,
                                candidate + ".gml")) ||
                                File.Exists(Path.Combine(root, "scripts", candidate,
                                candidate + ".yy")))
                                old = candidate;
                            break;
                        }
                    }
                }
                added.Add(current with { Name = old ?? current.Name });
            }
            return previous.Concat(added).ToArray();
        }

        internal static string Folder(AssetRename.Kind kind) =>
            kind switch
            {
                AssetRename.Kind.Sprite => "sprites",
                AssetRename.Kind.Sound => "sounds",
                AssetRename.Kind.Shader => "shaders",
                AssetRename.Kind.Script => "scripts",
                AssetRename.Kind.Object => "objects",
                _ => throw new InvalidDataException()
            };

        private static string SnapshotPath(string winPath, string root)
        {
            string key = Path.GetFullPath(winPath).ToUpperInvariant() + "\n" +
                Path.GetFullPath(root).ToUpperInvariant();
            string name = Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
            return Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
                "MewMewModTool", "Collaboration", name + ".asset-names.json");
        }
    }
}
