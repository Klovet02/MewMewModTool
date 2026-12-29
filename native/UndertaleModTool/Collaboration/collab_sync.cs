using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UndertaleModLib;

namespace UndertaleModTool.Collaboration
{
    internal static class GameMakerBridgeCollaboration
    {
        internal sealed record SyncResult(bool FirstExport, IReadOnlyList<string> ChangedPaths);
        internal sealed record JoinResult(IReadOnlyList<string> RestoredFiles);
        internal const string JoinRollbackFailed = "MMMT.Collaboration.JoinRollbackFailed";
        private static readonly SemaphoreSlim ExportGate = new(1, 1);

        private sealed record RecoveryManifest(
            string SourcePath, string SourceFileSha256, string DataIdentitySha256);

        internal static int suppressBridgeSummary;
        private const string BridgeDirectoryName = ProjectState.BridgeDirectoryName;

        internal static async Task<SyncResult> SyncAsync(MainWindow main, string root,
            string requestedExporterVersion = null)
        {
            if (main == null)
                throw new ArgumentNullException(nameof(main));
            CollaborationExportLog.Write("START collaboration sync");
            root = RequireGitRoot(root);
            CollaborationExportLog.Write("VALIDATED git root");

            var requestedData = main.Data;
            string requestedWin = main.FilePath;
            await ExportGate.WaitAsync();
            bool locked = false;
            bool oldEnabled = main.IsEnabled;
            rename_plan renameProjection = null;
            RenameReversal renameReversal = null;
            string stage = "selecting the GameMaker exporter";
            void EnterStage(string next)
            {
                stage = next;
                CollaborationExportLog.Write("CHECK " + stage);
            }
            try
            {
                if (!PrivateConfiguration.PrivateMode)
                    throw new InvalidOperationException("Collaboration is disabled in this build.");
                if (requestedData == null || !ReferenceEquals(main.Data, requestedData) ||
                    !string.Equals(main.FilePath, requestedWin, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Wait for the .win to finish opening before exporting.");
                if (requestedData.IsYYC())
                    throw new InvalidOperationException("YYC code cannot be exported as an editable GameMaker project.");
                if (requestedData.UnsupportedBytecodeVersion || requestedData.ToolInfo.rollback_failed || main.Project != null || main.IsSaving || WinEditorSafety.has_pending_changes(main))
                    throw new InvalidOperationException("The Code Editor has uncompiled changes. Compile or discard them first.");
                Mewsrc.verify_legacy_recovery(requestedData);
                string configured = WinTracking.GetWorkspace(requestedWin);
                if (string.IsNullOrWhiteSpace(configured) || !File.Exists(requestedWin) ||
                    !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured)), root,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("This Collaboration workspace is not configured for the open WIN.");
                locked = true;
                main.IsSaving = true;
                main.IsEnabled = false;
                EnterStage("selecting the GameMaker exporter");
                int chapter = FeatherDialogueFaces.DetectGameMakerExporterChapter(main.Data);
                string version = ExporterSelection.ValidateForChapter(
                    requestedExporterVersion ?? ExporterSelection.Read(root, chapter), chapter);
                string exporter = find_exporter_path(version);
                CollaborationExportLog.Write("RESOLVED bridge exporter " + version);
                EnterStage("checking the existing bridge project and tracked room code");
                bool first = !IsBridgeProject(root);
                EnterStage("checking function-rename readiness");
                var data = main.Data;
                string winPath = main.FilePath;
                try
                {
                    RenameTracking.VerifyReady(data, winPath, root);
                }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
                {
                    throw new InvalidOperationException(
                        "Function renaming is incomplete. Collaboration export was stopped.", ex);
                }
                EnterStage("reading the function-rename journal");
                string functionRenameHash = null;
                string functionJournal = baseline_check.SafePath(root, ".mmmt/function-renames.json");
                if (File.Exists(functionJournal))
                {
                    string journalText = File.ReadAllText(functionJournal, Encoding.UTF8);
                    functionRenameHash = Convert.ToHexString(SHA256.HashData(
                        Encoding.UTF8.GetBytes(journalText)));
                }
                EnterStage("checking pending asset renames");
                AssetRename.Target[] projected = Array.Empty<AssetRename.Target>();
                var renames = first ? Array.Empty<AssetRename.Target>() :
                    AssetRenameTracking.Pending(data, winPath, root,
                        args => GitRequired(root, args), out projected);
                var effectiveRenames = RenameManifest.MergePending(projected, renames);
                EnterStage("validating renamed resource references");
                var renameSources = first ? null : rename_source_sync.Prepare(data, root, effectiveRenames, projected);
                EnterStage("reading Collaboration drafts");
                string[] groupedPaths = first ? Array.Empty<string>() :
                    CollaborationDraftStore.Read(root).SelectMany(draft => draft.Resources).ToArray();
                if (renames.Length > 0 && projected.Length > 0 && groupedPaths.Any(path => RenameManifest.IncludesPath(projected, path)))
                    throw new InvalidOperationException("Commit or remove the existing rename change group before exporting more renames.");
                EnterStage("inventorying loaded resources");
                var inventory = AssetRename.Inventory(data);
                EnterStage("checking missing tracked assets");
                var missing = first || renames.Length > 0
                    ? Array.Empty<AssetRename.Slot>()
                    : RenameReversal.MissingTracked(inventory,
                        args => GitRequired(root, args), groupedPaths);
                EnterStage("checking asset-rename reversals");
                var reverted = first || renames.Length > 0
                    ? Array.Empty<AssetRename.Target>()
                    : RenameReversal.Pending(inventory, root,
                        args => GitRequired(root, args));
                EnterStage("marking missing tracked assets for export");
                foreach (var slot in missing)
                {
                    stage = "marking " + slot.Kind + " resource #" + slot.Index + " for export";
                    switch (slot.Kind)
                    {
                        case AssetRename.Kind.Sprite:
                            main.Project?.MarkAssetForExport(data.Sprites[slot.Index]);
                            break;
                        case AssetRename.Kind.Sound:
                            main.Project?.MarkAssetForExport(data.Sounds[slot.Index]);
                            break;
                        case AssetRename.Kind.Shader:
                            main.Project?.MarkAssetForExport(data.Shaders[slot.Index]);
                            break;
                        case AssetRename.Kind.Object:
                            main.Project?.MarkAssetForExport(data.GameObjects[slot.Index]);
                            break;
                    }
                }
                foreach (var target in renames.Where(target => target.Kind == AssetRename.Kind.Object))
                    main.Project?.MarkAssetForExport(data.GameObjects[target.Index]);
                EnterStage("preparing the asset-rename recovery snapshot");
                renameReversal = RenameReversal.Capture(root, reverted,
                    args => GitRequired(root, args), groupedPaths);
                EnterStage("backing up renamed asset folders");
                using (var protection = RenameBackup.Capture(
                    root, renames, args => GitRequired(root, args), projected))
                {
                    EnterStage("protecting repository-recovered files");
                    using (var recovered = RepositoryRecoveredFiles.ProtectDuringExport(root))
                    {
                        EnterStage("running the GameMaker Bridge exporter");
                        if (first)
                            await ExportFirstAsync(main, root, exporter);
                        else
                        {
                            using var manifestScope = renameSources.prep_plan(root, groupedPaths);
                            using var sourceScope = renameSources.Begin();
                            await RunExporterAsync(main, root, exporter, functionRenameHash);
                        }
                        main.IsEnabled = false;
                        if (!ReferenceEquals(main.Data, requestedData) || main.FilePath != requestedWin ||
                            WinTracking.GetWorkspace(requestedWin) != configured)
                            throw new InvalidOperationException("The Collaboration apply target is not the currently loaded WIN.");
                    }
                    EnterStage("restoring protected asset sources");
                    protection?.RestoreMissingSources();
                    EnterStage("applying the asset-rename projection");
                    renameProjection = rename_plan.Apply(root, renames,
                        args => GitRequired(root, args), projected);
                    if (renames.Length == 0 && projected.Length > 0)
                    {
                        EnterStage("verifying previously projected asset renames");
                        if (!RenameManifest.ReadPending(root, args => GitRequired(root, args)).SequenceEqual(projected))
                            throw new InvalidOperationException("Pending resource renames changed during export: " + RenameManifest.Path);
                        RenameManifest.check_plan(root, projected, args => GitRequired(root, args));
                    }
                }
                EnterStage("validating the completed GameMaker Bridge project");
                ValidateCompletedBridge(root);
                renameSources?.check_plan(root);
                EnterStage("reconciling pending asset renames");
                renameReversal?.sync(args => GitRequired(root, args),
                    CollaborationDraftStore.Read(root).SelectMany(draft => draft.Resources));
                EnterStage("saving the selected exporter version");
                ExporterSelection.Save(root, version);
                CollaborationExportLog.Write("VALIDATED destination");
                EnterStage("verifying Collaboration Git rules");
                init_git_rules(root);
                CollaborationLocalProjectFiles.init_local_ignore(GetGitDirectory(root));
                CollaborationExportLog.Write("ENSURED git rules");

                EnterStage("checking the Collaboration repository baseline");
                if (!GitSuccess(root, "rev-parse", "--verify", "HEAD"))
                {
                    EnterStage("writing the initial managed file state");
                    ProjectState.WriteManagedState(root);
                    CollaborationExportLog.Write("WROTE managed state");
                }

                EnterStage("reconciling rejected Mine changes");
                if (!first)
                {
                    CollaborationMineRejection.sync_after_export(root);
                    renameSources?.check_plan(root);
                }
                EnterStage("reading project changes");
                var changedPaths = first ? Array.Empty<string>() : ReadWorkingTreeChanges(root);
                EnterStage("recording projected asset names");
                renameSources?.Complete();
                AssetRenameTracking.record_plan(data, winPath, root, effectiveRenames);
                EnterStage("finishing the export transaction");
                renameProjection?.Complete();
                renameReversal?.Complete();
                AssetCollections.apply_resource_renames(data,
                    effectiveRenames.Concat(renames.Where(target =>
                        RenameManifest.plan_source_name(target, projected) != target.From).Select(target =>
                            target with { From = RenameManifest.plan_source_name(target, projected) }))
                    .Select(target => (AssetRename.ResourceAt(data, target.Kind, target.Index), target.From, target.To)));
                return new SyncResult(first, changedPaths);
            }
            catch (Exception ex)
            {
                CollaborationExportLog.Write("FAILED during " + stage + Environment.NewLine + ex);
                ex.Data["MMMT.Collaboration.ExportStage"] = stage;
                var rollback = new ResourceTransaction();
                if (renameProjection != null)
                    rollback.Record(renameProjection.Rollback);
                if (renameReversal != null)
                    rollback.Record(renameReversal.Rollback);
                Exception failure = rollback.Rollback(ex);
                if (!ReferenceEquals(failure, ex))
                {
                    CollaborationExportLog.Write(failure.ToString());
                    throw failure;
                }
                throw;
            }
            finally
            {
                if (locked)
                {
                    main.IsSaving = false;
                    main.IsEnabled = oldEnabled;
                }
                ExportGate.Release();
            }
        }

        internal static async Task<JoinResult> JoinExistingAsync(MainWindow main, string root, string branch,
            string requestedExporterVersion = null)
        {
            if (main == null)
                throw new ArgumentNullException(nameof(main));
            if (string.IsNullOrWhiteSpace(branch))
                throw new InvalidOperationException("Repository branch is missing.");
            root = RequireGitRoot(root);
            if (GitSuccess(root, "rev-parse", "--verify", "HEAD"))
                throw new InvalidOperationException(
                    "This local Collaboration workspace already has commits and cannot use the first-join path.");
            ValidateJoinWorkspaceEmpty(root);

            var requestedData = main.Data;
            string requestedWin = main.FilePath;
            await ExportGate.WaitAsync();
            string scratch = null;
            bool checkoutAttempted = false;
            JoinTreeComparison verified = null;
            var rollback = new ResourceTransaction();
            try
            {
                if (!PrivateConfiguration.PrivateMode || requestedData == null ||
                    !ReferenceEquals(main.Data, requestedData) || main.FilePath != requestedWin ||
                    !File.Exists(requestedWin) || requestedData.IsYYC() ||
                    requestedData.UnsupportedBytecodeVersion || requestedData.ToolInfo.rollback_failed ||
                    main.IsSaving || main.has_uncompiled_code)
                    throw new InvalidDataException();
                Mewsrc.verify_legacy_recovery(requestedData);
                GitRequired(root, "check-ref-format", "refs/heads/" + branch);
                ValidateJoinWorkspaceEmpty(root);
                CollaborationExportLog.Write("START repository join " + branch);
                string remoteRef = "refs/remotes/origin/" + branch;
                GitRequired(root, "fetch", "--no-tags", "origin",
                    "refs/heads/" + branch + ":" + remoteRef);
                string remoteCommit = GitRequired(root, "rev-parse", "--verify", remoteRef).Trim();

                int chapter = FeatherDialogueFaces.DetectGameMakerExporterChapter(main.Data);
                string version = ExporterSelection.ValidateForChapter(
                    requestedExporterVersion ?? ExporterSelection.Read(root, chapter), chapter);
                string exporter = find_exporter_path(version);
                scratch = Path.Combine(Path.GetTempPath(),
                    "MMMT_Collaboration_Join_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(scratch);
                await RunExporterAsync(main, scratch, exporter);
                string[] candidates = Directory.EnumerateDirectories(scratch)
                    .Where(IsBridgeProject).ToArray();
                if (candidates.Length != 1)
                    throw new InvalidOperationException(
                        "The GameMaker Bridge did not produce exactly one project while verifying this Repository.");

                string candidate = candidates[0];
                ValidateCompletedBridge(candidate);
                init_git_rules(candidate);
                verified = VerifyProjectMatchesRemoteTree(root, candidate, remoteCommit);
                string[] missingPaths = verified.MissingPaths;
                if (missingPaths.Length > 0)
                    CollaborationExportLog.Write("JOIN repository will restore " +
                        missingPaths.Length + " missing exported file(s)");

                ValidateJoinWorkspaceEmpty(root);
                if (!ReferenceEquals(main.Data, requestedData) || main.FilePath != requestedWin ||
                    requestedData.ToolInfo.rollback_failed || main.IsSaving || main.has_uncompiled_code ||
                    GitSuccess(root, "rev-parse", "--verify", "HEAD"))
                    throw new InvalidDataException();
                RecordJoinState(rollback, root, branch, remoteCommit);
                checkoutAttempted = true;
                GitRequired(root, "checkout", "-b", branch, remoteCommit);
                GitRequired(root, "branch", "--set-upstream-to=origin/" + branch, branch);
                if (verified.TrackedProjectPaths.Length != 0)
                    GitRequired(root, new[] { "update-index", "--skip-worktree", "--" }
                        .Concat(verified.TrackedProjectPaths).ToArray());

                string sourceBridge = Path.Combine(candidate, BridgeDirectoryName);
                string destinationBridge = Path.Combine(root, BridgeDirectoryName);
                if (Directory.Exists(destinationBridge) || File.Exists(destinationBridge))
                    throw new InvalidOperationException(
                        "Local Bridge state appeared while joining the Repository.");
                CopyDirectory(sourceBridge, destinationBridge);
                CollaborationLocalProjectFiles.InstallAfterCheckout(
                    candidate, root, GetGitDirectory(root), verified.TrackedProjectPaths);
                ValidateCompletedBridge(root);

                var dirty = Git(root, "status", "--porcelain=v1", "--untracked-files=all");
                if (dirty.Exit != 0)
                    throw new InvalidOperationException(dirty.Error);
                if (!string.IsNullOrWhiteSpace(dirty.Output))
                    throw new InvalidOperationException(
                        "Repository checkout was not clean after joining. No changes were accepted.");

                foreach (string missingPath in missingPaths)
                {
                    string recovered = Path.Combine(root,
                        missingPath.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(recovered))
                        throw new InvalidOperationException(
                            "Git checkout did not restore repository file: " + missingPath);
                }
                RepositoryRecoveredFiles.RecordJoin(root, missingPaths);
                ExporterSelection.Save(root, version);
                CollaborationExportLog.Write("FINISHED repository join " + branch +
                    "; restored " + missingPaths.Length + " missing project file(s)");
                rollback.Complete();
                return new JoinResult(missingPaths);
            }
            catch (Exception error)
            {
                if (checkoutAttempted)
                {
                    Exception failure = RestoreEmptyJoinWorkspace(rollback, root, verified, error);
                    if (!ReferenceEquals(failure, error))
                    {
                        failure.Data[JoinRollbackFailed] = true;
                        CollaborationExportLog.Write(failure.ToString());
                        throw failure;
                    }
                }
                throw;
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(scratch))
                    del_join_scratch(scratch);
                ExportGate.Release();
            }
        }


        private static void ValidateJoinWorkspaceEmpty(string root)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(root))
            {
                if (Path.GetFileName(entry).Equals(".git", StringComparison.Ordinal) &&
                    Directory.Exists(entry) && (File.GetAttributes(entry) & FileAttributes.ReparsePoint) == 0)
                    continue;
                throw new InvalidOperationException(
                    "Joining an existing Repository requires an empty local folder.");
            }
        }


