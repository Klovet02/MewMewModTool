using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationIncomingCommitRejection
    {
        internal sealed class Rejected
        {
            public string Commit
            {
                get; set;
            }
            public bool ResourceScoped
            {
                get; set;
            }
            public List<string> Paths { get; set; } = new();
        }

        private sealed class Store
        {
            public int Version { get; set; } = 1;
            public List<Rejected> Entries { get; set; } = new();
        }

        internal static Rejected[] Active(string root, string upstreamRef)
        {
            root = VerifyRoot(root);
            if (string.IsNullOrWhiteSpace(upstreamRef) ||
                upstreamRef == "(not configured)")
                return Array.Empty<Rejected>();
            var upstream = Git(root, "rev-parse", "--verify", upstreamRef);
            if (upstream.Exit != 0)
                return Array.Empty<Rejected>();
            string remote = upstream.Output.Trim();
            string local = Run(root, "rev-parse", "HEAD").Trim();
            return Read(root).Entries.Where(entry =>
            {
                if (!Success(root, "merge-base", "--is-ancestor", entry.Commit, remote) ||
                    Success(root, "merge-base", "--is-ancestor", entry.Commit, local))
                    return false;
                if (entry.Paths.Any(path => SameBlob(root, local, remote, path)))
                    return false;
                foreach (string path in entry.Paths)
                {
                    string key = CollaborationResourceBundles.KeyForPath(path);
                    if (HasLaterChangeToResource(root, entry.Commit, remote, key))
                        return false;
                }
                return true;
            }).ToArray();
        }

        internal static Rejected Reject(string root, string upstreamRef, string expectedRemote,
            string selectedCommit, string expectedLocal = null, string expectedBranch = null)
        {
            root = VerifyRoot(root);
            if (string.IsNullOrWhiteSpace(upstreamRef) || upstreamRef == "(not configured)")
                throw new InvalidOperationException("Connect the incoming tracking branch first.");
            if (string.IsNullOrWhiteSpace(selectedCommit) ||
                selectedCommit.Length > 40 || selectedCommit.Any(c => !Uri.IsHexDigit(c)))
                throw new InvalidOperationException("Invalid incoming commit selection.");
            string branch = Run(root, "symbolic-ref", "--quiet", "HEAD").Trim();
            string local = Run(root, "rev-parse", "HEAD").Trim();
            string remote = Run(root, "rev-parse", "--verify", upstreamRef).Trim();
            if ((expectedLocal != null && !string.Equals(local, expectedLocal, StringComparison.OrdinalIgnoreCase)) ||
                (expectedBranch != null && !string.Equals(branch, "refs/heads/" + expectedBranch, StringComparison.Ordinal)))
                throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
            if (!string.Equals(remote, expectedRemote, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
            if (Success(root, "merge-base", "--is-ancestor", remote, local))
                throw new InvalidOperationException("There are no pending incoming commits.");
            if (Run(root, "rev-list", "--merges", local + ".." + remote).Trim().Length > 0)
                throw new InvalidOperationException("Independent rejection of a merged incoming history is not supported.");
            string commit = Run(root, "rev-parse", "--verify", selectedCommit + "^{commit}").Trim();
            string[] pending = Run(root, "rev-list", "--no-merges", local + ".." + remote)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (!pending.Contains(commit, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("The selected commit is no longer pending.");
            if (pending.Length > 512)
                throw new InvalidOperationException("Review smaller incoming commit ranges first.");

            string[] paths = CommitPaths(root, commit);
            if (paths.Length == 0 || paths.Any(path => !ProjectState.IsReviewablePath(path)))
                throw new InvalidOperationException("This incoming commit has unsupported or no reviewable file changes.");
            var groups = paths.Select(CollaborationResourceBundles.KeyForPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string other in pending.Where(sha =>
                !sha.Equals(commit, StringComparison.OrdinalIgnoreCase)))
                if (CommitPaths(root, other).Any(path =>
                    groups.Contains(CollaborationResourceBundles.KeyForPath(path))))
                    throw new InvalidOperationException(
                        "Another incoming commit changes the same resource. Reject these changes together instead.");

            if (paths.Any(path => SameBlob(root, local, remote, path)))
                throw new InvalidOperationException(
                    "Part of this commit has already been accepted. Review those resources before rejecting it.");

            var acceptance = CollaborationIncomingAcceptance.Inspect(root, upstreamRef);
            var acceptedResources = acceptance.Known.Concat(acceptance.Resolved).Concat(acceptance.Kept)
                .Select(CollaborationResourceBundles.KeyForPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (groups.Overlaps(acceptedResources))
                throw new InvalidOperationException("The selected incoming resources are already accepted.");
            Store state = Read(root);
            if (state.Entries.Any(entry => !entry.ResourceScoped && entry.Commit.Equals(commit, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("This commit is already rejected.");
            if (state.Entries.Any(entry => entry.Paths.Any(path =>
                groups.Contains(CollaborationResourceBundles.KeyForPath(path)))))
                throw new InvalidOperationException(
                    "This commit overlaps a previously rejected resource.");
            var staged = Git(root, "diff", "--cached", "--quiet", "--exit-code");
            if (staged.Exit != 0)
                throw new InvalidOperationException("Unstage local changes before rejecting incoming commits.");

            if (!string.Equals(Run(root, "symbolic-ref", "--quiet", "HEAD").Trim(),
                    branch, StringComparison.Ordinal) ||
                !string.Equals(Run(root, "rev-parse", "HEAD").Trim(), local,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Run(root, "rev-parse", upstreamRef).Trim(), remote,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Incoming changed during review. Refresh and retry.");

            var rejected = new Rejected { Commit = commit, Paths = paths.ToList() };
            state.Entries.Add(rejected);
            Write(root, state);
            return rejected;
        }

        internal static void RejectPaths(string root, string upstreamRef, string expectedRemote,
            IReadOnlyList<string> paths, string expectedLocal = null, string expectedBranch = null)
        {
            root = VerifyRoot(root);
            string local = Run(root, "rev-parse", "HEAD").Trim();
            string remote = Run(root, "rev-parse", "--verify", upstreamRef).Trim();
            string branch = Run(root, "symbolic-ref", "--quiet", "HEAD").Trim();
            if ((expectedLocal != null && !string.Equals(local, expectedLocal, StringComparison.OrdinalIgnoreCase)) ||
                (expectedBranch != null && !string.Equals(branch, "refs/heads/" + expectedBranch, StringComparison.Ordinal)))
                throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
            if (!string.Equals(remote, expectedRemote, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
            if (paths == null || paths.Count == 0 ||
                paths.Any(path => !ProjectState.IsReviewablePath(path)))
                throw new InvalidOperationException("The selected incoming changes include unsupported files.");
            if (Git(root, "diff", "--cached", "--quiet", "--exit-code").Exit != 0)
                throw new InvalidOperationException("Unstage local changes before rejecting incoming commits.");
            var selected = paths.Distinct(StringComparer.OrdinalIgnoreCase)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var groups = selected.Select(CollaborationResourceBundles.KeyForPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var acceptance = CollaborationIncomingAcceptance.Inspect(root, upstreamRef);
            var accepted = acceptance.Resolved.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rejected = Active(root, upstreamRef).SelectMany(entry => entry.Paths)
                .Concat(acceptance.Kept)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            string commonBase = Run(root, "merge-base", local, remote).Trim();
            var pending = Run(root, "diff", "--name-only", "--no-renames", "-z",
                commonBase, remote, "--").Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Where(path => !SameBlob(root, local, remote, path) &&
                    !accepted.Contains(path) && !rejected.Contains(path))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!selected.IsSubsetOf(pending) ||
                pending.Any(path => groups.Contains(CollaborationResourceBundles.KeyForPath(path)) &&
                    !selected.Contains(path)))
                throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
            Store state = Read(root);
            state.Entries.RemoveAll(entry => entry.ResourceScoped &&
                entry.Paths.Any(path => groups.Contains(CollaborationResourceBundles.KeyForPath(path))));
            foreach (var group in selected.GroupBy(CollaborationResourceBundles.KeyForPath,
                StringComparer.OrdinalIgnoreCase))
                state.Entries.Add(new Rejected
                {
                    Commit = remote,
                    ResourceScoped = true,
                    Paths = group.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList()
                });
            if (state.Entries.Count > 512 || state.Entries.Any(entry => entry.Paths.Count > 2048))
                throw new InvalidOperationException("Review smaller incoming commit ranges first.");
            if (Run(root, "symbolic-ref", "--quiet", "HEAD").Trim() != branch ||
                Run(root, "rev-parse", "HEAD").Trim() != local ||
                Run(root, "rev-parse", upstreamRef).Trim() != remote)
                throw new InvalidOperationException("Incoming changed during review. Refresh and retry.");
            Write(root, state);
        }

        internal static string accept_merge(string root, string upstreamRef,
            string expectedRemote, string expectedLocal = null, string expectedBranch = null) =>
            add_merge_core(root, upstreamRef, expectedRemote, waitForPending: true,
                rejectRemaining: false, expectedLocal, expectedBranch);

        internal static string RejectRemaining(string root, string upstreamRef,
            string expectedRemote, string expectedLocal = null, string expectedBranch = null) =>
            add_merge_core(root, upstreamRef, expectedRemote, waitForPending: false,
                rejectRemaining: true, expectedLocal, expectedBranch);

        internal static string add_merge(string root, string upstreamRef) =>
            add_merge_core(root, upstreamRef, null, waitForPending: false,
                rejectRemaining: false);

        private static string add_merge_core(string root, string upstreamRef,
            string expectedRemote, bool waitForPending, bool rejectRemaining, string expectedLocal = null, string expectedBranch = null)
        {
            root = VerifyRoot(root);
            string branch = Run(root, "symbolic-ref", "--quiet", "HEAD").Trim();
            string local = Run(root, "rev-parse", "HEAD").Trim();
            string remote = Run(root, "rev-parse", "--verify", upstreamRef).Trim();
            if ((expectedLocal != null && !string.Equals(local, expectedLocal, StringComparison.OrdinalIgnoreCase)) ||
                (expectedBranch != null && !string.Equals(branch, "refs/heads/" + expectedBranch, StringComparison.Ordinal)))
                throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
            if (expectedRemote != null &&
                !string.Equals(remote, expectedRemote, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
            bool alreadyIntegrated = Success(root, "merge-base", "--is-ancestor", remote, local);
            if (alreadyIntegrated && (!waitForPending || local == remote ||
                !HasOnlyIncomingBookkeeping(root, remote, local)))
            {
                if (waitForPending)
                    return null;
                throw new InvalidOperationException("Incoming is already integrated.");
            }
            string gitDir = Run(root, "rev-parse", "--absolute-git-dir").Trim();
            if (File.Exists(Path.Combine(gitDir, "MERGE_HEAD")) ||
                File.Exists(Path.Combine(gitDir, "CHERRY_PICK_HEAD")) ||
                File.Exists(Path.Combine(gitDir, "REVERT_HEAD")) ||
                Directory.Exists(Path.Combine(gitDir, "rebase-merge")) ||
                Directory.Exists(Path.Combine(gitDir, "rebase-apply")))
                throw new InvalidOperationException("Finish the pending Git operation first.");
            string baseCommit = Run(root, "merge-base", local, remote).Trim();
            if (string.IsNullOrWhiteSpace(baseCommit))
                throw new InvalidOperationException("Incoming and Mine have no common history.");
            var staged = Git(root, "diff", "--cached", "--quiet", "--exit-code");
            if (staged.Exit != 0)
                throw new InvalidOperationException("Unstage local changes before merging incoming history.");
            if (alreadyIntegrated)
                return MoveHead(root, branch, upstreamRef, local, remote, remote);
            Rejected[] rejected = Active(root, upstreamRef);
            var acceptance = CollaborationIncomingAcceptance.Inspect(root, upstreamRef);
            var excluded = rejected.SelectMany(entry => entry.Paths)
                .Concat(acceptance.Kept)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] accepted = acceptance.Active;
            var acceptedSet = acceptance.Resolved
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (acceptedSet.Overlaps(excluded))
                throw new InvalidOperationException("The same incoming resource has conflicting accept and reject decisions.");
            string[] remotePaths = Run(root, "diff", "--name-only", "--no-renames", "-z",
                baseCommit, remote, "--").Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (!rejectRemaining)
            {
                string[] remaining = remotePaths.Where(path =>
                    !excluded.Contains(path) && !acceptedSet.Contains(path)).ToArray();
                foreach (string[] batch in CollaborationIncomingAcceptance.Batches(remaining))
                {
                    var localTree = CollaborationIncomingAcceptance.ReadTree(root, local, batch);
                    var remoteTree = CollaborationIncomingAcceptance.ReadTree(root, remote, batch);
                    foreach (string path in batch)
                    {
                        localTree.TryGetValue(path, out var localEntry);
                        remoteTree.TryGetValue(path, out var remoteEntry);
                        if (string.Equals(localEntry?.Blob, remoteEntry?.Blob, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (waitForPending)
                            return null;
                        throw new InvalidOperationException(
                            "Unaccepted incoming resources remain. Resolve them before merging: " + path);
                    }
                }
            }

            if (HasOnlyIncomingBookkeeping(root, remote, local))
                return MoveHead(root, branch, upstreamRef, local, remote, remote);

            string tree = accepted.Length == 0
                ? Run(root, "rev-parse", local + "^{tree}").Trim()
                : CollaborationIncomingAcceptance.make_tree_accepted(root, local, remote, accepted);
            string merged = Run(root,
                "-c", "user.name=MewMewModTool",
                "-c", "user.email=collaboration@local.invalid",
                "commit-tree", tree, "-p", local, "-p", remote, "-m",
                "MewMew Collaboration: integrate resolved incoming commits").Trim();
            return MoveHead(root, branch, upstreamRef, local, remote, merged);
        }

        internal static bool HasOnlyIncomingBookkeeping(string root, string remote, string local)
        {
            var history = Git(root, "log", "--no-show-signature", "--max-count=4097",
                "--format=%an%x09%ae%x09%cn%x09%ce%x09%s%x09%P", remote + ".." + local);
            if (history.Exit != 0)
                return false;
            string[] records = history.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (records.Length > 4096)
                return false;
            foreach (string record in records)
            {
                string[] fields = record.TrimEnd('\r').Split('\t');
                if (fields.Length != 6 || !IsIncomingBookkeepingCommit(
                    fields[0], fields[1], fields[2], fields[3], fields[4], fields[5]))
                    return false;
            }
            return true;
        }

        internal static bool IsIncomingBookkeepingCommit(string authorName, string authorEmail,
            string committerName, string committerEmail, string subject, string parentRevisions)
        {
            if (authorName != "MewMewModTool" || authorEmail != "collaboration@local.invalid" ||
                committerName != "MewMewModTool" || committerEmail != "collaboration@local.invalid")
                return false;
            int parents = parentRevisions.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            const string applyPrefix = "Apply incoming resources (";
            if (parents == 1 && subject.StartsWith(applyPrefix, StringComparison.Ordinal) &&
                subject.EndsWith(")", StringComparison.Ordinal) &&
                int.TryParse(subject.Substring(applyPrefix.Length,
                    subject.Length - applyPrefix.Length - 1), out int count) && count > 0)
                return true;
            return parents == 2 && subject is "Merge incoming changes" or
                "MewMew Collaboration: reject incoming changes (keep local resources)" or
                "MewMew Collaboration: integrate resolved incoming commits";
        }

        private static string MoveHead(string root, string branch, string upstreamRef,
            string local, string remote, string target)
        {
            if (!string.Equals(Run(root, "symbolic-ref", "--quiet", "HEAD").Trim(),
                    branch, StringComparison.Ordinal) ||
                !string.Equals(Run(root, "rev-parse", "HEAD").Trim(), local,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Run(root, "rev-parse", upstreamRef).Trim(), remote,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Incoming changed before integration. Refresh and retry.");
            if (Git(root, "diff", "--cached", "--quiet", "--exit-code").Exit != 0)
                throw new InvalidOperationException("Unstage local changes before merging incoming history.");
            Run(root, "update-ref", "-m", "MMMT integrate resolved incoming commits",
                branch, target, local);
            try
            {
                Run(root, "read-tree", "--reset", target);
            }
            catch (Exception failure)
            {
                try
                {
                    Run(root, "update-ref", branch, local, target);
                    Run(root, "read-tree", "--reset", local);
                }
                catch (Exception rollback)
                {
                    throw new AggregateException(failure, rollback);
                }
                throw;
            }
            return target;
        }

        private static bool HasLaterChangeToResource(string root, string older,
            string remote, string key)
        {
            var history = Git(root, "rev-list", "--no-merges", older + ".." + remote);
            if (history.Exit != 0)
                return true;
            return history.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Any(commit => CommitPaths(root, commit.Trim()).Any(path =>
                    CollaborationResourceBundles.KeyForPath(path) == key));
        }

        private static string[] CommitPaths(string root, string commit) =>
            Run(root, "diff-tree", "--no-commit-id", "--name-only", "--no-renames",
                "-r", "-z", commit + "^", commit, "--")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        private static bool SameBlob(string root, string left, string right, string path)
        {
            string Blob(string rev)
            {
                var result = Git(root, "rev-parse", "--verify", rev + ":" + path);
                return result.Exit == 0 ? result.Output.Trim() : null;
            }
            return string.Equals(Blob(left), Blob(right), StringComparison.OrdinalIgnoreCase);
        }

        private static Store Read(string root)
        {
            string file = StateFile(root);
            if (!File.Exists(file))
                return new Store();
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(file).Length > 1024 * 1024)
                throw new InvalidDataException("Invalid rejected incoming state.");
            Store state = JsonSerializer.Deserialize<Store>(File.ReadAllText(file, Encoding.UTF8));
            if (state?.Version != 1 || state.Entries == null ||
                state.Entries.Count > 512 || state.Entries.Any(entry =>
                    entry == null || entry.Commit == null || entry.Commit.Length != 40 ||
                    entry.Commit.Any(c => !Uri.IsHexDigit(c)) || entry.Paths == null ||
                    entry.Paths.Count == 0 || entry.Paths.Count > 2048 ||
                    entry.Paths.Any(path => !ProjectState.IsReviewablePath(path))))
                throw new InvalidDataException("Invalid rejected incoming state.");
            return state;
        }

        private static void Write(string root, Store state)
        {
            string file = StateFile(root);
            string json = JsonSerializer.Serialize(state);
            if (Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                throw new InvalidDataException("Invalid rejected incoming state.");
            AtomicFileWrite.WriteText(file, json, new UTF8Encoding(false));
        }

        private static string StateFile(string root) =>
            Path.Combine(Run(root, "rev-parse", "--absolute-git-dir").Trim(),
                "mmmt-rejected-incoming-commits.json");

        private static string VerifyRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
                throw new InvalidOperationException("Choose a Collaboration workspace.");
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            string gitRoot = Run(root, "rev-parse", "--show-toplevel").Trim();
            if (!string.Equals(root, Path.GetFullPath(gitRoot).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose the root of the Collaboration workspace.");
            return root;
        }

        private static bool Success(string root, params string[] args) => Git(root, args).Exit == 0;

        private static string Run(string root, params string[] args)
        {
            var r = Git(root, args);
            if (r.Exit != 0)
                throw new InvalidOperationException(r.Error.Length > 0
                    ? r.Error : "Git " + args[0] + " failed.");
            return r.Output;
        }

        private static GitProcess.Result Git(string root, params string[] args)
        {
            using var proc = GitProcess.Create(root);
            proc.StartInfo.ArgumentList.Add("--literal-pathspecs");
            foreach (string arg in args)
                proc.StartInfo.ArgumentList.Add(arg);
            return GitProcess.Run(proc, 30000, "Git unavailable.", () => "Git operation timed out.");
        }
    }
}
