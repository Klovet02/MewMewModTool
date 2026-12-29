using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationIncomingAcceptance
    {
        internal sealed class Accepted
        {
            public string Path
            {
                get; set;
            }
            public string Blob
            {
                get; set;
            }
            public string Revision
            {
                get; set;
            }
            public bool KeepLocal
            {
                get; set;
            }
            public string LocalRevision
            {
                get; set;
            }
        }

        private sealed class Store
        {
            public int Version { get; set; } = 1;
            public List<Accepted> Entries { get; set; } = new();
        }

        internal sealed record Inspection(string[] Known, string[] Integrated,
            string[] Active, string[] Resolved, string[] Kept);

        internal static string[] ActivePaths(string root, string upstreamRef) =>
            Inspect(root, upstreamRef, includeCommitted: false, includeKept: false).Active;

        internal static string[] KnownPaths(string root, string upstreamRef) =>
            Inspect(root, upstreamRef, includeCommitted: false, includeKept: false).Known;

        internal static string[] accepted_paths(string root, string upstreamRef) =>
            Inspect(root, upstreamRef, includeKept: false).Resolved;

        internal static string[] known_paths(string root, string upstreamRef) =>
            Inspect(root, upstreamRef, includeWorking: false, includeKept: false).Integrated;

        internal static string[] KeptPaths(string root, string upstreamRef) =>
            Inspect(root, upstreamRef, includeWorking: false, includeCommitted: false).Kept;

        internal static Inspection Inspect(string root, string upstreamRef,
            bool includeWorking = true, bool includeCommitted = true, bool includeKept = true)
        {
            var empty = new Inspection(Array.Empty<string>(), Array.Empty<string>(),
                Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
            if (string.IsNullOrWhiteSpace(upstreamRef) || upstreamRef == "(not configured)")
                return empty;
            var upstream = Git(root, "rev-parse", "--verify", upstreamRef);
            if (upstream.Exit != 0)
                return empty;
            string remote = upstream.Output.Trim();
            string head = Required(root, "rev-parse", "--verify", "HEAD").Trim();
            if (IsAncestor(root, remote, head))
                return empty;
            var entries = Read(root).Entries;
            if (entries.Count == 0)
                return empty;
            var ancestry = new Dictionary<(string, string), bool>();
            bool Ancestor(string ancestor, string descendant)
            {
                var key = (ancestor, descendant);
                if (!ancestry.TryGetValue(key, out bool result))
                {
                    result = IsAncestor(root, ancestor, descendant);
                    ancestry.Add(key, result);
                }
                return result;
            }

            var candidates = entries.Where(entry =>
                (entry.KeepLocal ? includeKept : entry.LocalRevision == null ? includeWorking :
                    includeCommitted && Ancestor(entry.LocalRevision, head)) &&
                Ancestor(entry.Revision, remote) && !Ancestor(entry.Revision, head)).ToArray();
            var remoteEntries = ReadTree(root, remote, candidates.Select(entry => entry.Path));
            var headEntries = ReadTree(root, head, candidates.Where(entry => !entry.KeepLocal)
                .Select(entry => entry.Path));
            var working = candidates.Where(entry => !entry.KeepLocal && entry.LocalRevision == null &&
                !SameBlob(headEntries, entry.Path, entry.Blob)).ToArray();
            var exact = ExactWorkingBlobs(root, working.Select(entry => (entry.Path, entry.Blob)));
            string[] known = working.Where(entry => exact.Contains(entry.Path))
                .Select(entry => entry.Path).ToArray();
            string[] active = working.Where(entry => exact.Contains(entry.Path) &&
                SameBlob(remoteEntries, entry.Path, entry.Blob)).Select(entry => entry.Path).ToArray();
            var committed = candidates.Where(entry => !entry.KeepLocal && entry.LocalRevision != null).ToArray();
            string[] integrated = committed.Where(entry => SameBlob(headEntries, entry.Path, entry.Blob))
                .Select(entry => entry.Path).ToArray();
            string[] resolved = active.Concat(committed.Where(entry => SameBlob(remoteEntries, entry.Path, entry.Blob))
                .Select(entry => entry.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string[] kept = candidates.Where(entry => entry.KeepLocal && SameBlob(remoteEntries, entry.Path, entry.Blob))
                .Select(entry => entry.Path).ToArray();
            return new Inspection(known, integrated, active, resolved, kept);
        }

        internal sealed record TreeEntry(string Mode, string Type, string Blob, string Size);

        internal static Dictionary<string, TreeEntry> ReadTree(string root, string revision,
            IEnumerable<string> paths, bool includeSize = false, bool recursive = false)
        {
            var result = new Dictionary<string, TreeEntry>(StringComparer.Ordinal);
            foreach (string[] batch in Batches(paths))
            {
                string[] args = new[] { "--literal-pathspecs", "ls-tree", "-z" }
                    .Concat(includeSize ? new[] { "-l" } : Array.Empty<string>())
                    .Concat(recursive ? new[] { "-r" } : Array.Empty<string>())
                    .Concat(new[] { revision, "--" }).Concat(batch).ToArray();
                foreach (string entry in Required(root, args).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    int tab = entry.IndexOf('\t');
                    if (tab < 0)
                        throw new InvalidDataException("Invalid local incoming acceptance state.");
                    string[] fields = entry.Substring(0, tab).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length != (includeSize ? 4 : 3) || !IsSha(fields[2]))
                        throw new InvalidDataException("Invalid local incoming acceptance state.");
                    result[entry.Substring(tab + 1)] = new TreeEntry(fields[0], fields[1], fields[2],
                        includeSize ? fields[3] : null);
                }
            }
            return result;
        }

        private const string DeletedRoomBlob = "0000000000000000000000000000000000000000";

        private static bool SameBlob(Dictionary<string, TreeEntry> entries, string path, string blob) =>
            entries.TryGetValue(path, out var entry)
                ? string.Equals(entry.Blob, blob, StringComparison.OrdinalIgnoreCase)
                : blob == DeletedRoomBlob && ProjectState.IsReviewablePath(path);

        internal static IEnumerable<string[]> Batches(IEnumerable<string> paths, int overhead = 0)
        {
            var batch = new List<string>();
            int length = 0;
            foreach (string path in paths)
            {
                int cost = path.Length * 2 + overhead + 4;
                if (batch.Count > 0 && length + cost > 16000)
                {
                    yield return batch.ToArray();
                    batch.Clear();
                    length = 0;
                }
                batch.Add(path);
                length += cost;
            }
            if (batch.Count > 0)
                yield return batch.ToArray();
        }

        internal static bool ContainsChange(HashSet<string> changes, string path) =>
            changes.Contains(path) || changes.Any(change => change.StartsWith(path + "/",
                StringComparison.OrdinalIgnoreCase));

        internal static HashSet<string> MatchingIncomingAdditions(string root,
            IReadOnlyDictionary<string, TreeEntry> head, IReadOnlyDictionary<string, TreeEntry> remote,
            IEnumerable<string> untrackedPaths)
        {
            var candidates = new List<(string Path, string Blob)>();
            foreach (string path in untrackedPaths.Distinct(StringComparer.Ordinal))
            {
                if (!ProjectState.IsNewGmlResourcePath(path) || head.ContainsKey(path) ||
                    !remote.TryGetValue(path, out var entry) || entry.Mode != "100644" || entry.Type != "blob")
                    continue;
                try
                {
                    SafePath(root, path);
                    candidates.Add((path, entry.Blob));
                }
                catch (InvalidOperationException)
                {
                    continue;
                }
            }
            return ExactWorkingBlobs(root, candidates);
        }

        private static HashSet<string> ExactWorkingBlobs(string root,
            IEnumerable<(string Path, string Blob)> entries, IReadOnlySet<string> renameDeletions = null)
        {
            var candidates = new Dictionary<string, string>(StringComparer.Ordinal);
            var exact = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                string full = SafePath(root, entry.Path);
                if (entry.Blob == DeletedRoomBlob && (ProjectState.IsRoomCodePath(entry.Path) || renameDeletions?.Contains(entry.Path) == true))
                {
                    if (!File.Exists(full) && !Directory.Exists(full))
                        candidates.Add(entry.Path, entry.Blob);
                }
                else if (File.Exists(full) && !Directory.Exists(full) &&
                    (File.GetAttributes(full) & FileAttributes.ReparsePoint) == 0)
                    candidates.Add(entry.Path, entry.Blob);
            }
            foreach (string[] batch in Batches(candidates.Keys))
            {
                var staged = Git(root, new[] { "--literal-pathspecs", "diff", "--cached", "--name-only",
                    "--no-renames", "--no-ext-diff", "-z", "--" }.Concat(batch).ToArray());
                if (staged.Exit != 0)
                    continue;
                var changed = staged.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                string[] clean = batch.Where(path => !ContainsChange(changed, path)).ToArray();
                foreach (string path in clean.Where(path => candidates[path] == DeletedRoomBlob))
                {
                    string full = SafePath(root, path);
                    if (!File.Exists(full) && !Directory.Exists(full))
                        exact.Add(path);
                }
                clean = clean.Where(path => candidates[path] != DeletedRoomBlob).ToArray();
                if (clean.Length == 0)
                    continue;
                var hashes = Git(root, new[] { "hash-object", "--" }.Concat(clean).ToArray());
                string[] values = hashes.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (hashes.Exit != 0 || values.Length != clean.Length)
                {
                    foreach (string path in clean)
                        if (IsExactWorkingBlob(root, path, candidates[path]))
                            exact.Add(path);
                    continue;
                }
                for (int i = 0; i < clean.Length; i++)
                    if (string.Equals(values[i].Trim(), candidates[clean[i]], StringComparison.OrdinalIgnoreCase))
                        exact.Add(clean[i]);
            }
            return exact;
        }

        internal static void RecordKept(string root, string upstreamRef, string expectedRemote,
            IReadOnlyList<string> paths, CollaborationMineAudit.Identity reviewed = null)
        {
            RecordCore(root, upstreamRef, expectedRemote, paths, true, reviewed);
        }

        internal static void Record(string root, string upstreamRef, string expectedRemote,
            IReadOnlyList<string> paths) =>
            RecordCore(root, upstreamRef, expectedRemote, paths, false);

        private static void RecordCore(string root, string upstreamRef, string expectedRemote,
            IReadOnlyList<string> paths, bool keepLocal, CollaborationMineAudit.Identity reviewed = null)
        {
            if (paths == null || paths.Count == 0)
                throw new InvalidOperationException("No selected incoming resources to record.");
            string remote = Required(root, "rev-parse", "--verify", upstreamRef).Trim();
            if (!string.Equals(remote, expectedRemote, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
            string head = Required(root, "rev-parse", "--verify", "HEAD").Trim();
            if (IsAncestor(root, remote, head))
                throw new InvalidOperationException("Incoming history is already integrated. Refresh Collaboration.");
            var indexed = Git(root, "diff", "--cached", "--quiet", "--exit-code");
            if (indexed.Exit != 0)
                throw new InvalidOperationException("Commit or unstage existing Git index changes before accepting Incoming.");
            var map = Read(root).Entries.ToDictionary(entry => entry.Path,
                StringComparer.OrdinalIgnoreCase);
            string[] selected = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (string path in selected)
                if (!ProjectState.IsReviewablePath(path))
                    throw new InvalidOperationException("Unsupported incoming resource path: " + path);
            var remoteEntries = ReadTree(root, remote, selected);
            foreach (string path in selected)
            {
                if (!remoteEntries.TryGetValue(path, out var entry) ||
                    (keepLocal && (entry.Mode != "100644" || entry.Type != "blob")))
                    throw new InvalidOperationException("Incoming changed during acceptance.");
                map[path] = new Accepted { Path = path, Blob = entry.Blob, Revision = remote, KeepLocal = keepLocal };
            }
            if (reviewed != null && (reviewed.Head != head || reviewed.Upstream != remote ||
                CollaborationMineAudit.Capture(root, upstreamRef, paths) != reviewed))
                throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
            if (!keepLocal && ExactWorkingBlobs(root, selected.Select(path => (path, map[path].Blob))).Count != selected.Length)
                throw new InvalidOperationException("Incoming changed during acceptance.");
            if (!string.Equals(Required(root, "rev-parse", "HEAD").Trim(), head,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Required(root, "rev-parse", upstreamRef).Trim(), remote,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Incoming changed during acceptance.");
            Write(root, new Store { Entries = map.Values.ToList() });
        }

        internal static string CommitSelected(string root, string upstreamRef, string expectedRemote,
            string expectedHead, IReadOnlyList<string> paths, Action restoreResolvedWorkspace = null,
            string renameManifest = null, string expectedBranch = null,
            IReadOnlySet<string> scriptDeletions = null)
        {
            if (paths == null || paths.Count == 0)
                throw new InvalidOperationException("No selected incoming resources to record.");
            string remote = Required(root, "rev-parse", "--verify", upstreamRef).Trim();
            string head = Required(root, "rev-parse", "--verify", "HEAD").Trim();
            string branch = Required(root, "symbolic-ref", "--quiet", "HEAD").Trim();
            if (!string.Equals(remote, expectedRemote, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(head, expectedHead, StringComparison.OrdinalIgnoreCase) ||
                (expectedBranch != null && branch != expectedBranch) ||
                IsAncestor(root, remote, head))
                throw new InvalidOperationException("Incoming changed during acceptance.");
            var map = Read(root).Entries.ToDictionary(entry => entry.Path,
                StringComparer.OrdinalIgnoreCase);
            string[] selected = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (string path in selected)
                if (!ProjectState.IsReviewablePath(path))
                    throw new InvalidOperationException("Unsupported incoming resource path: " + path);
            var renameDeletions = new HashSet<string>(StringComparer.Ordinal);
            if (renameManifest != null)
            {
                if (restoreResolvedWorkspace != null || paths.Count != selected.Length)
                    throw new InvalidDataException();
                renameDeletions.UnionWith(BridgeResourceBundleApply.VerifyRenameManifest(
                    root, head, remote, renameManifest, selected));
            }
            else if (selected.Contains(RenameManifest.Path, StringComparer.Ordinal))
                throw new InvalidDataException();
            var remoteEntries = ReadTree(root, remote, selected);
            var headEntries = ReadTree(root, head, selected);
            if (scriptDeletions != null)
                foreach (string path in scriptDeletions)
                {
                    string gml = Path.ChangeExtension(path, ".gml");
                    if (!ProjectState.is_script_path(path) || !selected.Contains(path, StringComparer.Ordinal) ||
                        !scriptDeletions.Contains(gml) || !headEntries.ContainsKey(path) ||
                        remoteEntries.ContainsKey(path) || remoteEntries.ContainsKey(gml))
                        throw new InvalidDataException(path);
                    renameDeletions.Add(path);
                }
            foreach (string path in selected)
            {
                if (!remoteEntries.TryGetValue(path, out var entry) && (ProjectState.IsRoomCodePath(path) || renameDeletions.Contains(path)) && headEntries.ContainsKey(path))
                    map[path] = new Accepted { Path = path, Blob = DeletedRoomBlob, Revision = remote };
                else
                {
                    if (entry == null || entry.Mode != "100644" || entry.Type != "blob" || SameBlob(headEntries, path, entry.Blob))
                        throw new InvalidOperationException("Incoming changed during acceptance.");
                    map[path] = new Accepted { Path = path, Blob = entry.Blob, Revision = remote };
                }
            }
            if (ExactWorkingBlobs(root, selected.Select(path => (path, map[path].Blob)), renameDeletions).Count != selected.Length)
                throw new InvalidOperationException("Incoming changed during acceptance.");
            string tree = make_tree_accepted(root, head, remoteEntries, selected, renameDeletions);
            string commit = Required(root, "-c", "user.name=MewMewModTool",
                "-c", "user.email=collaboration@local.invalid", "-c", "commit.gpgsign=false",
                "commit-tree", tree, "-p", head, "-m",
                "Apply incoming resources (" + selected.Length + ")").Trim();
            foreach (string path in selected)
                map[path].LocalRevision = commit;
            if (Git(root, "diff", "--cached", "--quiet", "--exit-code").Exit != 0 ||
                Required(root, "symbolic-ref", "--quiet", "HEAD").Trim() != branch ||
                Required(root, "rev-parse", "HEAD").Trim() != head ||
                Required(root, "rev-parse", upstreamRef).Trim() != remote ||
                ExactWorkingBlobs(root, selected.Select(path => (path, map[path].Blob)), renameDeletions).Count != selected.Length)
                throw new InvalidOperationException("Incoming changed during acceptance.");
            Required(root, "update-ref", branch, commit, head);
            try
            {
                Required(root, "reset", "--mixed", commit);
                restoreResolvedWorkspace?.Invoke();
                Write(root, new Store { Entries = map.Values.ToList() });
            }
            catch (Exception failure)
            {
                try
                {
                    Required(root, "update-ref", branch, head, commit);
                    Required(root, "reset", "--mixed", head);
                }
                catch (Exception rollback)
                {
                    throw new AggregateException(failure, rollback);
                }
                throw;
            }
            return commit;
        }

        internal static string make_tree_accepted(string root, string local,
            string remote, IReadOnlyList<string> accepted)
        {
            return make_tree_accepted(root, local, ReadTree(root, remote, accepted), accepted);
        }

        private static string make_tree_accepted(string root, string local,
            Dictionary<string, TreeEntry> entries, IReadOnlyList<string> accepted,
            IReadOnlySet<string> renameDeletions = null)
        {
            string gitDir = Required(root, "rev-parse", "--absolute-git-dir").Trim();
            string index = Path.Combine(gitDir, "mmmt-incoming-" + Guid.NewGuid().ToString("N") + ".index");
            try
            {
                RunWithIndex(root, index, "read-tree", local);
                var localEntries = ReadTree(root, local, accepted);
                foreach (string path in accepted)
                    if ((!entries.TryGetValue(path, out var entry) && !ProjectState.IsRoomCodePath(path) &&
                        renameDeletions?.Contains(path) != true && localEntries.ContainsKey(path)) ||
                        (entry != null && (entry.Mode != "100644" || entry.Type != "blob")))
                        throw new InvalidOperationException("Incoming resource is not a regular file: " + path);
                foreach (string[] batch in Batches(accepted.Where(path => !entries.ContainsKey(path))))
                    RunWithIndex(root, index, new[] { "update-index", "--force-remove", "--" }.Concat(batch).ToArray());
                foreach (string[] batch in Batches(accepted.Where(entries.ContainsKey), overhead: 80))
                {
                    var args = new List<string> { "update-index", "--add" };
                    foreach (string path in batch)
                    {
                        args.Add("--cacheinfo");
                        args.Add("100644," + entries[path].Blob + "," + path);
                    }
                    RunWithIndex(root, index, args.ToArray());
                }
                return RunWithIndex(root, index, "write-tree").Trim();
            }
            finally
            {
                if (File.Exists(index))
                    File.Delete(index);
            }
        }

        private static string RunWithIndex(string root, string index, params string[] args)
        {
            using var proc = GitProcess.Create(root);
            proc.StartInfo.Environment["GIT_INDEX_FILE"] = index;
            proc.StartInfo.ArgumentList.Add("-c");
            proc.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (string arg in args)
                proc.StartInfo.ArgumentList.Add(arg);
            var result = GitProcess.Run(proc, 30000, "Git unavailable.", () => "Git " + args[0] + " timed out.");
            if (result.Exit != 0)
                throw new InvalidOperationException(result.Error);
            return result.Output;
        }

        private static bool IsExactWorkingBlob(string root, string path, string blob)
        {
            string full = SafePath(root, path);
            if (!File.Exists(full) || Directory.Exists(full) ||
                (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                return false;
            var staged = Git(root, "--literal-pathspecs", "diff", "--cached", "--quiet", "--exit-code", "--", path);
            if (staged.Exit != 0)
                return false;
            var hash = Git(root, "hash-object", "--path=" + path, "--", path);
            return hash.Exit == 0 &&
                string.Equals(hash.Output.Trim(), blob, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAncestor(string root, string ancestor, string descendant) =>
            Git(root, "merge-base", "--is-ancestor", ancestor, descendant).Exit == 0;

        private static Store Read(string root)
        {
            string file = StateFile(root);
            if (!File.Exists(file))
                return new Store();
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(file).Length > 1024 * 1024)
                throw new InvalidDataException("Invalid local incoming acceptance state.");
            Store state = JsonSerializer.Deserialize<Store>(File.ReadAllText(file, Encoding.UTF8));
            if (state == null || state.Version != 1 || state.Entries == null ||
                state.Entries.Any(entry => entry == null ||
                    !ProjectState.IsReviewablePath(entry.Path) ||
                    !IsSha(entry.Blob) || !IsSha(entry.Revision) ||
                    (entry.Blob == DeletedRoomBlob && !ProjectState.IsRoomCodePath(entry.Path) &&
                        (entry.LocalRevision == null || entry.KeepLocal)) ||
                    (entry.LocalRevision != null && !IsSha(entry.LocalRevision))) ||
                state.Entries.Select(entry => entry.Path)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count() != state.Entries.Count)
                throw new InvalidDataException("Invalid local incoming acceptance state.");
            return state;
        }

        private static bool IsSha(string value) =>
            value != null && value.Length == 40 && value.All(Uri.IsHexDigit);

        private static string SafePath(string root, string path)
        {
            if (!ProjectState.IsReviewablePath(path))
                throw new InvalidOperationException("Unsafe incoming resource path: " + path);
            return baseline_check.SafePath(root, path);
        }

        internal static string StateFile(string root) =>
            Path.Combine(Required(root, "rev-parse", "--absolute-git-dir").Trim(),
                "mmmt-accepted-incoming.json");

        private static void Write(string root, Store state)
        {
            string file = StateFile(root);
            string json = JsonSerializer.Serialize(new Store
            {
                Entries = state.Entries
                    .OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToList()
            });
            if (Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                throw new InvalidDataException("Invalid local incoming acceptance state.");
            AtomicFileWrite.WriteText(file, json, new UTF8Encoding(false));
        }

        private static string Required(string root, params string[] args)
        {
            var result = Git(root, args);
            if (result.Exit != 0)
                throw new InvalidOperationException(result.Error.Length == 0
                    ? "Git " + args[0] + " failed." : result.Error);
            return result.Output;
        }

        private static GitProcess.Result Git(string root, params string[] args)
        {
            using var process = GitProcess.Create(root);
            process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=false");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);
            return GitProcess.Run(process, 120000, "Git unavailable.", () => "Git operation timed out.");
        }
    }
}