        private sealed record JoinTreeComparison(string[] MissingPaths, string[] TrackedProjectPaths,
            Dictionary<string, string> CheckoutFiles, string ObjectFormat);

        private static JoinTreeComparison VerifyProjectMatchesRemoteTree(string gitRoot,
            string candidateRoot, string remoteRef)
        {
            var tree = Git(gitRoot, "ls-tree", "-r", "-z", "--full-tree", remoteRef);
            if (tree.Exit != 0)
                throw new InvalidOperationException(tree.Error);

            var remote = new Dictionary<string, string>(StringComparer.Ordinal);
            var trackedProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var checkoutFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string record in tree.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                int tab = record.IndexOf('\t');
                if (tab <= 0)
                    throw new InvalidOperationException("Repository tree entry is malformed.");
                string[] metadata = record.Substring(0, tab).Split(' ',
                    StringSplitOptions.RemoveEmptyEntries);
                if (metadata.Length != 3 || metadata[1] != "blob" ||
                    (metadata[0] != "100644" && metadata[0] != "100755"))
                    throw new InvalidOperationException(
                        "Repository contains an unsupported non-file entry: " + record.Substring(tab + 1));
                string path = record.Substring(tab + 1);
                if (path.Contains('\\') || !checkoutFiles.TryAdd(path, metadata[2]))
                    throw new InvalidDataException(path);
                if (CollaborationLocalProjectFiles.IsLocalProjectFile(path))
                {
                    if (path.Contains('/') || !ProjectState.IsManagedProjectPath(path) ||
                        !trackedProjects.Add(path))
                        throw new InvalidOperationException(
                            "Repository contains an unsafe legacy GameMaker project path: " + path);
                    continue;
                }
                if (!ProjectState.IsManagedProjectPath(path) ||
                    !remote.TryAdd(path, metadata[2]))
                    throw new InvalidOperationException(
                        "Repository contains an unsafe or duplicate project path: " + path);
            }

