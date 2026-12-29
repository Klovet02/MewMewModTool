using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace UndertaleModTool.Collaboration
{
    internal static partial class CollaborationCommit
    {
        internal sealed record CommitResult(string Revision, int ResourceCount);

        private sealed class ProjectedCommitHead
        {
            private readonly HashSet<string> trackedPaths;
            internal Dictionary<string, string> Status { get; }
            private readonly Dictionary<string, string> authoredSpriteMetadata =
                new(StringComparer.OrdinalIgnoreCase);

            internal IReadOnlyCollection<string> TrackedPaths => trackedPaths;

            internal ProjectedCommitHead(string root, IReadOnlyDictionary<string, string> status)
            {
                trackedPaths = RequireGit(root, "ls-files", "-z", "--")
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries)
                    .ToHashSet(StringComparer.Ordinal);
                Status = new Dictionary<string, string>(status, StringComparer.Ordinal);
            }

            internal string ReadSpriteMetadata(string root, string path) =>
                authoredSpriteMetadata.TryGetValue(path, out string text)
                    ? text : RequireGit(root, "show", "HEAD:" + path);

            internal void Apply(string root, CollaborationDraftStore.Draft draft)
            {
                foreach (string path in draft.Resources)
                {
                    Status.Remove(path);
                    if (string.Equals(draft.ResourceHashes[path],
                        CollaborationDraftStore.DeletedResourceHash, StringComparison.Ordinal))
                    {
                        trackedPaths.Remove(path);
                        authoredSpriteMetadata.Remove(path);
                    }
                    else
                    {
                        trackedPaths.Add(path);
                        if (ProjectState.IsNewSpriteMetadataPath(path))
                        {
                            string absolute = baseline_check.SafePath(root, path);
                            authoredSpriteMetadata[path] = File.ReadAllText(absolute);
                        }
                    }
                }
            }
        }

        internal static CommitResult CommitDraft(string root, CollaborationDraftStore.Draft draft,
            IReadOnlyDictionary<int, string[]> rootPaths = null) =>
            CommitDrafts(root, new[] { draft }, rootPaths);

        internal static CommitResult CommitDrafts(string root,
            IReadOnlyList<CollaborationDraftStore.Draft> drafts,
            IReadOnlyDictionary<int, string[]> rootPaths = null) =>
            CommitDraftsCore(root, drafts, rootPaths);

        internal static int sync_drafts(string root)
        {
            IReadOnlyList<CollaborationDraftStore.Draft> drafts = CollaborationDraftStore.Read(root);
            int reconciled = 0;
            if (drafts.Count == 0)
                return 0;
            var dirty = read_status(root).Keys.ToHashSet(StringComparer.Ordinal);
            foreach (CollaborationDraftStore.Draft draft in drafts)
            {
                if (!find_draft(root, draft, out _, dirty: dirty))
                    continue;
                CollaborationDraftStore.Delete(root, draft.Id);
                reconciled++;
            }
            return reconciled;
        }

        private static bool find_draft(string root,
            CollaborationDraftStore.Draft draft, out string revision,
            string expectedParent = null, IReadOnlySet<string> dirty = null)
        {
            revision = null;
            if (draft == null || !Guid.TryParseExact(draft.Id, "N", out _) ||
                draft.Resources == null || draft.Resources.Length == 0 ||
                draft.Resources.Any(path => !ValidPath(path)) ||
                draft.Resources.Distinct(StringComparer.Ordinal).Count() != draft.Resources.Length)
                return false;

            if (dirty != null)
            {
                if (draft.Resources.Any(dirty.Contains))
                    return false;
            }
            else
                foreach (string[] statusArguments in StatusPathBatches(draft.Resources))
                    if (!string.IsNullOrEmpty(RequireGit(root, statusArguments)))
                        return false;

            string candidate = RequireGit(root, "log", "-1", "--format=%H",
                "--fixed-strings", "--grep=MMMT-Draft-ID: " + draft.Id, "HEAD").Trim();
            if (candidate.Length != 40 || candidate.Any(c => !Uri.IsHexDigit(c)))
                return false;

            string message = RequireGit(root, "show", "-s", "--format=%B", candidate)
                .TrimEnd('\r', '\n');
            if (!string.Equals(message,
                    make_commit_msg(new[] { draft }).TrimEnd('\r', '\n'),
                    StringComparison.Ordinal))
                return false;

            if (expectedParent != null &&
                !string.Equals(RequireGit(root, "rev-parse", candidate + "^").Trim(),
                    expectedParent, StringComparison.OrdinalIgnoreCase))
                return false;

            string[] committedPaths = RequireGit(root, "diff-tree", "--no-commit-id",
                "--name-only", "--no-renames", "-r", "-z", candidate)
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (!new HashSet<string>(committedPaths, StringComparer.Ordinal)
                    .SetEquals(draft.Resources))
                return false;

            revision = candidate;
            return true;
        }

        internal static IEnumerable<string[]> StatusPathBatches(IEnumerable<string> resources)
        {
            const int pathArgumentBudget = 16000;
            string[] prefix = { "status", "--porcelain=v1", "-z", "--untracked-files=all", "--" };
            var arguments = new List<string>(prefix);
            int used = 0;
            foreach (string path in resources)
            {
                int cost = path.Length * 2 + 3;
                if (used > 0 && used + cost > pathArgumentBudget)
                {
                    yield return arguments.ToArray();
                    arguments = new List<string>(prefix);
                    used = 0;
                }
                arguments.Add(path);
                used += cost;
            }
            if (used > 0)
                yield return arguments.ToArray();
        }

        private static CommitResult CommitDraftsCore(string root,
            IReadOnlyList<CollaborationDraftStore.Draft> drafts,
            IReadOnlyDictionary<int, string[]> rootPaths)
        {
            if (drafts == null || drafts.Count == 0)
                throw new ArgumentException("Select at least one change group.", nameof(drafts));
            if (drafts.Any(d => d == null))
                throw new ArgumentException("Selected change groups contain an invalid entry.", nameof(drafts));

            var selected = drafts
                .GroupBy(d => d.Id, StringComparer.Ordinal)
                .Select(group => group.First())
                .ToArray();
            string gitRoot = RequireGit(root, "rev-parse", "--show-toplevel").Trim();
            if (!string.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(gitRoot).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Open the repository root, not a subfolder.");
            string branch = RequireGit(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim();
            if (string.IsNullOrWhiteSpace(branch))
                throw new InvalidOperationException("Cannot commit from detached HEAD.");

            var stored = CollaborationDraftStore.Read(root)
                .ToDictionary(d => d.Id, StringComparer.Ordinal);
            var current = new List<CollaborationDraftStore.Draft>(selected.Length);
            foreach (var draft in selected)
            {
                if (!stored.TryGetValue(draft.Id, out var live) ||
                    live.Title != draft.Title || live.Description != draft.Description ||
                    live.Category != draft.Category || !live.Resources.SequenceEqual(draft.Resources))
                    throw new InvalidOperationException(
                        "A selected change group changed or was deleted. Refresh before committing.");
                current.Add(live);
            }

            var status = read_status(root);
            var dirty = status.Keys.ToHashSet(StringComparer.Ordinal);
            if (current.Count == 1 && find_draft(root, current[0], out string completedRevision, dirty: dirty))
            {
                CollaborationDraftStore.Delete(root, current[0].Id);
                return new CommitResult(completedRevision, current[0].Resources.Length);
            }

            if (status.Values.Any(value => value != "??" && value[0] != ' '))
                throw new InvalidOperationException("The Git index has staged changes. Commit or unstage them first.");
            if (!string.IsNullOrEmpty(RequireGit(root, "ls-files", "-u")))
                throw new InvalidOperationException("Resolve Git merge conflicts before committing.");
            string gitDirectory = RequireGit(root, "rev-parse", "--absolute-git-dir").Trim();
            string head = RequireGit(root, "rev-parse", "HEAD").Trim();
            Action checkOperation = () =>
            {
                if (File.Exists(Path.Combine(gitDirectory, "MERGE_HEAD")) ||
                    File.Exists(Path.Combine(gitDirectory, "CHERRY_PICK_HEAD")) ||
                    File.Exists(Path.Combine(gitDirectory, "REVERT_HEAD")) ||
                    Directory.Exists(Path.Combine(gitDirectory, "rebase-merge")) ||
                    Directory.Exists(Path.Combine(gitDirectory, "rebase-apply")))
                    throw new InvalidOperationException("Finish the pending Git operation first.");
            };
            checkOperation();

            var selectedResources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var draft in current)
                foreach (string path in draft.Resources)
                    if (!selectedResources.Add(path))
                        throw new InvalidOperationException(
                            "A resource belongs to more than one selected change group: " + path);

            var projectedHead = new ProjectedCommitHead(root, status);
            var plans = new List<(CollaborationDraftStore.Draft Draft, string[] FirstShares, string Completed)>();
            foreach (var draft in current)
            {
                if (find_draft(root, draft, out string recovered, dirty: dirty))
                {
                    plans.Add((draft, Array.Empty<string>(), recovered));
                    continue;
                }
                plans.Add((draft, check_group(root, draft, rootPaths, projectedHead), null));
                projectedHead.Apply(root, draft);
            }

            string lastRevision = null;
            int resourceCount = 0;
            int completedGroups = 0;
            foreach (var plan in plans)
            {
                try
                {
                    if (plan.Completed != null)
                    {
                        CollaborationDraftStore.Delete(root, plan.Draft.Id);
                        lastRevision = plan.Completed;
                    }
                    else
                    {
                        checkOperation();
                        if (RequireGit(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim() != branch ||
                            RequireGit(root, "rev-parse", "HEAD").Trim() != head)
                            throw new InvalidOperationException("Mine changed since the last review. Refresh Collaboration first.");
                        var latest = read_status(root);
                        if (latest.Count != status.Count || latest.Any(item =>
                            !status.TryGetValue(item.Key, out string previous) || previous != item.Value))
                            throw new InvalidOperationException("Mine changed since the last review. Refresh Collaboration first.");
                        var live = CollaborationDraftStore.Read(root).SingleOrDefault(draft => draft.Id == plan.Draft.Id);
                        if (live == null || live.Title != plan.Draft.Title || live.Description != plan.Draft.Description ||
                            live.Category != plan.Draft.Category || !live.Resources.SequenceEqual(plan.Draft.Resources) ||
                            live.ResourceHashes == null || plan.Draft.ResourceHashes == null ||
                            live.ResourceHashes.Count != plan.Draft.ResourceHashes.Count ||
                            live.ResourceHashes.Any(pair => !plan.Draft.ResourceHashes.TryGetValue(pair.Key, out var hash) || hash != pair.Value))
                            throw new InvalidOperationException(
                                "A selected change group changed or was deleted. Refresh before committing.");
                        CollaborationCustomBundles.RequirePublication(root, plan.Draft.Resources, latest.Keys);
                        foreach (string path in plan.Draft.Resources)
                            check_hash(root, plan.Draft, path, latest);
                        lastRevision = coomit_safe(root, plan.Draft, plan.FirstShares, gitDirectory, head);
                        head = lastRevision;
                        foreach (string path in plan.Draft.Resources)
                            status.Remove(path);
                    }
                    resourceCount += plan.Draft.Resources.Length;
                    completedGroups++;
                }
                catch (Exception ex)
                {
                    if (completedGroups > 0)
                        throw new InvalidOperationException(
                            completedGroups + (completedGroups == 1 ? " commit was" : " commits were") +
                            " created before the next change group failed: " + ex.Message, ex);
                    throw;
                }
            }
            return new CommitResult(lastRevision, resourceCount);
        }

        private static string[] check_group(string root, CollaborationDraftStore.Draft draft,
            IReadOnlyDictionary<int, string[]> rootPaths, ProjectedCommitHead projectedHead)
        {
            string[] selectedForSharing = draft.Resources;
            CollaborationCustomBundles.RequirePublication(root, selectedForSharing, projectedHead.Status.Keys);
            var selectedSet = new HashSet<string>(selectedForSharing, StringComparer.OrdinalIgnoreCase);
            string[] newFiles = projectedHead.Status.Where(pair => pair.Value == "??")
                .Select(pair => pair.Key).ToArray();
            string[] existingDefinitions = projectedHead.TrackedPaths.ToArray();
            var validatedRenamePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var validatedRenameDeletions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] deleted = projectedHead.Status.Where(pair => pair.Value.Contains('D')).Select(pair => pair.Key).ToArray();
            bool hasRenameManifest = selectedSet.Contains(RenameManifest.Path);
            bool hasFunctionRenameManifest = selectedSet.Contains(RenameJournal.Path);
            if (hasRenameManifest && hasFunctionRenameManifest)
                throw new InvalidOperationException("Function renaming is incomplete. Collaboration export was stopped.");
            ValidateFunctionRenameDraft(root, selectedForSharing, rootPaths, projectedHead);
            if (!hasRenameManifest && projectedHead.Status.TryGetValue(RenameManifest.Path, out string manifestStatus) &&
                !manifestStatus.Contains('D'))
            {
                var pendingRenames = RenameManifest.ReadLocal(root);
                if (selectedForSharing.Any(path => RenameManifest.IncludesPath(pendingRenames, path)))
                    throw new InvalidOperationException("Required rename files are missing from the selection: " + RenameManifest.Path);
            }
            if (hasRenameManifest)
            {
                string absolute = baseline_check.SafePath(root, RenameManifest.Path);
                if (!File.Exists(absolute))
                    throw new InvalidOperationException("Rename manifest is missing: " + RenameManifest.Path);
                if ((File.GetAttributes(absolute) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Invalid or unsafe rename manifest: " + RenameManifest.Path +
                        ". Expected: regular file. Actual: reparse point.");
                string json = File.ReadAllText(absolute, Encoding.UTF8);
                var renameTargets = RenameManifest.ReadForPublication(json);
                string[] renamePaths = selectedForSharing.Where(path => RenameManifest.IncludesPath(renameTargets, path)).ToArray();
                RenameManifest.ValidatePublication(json, renamePaths,
                    existingDefinitions, deleted, newFiles, relative =>
                    {
                        string metadata = baseline_check.SafePath(root, relative);
                        if (!File.Exists(metadata))
                            throw new InvalidOperationException("Required resource metadata is missing: " + relative);
                        if ((File.GetAttributes(metadata) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidOperationException("Invalid or unsafe resource metadata: " + relative +
                                ". Expected: regular file. Actual: reparse point.");
                        return File.ReadAllText(metadata, Encoding.UTF8);
                    });
                validatedRenamePaths.UnionWith(renamePaths);
                validatedRenameDeletions.UnionWith(deleted.Where(validatedRenamePaths.Contains));
            }
            string[] resources = selectedForSharing.OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var tracked = projectedHead.TrackedPaths.ToHashSet(StringComparer.Ordinal);
            var firstSharedFolderLayouts = new List<string>();
            foreach (string path in resources)
            {
                check_hash(root, draft, path, projectedHead.Status);
                string absolute = baseline_check.SafePath(root, path);
                string expectedHash = draft.ResourceHashes[path];
                bool isTracked = tracked.Contains(path);
                if (!isTracked)
                {
                    if (ProjectState.IsNativeFolderLayoutPath(path))
                        NativeAssetFolderPortableLayout.Parse(File.ReadAllText(absolute));
                    else if (CollaborationCodeTooltips.IsResourcePath(path))
                        CollaborationCodeTooltips.ValidateResource(root, path);
                    else if (CollaborationCustomBundles.IsDefinitionPath(path))
                        CollaborationCustomBundles.Parse(path, File.ReadAllText(absolute));
                    else if (validatedRenamePaths.Contains(path) && (path == RenameManifest.Path ||
                        path.StartsWith("sprites/", StringComparison.OrdinalIgnoreCase) ||
                        path.StartsWith("sounds/", StringComparison.OrdinalIgnoreCase) ||
                        path.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase)))
                    {
                    }
                    else if (!(hasFunctionRenameManifest &&
                             string.Equals(path, RenameJournal.Path,
                                 StringComparison.OrdinalIgnoreCase)) &&
                             !ProjectState.IsNewSoundResourcePath(path) &&
                             !ProjectState.IsNewGmlResourcePath(path) &&
                             !ProjectState.IsRoomResourcePath(path) &&
                             !ProjectState.IsNewSpriteResourcePath(path))
                        throw new InvalidOperationException(
                            "Untracked resources are excluded from Collaboration commits: " + path);
                    firstSharedFolderLayouts.Add(path);
                    continue;
                }

                if (CollaborationCodeTooltips.IsResourcePath(path) &&
                    !string.Equals(expectedHash, CollaborationDraftStore.DeletedResourceHash,
                        StringComparison.Ordinal))
                    CollaborationCodeTooltips.ValidateResource(root, path);
                if (!projectedHead.Status.TryGetValue(path, out string state) || state == "??")
                    throw new InvalidOperationException(
                        "Resource no longer has uncommitted changes: " + path);
            }


            CollaborationNewSoundSupport.ValidateDraft(root, resources,
                firstSharedFolderLayouts.Where(ProjectState.IsNewSoundResourcePath).ToArray());

            string[] headSpritePaths = projectedHead.TrackedPaths.Where(path =>
                path.StartsWith("sprites/", StringComparison.OrdinalIgnoreCase)).ToArray();
            string[] trackedSpriteDefinitions = headSpritePaths
                .Where(ProjectState.IsNewSpriteMetadataPath).ToArray();
            CollaborationNewSpriteSupport.ValidateDraft(root, resources,
                firstSharedFolderLayouts.Where(ProjectState.IsNewSpriteResourcePath).ToArray(),
                trackedSpriteDefinitions);
            SpriteCommitIntegrity.Validate(root,
                resources.Where(path => !validatedRenameDeletions.Contains(path)).ToArray(), headSpritePaths,
                metadata => projectedHead.ReadSpriteMetadata(root, metadata));

            var untrackedGmlResources = newFiles.Where(ProjectState.IsNewGmlResourcePath).ToArray();
            var trackedGmlPaths = projectedHead.TrackedPaths;
            var trackedGmlResources = trackedGmlPaths
                .Where(path => path.EndsWith(".gml", StringComparison.OrdinalIgnoreCase) &&
                    ProjectState.IsNewGmlResourcePath(path)).ToArray();
            CollaborationNewGmlSupport.ValidateDraft(root, resources,
                untrackedGmlResources, trackedGmlResources);

            return firstSharedFolderLayouts.ToArray();
        }

        private static void check_hash(string root, CollaborationDraftStore.Draft draft, string path,
            IReadOnlyDictionary<string, string> status)
        {
            if (!ValidPath(path))
                throw new InvalidOperationException("Invalid draft path: " + path);
            string absolute = baseline_check.SafePath(root, path);
            if (draft.ResourceHashes == null ||
                !draft.ResourceHashes.TryGetValue(path, out string expectedHash))
                throw new InvalidOperationException("Resource changed since change-group creation: " + path);
            if (string.Equals(expectedHash, CollaborationDraftStore.DeletedResourceHash, StringComparison.Ordinal))
            {
                if (File.Exists(absolute) || Directory.Exists(absolute) ||
                    !status.TryGetValue(path, out string state) || !state.Contains('D'))
                    throw new InvalidOperationException("Deleted resource changed since change-group creation: " + path);
            }
            else if (!File.Exists(absolute) || (File.GetAttributes(absolute) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Resource changed since change-group creation: " + path);
            else
            {
                using var stream = File.OpenRead(absolute);
                if (!string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Resource changed since change-group creation: " + path);
            }
        }

        private static string coomit_safe(string root, CollaborationDraftStore.Draft draft,
            string[] firstSharedFolderLayouts, string gitDirectory, string head)
        {
            string[] resources = draft.Resources.OrderBy(path => path, StringComparer.Ordinal).ToArray();
            string message = make_commit_msg(new[] { draft });
            string pathspec = WritePathspecFile(gitDirectory, resources);
            string firstShareSpec = firstSharedFolderLayouts.Length == 0 ? null :
                WritePathspecFile(gitDirectory, firstSharedFolderLayouts);
            bool committed = false;
            string revision = null;
            try
            {
                if (firstShareSpec != null)
                    RequireGitWithTimeout(root, 120000, "add", "-N",
                        "--pathspec-from-file=" + firstShareSpec, "--pathspec-file-nul");
                try
                {
                    RequireGitWithTimeout(root, 180000, "commit", "--only", "-m", message,
                        "--pathspec-from-file=" + pathspec, "--pathspec-file-nul");
                    committed = true;
                }
                catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
                {
                    try
                    {
                        if (find_draft(root, draft, out revision, head))
                            committed = true;
                    }
                    catch
                    {
                    }
                    if (!committed)
                        throw;
                }
            }
            finally
            {
                if (!committed && firstShareSpec != null)
                {
                    try
                    {
                        RequireGitWithTimeout(root, 120000, "reset",
                            "--pathspec-from-file=" + firstShareSpec, "--pathspec-file-nul");
                    }
                    catch
                    {
                    }
                }
                try
                {
                    if (File.Exists(pathspec))
                        File.Delete(pathspec);
                }
                catch
                {
                }
                try
                {
                    if (firstShareSpec != null && File.Exists(firstShareSpec))
                        File.Delete(firstShareSpec);
                }
                catch
                {
                }
            }

            if (revision == null)
            {
                try
                {
                    revision = RequireGit(root, "rev-parse", "HEAD").Trim();
                }
                catch (TimeoutException)
                {
                    if (!find_draft(root, draft, out revision, head))
                        throw;
                }
            }
            if (revision == head)
                throw new InvalidOperationException("Git did not create a new commit.");

            try
            {
                CollaborationDraftStore.Delete(root, draft.Id);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Commit " + revision +
                    " was created, but change-group cleanup failed: " + ex.Message, ex);
            }
            return revision;
        }

        private static void ValidateFunctionRenameDraft(string root,
            IReadOnlyCollection<string> selected,
            IReadOnlyDictionary<int, string[]> rootPaths, ProjectedCommitHead projectedHead)
        {
            string journalPath = RenameJournal.Path;
            string[] allPaths = projectedHead.Status.Keys.ToArray();
            if (!allPaths.Contains(journalPath, StringComparer.OrdinalIgnoreCase))
            {
                if (selected.Contains(journalPath, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                return;
            }
            if (rootPaths == null)
                throw new InvalidOperationException(
                    "Function renaming is incomplete. Collaboration export was stopped.");
            string absolute = baseline_check.SafePath(root, RenameJournal.Path);
            if (!File.Exists(absolute) ||
                (File.GetAttributes(absolute) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(absolute).Length is <= 0 or > RenameJournal.MaxBytes)
                throw new InvalidDataException();
            string journal = File.ReadAllText(absolute, Encoding.UTF8);
            var prior = RequireGitWithFailure(root, "show",
                "HEAD:" + journalPath);
            string previous = prior.Exit == 0 ? prior.Output : null;
            var removed = projectedHead.Status.Where(pair => pair.Value.Contains('D'))
                .Select(pair => pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var available = allPaths.Select(path =>
                new RenameSelection.Change(path,
                    removed.Contains(path))).ToArray();
            var resolution = RenameSelection.Expand(
                journal, previous, available, selected, rootPaths);
            if (resolution.ContainsTransaction &&
                !new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase)
                    .IsSupersetOf(resolution.Dependencies))
                throw new InvalidOperationException(
                    "Function renaming is incomplete. Collaboration export was stopped.");
        }

        private static (int Exit, string Output) RequireGitWithFailure(
            string root, params string[] args)
        {
            using var process = GitProcess.Create(root);
            process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=false");
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);
            if (!process.Start())
                throw new InvalidDataException();
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                throw new TimeoutException();
            }
            Task.WaitAll(output, error);
            return (process.ExitCode, output.Result);
        }

        private static string make_commit_msg(IReadOnlyList<CollaborationDraftStore.Draft> drafts)
        {
            if (drafts == null || drafts.Count != 1)
                throw new InvalidOperationException("Each Git commit must correspond to exactly one change group.");
            var draft = drafts[0];
            return draft.Title + "\n\n" +
                (string.IsNullOrWhiteSpace(draft.Description) ? "" : draft.Description.Trim() + "\n\n") +
                "MMMT-Category: " + draft.Category + "\n" +
                "MMMT-Draft-ID: " + draft.Id;
        }

        private static string WritePathspecFile(string gitDirectory, IReadOnlyList<string> resources)
        {
            string folder = Path.Combine(gitDirectory, "mmmt-collaboration");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "commit-pathspec-" + Guid.NewGuid().ToString("N") + ".bin");
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            foreach (string resource in resources)
            {
                byte[] bytes = new UTF8Encoding(false, true).GetBytes(resource);
                stream.Write(bytes, 0, bytes.Length);
                stream.WriteByte(0);
            }
            return path;
        }
    }
}
