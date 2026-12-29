using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public sealed partial class GitCollaborationWindow
    {
        private sealed record Change(string Path, string Status, bool Incoming, bool ConflictRisk,
            bool CanApplyToWin = false)
        {
            public IReadOnlyList<Change> Parts { get; init; } = Array.Empty<Change>();
            public bool AppliedToDataFile { get; init; }
            public string CustomKey { get; init; }
            public string CustomName { get; init; }
            public string BundleKey => CustomKey ?? CollaborationResourceBundles.KeyForPath(Path);
            public string DisplayName => CustomName ?? CollaborationResourceBundles.NameForKey(BundleKey);
            public string Detail => (CustomKey == null ? CollaborationResourceBundles.KindForKey(BundleKey) : "Bundle") + ": " +
                (Parts.Count == 0 ? 1 : Parts.Count) + (Parts.Count == 1 ? " file" : " files");
            public string Badge => AppliedToDataFile ? "Applied to data file"
                : ConflictRisk ? Status + ": Conflict risk" : Status;
            public override string ToString() => DisplayName;
        }

        private sealed record CommitSummary(string Id, string Title, string Details, bool IsBookkeeping)
        {
            public IReadOnlyCollection<string> Paths { get; init; } = Array.Empty<string>();
            public override string ToString() => Title + "  (" + Id + ")";
        }

        private sealed record Snapshot(string Root, string Branch, string Upstream,
            List<Change> Mine, List<Change> Incoming, List<CommitSummary> IncomingCommits,
            string Notice, bool HasHead, int AheadCommits, string RepositoryUrl, string UpstreamRevision,
            IReadOnlyCollection<string> UntrackedPaths,
            IReadOnlyCollection<string> GridOnlyRoomPaths,
            IReadOnlyDictionary<string, CollaborationMineHidden.Hidden> HiddenMine)
        {
            public CollaborationCustomBundles.Definition[] LocalBundles { get; init; } = Array.Empty<CollaborationCustomBundles.Definition>();
            public CollaborationCustomBundles.Definition[] IncomingBundles { get; init; } = Array.Empty<CollaborationCustomBundles.Definition>();
            public AssetRename.Target[] LocalRenames { get; init; } = Array.Empty<AssetRename.Target>();
            public AssetRename.Target[] IncomingRenames { get; init; } = Array.Empty<AssetRename.Target>();
            public string HeadRevision { get; init; }
            public bool HeadsMatch => HasHead && !string.IsNullOrWhiteSpace(UpstreamRevision) &&
                string.Equals(HeadRevision, UpstreamRevision, StringComparison.OrdinalIgnoreCase);
            public IReadOnlyList<CollaborationIncomingCommitRejection.Rejected> RejectedIncoming
            { get; init; } = Array.Empty<CollaborationIncomingCommitRejection.Rejected>();
        }

        private static bool IsCodeMetadataPath(string path) =>
            path != null && path.EndsWith(".yy", StringComparison.OrdinalIgnoreCase) &&
            (path.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith("objects/", StringComparison.OrdinalIgnoreCase)) &&
            !CollaborationResourceBundles.KeyForPath(path).StartsWith("file:", StringComparison.Ordinal);

        private static IEnumerable<ResourceStatus.Change> ReviewResourceChanges(Snapshot review) =>
            review.Mine.Select(change => new ResourceStatus.Change(change.Path,
                ResourceStatus.FromLocalStatus(change.Status)))
            .Concat(review.Incoming.Select(change => new ResourceStatus.Change(change.Path,
                ResourceFlags.Incoming | (change.ConflictRisk ? ResourceFlags.Conflict : ResourceFlags.None))));

        internal static Dictionary<string, ResourceFlags> ReadResourceStatus(string root) =>
            ResourceStatus.Group(ReviewResourceChanges(Inspect(root, includeReviewDetails: false, readOnly: true)));

        private static Snapshot Inspect(string path, bool allowMatchingHeadsFastPath = true,
            bool includeReviewDetails = true, bool readOnly = false)
        {
            var inspectWatch = Stopwatch.StartNew();
            var rootResult = Git(path, "rev-parse", "--show-toplevel");
            if (rootResult.Exit != 0)
                throw new InvalidOperationException("This folder is not inside a Git repository.");
            string root = rootResult.Output.Trim();
            string branch = Git(root, "branch", "--show-current").Output.Trim();
            var origin = Git(root, "remote", "get-url", "origin");
            string repositoryUrl = origin.Exit == 0 && !string.IsNullOrWhiteSpace(origin.Output)
                ? origin.Output.Trim() : null;
            var up = Git(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}");
            string upstream = up.Exit == 0 ? up.Output.Trim() : "(not configured)";
            var headState = Git(root, "rev-parse", "--verify", "HEAD");
            bool hasHead = headState.Exit == 0;
            string upstreamRevision = up.Exit == 0
                ? Git(root, "rev-parse", "--verify", "@{upstream}").Output.Trim()
                : string.Empty;
            bool headsMatch = allowMatchingHeadsFastPath && hasHead && !string.IsNullOrWhiteSpace(upstreamRevision) &&
                string.Equals(headState.Output.Trim(), upstreamRevision, StringComparison.OrdinalIgnoreCase);
            int aheadCommits = 0;
            var gridOnlyRoomPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (includeReviewDetails && hasHead && !headsMatch)
            {
                var count = up.Exit == 0
                    ? Git(root, "rev-list", "--count", "@{upstream}..HEAD")
                    : Git(root, "rev-list", "--count", "HEAD");
                if (count.Exit == 0)
                    int.TryParse(count.Output.Trim(), out aheadCommits);
                if (aheadCommits > 0 && up.Exit == 0 &&
                    CollaborationIncomingCommitRejection.HasOnlyIncomingBookkeeping(
                        root, upstream, headState.Output.Trim()))
                    aheadCommits = 0;
            }
            var mine = new List<Change>();
            var incoming = new List<Change>();
            var incomingCommitList = new List<CommitSummary>();
            var dirtyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var untrackedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string notice = "Mine shows local workspace changes and commits.";

            if (hasHead)
            {
                var dirty = Git(root, "status", "--porcelain=v1", "-z", "--untracked-files=all");
                if (dirty.Exit != 0)
                    throw new InvalidOperationException(dirty.Error);

                var chunks = dirty.Output.Split('\0');
                var textChanges = new List<string>();
                for (int i = 0; i < chunks.Length; i++)
                {
                    string entry = chunks[i];
                    if (entry.Length < 4 || entry[2] != ' ')
                        continue;
                    string state = entry.Substring(0, 2);
                    string changedPath = entry.Substring(3).Replace('\\', '/');
                    if (state.Contains('R') || state.Contains('C'))
                        i++;
                    if (state != "??" && IsResourcePath(changedPath) && IsTextPreviewPath(changedPath))
                        textChanges.Add(changedPath);
                }
                bool meaningfulSuccess = true;
                var meaningfulPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string[] batch in CollaborationIncomingAcceptance.Batches(textChanges))
                {
                    var meaningful = Git(root, new[] { "diff", "--numstat", "-z", "--no-renames",
                        "--ignore-space-at-eol", "HEAD", "--" }.Concat(batch).ToArray());
                    if (meaningful.Exit != 0)
                    {
                        meaningfulSuccess = false;
                        CollaborationExportLog.Write("UI REVIEW batched comparison failed; " +
                            "showing all modified paths. Exit: " + meaningful.Exit);
                        break;
                    }
                    foreach (string entry in meaningful.Output.Split('\0'))
                    {
                        int firstTab = entry.IndexOf('\t');
                        int secondTab = firstTab < 0 ? -1 : entry.IndexOf('\t', firstTab + 1);
                        if (secondTab >= 0 && secondTab + 1 < entry.Length)
                            meaningfulPaths.Add(entry.Substring(secondTab + 1).Replace('\\', '/'));
                    }
                }
                bool renameManifestPresent = File.Exists(Path.Combine(
                    root, ".mmmt", "asset-renames.json"));
                var newSoundMetadata = new HashSet<string>(
                    chunks.Where(entry => entry.StartsWith("?? ", StringComparison.Ordinal))
                        .Select(entry => entry.Substring(3).Replace('\\', '/'))
                        .Where(ProjectState.IsNewSoundMetadataPath),
                    StringComparer.OrdinalIgnoreCase);
                var newSpriteMetadata = new HashSet<string>(
                    chunks.Where(entry => entry.StartsWith("?? ", StringComparison.Ordinal))
                        .Select(entry => entry.Substring(3).Replace('\\', '/'))
                        .Where(ProjectState.IsNewSpriteMetadataPath),
                    StringComparer.OrdinalIgnoreCase);
                var trackedSpriteMetadata = chunks.Any(entry => entry.StartsWith("?? sprites/",
                    StringComparison.OrdinalIgnoreCase)) ? Git(root, "ls-files", "-z", "--", "sprites/") : null;
                if (trackedSpriteMetadata?.Exit == 0)
                    newSpriteMetadata.UnionWith(
                        trackedSpriteMetadata.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                            .Where(ProjectState.IsNewSpriteMetadataPath));
                for (int i = 0; i < chunks.Length; i++)
                {
                    string item = chunks[i];
                    if (item.Length < 4 || item[2] != ' ')
                        continue;
                    string xy = item.Substring(0, 2);
                    string file = item.Substring(3).Replace('\\', '/');
                    if (xy.Contains('R') || xy.Contains('C'))
                    {
                        if (i + 1 < chunks.Length)
                            i++;
                    }
                    if (!IsResourcePath(file))
                        continue;
                    if (xy != "??" && !xy.Contains('D') &&
                        file.Equals(CollaborationExporterMetadata.GeneratedEnumHelperSourcePath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        var helperDiff = Git(root, "diff", "--no-ext-diff", "--no-color",
                            "--unified=0", "HEAD", "--", file);
                        if (helperDiff.Exit == 0 &&
                            CollaborationExporterMetadata.is_banner_diff(file,
                                helperDiff.Output))
                            continue;
                    }
                    if (xy == "??")
                    {
                        if (ProjectState.IsNativeFolderLayoutPath(file) ||
                            (ProjectState.IsNewSoundResourcePath(file) &&
                             newSoundMetadata.Contains("sounds/" + file.Split('/')[1] + "/" +
                                 file.Split('/')[1] + ".yy")) ||
                            ProjectState.IsNewGmlResourcePath(file) ||
                            ProjectState.IsRoomResourcePath(file) ||
                            CollaborationCodeTooltips.IsResourcePath(file) ||
                            CollaborationCustomBundles.IsDefinitionPath(file) ||
                            BridgeResourceBundleApply.IsRenameManifestPath(file) ||
                            RenameJournal.IsManifestPath(file) ||
                            (renameManifestPresent &&
                             file.StartsWith("shaders/", StringComparison.Ordinal) &&
                             BridgeResourceBundleApply.IsApplicableResourcePath(file)) ||
                            CollaborationNewSpriteSupport.CanReviewUntrackedSprite(file, newSpriteMetadata))
                        {
                            mine.Add(new Change(file, "Untracked", false, false));
                            dirtyPaths.Add(file);
                        }
                        else
                            untrackedPaths.Add(file);
                        continue;
                    }

                    if (xy != "??" && !xy.Contains('U') && xy != "AA" && xy != "DD" &&
                        IsTextPreviewPath(file) &&
                        meaningfulSuccess && !meaningfulPaths.Contains(file))
                        continue;

                    string state = xy.IndexOf('D') >= 0 ? "Deleted" : "Modified";
                    mine.Add(new Change(file, state, false, false));
                    dirtyPaths.Add(file);
                }
            }
            else
            {
                try
                {
                    int managedCount = ProjectState.ReadManagedState(root).Count;
                    notice = "Initial snapshot pending: " + managedCount.ToString("N0") +
                        (managedCount == 1 ? " managed project file." : " managed project files.");
                }
                catch
                {
                    notice = "Initial snapshot pending. Export the open WIN to populate the Collaboration project.";
                }
            }
            CollaborationExportLog.Write("UI REVIEW workspace inspection " +
                inspectWatch.ElapsedMilliseconds + " ms");
            inspectWatch.Restart();
            var matchingAdditions = new HashSet<string>(StringComparer.Ordinal);
            var acceptance = up.Exit == 0 && hasHead && !headsMatch
                ? CollaborationIncomingAcceptance.Inspect(root, upstream) : null;
            if (acceptance != null)
            {
                CollaborationExportLog.Write("UI REVIEW acceptance inspection " +
                    inspectWatch.ElapsedMilliseconds + " ms");
                inspectWatch.Restart();
                var knownAccepted = acceptance.Known
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                mine.RemoveAll(change => knownAccepted.Contains(change.Path));
                dirtyPaths.ExceptWith(knownAccepted);
                var outstanding = Git(root, "diff", "--no-renames", "--name-only", "-z", "HEAD", "@{upstream}", "--");
                var outstandingPaths = new HashSet<string>(
                    outstanding.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries),
                    StringComparer.OrdinalIgnoreCase);
                var knownIntegrated = acceptance.Integrated
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var ahead = Git(root, "diff", "--ignore-space-at-eol", "--name-only", "-z", "@{upstream}...HEAD", "--");
                if (ahead.Exit == 0 && outstanding.Exit == 0)
                    foreach (string file in ahead.Output.Split('\0').Where(IsResourcePath))
                        if (!dirtyPaths.Contains(file) && outstandingPaths.Contains(file) &&
                            !knownIntegrated.Contains(file))
                            mine.Add(new Change(file, "Committed", false, false));

                if (includeReviewDetails)
                {
                    string commitRange = headState.Output.Trim() + ".." + upstreamRevision;
                    var commits = Git(root, "log", "--no-merges", "--no-show-signature",
                        "--format=%h%x09%an%x09%ae%x09%cn%x09%ce%x09%P%x09%s%x09%b%x00",
                        commitRange, "-n", "80");
                    if (commits.Exit == 0)
                        foreach (string item in commits.Output.Split('\0'))
                        {
                            string record = item.TrimStart('\r', '\n');
                            string[] fields = record.Split('\t', 8);
                            if (fields.Length != 8 || fields[0].Length == 0)
                                continue;
                            bool bookkeeping = CollaborationIncomingCommitRejection.IsIncomingBookkeepingCommit(
                                fields[1], fields[2], fields[3], fields[4], fields[6], fields[5]);
                            incomingCommitList.Add(new CommitSummary(fields[0],
                                fields[6], fields[7].Trim(), bookkeeping));
                        }
                    if (incomingCommitList.Any(commit => !commit.IsBookkeeping))
                    {
                        var paths = Git(root, "log", "--no-merges", "--no-show-signature",
                            "--format=%x00%h", "--name-only", "--no-renames", "-z",
                            commitRange, "-n", "80");
                        if (paths.Exit == 0)
                        {
                            var byCommit = IncomingCommitSelection.ParsePaths(paths.Output);
                            for (int i = 0; i < incomingCommitList.Count; i++)
                                if (byCommit.TryGetValue(incomingCommitList[i].Id, out var changed))
                                    incomingCommitList[i] = incomingCommitList[i] with { Paths = changed };
                        }
                        else
                            CollaborationExportLog.Write("UI REVIEW incoming commit path inspection failed. Exit: " + paths.Exit);
                    }
                }

                var incomingApplicable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var modified = Git(root, "diff", "--diff-filter=AM", "--no-renames", "--name-only", "-z",
                    "HEAD...@{upstream}", "--");
                if (modified.Exit == 0)
                    foreach (string file in modified.Output.Split('\0').Where(IsResourcePath))
                        if (IsApplicableApplyPath(file) || IsCodeMetadataPath(file))
                            incomingApplicable.Add(file);

                var deletedRoomCode = Git(root, "diff", "--diff-filter=D", "--no-renames", "--name-only", "-z",
                    "HEAD...@{upstream}", "--", "rooms/");
                if (deletedRoomCode.Exit == 0)
                    foreach (string file in deletedRoomCode.Output.Split('\0').Where(ProjectState.IsRoomCodePath))
                        incomingApplicable.Add(file);

                var deletedScripts = Git(root, "diff", "--diff-filter=D", "--no-renames", "--name-only", "-z",
                    "HEAD...@{upstream}", "--", "scripts/");
                var deletedScriptPaths = deletedScripts.Exit == 0
                    ? deletedScripts.Output.Split('\0').Where(ProjectState.is_script_path).ToHashSet(StringComparer.Ordinal)
                    : new HashSet<string>(StringComparer.Ordinal);
                incomingApplicable.UnionWith(deletedScriptPaths);

                if (includeReviewDetails)
                {
                    var roomGridDiff = Git(root, "diff", "--no-ext-diff", "--no-color",
                        "--unified=0", "HEAD...@{upstream}", "--", "rooms/");
                    if (roomGridDiff.Exit == 0)
                        gridOnlyRoomPaths = CollaborationExporterMetadata.FindGridOnlyRoomPaths(roomGridDiff.Output);
                }

                string[] untrackedCode = mine.Where(change => change.Status == "Untracked" &&
                    incomingApplicable.Contains(change.Path) && outstandingPaths.Contains(change.Path) &&
                    ProjectState.IsNewGmlResourcePath(change.Path))
                    .Select(change => change.Path).ToArray();
                if (untrackedCode.Length != 0 && outstanding.Exit == 0)
                {
                    var additions = Git(root, "diff", "--diff-filter=A", "--name-only", "--no-renames", "-z",
                        "HEAD...@{upstream}", "--");
                    if (additions.Exit == 0)
                    {
                        var added = additions.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                            .ToHashSet(StringComparer.Ordinal);
                        string[] candidates = untrackedCode.Where(added.Contains).ToArray();
                        matchingAdditions = CollaborationIncomingAcceptance.MatchingIncomingAdditions(root,
                            CollaborationIncomingAcceptance.ReadTree(root, headState.Output.Trim(), candidates),
                            CollaborationIncomingAcceptance.ReadTree(root, upstreamRevision, candidates), candidates);
                    }
                }
                var minePaths = mine.Select(change => change.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var behind = Git(root, "diff", "--no-renames", "--ignore-space-at-eol", "--name-only", "-z", "HEAD...@{upstream}", "--");
                if (behind.Exit == 0 && outstanding.Exit == 0)
                    foreach (string file in behind.Output.Split('\0').Where(IsResourcePath))
                    {
                        if (!outstandingPaths.Contains(file))
                            continue;
                        bool conflictRisk = !matchingAdditions.Contains(file) &&
                            (dirtyPaths.Contains(file) || minePaths.Contains(file));
                        incoming.Add(new Change(file, deletedScriptPaths.Contains(file) ? "Deleted" : "Incoming", true, conflictRisk,
                            incomingApplicable.Contains(file)));
                    }
                else
                    notice = "The current branch and upstream have no common base, or cannot be compared.";
            }
            string[] acceptedPaths = acceptance != null
                ? acceptance.Active
                : Array.Empty<string>();
            var acceptedSet = acceptedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            mine.RemoveAll(change => acceptedSet.Contains(change.Path));
            var resolvedSet = acceptance != null
                ? acceptance.Resolved
                    .ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            incoming.RemoveAll(change => resolvedSet.Contains(change.Path));
            if (acceptance != null)
            {
                var kept = acceptance.Kept
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                incoming.RemoveAll(change => kept.Contains(change.Path));
            }
            if (headsMatch)
            {
                var revisions = Git(root, "rev-parse", "HEAD", "@{upstream}");
                string[] verified = revisions.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (revisions.Exit != 0 || verified.Length != 2 ||
                    verified.Any(revision => !string.Equals(revision.Trim(), upstreamRevision,
                        StringComparison.OrdinalIgnoreCase)))
                    return Inspect(path, allowMatchingHeadsFastPath: false, includeReviewDetails: includeReviewDetails, readOnly: readOnly);
            }
            CollaborationExportLog.Write("UI REVIEW incoming comparison " +
                inspectWatch.ElapsedMilliseconds + " ms");
            inspectWatch.Restart();
            var rejectedIncoming = up.Exit == 0 && hasHead && !headsMatch
                ? CollaborationIncomingCommitRejection.Active(root, upstream)
                : Array.Empty<CollaborationIncomingCommitRejection.Rejected>();
            var rejectedPaths = rejectedIncoming.SelectMany(entry => entry.Paths)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rejectedCommits = rejectedIncoming.Where(entry => !entry.ResourceScoped)
                .Select(entry => entry.Commit)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            incoming.RemoveAll(change => rejectedPaths.Contains(change.Path));
            var matchingPending = incoming.Where(change => matchingAdditions.Contains(change.Path))
                .Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
            mine.RemoveAll(change => change.Status == "Untracked" && matchingPending.Contains(change.Path));
            var localBundles = CollaborationCustomBundles.ReadLocal(root);
            var incomingBundles = hasHead && up.Exit == 0 && !headsMatch ? CollaborationCustomBundles.ReadRevision(root, upstreamRevision) : Array.Empty<CollaborationCustomBundles.Definition>();
            var localRenames = ReviewRenames(mine, root, null);
            var incomingRenames = ReviewRenames(incoming, root, upstreamRevision);
            IReadOnlyDictionary<string, CollaborationMineHidden.Hidden> hiddenMine =
                new Dictionary<string, CollaborationMineHidden.Hidden>(StringComparer.OrdinalIgnoreCase);
            if (includeReviewDetails)
            {
                var mineMap = mine.ToDictionary(c => c.Path, StringComparer.OrdinalIgnoreCase);
                var mineGroups = CollaborationCustomBundles.Group(mineMap.Keys, localBundles, localRenames)
                    .Select(group => new CollaborationMineHidden.Resource(group.Key, group.Paths
                        .Select(path => (path, mineMap[path].Status)).ToArray())).ToArray();
                hiddenMine = CollaborationMineHidden.sync(root, mineGroups, persist: !readOnly);
            }
            incomingCommitList.RemoveAll(commit =>
                rejectedCommits.Any(id => id.StartsWith(commit.Id, StringComparison.OrdinalIgnoreCase)));
            CollaborationExportLog.Write("UI REVIEW hidden and rejected changes " +
                inspectWatch.ElapsedMilliseconds + " ms");
            return new Snapshot(root, string.IsNullOrEmpty(branch) ? "(detached HEAD)" : branch, upstream,
                mine.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList(),
                incoming.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList(),
                incomingCommitList, notice, hasHead, aheadCommits, repositoryUrl, upstreamRevision,
                untrackedPaths, gridOnlyRoomPaths, hiddenMine)
            { RejectedIncoming = rejectedIncoming, HeadRevision = hasHead ? headState.Output.Trim() : null, LocalBundles = localBundles, IncomingBundles = incomingBundles,
                LocalRenames = localRenames, IncomingRenames = incomingRenames };
        }

        private static AssetRename.Target[] ReviewRenames(IEnumerable<Change> changes, string root, string revision)
        {
            if (!changes.Any(change => BridgeResourceBundleApply.IsRenameManifestPath(change.Path) && change.Status != "Deleted"))
                return Array.Empty<AssetRename.Target>();
            try
            {
                return RenameManifest.ReadForPublication(BridgeResourceBundleApply.ReadRenameManifest(root, revision));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                CollaborationExportLog.Write("Could not group resource renames: " + ex);
                return Array.Empty<AssetRename.Target>();
            }
        }

        private static string RepositoryDisplayName(string url)
        {
            string value = (url ?? string.Empty).Trim().TrimEnd('/');
            if (value.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(0, value.Length - 4);
            int colon = value.IndexOf(':');
            if (value.StartsWith("git@", StringComparison.OrdinalIgnoreCase) && colon >= 0)
                value = value.Substring(colon + 1);
            else if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
                value = uri.AbsolutePath.Trim('/');
            value = value.Replace('\\', '/');
            string[] parts = value.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2
                ? parts[^2] + "/" + parts[^1]
                : parts.Length == 1 ? parts[0] : "Connected";
        }


        private static bool IsApplicableGmlPath(string path) =>
            !string.IsNullOrWhiteSpace(path) &&
            path.EndsWith(".gml", StringComparison.OrdinalIgnoreCase) &&
            (path.StartsWith("scripts/", StringComparison.Ordinal) ||
             path.StartsWith("objects/", StringComparison.Ordinal));

        private static bool IsApplicableApplyPath(string path) =>
            IsApplicableGmlPath(path) || BridgeResourceBundleApply.IsApplicableResourcePath(path) ||
            CollaborationCustomBundles.IsDefinitionPath(path) || BridgeResourceBundleApply.IsRenameManifestPath(path);


        private static bool IsCodePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            string extension = Path.GetExtension(path);
            return extension.Equals(".gml", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".vsh", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".fsh", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsTextPreviewPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            string extension = Path.GetExtension(path);
            return IsCodePath(path) ||
                   extension.Equals(".yy", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".yyp", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".xml", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".ini", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".cfg", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".csv", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".resource_order", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsResourcePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            string p = path.Replace('\\', '/');
            return !p.StartsWith("../", StringComparison.Ordinal) &&
                ProjectState.IsReviewablePath(p);
        }

        private static GitProcess.Result Git(string workingDirectory, params string[] args) =>
            GitCore(workingDirectory, false, args);

        private static GitProcess.Result GitWithCredentialUi(string workingDirectory, params string[] args) =>
            GitCore(workingDirectory, true, args);

        private static GitProcess.Result GitCore(string workingDirectory, bool allowCredentialUi,
            params string[] args)
        {
            using var proc = GitProcess.Create(workingDirectory);
            proc.StartInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            if (!allowCredentialUi)
                proc.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            proc.StartInfo.ArgumentList.Add("--literal-pathspecs");
            proc.StartInfo.ArgumentList.Add("-c");
            proc.StartInfo.ArgumentList.Add("core.quotepath=false");
            proc.StartInfo.ArgumentList.Add("-c");
            proc.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (string arg in args)
                proc.StartInfo.ArgumentList.Add(arg);
            int timeout = allowCredentialUi && args.Contains("fetch") ? 300000 :
                args.Contains("fetch") ? 30000 : 10000;
            return GitProcess.Run(proc, timeout, "Could not start Git.", () => "Git operation timed out.");
        }
    }
}