            var local = CollaborationLocalProjectFiles.EnumerateComparableFiles(
                candidateRoot, ProjectState.IsManagedProjectPath, BridgeDirectoryName);
            string[] missing = remote.Keys.Except(local, StringComparer.Ordinal)
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
            string extra = local.Except(remote.Keys, StringComparer.Ordinal).FirstOrDefault();
            if (extra != null)
                throw new InvalidOperationException(
                    "This WIN does not match the Repository baseline. Extra local project file: " + extra);

            string objectFormat = GitRequired(gitRoot, "rev-parse", "--show-object-format").Trim();
            foreach (string path in local)
            {
                string absolute = baseline_check.SafePath(candidateRoot, path);
                string blob = GitBlobHash(absolute, objectFormat);
                if (!string.Equals(blob, remote[path], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "This WIN does not match the Repository baseline. Different project file: " + path +
                        ". Local content was not replaced.");
            }
            string bridge = baseline_check.SafePath(candidateRoot, BridgeDirectoryName);
            foreach (string file in Directory.EnumerateFiles(bridge, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(candidateRoot, file).Replace('\\', '/');
                if (!checkoutFiles.TryAdd(relative, GitBlobHash(baseline_check.SafePath(candidateRoot, relative), objectFormat)))
                    throw new InvalidDataException(relative);
            }
            return new JoinTreeComparison(missing, trackedProjects.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                checkoutFiles, objectFormat);
        }


        private static string GitBlobHash(string path, string objectFormat)
        {
            HashAlgorithmName algorithm = objectFormat.Equals("sha256", StringComparison.OrdinalIgnoreCase)
                ? HashAlgorithmName.SHA256 : objectFormat.Equals("sha1", StringComparison.OrdinalIgnoreCase)
                    ? HashAlgorithmName.SHA1 : throw new InvalidOperationException(
                        "Unsupported Git object format: " + objectFormat);
            using var hash = IncrementalHash.CreateHash(algorithm);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read);
            hash.AppendData(Encoding.ASCII.GetBytes("blob " + stream.Length + "\0"));
            byte[] buffer = new byte[1024 * 1024];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                hash.AppendData(buffer, 0, read);
            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }


