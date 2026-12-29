using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModTool;

namespace UndertaleModTool.Collaboration
{
    internal static partial class BridgeResourceBundleApply
    {
        internal sealed record RoomMergeItem(CollaborationRoomInstances.Snapshot Base,
            CollaborationRoomMerge.Local Mine, CollaborationRoomInstances.Snapshot Incoming);

        internal sealed record RoomMergeReview(string Root, string Upstream, string Head, string Remote,
            string CommonBase, UndertaleData Data, string[] Paths, string[] Names,
            IReadOnlyList<RoomMergeItem> Items, IReadOnlyDictionary<string, string> WorkspaceHashes,
            baseline_check Bridge, string Branch, bool WholeRoom = false);

        internal static RoomMergeReview ReviewRooms(string root, string upstream, string expectedRemote,
            UndertaleData data, IReadOnlyList<string> selectedPaths, CancellationToken cancellation,
            string expectedHead = null, string expectedBranch = null, bool wholeRoom = false)
        {
            var resources = GetSelectedResources(selectedPaths);
            if (resources.Length == 0 || resources.Any(r => r.Kind != ResourceKind.Room))
                throw new InvalidOperationException("Select applicable resource bundles.");
            string branch = RunGitText(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim();
            string head = git_commit(root, "HEAD");
            string remote = git_commit(root, upstream);
            string common = RunGitText(root, "merge-base", head, remote).Trim();
            if (remote != expectedRemote || common == remote ||
                (expectedHead != null && head != expectedHead) || (expectedBranch != null && branch != expectedBranch) ||
                RunGitText(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}").Trim() != upstream)
                throw new InvalidOperationException("Incoming changed during validation. Review the updated Repository changes before applying.");
            var names = resources.Select(r => r.Name).ToArray();
            var prefixes = resources.Select(r => r.Prefix).ToArray();
            var workspaceHashes = ReadRoomWorkspaceHashes(root, names);
            string scratch = CreateScratchRoot();
            try
            {
                var baseTree = CollaborationIncomingAcceptance.ReadTree(root, common, prefixes, recursive: true);
                var headTree = CollaborationIncomingAcceptance.ReadTree(root, head, prefixes, recursive: true);
                var remoteTree = CollaborationIncomingAcceptance.ReadTree(root, remote, prefixes, recursive: true);
                string Blob(Dictionary<string, CollaborationIncomingAcceptance.TreeEntry> tree, string path) =>
                    tree.TryGetValue(path, out var entry) ? entry.Blob : null;
                var allPaths = baseTree.Keys.Union(headTree.Keys, StringComparer.Ordinal).Union(remoteTree.Keys, StringComparer.Ordinal).ToArray();
                if (allPaths.Any(path => !ProjectState.IsRoomResourcePath(path))) throw new InvalidDataException(root);
                var already = CollaborationIncomingAcceptance.Inspect(root, upstream).Resolved.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var incoming = allPaths.Where(p => Blob(baseTree, p) != Blob(remoteTree, p) &&
                    Blob(headTree, p) != Blob(remoteTree, p) && !already.Contains(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (incoming.Count == 0 || !incoming.SetEquals(selectedPaths))
                    throw new InvalidOperationException("Incoming changed during validation. Review the updated Repository changes before applying.");
                if (wholeRoom)
                {
                    if (allPaths.Concat(workspaceHashes.Keys).Any(path => !ProjectState.IsRoomResourcePath(path)) ||
                        allPaths.Union(workspaceHashes.Keys, StringComparer.Ordinal).GroupBy(path => path, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() != 1))
                        throw new InvalidDataException(root);
                    var replacementPaths = allPaths.Where(path => Blob(headTree, path) != Blob(remoteTree, path))
                        .ToHashSet(StringComparer.Ordinal);
                    if (replacementPaths.Any(already.Contains))
                        throw new InvalidOperationException("Incoming changed during validation. Review the updated Repository changes before applying.");
                    foreach (string path in workspaceHashes.Keys.Union(remoteTree.Keys, StringComparer.Ordinal))
                    {
                        if (replacementPaths.Contains(path)) continue;
                        if (!remoteTree.TryGetValue(path, out var entry) || !workspaceHashes.ContainsKey(path) ||
                            RunGitText(root, "hash-object", "--path=" + path, "--", path).Trim() != entry.Blob)
                            throw new InvalidOperationException("Selected file has uncommitted changes. Review it first: " + path);
                    }
                    var incomingSnapshots = SnapshotGitResources(root, remote, resources, Path.Combine(scratch, "incoming"));
                    var replacementItems = new List<RoomMergeItem>();
                    foreach (var snapshot in incomingSnapshots)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var target = CollaborationRoomInstances.Read(snapshot.Root, snapshot.Resource.Name);
                        if (CollaborationRoomInstances.Definition(target) == null)
                            throw new InvalidDataException(snapshot.Resource.Name + ".yy");
                        var local = CollaborationRoomMerge.CaptureLocal(data, root, target, captureDefinition: true);
                        replacementItems.Add(new RoomMergeItem(null, local, target));
                    }
                    var replacementBridge = new baseline_check(root, allPaths, names.Select(n => "room:" + n));
                    var replacement = new RoomMergeReview(root, upstream, head, remote, common, data,
                        replacementPaths.OrderBy(path => path, StringComparer.Ordinal).ToArray(), names,
                        replacementItems, workspaceHashes, replacementBridge, branch, true);
                    check_room_ws(replacement, data: data);
                    return replacement;
                }
                var bridge = new baseline_check(root, incoming, names.Select(n => "room:" + n));
                var baselines = SnapshotGitResources(root, common, resources, Path.Combine(scratch, "base"));
                var heads = SnapshotGitResources(root, head, resources, Path.Combine(scratch, "head"));
                var remotes = SnapshotGitResources(root, remote, resources, Path.Combine(scratch, "incoming"));
                var workspace = SnapshotWorkspaceResources(root, resources, Path.Combine(scratch, "mine"));
                var items = new List<RoomMergeItem>();
                for (int i = 0; i < resources.Length; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string name = resources[i].Name;
                    var b = CollaborationRoomInstances.Read(baselines[i].Root, name);
                    var h = CollaborationRoomInstances.Read(heads[i].Root, name);
                    var r = CollaborationRoomInstances.Read(remotes[i].Root, name);
                    var w = CollaborationRoomInstances.Read(workspace[i].Root, name);
                    var mine = CollaborationRoomMerge.CaptureLocal(data, root, b, w);
                    if (!SameRoomSnapshot(w, mine.Snapshot))
                    {
                        if (!SameRoomSnapshot(w, h))
                            throw new InvalidOperationException("Your version of this resource conflicts with Incoming. Resolve the conflict first: " + name);
                        var includesHead = CollaborationRoomMerge.Preview(b, mine.Snapshot, h, unverifiedMine: mine.UnverifiedSources);
                        if (!includesHead.Clean || !SameRoomSnapshot(includesHead.Merged, mine.Snapshot))
                            throw new InvalidOperationException("Your version of this resource conflicts with Incoming. Resolve the conflict first: " + name);
                    }
                    items.Add(new RoomMergeItem(b, mine, r));
                }
                var result = new RoomMergeReview(root, upstream, head, remote, common, data,
                    incoming.OrderBy(p => p, StringComparer.Ordinal).ToArray(), names, items, workspaceHashes, bridge, branch);
                check_room_ws(result, data: data);
                return result;
            }
            finally { del_dir(scratch); }
        }

        internal static Task<ApplyResult> apply_rooms_async(MainWindow main, RoomMergeReview review,
            IReadOnlyDictionary<string, CollaborationRoomMerge.Choice> choices)
        {
            if (main?.Data == null || main.IsSaving || review == null || !ReferenceEquals(main.Data, review.Data))
                throw new InvalidOperationException("The Collaboration apply target is not the currently loaded WIN.");
            return ApplyMixedIncomingAsync(main, review.Root, review.Upstream, review.Remote,
                review.Paths, Array.Empty<string>(), review.Paths, null, roomReview: review, roomChoices: choices);
        }

        private static Dictionary<string, byte[]> make_room_files(RoomMergeReview review,
            IEnumerable<CollaborationRoomInstances.Snapshot> snapshots)
        {
            var selected = review.Paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var remote = CollaborationIncomingAcceptance.ReadTree(review.Root, review.Remote, review.Paths, includeSize: true);
            byte[] Expected(string path)
            {
                if (selected.Contains(path))
                {
                    if (!remote.TryGetValue(path, out var entry)) return null;
                    if (entry.Mode != "100644" || entry.Type != "blob" || !int.TryParse(entry.Size, out int size) || size < 0 || size > MaxFileBytes)
                        throw new InvalidDataException(path);
                    return ReadGitBlob(review.Root, entry.Blob, size);
                }
                string file = baseline_check.SafePath(review.Root, path);
                return File.Exists(file) ? File.ReadAllBytes(file) : null;
            }
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var snapshot in snapshots)
            {
                string prefix = "rooms/" + snapshot.Name + "/";
                string metadata = prefix + snapshot.Name + ".yy";
                var template = Expected(metadata) ?? throw new InvalidDataException(metadata);
                var item = review.Items.Single(x => x.Base.Name == snapshot.Name);
                if (!JsonNode.DeepEquals(JsonNode.Parse(item.Incoming.NonInstanceProjection), JsonNode.Parse(snapshot.NonInstanceProjection)))
                {
                    if (!JsonNode.DeepEquals(JsonNode.Parse(item.Mine.Snapshot.NonInstanceProjection), JsonNode.Parse(snapshot.NonInstanceProjection)))
                        throw new InvalidDataException(metadata);
                    template = File.ReadAllBytes(baseline_check.SafePath(review.Root, metadata));
                }
                var files = CollaborationRoomInstances.plan_files(snapshot, Encoding.UTF8.GetString(template));
                foreach (string path in review.WorkspaceHashes.Keys.Concat(review.Paths).Concat(files.Keys)
                    .Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    files.TryGetValue(path, out string text);
                    byte[] before = Expected(path);
                    string prior = before == null ? null : Encoding.UTF8.GetString(before);
                    bool same = text == null || prior == null ? text == prior :
                        path.EndsWith(".yy", StringComparison.OrdinalIgnoreCase)
                            ? JsonNode.DeepEquals(JsonNode.Parse(text), JsonNode.Parse(prior, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }))
                            : text.Replace("\r\n", "\n").TrimEnd('\r', '\n') == prior.Replace("\r\n", "\n").TrimEnd('\r', '\n');
                    if (!same) result.Add(path, text == null ? null : Encoding.UTF8.GetBytes(text));
                }
            }
            return result;
        }

        private static void check_room_ws(RoomMergeReview review,
            bool checkWorkspace = true, UndertaleData data = null)
        {
            if (git_commit(review.Root, "HEAD") != review.Head || git_commit(review.Root, review.Upstream) != review.Remote ||
                RunGitText(review.Root, "merge-base", review.Head, review.Remote).Trim() != review.CommonBase ||
                RunGitText(review.Root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim() != review.Branch ||
                RunGitText(review.Root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}").Trim() != review.Upstream)
                throw new InvalidOperationException("Incoming changed during validation. Review the updated Repository changes before applying.");
            review.Bridge.Verify();
            if (checkWorkspace)
            {
                var hashes = ReadRoomWorkspaceHashes(review.Root, review.Names);
                if (hashes.Count != review.WorkspaceHashes.Count || hashes.Any(pair =>
                    !review.WorkspaceHashes.TryGetValue(pair.Key, out string value) || value != pair.Value))
                    throw new InvalidOperationException("Git references, Bridge identity, or the loaded WIN changed during review. Retry.");
            }
            else if (review.WholeRoom)
            {
                var hashes = ReadRoomWorkspaceHashes(review.Root, review.Names);
                var tree = CollaborationIncomingAcceptance.ReadTree(review.Root, review.Remote,
                    review.Names.Select(name => "rooms/" + name + "/"), recursive: true);
                if (!hashes.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(tree.Keys) || tree.Any(pair =>
                    RunGitText(review.Root, "hash-object", "--path=" + pair.Key, "--", pair.Key).Trim() != pair.Value.Blob))
                    throw new InvalidOperationException("Incoming changed during acceptance.");
            }
            if (data != null)
            {
                foreach (var item in review.Items)
                {
                    var current = review.WholeRoom
                        ? CollaborationRoomMerge.CaptureLocal(data, review.Root, item.Incoming, captureDefinition: true)
                        : CollaborationRoomMerge.CaptureLocal(data, review.Root, item.Base, item.Mine.Snapshot);
                    if (!SameRoomSnapshot(current.Snapshot, item.Mine.Snapshot) ||
                        !current.UnverifiedSources.SetEquals(item.Mine.UnverifiedSources))
                        throw new InvalidOperationException("Git references, Bridge identity, or the loaded WIN changed during review. Retry.");
                }
            }
        }

        private static Dictionary<string, string> ReadRoomWorkspaceHashes(string root, IEnumerable<string> names)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            long size = 0;
            foreach (string name in names)
            {
                string directory = baseline_check.SafePath(root, "rooms/" + name);
                if (!Directory.Exists(directory) || Directory.EnumerateDirectories(directory).Any()) throw new InvalidDataException(directory);
                foreach (string file in Directory.EnumerateFiles(directory))
                {
                    string path = "rooms/" + name + "/" + Path.GetFileName(file);
                    if (!ProjectState.IsRoomResourcePath(path)) throw new InvalidDataException(path);
                    string safe = baseline_check.SafePath(root, path);
                    var length = new FileInfo(safe).Length;
                    if (length > MaxFileBytes || (size += length) > MaxApplyBytes) throw new InvalidDataException(path);
                    result.Add(path, baseline_check.Hash(safe));
                }
            }
            return result;
        }

        private static bool SameRoomSnapshot(CollaborationRoomInstances.Snapshot a, CollaborationRoomInstances.Snapshot b) =>
            a != null && b != null && a.Name == b.Name &&
            JsonNode.DeepEquals(JsonSerializer.SerializeToNode(a.State), JsonSerializer.SerializeToNode(b.State)) &&
            JsonNode.DeepEquals(JsonNode.Parse(a.NonInstanceProjection), JsonNode.Parse(b.NonInstanceProjection)) &&
            a.Sources.Count == b.Sources.Count && a.Sources.All(pair => b.Sources.TryGetValue(pair.Key, out string source) &&
                pair.Value.Replace("\r\n", "\n").TrimEnd('\r', '\n') == source.Replace("\r\n", "\n").TrimEnd('\r', '\n'));
    }
}
