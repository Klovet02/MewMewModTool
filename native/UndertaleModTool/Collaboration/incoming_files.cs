using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace UndertaleModTool.Collaboration
{
    internal static class IncomingFiles
    {
        internal sealed record Result(string Commit, int FileCount);

        internal static bool IsSupportedPath(string path) =>
            CollaborationDatafileInstaller.IsDatafile(path);

        internal static bool IsSupportedAppliedPath(string path) =>
            CollaborationCodeTooltips.IsResourcePath(path) ||
            CollaborationCustomBundles.IsDefinitionPath(path) ||
            ProjectState.IsRoomResourcePath(path) ||
            BridgeResourceBundleApply.IsApplicableResourcePath(path) ||
            BridgeResourceBundleApply.IsRenameManifestPath(path) ||
            (path != null && path.EndsWith(".gml", StringComparison.OrdinalIgnoreCase) &&
                (path.StartsWith("scripts/", StringComparison.Ordinal) ||
                 path.StartsWith("objects/", StringComparison.Ordinal))) ||
            (path != null && path.EndsWith(".yy", StringComparison.OrdinalIgnoreCase) &&
                ProjectState.IsNewGmlResourcePath(path));

        internal static Result Accept(string root, string upstreamRef,
            string expectedUpstreamRevision, IReadOnlyList<string> selectedPaths,
            string chapterDirectory) =>
            AcceptCore(root, upstreamRef, expectedUpstreamRevision, selectedPaths, chapterDirectory,
                datafiles: true, previewOnly: false);

        internal static Result PreviewAppliedResources(string root, string upstreamRef,
            string expectedUpstreamRevision, IReadOnlyList<string> selectedPaths) =>
            AcceptCore(root, upstreamRef, expectedUpstreamRevision, selectedPaths, null,
                datafiles: false, previewOnly: true);

        internal static Result AcceptAppliedResources(string root, string upstreamRef,
            string expectedUpstreamRevision, IReadOnlyList<string> selectedPaths) =>
            AcceptCore(root, upstreamRef, expectedUpstreamRevision, selectedPaths, null,
                datafiles: false, previewOnly: false);

        internal static Task<Result> AcceptAppliedResourcesAsync(string root, string upstreamRef,
            string expectedUpstreamRevision, IReadOnlyList<string> selectedPaths, Func<Task> apply) =>
            AcceptCoreAsync(root, upstreamRef, expectedUpstreamRevision, selectedPaths, null,
                datafiles: false, previewOnly: false, explicitConflict: false,
                apply: apply ?? throw new ArgumentNullException(nameof(apply)));

        internal static Task<Result> AcceptConflictsAsync(string root, string upstreamRef,
            string expectedUpstreamRevision, IReadOnlyList<string> selectedPaths, Func<Task> apply,
            string expectedHead = null, Action verifyResolution = null) =>
            AcceptCoreAsync(root, upstreamRef, expectedUpstreamRevision, selectedPaths, null,
                datafiles: false, previewOnly: false, explicitConflict: true,
                apply: apply ?? throw new ArgumentNullException(nameof(apply)),
                expectedResolutionHead: expectedHead, verifyResolution: verifyResolution);

        internal static Task<Result> accept_async(string root, string upstreamRef,
            string expectedUpstreamRevision, string expectedHead, IReadOnlyList<string> selectedPaths,
            Action verifyResolution, Func<Task> apply, IReadOnlyDictionary<string, byte[]> resultFiles) =>
            AcceptCoreAsync(root, upstreamRef, expectedUpstreamRevision, selectedPaths, null,
                datafiles: false, previewOnly: false, explicitConflict: true,
                apply: apply ?? throw new ArgumentNullException(nameof(apply)),
                expectedResolutionHead: expectedHead ?? throw new ArgumentNullException(nameof(expectedHead)),
                verifyResolution: verifyResolution ?? throw new ArgumentNullException(nameof(verifyResolution)),
                resultFiles: resultFiles ?? throw new ArgumentNullException(nameof(resultFiles)));

        internal static Result PreviewUnified(string root, string upstreamRef,
            string expectedUpstreamRevision, IReadOnlyList<string> selectedPaths, string chapterDirectory, string renameManifest = null) =>
            AcceptCoreAsync(root, upstreamRef, expectedUpstreamRevision, selectedPaths,
                chapterDirectory, datafiles: false, previewOnly: true, explicitConflict: false,
                apply: null, unified: true, renameManifest: renameManifest).GetAwaiter().GetResult();

        internal static Task<Result> AcceptUnifiedAsync(string root, string upstreamRef,
            string expectedUpstreamRevision, IReadOnlyList<string> selectedPaths,
            string chapterDirectory, Func<Task> apply = null, string renameManifest = null) =>
            AcceptCoreAsync(root, upstreamRef, expectedUpstreamRevision, selectedPaths,
                chapterDirectory, datafiles: false, previewOnly: false, explicitConflict: false,
                apply: apply, unified: true, renameManifest: renameManifest);

        private static Result AcceptCore(string root, string upstreamRef,
            string expectedUpstreamRevision, IReadOnlyList<string> selectedPaths,
            string chapterDirectory, bool datafiles, bool previewOnly) =>
            AcceptCoreAsync(root, upstreamRef, expectedUpstreamRevision, selectedPaths,
                chapterDirectory, datafiles, previewOnly, false, null).GetAwaiter().GetResult();

        private static async Task<Result> AcceptCoreAsync(string root, string upstreamRef,
            string expectedUpstreamRevision, IReadOnlyList<string> selectedPaths,
            string chapterDirectory, bool datafiles, bool previewOnly,
            bool explicitConflict, Func<Task> apply, bool unified = false,
            string expectedResolutionHead = null, Action verifyResolution = null,
            IReadOnlyDictionary<string, byte[]> resultFiles = null, string renameManifest = null)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(upstreamRef) ||
                upstreamRef == "(not configured)" || string.IsNullOrWhiteSpace(expectedUpstreamRevision))
                throw new InvalidOperationException("Refresh the connected Collaboration workspace first.");
            if (selectedPaths == null || selectedPaths.Count == 0)
                throw new InvalidOperationException("No selected incoming resources to record.");

            string[] selected = selectedPaths.Select(p => p?.Replace('\\', '/'))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (selected.Any(p => !(datafiles ? IsSupportedPath(p) :
                    IsSupportedAppliedPath(p) || (unified && IsSupportedPath(p)))))
                throw new InvalidOperationException(
                    "The selected incoming changes include unsupported files.");
            if (selected.Any(IsSupportedPath))
                chapterDirectory = CollaborationDatafileInstaller.ValidateChapterDirectory(chapterDirectory);
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            string gitRoot = Required(root, "rev-parse", "--show-toplevel").Trim();
            if (!string.Equals(root, Path.GetFullPath(gitRoot).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose the root of the Collaboration Git workspace.");
            string branch = Required(root, "symbolic-ref", "--quiet", "HEAD").Trim();
            if (!branch.StartsWith("refs/heads/", StringComparison.Ordinal))
                throw new InvalidOperationException("Cannot accept selected files on a detached HEAD.");

            string head = Required(root, "rev-parse", "HEAD").Trim();
            if (expectedResolutionHead != null && !string.Equals(head, expectedResolutionHead, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Incoming changed during acceptance.");
            string remote = Required(root, "rev-parse", "--verify", upstreamRef).Trim();
            if (!string.Equals(remote, expectedUpstreamRevision, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Incoming has changed since review. Refresh before accepting.");

            var renameDeletions = new HashSet<string>(StringComparer.Ordinal);
            if (renameManifest != null)
            {
                if (!unified || datafiles || explicitConflict || (!previewOnly && apply == null) ||
                    selected.Length != selectedPaths.Count || !selected.SequenceEqual(selectedPaths))
                    throw new InvalidDataException();
                renameDeletions.UnionWith(BridgeResourceBundleApply.VerifyRenameManifest(
                    root, head, remote, renameManifest, selected));
            }
            else if (selected.Contains(RenameManifest.Path, StringComparer.Ordinal))
                throw new InvalidDataException();

            string commonBase = Required(root, "merge-base", head, remote).Trim();
            if (string.IsNullOrWhiteSpace(commonBase))
                throw new InvalidOperationException("Incoming and local branches have no common base.");
            var staged = Git(root, "diff", "--cached", "--quiet", "--exit-code");
            if (staged.Exit != 0)
                throw new InvalidOperationException(staged.Exit == 1
                    ? "Commit or unstage existing Git index changes before accepting Incoming."
                    : "Could not verify the Git index: " + staged.Error);
            if (!string.IsNullOrEmpty(Required(root, "ls-files", "-u")))
                throw new InvalidOperationException("Finish the existing Git merge before accepting files.");

            string gitDir = Required(root, "rev-parse", "--absolute-git-dir").Trim();
            if (File.Exists(Path.Combine(gitDir, "MERGE_HEAD")) ||
                File.Exists(Path.Combine(gitDir, "CHERRY_PICK_HEAD")) ||
                File.Exists(Path.Combine(gitDir, "REVERT_HEAD")) ||
                Directory.Exists(Path.Combine(gitDir, "rebase-merge")) ||
                Directory.Exists(Path.Combine(gitDir, "rebase-apply")))
                throw new InvalidOperationException("Finish the pending Git operation first.");

            var acceptance = CollaborationIncomingAcceptance.Inspect(root, upstreamRef);
            CollaborationCustomBundles.RequireIncoming(root, head, commonBase, remote, acceptance.Resolved, selected);
            var knownAccepted = acceptance.Known.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string path in selected)
            {
                string full = SafePath(root, path, IsSupportedPath(path));
                for (string current = Path.GetDirectoryName(full);
                    current != null && current.Length >= root.Length;
                    current = Path.GetDirectoryName(current))
                {
                    if (Directory.Exists(current) &&
                        (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Unsafe linked directory: " + path);
                    if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
                        break;
                }
            }

            var headEntries = CollaborationIncomingAcceptance.ReadTree(root, head, selected);
            var remoteEntries = CollaborationIncomingAcceptance.ReadTree(root, remote, selected, includeSize: true);
            var scriptDeletions = new HashSet<string>(StringComparer.Ordinal);
            if (unified && !datafiles && (previewOnly || apply != null))
                foreach (string path in selected.Where(ProjectState.is_script_path))
                {
                    if (remoteEntries.ContainsKey(path) || !headEntries.ContainsKey(path))
                        continue;
                    string gml = Path.ChangeExtension(path, ".gml");
                    if (!selected.Contains(gml, StringComparer.Ordinal) ||
                        !headEntries.ContainsKey(gml) || remoteEntries.ContainsKey(gml))
                        throw new InvalidDataException(path);
                    scriptDeletions.Add(path);
                }
            var dirty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var untracked = new HashSet<string>(StringComparer.Ordinal);
            var history = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] batch in CollaborationIncomingAcceptance.Batches(selected))
            {
                var status = Git(root, new[] { "--literal-pathspecs", "status", "--porcelain=v1", "-z",
                    "--no-renames", "--untracked-files=all", "--" }.Concat(batch).ToArray());
                if (status.Exit != 0)
                    throw new InvalidOperationException(
                        "Selected file has uncommitted changes. Review it first: " + batch[0]);
                foreach (string entry in status.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (entry.Length < 4 || entry[2] != ' ')
                        throw new InvalidOperationException(
                            "Selected file has uncommitted changes. Review it first: " + batch[0]);
                    string path = entry.Substring(3);
                    dirty.Add(path);
                    if (entry.StartsWith("?? ", StringComparison.Ordinal))
                        untracked.Add(path);
                }

                var diff = Git(root, new[] { "--literal-pathspecs", "diff", "--name-only", "--no-renames",
                    "--no-ext-diff", "-z", commonBase, head, "--" }.Concat(batch).ToArray());
                if (diff.Exit != 0)
                    throw new InvalidOperationException("Could not verify local changes to " + batch[0] + ": " + diff.Error);
                history.UnionWith(diff.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries));
            }

            var matchingAdditions = !datafiles && !explicitConflict
                ? CollaborationIncomingAcceptance.MatchingIncomingAdditions(root, headEntries, remoteEntries,
                    selected.Where(path => untracked.Contains(path) &&
                        !CollaborationIncomingAcceptance.ContainsChange(history, path)))
                : new HashSet<string>(StringComparer.Ordinal);
            long totalSize = 0;
            long totalDatafileSize = 0;
            var differentBlobs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var preflightHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in selected)
            {
                string full = SafePath(root, path, IsSupportedPath(path));
                if (!datafiles && !explicitConflict && !knownAccepted.Contains(path) &&
                    CollaborationIncomingAcceptance.ContainsChange(dirty, path) && !matchingAdditions.Contains(path))
                    throw new InvalidOperationException(
                        "Selected file has uncommitted changes. Review it first: " + path);
                if (Directory.Exists(full) ||
                    (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0))
                    throw new InvalidOperationException("Unsafe local file: " + path);
                preflightHashes[path] = baseline_check.Hash(full);
                string headBlob = headEntries.TryGetValue(path, out var headEntry) ? headEntry.Blob : null;
                if (File.Exists(full))
                {
                    if (headBlob == null && !datafiles && !explicitConflict && !knownAccepted.Contains(path) &&
                        !matchingAdditions.Contains(path))
                        throw new InvalidOperationException(
                            "A local untracked or ignored file would be overwritten: " + path);
                }
                else if (headBlob != null && verifyResolution == null)
                    throw new InvalidOperationException(
                        "A local resource is unexpectedly missing: " + path);

                if (CollaborationIncomingAcceptance.ContainsChange(history, path) &&
                    !datafiles && !explicitConflict && !MatchesEarlierIncomingVersion(root, remote, path, headBlob))
                    throw new InvalidOperationException(
                        "Your version of this resource conflicts with Incoming. Resolve the conflict first.");

                if (!remoteEntries.TryGetValue(path, out var entry) && (ProjectState.IsRoomCodePath(path) || renameDeletions.Contains(path) || scriptDeletions.Contains(path)) && headBlob != null)
                {
                    differentBlobs.Add(path);
                    continue;
                }
                if (entry == null || entry.Mode != "100644" || entry.Type != "blob")
                    throw new InvalidOperationException(
                        "Incoming resource must be a regular file, not a symlink: " + path);

                bool external = IsSupportedPath(path);
                if (!long.TryParse(entry.Size, out long length) || length < 0 ||
                    length > (external ? 64L : 512L) * 1024 * 1024 ||
                    (external ? (totalDatafileSize += length) > 128L * 1024 * 1024 :
                        (totalSize += length) > 1024L * 1024 * 1024))
                    throw new InvalidOperationException("Incoming files exceed the safe size limit.");
                if (!string.Equals(headBlob, entry.Blob, StringComparison.OrdinalIgnoreCase))
                    differentBlobs.Add(path);
            }

            var accepted = acceptance.Resolved
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            string[] changed = selected.Where(path =>
                !accepted.Contains(path) && differentBlobs.Contains(path)).ToArray();
            if (renameManifest != null && !changed.ToHashSet(StringComparer.Ordinal).SetEquals(selected))
                throw new InvalidDataException();
            if (changed.Length == 0)
                throw new InvalidOperationException("These files already match Incoming. Refresh Collaboration.");
            var rejectedPaths = CollaborationIncomingCommitRejection.Active(root, upstreamRef)
                .SelectMany(entry => entry.Paths)
                .Concat(acceptance.Kept).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (changed.Any(path => rejectedPaths.Contains(path)))
                throw new InvalidOperationException("A selected incoming commit was rejected. Refresh Collaboration.");
            if (previewOnly)
                return new Result(head, changed.Length);

            if (!string.Equals(Required(root, "rev-parse", "HEAD").Trim(), head,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Required(root, "rev-parse", upstreamRef).Trim(), remote,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Git changed during review. Refresh and retry.");

            string[] affected = changed.Concat(resultFiles?.Keys ?? Array.Empty<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (resultFiles != null)
            {
                var selectedRooms = changed.Where(ProjectState.IsRoomResourcePath)
                    .Select(path => path.Substring(0, path.LastIndexOf('/') + 1)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                long resultBytes = 0;
                foreach (var result in resultFiles)
                {
                    if (!IsSupportedAppliedPath(result.Key) || IsSupportedPath(result.Key) ||
                        (!changed.Contains(result.Key, StringComparer.OrdinalIgnoreCase) &&
                         (!ProjectState.IsRoomResourcePath(result.Key) ||
                          !selectedRooms.Contains(result.Key.Substring(0, result.Key.LastIndexOf('/') + 1)))) ||
                        (result.Value != null && (resultBytes += result.Value.LongLength) > 512L * 1024 * 1024))
                        throw new InvalidDataException(result.Key);
                    baseline_check.SafePath(root, result.Key);
                }
            }
            verifyResolution?.Invoke();

            string backupDirectory = null;
            var localBackups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var originalHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var writtenHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool rollbackFailed = false;
            string CurrentHash(string path) => baseline_check.Hash(SafePath(root, path, IsSupportedPath(path)));
            void RequireCurrent(string path)
            {
                string expected = writtenHashes.TryGetValue(path, out string written) ? written : originalHashes[path];
                if (CurrentHash(path) != expected)
                    throw new InvalidOperationException("Incoming changed during acceptance.\n" + path);
            }
            try
            {
                foreach (string path in affected)
                {
                    string full = SafePath(root, path, IsSupportedPath(path));
                    string hash = CurrentHash(path);
                    if (preflightHashes.TryGetValue(path, out string preflight) && hash != preflight)
                        throw new InvalidOperationException("Incoming changed during acceptance.\n" + path);
                    originalHashes.Add(path, hash);
                    if (hash == null)
                        continue;
                    if (backupDirectory == null)
                    {
                        backupDirectory = Path.Combine(Path.GetTempPath(),
                            "MMMT_Incoming_Files_" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(backupDirectory);
                    }
                    string backup = Path.Combine(backupDirectory, localBackups.Count.ToString());
                    File.Copy(full, backup);
                    localBackups.Add(path, backup);
                    if (baseline_check.Hash(backup) != hash)
                        throw new InvalidOperationException("Incoming changed during acceptance.\n" + path);
                }

                verifyResolution?.Invoke();
                foreach (string path in affected)
                    RequireCurrent(path);
                string[] externalPaths = changed.Where(IsSupportedPath).ToArray();
                using var install = externalPaths.Length != 0
                    ? CollaborationDatafileInstaller.Install(root, remote, chapterDirectory, externalPaths)
                    : null;
                try
                {
                    if (Required(root, "symbolic-ref", "--quiet", "HEAD").Trim() != branch ||
                        !string.Equals(Required(root, "rev-parse", "HEAD").Trim(), head,
                            StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(Required(root, "rev-parse", upstreamRef).Trim(), remote,
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(
                            "Incoming has changed since review. Refresh before accepting.");
                    if (CollaborationIncomingAcceptance.MatchingIncomingAdditions(root, headEntries,
                            remoteEntries, matchingAdditions).Count != matchingAdditions.Count)
                        throw new InvalidOperationException("Incoming changed during acceptance.");
                    foreach (string[] batch in CollaborationIncomingAcceptance.Batches(
                        changed.Where(path => !matchingAdditions.Contains(path))))
                    {
                        foreach (string path in batch)
                            RequireCurrent(path);
                        attempted.UnionWith(batch);
                        Required(root, new[] { "--literal-pathspecs", "restore", "--source=" + remote,
                            "--worktree", "--" }.Concat(batch).ToArray());
                        var hashes = batch.ToDictionary(path => path, CurrentHash, StringComparer.Ordinal);
                        string[] present = batch.Where(remoteEntries.ContainsKey).ToArray();
                        var blobHashes = present.Length == 0 ? null : Git(root,
                            new[] { "hash-object", "--" }.Concat(present).ToArray());
                        string[] values = blobHashes?.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                            ?? Array.Empty<string>();
                        var verified = new HashSet<string>(StringComparer.Ordinal);
                        if (blobHashes?.Exit == 0 && values.Length == present.Length)
                        {
                            for (int i = 0; i < present.Length; i++)
                                if (values[i].Trim() == remoteEntries[present[i]].Blob)
                                    verified.Add(present[i]);
                        }
                        else
                        {
                            foreach (string path in present)
                            {
                                var blob = Git(root, "hash-object", "--path=" + path, "--", path);
                                if (blob.Exit == 0 && blob.Output.Trim() == remoteEntries[path].Blob)
                                    verified.Add(path);
                            }
                        }
                        string failedPath = null;
                        foreach (string path in batch)
                        {
                            string hash = hashes[path];
                            if ((remoteEntries.ContainsKey(path) ? hash == null || !verified.Contains(path) : hash != null) ||
                                CurrentHash(path) != hash)
                            {
                                failedPath ??= path;
                                continue;
                            }
                            writtenHashes[path] = hash;
                        }
                        if (failedPath != null)
                            throw new InvalidOperationException("Incoming changed during acceptance.\n" + failedPath);
                    }
                    foreach (string path in changed)
                        if (CollaborationCodeTooltips.IsResourcePath(path))
                            CollaborationCodeTooltips.ValidateResource(root, path);
                    if (changed.Any(CollaborationCustomBundles.IsDefinitionPath))
                        CollaborationCustomBundles.ReadLocal(root);

                    if (apply != null)
                        await apply().ConfigureAwait(false);
                    foreach (string path in affected)
                        RequireCurrent(path);
                    string commit = CollaborationIncomingAcceptance.CommitSelected(
                        root, upstreamRef, remote, head, changed, resultFiles == null ? null : () =>
                        {
                            foreach (var result in resultFiles)
                            {
                                RequireCurrent(result.Key);
                                string path = baseline_check.SafePath(root, result.Key);
                                attempted.Add(result.Key);
                                string hash = result.Value == null ? null : Convert.ToHexString(SHA256.HashData(result.Value));
                                if (result.Value == null)
                                {
                                    if (File.Exists(path)) File.Delete(path);
                                }
                                else AtomicFileWrite.Write(path, stream => stream.Write(result.Value), _ => RequireCurrent(result.Key));
                                writtenHashes[result.Key] = hash;
                                RequireCurrent(result.Key);
                            }
                        }, renameManifest, branch, scriptDeletions);
                    install?.Complete();
                    return new Result(commit, changed.Length);
                }
                catch (Exception failure)
                {
                    var rollbackErrors = new List<Exception>();
                    bool sameCheckout = false;
                    if (attempted.Count != 0)
                    {
                        try
                        {
                            sameCheckout = Git(root, "symbolic-ref", "--quiet", "HEAD").Output.Trim() == branch &&
                                Git(root, "rev-parse", "HEAD").Output.Trim() == head;
                        }
                        catch (Exception error)
                        {
                            rollbackErrors.Add(error);
                        }
                    }
                    foreach (string path in attempted)
                    {
                        try
                        {
                            string current = CurrentHash(path);
                            if (current == originalHashes[path])
                                continue;
                            if (!sameCheckout || !writtenHashes.TryGetValue(path, out string written) || current != written)
                                throw new IOException("Incoming changed during rollback.: " + path);
                            string destination = SafePath(root, path, IsSupportedPath(path));
                            if (localBackups.TryGetValue(path, out string backup))
                            {
                                if (baseline_check.Hash(backup) != originalHashes[path])
                                    throw new IOException("Incoming backup changed: " + path);
                                AtomicFileWrite.Write(destination, stream =>
                                {
                                    using var source = File.OpenRead(backup);
                                    source.CopyTo(stream);
                                }, _ => RequireCurrent(path));
                            }
                            else
                            {
                                RequireCurrent(path);
                                File.Delete(destination);
                            }
                        }
                        catch (Exception error)
                        {
                            rollbackErrors.Add(error);
                        }
                    }
                    if (rollbackErrors.Count == 0)
                        throw;
                    rollbackFailed = true;
                    CollaborationExportLog.Write(nameof(AcceptCoreAsync) + ": " + root + ": " + backupDirectory);
                    foreach (var backup in localBackups)
                        CollaborationExportLog.Write(backup.Value + " -> " + backup.Key);
                    rollbackErrors.Insert(0, failure);
                    throw new AggregateException(rollbackErrors);
                }
            }
            finally
            {
                if (!rollbackFailed && backupDirectory != null)
                {
                    try
                    {
                        if (Directory.Exists(backupDirectory))
                            Directory.Delete(backupDirectory, recursive: true);
                    }
                    catch (Exception error)
                    {
                        CollaborationExportLog.Write(nameof(AcceptCoreAsync) + ": " + error);
                    }
                }
            }
        }

        private static bool MatchesEarlierIncomingVersion(string root,
            string remote, string path, string currentBlob)
        {
            if (string.IsNullOrWhiteSpace(currentBlob))
                return false;
            var history = Git(root, "--literal-pathspecs", "rev-list", "--max-count=128", remote, "--", path);
            if (history.Exit != 0)
                return false;
            foreach (string revision in history.Output.Split('\n',
                StringSplitOptions.RemoveEmptyEntries))
                if (string.Equals(get_blob(root, revision.Trim(), path), currentBlob,
                    StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static string get_blob(string root, string revision, string path)
        {
            var result = Git(root, "rev-parse", "--verify", revision + ":" + path);
            return result.Exit == 0 ? result.Output.Trim() : null;
        }

        private static string SafePath(string root, string path, bool datafiles)
        {
            if (!(datafiles ? IsSupportedPath(path) : IsSupportedAppliedPath(path)))
                throw new InvalidOperationException("Unsupported incoming resource path: " + path);
            return baseline_check.SafePath(root, path);
        }

        private static string Required(string root, params string[] args)
        {
            var result = Git(root, args);
            if (result.Exit != 0)
                throw new InvalidOperationException("Git " + (args.Length == 0 ? "operation" : args[0]) +
                    " failed: " + (string.IsNullOrWhiteSpace(result.Error) ? result.Output.Trim() : result.Error));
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
            return GitProcess.Run(process, 120000, "Git executable unavailable.", () => "Git operation timed out.");
        }
    }
}