        private static void RecordJoinState(ResourceTransaction rollback,
            string root, string branch, string remoteCommit)
        {
            string branchRef = "refs/heads/" + branch;
            if (JoinBranchExists(root, branchRef))
                throw new InvalidOperationException(
                    "This local Collaboration workspace already has commits and cannot use the first-join path.");
            if (GitRequired(root, "ls-files", "-z").Length != 0)
                throw new InvalidOperationException(
                    "Joining an existing Repository requires an empty local folder.");

            string originalHead = GitRequired(root, "symbolic-ref", "HEAD").Trim();
            string gitDirectory = GetGitDirectory(root);
            RecordJoinFile(rollback, Path.Combine(gitDirectory, "info", "exclude"));
            RecordJoinFile(rollback, Path.Combine(gitDirectory, "mmmt-collaboration", "recovered-files.json"));
            RecordJoinFile(rollback, Path.Combine(gitDirectory, "mmmt-collaboration", "exporter-version.txt"));
            RecordJoinConfig(rollback, root, "branch." + branch + ".remote");
            RecordJoinConfig(rollback, root, "branch." + branch + ".merge");
            rollback.Record(() =>
            {
                if (JoinBranchExists(root, branchRef))
                    GitRequired(root, "update-ref", "-d", branchRef, remoteCommit);
            });
            rollback.Record(() => GitRequired(root, "symbolic-ref", "HEAD", originalHead));
            rollback.Record(() => GitRequired(root, "read-tree", "--empty"));
        }

        private static bool JoinBranchExists(string root, string branchRef)
        {
            var result = Git(root, "show-ref", "--verify", "--quiet", branchRef);
            if (result.Exit == 0)
                return true;
            if (result.Exit == 1 && string.IsNullOrEmpty(result.Error))
                return false;
            throw new InvalidOperationException(result.Error);
        }

        private static void RecordJoinConfig(ResourceTransaction rollback, string root, string key)
        {
            var original = Git(root, "config", "--local", "-z", "--get-all", key);
            if (original.Exit != 0 && (original.Exit != 1 || !string.IsNullOrEmpty(original.Error)))
                throw new InvalidOperationException(original.Error);
            string[] values = original.Exit == 0
                ? original.Output.Split('\0').SkipLast(1).ToArray()
                : Array.Empty<string>();
            rollback.Record(() =>
            {
                var unset = Git(root, "config", "--local", "--unset-all", key);
                if (unset.Exit != 0 && (unset.Exit != 5 || !string.IsNullOrEmpty(unset.Error)))
                    throw new InvalidOperationException(unset.Error);
                foreach (string value in values)
                    GitRequired(root, "config", "--local", "--add", key, value);
            });
        }

        private static void RecordJoinFile(ResourceTransaction rollback, string path)
        {
            if (File.Exists(path))
            {
                byte[] original = File.ReadAllBytes(path);
                rollback.Record(() => AtomicFileWrite.Write(path, stream => stream.Write(original)));
            }
            else
            {
                rollback.Record(() =>
                {
                    if (Directory.Exists(Path.GetDirectoryName(path)))
                        File.Delete(path);
                });
            }
        }

        private static Exception RestoreEmptyJoinWorkspace(ResourceTransaction rollback,
            string root, JoinTreeComparison verified, Exception original)
        {
            rollback.Record(() =>
            {
                var failures = new List<Exception>();
                var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in verified.CheckoutFiles)
                {
                    try
                    {
                        string path = baseline_check.SafePath(root, pair.Key);
                        string directory = Path.GetDirectoryName(path);
                        while (!string.Equals(directory, root, StringComparison.OrdinalIgnoreCase))
                        {
                            directories.Add(directory);
                            directory = Path.GetDirectoryName(directory);
                        }
                        if (File.Exists(path))
                        {
                            if (GitBlobHash(path, verified.ObjectFormat) != pair.Value)
                                throw new InvalidDataException(path);
                            File.Delete(path);
                        }
                        else if (Directory.Exists(path))
                            throw new InvalidDataException(path);
                    }
                    catch (Exception error)
                    {
                        failures.Add(error);
                    }
                }
                foreach (string directory in directories.OrderByDescending(path => path.Length))
                {
                    try
                    {
                        if (Directory.Exists(directory) &&
                            !Directory.EnumerateFileSystemEntries(directory).Any())
                            Directory.Delete(directory);
                    }
                    catch (Exception error)
                    {
                        failures.Add(error);
                    }
                }
                try
                {
                    ValidateJoinWorkspaceEmpty(root);
                }
                catch (Exception error)
                {
                    failures.Add(error);
                }
                if (failures.Count != 0)
                    throw new AggregateException(failures);
            });
            return rollback.Rollback(original);
        }


        private static void del_join_scratch(string scratch)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(scratch) && Directory.Exists(scratch) &&
                    Path.GetFileName(scratch).StartsWith("MMMT_Collaboration_Join_", StringComparison.Ordinal))
                    Directory.Delete(scratch, true);
            }
            catch (Exception error)
            {
                CollaborationExportLog.Write(error.ToString());
            }
        }


        private static async Task ExportFirstAsync(MainWindow main, string root, string exporter)
        {
            ValidateFreshWorkspace(root);

            string scratch = Path.Combine(Path.GetTempPath(),
                "MMMT_Collaboration_Bridge_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            CollaborationExportLog.Write("CREATED scratch root");
            bool completed = false;
            bool installed = false;
            try
            {
                await RunExporterAsync(main, scratch, exporter);
                var candidates = Directory.EnumerateDirectories(scratch)
                    .Where(IsBridgeProject).ToArray();
                if (candidates.Length != 1)
                    throw new InvalidOperationException(
                        "The GameMaker Bridge did not produce exactly one completed project.");

                string project = candidates[0];
                CollaborationExportLog.Write("FOUND exported project");
                ValidateCompletedBridge(project);
                CollaborationExportLog.Write("VALIDATED exported project");
                completed = true;
                CollaborationExportLog.Write("START install");
                InstallProjectTree(project, root);
                CollaborationExportLog.Write("FINISHED install");
                installed = true;
            }
            finally
            {
                if (installed || !completed)
                    del_scratch_root(scratch);
            }
        }

        private static string FindRecoverableBridge(MainWindow main)
        {
            string sourcePath = main.FilePath;
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                return null;

            var data = main.Data;
            if (data == null)
                return null;

            string expectedPath = Path.GetFullPath(sourcePath);
            string expectedHash = ProjectState.HashFile(expectedPath);
            string expectedIdentity = GmlBaselineIdentity.Calculate(data, includeExtensions: true);
            string tempRoot = Path.GetTempPath();

            IEnumerable<string> scratchRoots;
            try
            {
                scratchRoots = Directory.EnumerateDirectories(
                        tempRoot, "MMMT_Collaboration_Bridge_*",
                        SearchOption.TopDirectoryOnly)
                    .OrderByDescending(Directory.GetLastWriteTimeUtc)
                    .Take(32)
                    .ToArray();
            }
            catch
            {
                return null;
            }

            foreach (string scratch in scratchRoots)
            {
                try
                {
                    if ((File.GetAttributes(scratch) &
                         FileAttributes.ReparsePoint) != 0)
                        continue;

                    foreach (string project in Directory.EnumerateDirectories(scratch))
                    {
                        if (!IsBridgeProject(project))
                            continue;

                        string manifestPath = Path.Combine(project,
                            BridgeDirectoryName, "manifest.json");
                        var manifest = JsonSerializer.Deserialize<RecoveryManifest>(
                            File.ReadAllText(manifestPath, Encoding.UTF8));
                        if (manifest == null ||
                            string.IsNullOrWhiteSpace(manifest.SourcePath) ||
                            string.IsNullOrWhiteSpace(manifest.SourceFileSha256) ||
                            string.IsNullOrWhiteSpace(manifest.DataIdentitySha256))
                            continue;

                        string manifestSource = Path.GetFullPath(
                            manifest.SourcePath);
                        if (!string.Equals(manifestSource, expectedPath,
                                StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(manifest.SourceFileSha256,
                                expectedHash, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(manifest.DataIdentitySha256,
                                expectedIdentity, StringComparison.OrdinalIgnoreCase))
                            continue;

                        ValidateCompletedBridge(project);
                        return project;
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        private static void del_scratch_root(string scratch)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(scratch) &&
                    Directory.Exists(scratch) &&
                    Path.GetFileName(scratch).StartsWith(
                        "MMMT_Collaboration_Bridge_",
                        StringComparison.Ordinal))
                    Directory.Delete(scratch, true);
            }
            catch
            {
            }
        }

        internal static string CreateComparisonScratch()
        {
            string scratch = Path.Combine(Path.GetTempPath(),
                "MMMT_Collaboration_Compare_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            return scratch;
        }

        internal static void DeleteComparisonScratch(string scratch)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(scratch))
                    return;
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(scratch));
                if (Directory.Exists(full) &&
                    string.Equals(Path.GetDirectoryName(full), Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(full).StartsWith("MMMT_Collaboration_Compare_", StringComparison.Ordinal) &&
                    (File.GetAttributes(full) & FileAttributes.ReparsePoint) == 0)
                    Directory.Delete(full, true);
            }
            catch (Exception error)
            {
                CollaborationExportLog.Write(error.ToString());
            }
        }

        internal static async Task<(string Root, IReadOnlyDictionary<string, string> BinaryHashes)> ProjectForComparisonAsync(MainWindow main,
            string root, string scratch, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            root = RequireGitRoot(root);
            var data = main.Data;
            string sourcePath = main.FilePath;
            win_owner.check_owner(main, root, data);
            if (!PrivateConfiguration.PrivateMode || main.Project != null || main.IsSaving || data.IsYYC() ||
                data.UnsupportedBytecodeVersion || data.ToolInfo.rollback_failed || WinEditorSafety.has_pending_changes(main))
                throw new InvalidOperationException("Open a WIN file before applying Collaboration resources.");
            await ExportGate.WaitAsync(cancellationToken);
            bool locked = false;
            bool oldEnabled = main.IsEnabled;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(main.Data, data) || main.FilePath != sourcePath || main.IsSaving || WinEditorSafety.has_pending_changes(main))
                    throw new InvalidOperationException("The Collaboration apply target is not the currently loaded WIN.");
                win_owner.check_owner(main, root, data);
                Mewsrc.verify_legacy_recovery(data);
                if (!Directory.Exists(scratch) || Directory.EnumerateFileSystemEntries(scratch).Any() ||
                    (File.GetAttributes(scratch) & FileAttributes.ReparsePoint) != 0 ||
                    !string.Equals(Path.GetDirectoryName(Path.GetFullPath(scratch)), Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) ||
                    !Path.GetFileName(scratch).StartsWith("MMMT_Collaboration_Compare_", StringComparison.Ordinal))
                    throw new InvalidDataException(scratch);
                locked = true;
                main.IsSaving = true;
                main.IsEnabled = false;
                int chapter = FeatherDialogueFaces.DetectGameMakerExporterChapter(data);
                string version = ExporterSelection.ValidateForChapter(
                    ExporterSelection.Read(root, chapter), chapter);
                string exporter = find_exporter_path(version);
                bool separateRoomCode = ExporterSelection.UsesSeparateRoomCode(exporter, version);
                string seed = separateRoomCode || version is "2.7.0" or "2.7.1" or "Chapter 5"
                    ? await Task.Run(() => DataComparison.seed_plan(root, scratch, sourcePath, cancellationToken), cancellationToken)
                    : null;
                cancellationToken.ThrowIfCancellationRequested();
                if (seed != null)
                {
                    string manifestPath = Path.Combine(seed, BridgeDirectoryName, "manifest.json");
                    string previousManifest = File.ReadAllText(manifestPath);
                    await RunExporterAsync(main, seed, exporter);
                    main.IsEnabled = false;
                    cancellationToken.ThrowIfCancellationRequested();
                    ValidateCompletedBridge(seed);
                    if (separateRoomCode)
                        check_room_manifest(seed);
                    string updatedManifest = File.ReadAllText(manifestPath);
                    if (updatedManifest == previousManifest)
                        throw new InvalidOperationException("GameMaker Bridge export did not produce its manifest/baseline.");
                    using var doc = JsonDocument.Parse(updatedManifest);
                    bool skipped = doc.RootElement.GetProperty("Warnings").EnumerateArray().Any(
                        warning => warning.GetString().Contains(" skipped:", StringComparison.OrdinalIgnoreCase));
                    if (!skipped)
                    {
                        if (!ReferenceEquals(main.Data, data) || main.FilePath != sourcePath)
                            throw new InvalidOperationException("The Collaboration apply target is not the currently loaded WIN.");
                        var hashes = await Task.Run(() => DataComparison.read_binary_hashes(seed, cancellationToken), cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!ReferenceEquals(main.Data, data) || main.FilePath != sourcePath)
                            throw new InvalidOperationException("The Collaboration apply target is not the currently loaded WIN.");
                        return (seed, hashes);
                    }
                    Directory.Delete(seed, true);
                }
                cancellationToken.ThrowIfCancellationRequested();
                await RunExporterAsync(main, scratch, exporter);
                main.IsEnabled = false;
                cancellationToken.ThrowIfCancellationRequested();
                string[] candidates = Directory.EnumerateDirectories(scratch).Where(IsBridgeProject).ToArray();
                if (candidates.Length != 1)
                    throw new InvalidOperationException(
                        "The GameMaker Bridge did not produce exactly one project while verifying this Repository.");
                ValidateCompletedBridge(candidates[0]);
                if (separateRoomCode)
                    check_room_manifest(candidates[0]);
                if (!ReferenceEquals(main.Data, data) || main.FilePath != sourcePath)
                    throw new InvalidOperationException("The Collaboration apply target is not the currently loaded WIN.");
                return (candidates[0], null);
            }
            finally
            {
                if (locked)
                {
                    main.IsSaving = false;
                    main.IsEnabled = oldEnabled;
                }
                ExportGate.Release();
            }
        }

        private static async Task RunExporterAsync(MainWindow main, string outputFolder,
            string exporter, string functionRenameHash = null)
        {
            Mewsrc.verify_legacy_recovery(main.Data);
            string previous = Environment.GetEnvironmentVariable("MMMT_GM_BRIDGE_FOLDER");
            string previousRenameHash = Environment.GetEnvironmentVariable(
                "MMMT_GM_BRIDGE_FUNCTION_RENAME_SHA256");
            Interlocked.Increment(ref suppressBridgeSummary);
            try
            {
                Environment.SetEnvironmentVariable("MMMT_GM_BRIDGE_FOLDER", outputFolder);
                Environment.SetEnvironmentVariable("MMMT_GM_BRIDGE_FUNCTION_RENAME_SHA256", functionRenameHash);
                CollaborationExportLog.Write("START bridge script");
                await main.RunScript(exporter);
                CollaborationExportLog.Write("BRIDGE SCRIPT RETURNED");
                if (!main.ScriptExecutionSuccess)
                {
                    string type = string.IsNullOrWhiteSpace(main.ScriptErrorType)
                        ? "script error" : main.ScriptErrorType;
                    string message = string.IsNullOrWhiteSpace(main.ScriptErrorMessage)
                        ? "No script error message was provided." : main.ScriptErrorMessage;
                    throw new InvalidOperationException(
                        Path.GetFileNameWithoutExtension(exporter) + " did not complete successfully (" +
                        type + "):\n" + message);
                }
            }
            finally
            {
                Interlocked.Decrement(ref suppressBridgeSummary);
                Environment.SetEnvironmentVariable("MMMT_GM_BRIDGE_FOLDER", previous);
                Environment.SetEnvironmentVariable("MMMT_GM_BRIDGE_FUNCTION_RENAME_SHA256",
                    previousRenameHash);
            }
        }

        private static string find_exporter_path(string version)
        {
            string name = ExporterSelection.ScriptName(version);
            string path = ExporterSelection.find_installed_path(version);
            if (path != null)
                return path;
            throw new FileNotFoundException(
                "GameMaker Bridge exporter " + version + " is not installed. " +
                "Install " + name + " in Scripts\\Technical Scripts, " +
                "MMMT will not silently substitute another exporter version.",
                name);
        }

        private static void ValidateFreshWorkspace(string root)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(root))
            {
                string name = Path.GetFileName(entry);
                if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(".gitignore", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(".gitattributes", StringComparison.OrdinalIgnoreCase))
                    continue;
                throw new InvalidOperationException(
                    "A first collaboration export requires an otherwise empty Git repository. " +
                    "Unexpected entry: " + name);
            }
        }

        private static void InstallProjectTree(string sourceRoot, string destinationRoot)
        {
            var transaction = new ResourceTransaction();
            string staging = Path.Combine(destinationRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            transaction.Record(() => Directory.Delete(staging, true));
            try
            {
                foreach (string source in Directory.EnumerateFileSystemEntries(sourceRoot))
                {
                    string name = Path.GetFileName(source);
                    string destination = Path.Combine(destinationRoot, name);
                    if (File.Exists(destination) || Directory.Exists(destination))
                        throw new IOException("Workspace entry appeared during first export: " + name);

                    if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException(
                            "Bridge export contains a symlink/reparse entry: " + name);

                    string staged = Path.Combine(staging, name);
                    if (Directory.Exists(source))
                    {
                        CopyDirectory(source, staged);
                        Directory.Move(staged, destination);
                        transaction.Record(() => Directory.Delete(destination, true));
                    }
                    else
                    {
                        File.Copy(source, staged, false);
                        File.Move(staged, destination);
                        transaction.Record(() => File.Delete(destination));
                    }
                }
                Directory.Delete(staging);
                transaction.Complete();
            }
            catch (Exception error)
            {
                Exception failure = transaction.Rollback(error);
                if (!ReferenceEquals(failure, error))
                    throw failure;
                throw;
            }
        }

        private static void CopyDirectory(string source, string destination)
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Symlinked Bridge directory is unsafe.");
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.EnumerateFiles(source))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Symlinked Bridge file is unsafe.");
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), false);
            }
            foreach (string directory in Directory.EnumerateDirectories(source))
                CopyDirectory(directory,
                    Path.Combine(destination, Path.GetFileName(directory)));
        }

        internal static bool HasPendingInitialSnapshot(string root) =>
            IsBridgeProject(root) &&
            WorkspaceSetup.IsExactGitRoot(root) &&
            !WorkspaceSetup.HasHead(root);

        private static bool IsBridgeProject(string root)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                return false;
            string bridge = Path.Combine(root, BridgeDirectoryName);
            return File.Exists(Path.Combine(bridge, "manifest.json")) &&
                   Directory.Exists(Path.Combine(bridge, "baseline")) &&
                   !File.Exists(Path.Combine(bridge, "EXPORT_INCOMPLETE.txt"));
        }

        private static void check_room_manifest(string root)
        {
            string path = baseline_check.SafePath(root, BridgeDirectoryName + "/manifest.json");
            using var manifest = JsonDocument.Parse(File.ReadAllText(path));
            if (manifest.RootElement.GetProperty("Version").GetInt32() != 14)
                throw new InvalidDataException(path);
        }

        private static void ValidateCompletedBridge(string root)
        {
            string bridge = baseline_check.SafePath(root, BridgeDirectoryName);
            if (!File.Exists(baseline_check.SafePath(bridge, "manifest.json")) ||
                !Directory.Exists(baseline_check.SafePath(bridge, "baseline")))
                throw new InvalidOperationException(
                    "GameMaker Bridge export did not produce its manifest/baseline.");
            if (File.Exists(baseline_check.SafePath(bridge, "EXPORT_INCOMPLETE.txt")))
                throw new InvalidOperationException(
                    "GameMaker Bridge left EXPORT_INCOMPLETE.txt. " +
                    "The collaboration project was not accepted.");
            check_room_manifest(root);
        }

        internal static bool BeforeScriptMessage(string message)
        {
            return Volatile.Read(ref suppressBridgeSummary) == 0 ||
                string.IsNullOrEmpty(message) ||
                (!message.StartsWith("GameMaker export complete.",
                    StringComparison.Ordinal) &&
                 !message.StartsWith("Export complete.",
                    StringComparison.Ordinal) &&
                 !string.Equals(message, "The project was exported.", StringComparison.Ordinal));
        }
        private static void init_git_rules(string root)
        {
            string ignore = baseline_check.SafePath(root, ".gitignore");
            string ignoreText = File.Exists(ignore)
                ? File.ReadAllText(ignore, Encoding.UTF8).Replace("\r\n", "\n")
                : "";
            if (!ignoreText.Split('\n').Any(line =>
                    line.Trim().Equals(".mmmt-bridge/", StringComparison.Ordinal)))
            {
                if (ignoreText.Length > 0 && !ignoreText.EndsWith("\n", StringComparison.Ordinal))
                    ignoreText += "\n";
                ignoreText += ".mmmt-bridge/\n";
                AtomicFileWrite.WriteText(ignore, ignoreText, new UTF8Encoding(false));
            }

            string attributes = baseline_check.SafePath(root, ".gitattributes");
            string required =
                "*.gml -text\n" +
                "*.yy -text\n" +
                "*.yyp -text\n" +
                "*.vsh -text\n" +
                "*.fsh -text\n" +
                "*.resource_order -text\n";
            if (!File.Exists(attributes))
                AtomicFileWrite.WriteText(attributes, required, new UTF8Encoding(false));
            else
            {
                string existing = File.ReadAllText(attributes, Encoding.UTF8)
                    .Replace("\r\n", "\n");
                var lines = new HashSet<string>(existing.Split('\n'),
                    StringComparer.Ordinal);
                var missing = required.Split('\n')
                    .Where(line => line.Length > 0 && !lines.Contains(line)).ToArray();
                if (missing.Length > 0)
                {
                    if (existing.Length > 0 && !existing.EndsWith("\n", StringComparison.Ordinal))
                        existing += "\n";
                    existing += string.Join("\n", missing) + "\n";
                    AtomicFileWrite.WriteText(attributes, existing, new UTF8Encoding(false));
                }
            }
        }

        private static string[] ReadWorkingTreeChanges(string root)
        {
            var result = Git(root, "status", "--porcelain=v1", "-z",
                "--untracked-files=all");
            if (result.Exit != 0)
                throw new InvalidOperationException(result.Error);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var chunks = result.Output.Split('\0');
            for (int i = 0; i < chunks.Length; i++)
            {
                string item = chunks[i];
                if (item.Length < 4 || item[2] != ' ')
                    continue;
                string xy = item.Substring(0, 2);
                string path = item.Substring(3).Replace('\\', '/');
                if (xy.Contains('R') || xy.Contains('C'))
                {
                    if (i + 1 < chunks.Length)
                        i++;
                }
                if (ProjectState.IsReviewablePath(path))
                    paths.Add(path);
            }
            return paths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal static string GetGitDirectory(string root) =>
            GitRequired(root, "rev-parse", "--absolute-git-dir").Trim();

        private static string RequireGitRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                throw new InvalidOperationException("Choose an existing Git workspace.");
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Symlinked Git workspace root is unsafe.");
            string actual = GitRequired(root, "rev-parse", "--show-toplevel").Trim();
            actual = Path.GetFullPath(actual).TrimEnd(Path.DirectorySeparatorChar);
            if (!string.Equals(root, actual, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose the Git repository root.");
            return root;
        }

        private static bool GitSuccess(string root, params string[] args) =>
            Git(root, args).Exit == 0;

        private static string GitRequired(string root, params string[] args)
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
            process.StartInfo.ArgumentList.Add("--literal-pathspecs");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=false");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);
            int timeout = 30000;
            return GitProcess.Run(process, timeout, "Git executable unavailable.", () => "Git operation timed out.");
        }
    }
}
