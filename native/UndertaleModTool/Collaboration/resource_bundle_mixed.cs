using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;

namespace UndertaleModTool.Collaboration
{
    internal static partial class BridgeResourceBundleApply
    {
        internal static async Task<ApplyResult> ApplyMixedIncomingAsync(MainWindow main, string root,
            string upstreamRef, string remote, IReadOnlyList<string> bridgePaths, IReadOnlyList<string> codePaths,
            IReadOnlyList<string> acceptedPaths, string chapterDirectory,
            CollaborationMineAudit.Identity reviewedMine = null, IReadOnlyList<string> reviewedMinePaths = null,
            GmlIncomingReview.Review mergedReview = null, GmlIncomingReview.Item mergedItem = null,
            string mergedSource = null, bool explicitlyResolved = false,
            RoomMergeReview roomReview = null, IReadOnlyDictionary<string, CollaborationRoomMerge.Choice> roomChoices = null,
            IReadOnlyList<DataComparison.Bundle> reviewedDataFile = null, string reviewedProjection = null,
            CollaborationMineAudit.Identity reviewedConflict = null)
        {
            root = Prepare(main, root, acceptedPaths, out var data);
            bool fromDataFile = reviewedDataFile != null;
            bool fromIncoming = reviewedMine == null && !fromDataFile;
            if (fromDataFile && (reviewedMine != null || reviewedProjection == null || reviewedDataFile.Count == 0 ||
                reviewedDataFile.Any(item => !item.CanApply) || reviewedDataFile.Select(item => item.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != reviewedDataFile.Count))
                throw new InvalidDataException();
            if (!fromIncoming && !fromDataFile && (reviewedMinePaths == null || !acceptedPaths.All(path => reviewedMinePaths.Contains(path, StringComparer.Ordinal))))
                throw new InvalidDataException();
            if (codePaths == null || bridgePaths == null || (bridgePaths.Count == 0 && codePaths.Count == 0) ||
                !codePaths.All(path => acceptedPaths.Contains(path, StringComparer.Ordinal)) ||
                !bridgePaths.All(path => acceptedPaths.Contains(path, StringComparer.Ordinal)) ||
                acceptedPaths.Any(path => !bridgePaths.Contains(path, StringComparer.Ordinal) &&
                    !codePaths.Contains(path, StringComparer.Ordinal) &&
                    !IncomingFiles.IsSupportedPath(path) && !CollaborationCodeTooltips.IsResourcePath(path) &&
                    !CollaborationCustomBundles.IsDefinitionPath(path)))
                throw new InvalidOperationException("The selected incoming changes include unsupported files.");
            bool resolvedGml = mergedReview != null;
            bool resolvedRoom = roomReview != null;
            bool resolvedMerge = resolvedGml || resolvedRoom;
            if (resolvedGml && (!fromIncoming || mergedItem == null || main.IsSaving || bridgePaths.Count != 0 ||
                codePaths.Count != 1 || acceptedPaths.Count != 1 || codePaths[0] != mergedItem.Path ||
                acceptedPaths[0] != mergedItem.Path || remote != mergedReview.UpstreamCommit ||
                upstreamRef != mergedReview.Upstream))
                throw new InvalidDataException();
            if (resolvedRoom && (resolvedGml || !fromIncoming || main.IsSaving || !ReferenceEquals(data, roomReview.Data) ||
                (roomReview.WholeRoom ? roomChoices != null && roomChoices.Count != 0 : roomChoices == null) ||
                codePaths.Count != 0 || remote != roomReview.Remote || upstreamRef != roomReview.Upstream ||
                !bridgePaths.ToHashSet(StringComparer.Ordinal).SetEquals(roomReview.Paths) ||
                !acceptedPaths.ToHashSet(StringComparer.Ordinal).SetEquals(roomReview.Paths)))
                throw new InvalidDataException();
            if (reviewedConflict != null && (!fromIncoming || resolvedMerge || bridgePaths.Count != 0 ||
                !acceptedPaths.ToHashSet(StringComparer.Ordinal).SetEquals(codePaths) || reviewedConflict.Upstream != remote))
                throw new InvalidDataException();
            var resources = GetSelectedResources(bridgePaths);
            var rooms = resources.Where(r => r.Kind == ResourceKind.Room).ToArray();
            var media = resources.Where(r => r.Kind != ResourceKind.Room).ToArray();
            if (!fromIncoming && ((!fromDataFile && rooms.Length != 0) || acceptedPaths.Any(path => !bridgePaths.Contains(path, StringComparer.Ordinal) && !codePaths.Contains(path, StringComparer.Ordinal))))
                throw new InvalidOperationException("Select applicable resource bundles.");
            if (fromIncoming && git_commit(root, upstreamRef) != remote)
                throw new InvalidOperationException("Incoming changed during validation. Review the updated Repository changes before applying.");
            string head = git_commit(root, "HEAD");
            var reviewedHashes = fromDataFile ? reviewedDataFile.SelectMany(item => item.WorkspaceFiles)
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal) : null;
            if (fromDataFile && (!acceptedPaths.All(reviewedHashes.ContainsKey) ||
                rooms.Length != 0 && (rooms.Length != reviewedDataFile.Count || codePaths.Count != 0 || media.Length != 0)))
                throw new InvalidDataException();
            string scratch = CreateScratchRoot();
            bool locked = false;
            bool accepted = false;
            var baselineTransaction = resolvedMerge ? new ResourceTransaction() : null;
            List<Snapshot> mediaSnapshots = null;
            List<Snapshot> roomSnapshots = null;
            try
            {
                var prefixes = resources.Select(r => r.Prefix).ToArray();
                if (fromIncoming && !resolvedRoom)
                {
                    var beforeTree = CollaborationIncomingAcceptance.ReadTree(root, head, prefixes, recursive: true);
                    var afterTree = CollaborationIncomingAcceptance.ReadTree(root, remote, prefixes, recursive: true);
                    string Blob(Dictionary<string, CollaborationIncomingAcceptance.TreeEntry> tree, string path) =>
                        tree.TryGetValue(path, out var entry) ? entry.Blob : null;
                    var selected = bridgePaths.ToHashSet(StringComparer.Ordinal);
                    var allPaths = beforeTree.Keys.Union(afterTree.Keys, StringComparer.Ordinal).ToArray();
                    if (!selected.SetEquals(allPaths.Where(path => Blob(beforeTree, path) != Blob(afterTree, path))))
                        throw new InvalidOperationException("Your version of this resource conflicts with Incoming. Resolve the conflict first.");
                }
                void CheckWorkspace()
                {
                    check_owner(main, root, data);
                    if (!fromIncoming)
                    {
                        if (fromDataFile)
                            DataComparison.VerifyWorkspace(root, reviewedDataFile);
                        else if (CollaborationMineAudit.Capture(root, upstreamRef, reviewedMinePaths) != reviewedMine)
                            throw new InvalidOperationException("Mine changed since the last review. Refresh Collaboration first.");
                        if (mediaSnapshots != null)
                            RevalidateWorkspace(root, mediaSnapshots);
                        if (roomSnapshots != null)
                            RevalidateWorkspace(root, roomSnapshots);
                        return;
                    }
                    if (!ReferenceEquals(main.Data, data) || git_commit(root, upstreamRef) != remote || git_commit(root, "HEAD") != head)
                        throw new InvalidOperationException("Incoming changed during validation. Review the updated Repository changes before applying.");
                    if (reviewedConflict != null && CollaborationMineAudit.Capture(root, upstreamRef, acceptedPaths) != reviewedConflict)
                        throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
                    if (resolvedGml)
                        GmlWorkspaceApply.VerifyMergedReview(root, data, mergedReview, mergedItem);
                    if (resolvedRoom)
                    {
                        check_room_ws(roomReview, data: data);
                        return;
                    }
                    foreach (string[] batch in CollaborationIncomingAcceptance.Batches(prefixes))
                        if (!string.IsNullOrEmpty(RunGitText(root, new[] { "--literal-pathspecs", "status", "--porcelain=v1", "-z",
                            "--no-renames", "--untracked-files=all", "--" }.Concat(batch).ToArray())))
                            throw new InvalidOperationException("Your version of this resource conflicts with Incoming. Resolve the conflict first.");
                }
                locked = true;
                main.IsSaving = true;
                main.IsEnabled = false;
                CheckWorkspace();
                CollaborationRoomInstances.Change[] roomChanges = Array.Empty<CollaborationRoomInstances.Change>();
                Dictionary<string, byte[]> resolvedFiles = null;
                if (resolvedGml)
                    resolvedFiles = new Dictionary<string, byte[]> { [mergedItem.Path] = Encoding.UTF8.GetBytes(mergedSource) };
                if (resolvedRoom)
                {
                    roomChanges = roomReview.Items.Select(item =>
                    {
                        if (roomReview.WholeRoom)
                            return new CollaborationRoomInstances.Change(item.Mine.Snapshot, item.Incoming);
                        string prefix = "rooms/" + item.Base.Name + "/";
                        var localChoices = roomChoices.Where(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                        var merged = CollaborationRoomMerge.Preview(item.Base, item.Mine.Snapshot, item.Incoming, localChoices,
                            item.Mine.UnverifiedSources, allowUnusedChoices: true);
                        if (!merged.Clean)
                            throw new InvalidOperationException("Resolve all conflicts before applying.");
                        return new CollaborationRoomInstances.Change(item.Mine.Snapshot, merged.Merged);
                    }).ToArray();
                    resolvedFiles = roomReview.WholeRoom ? new Dictionary<string, byte[]>() :
                        make_room_files(roomReview, roomChanges.Select(change => change.After));
                    mediaSnapshots = new List<Snapshot>();
                }
                else if (fromIncoming)
                {
                    if (!resolvedMerge && reviewedConflict == null)
                        IncomingFiles.PreviewUnified(root, upstreamRef, remote, acceptedPaths, chapterDirectory);

                    var before = SnapshotGitResources(root, head, rooms, Path.Combine(scratch, "before"));
                    var after = SnapshotGitResources(root, remote, rooms, Path.Combine(scratch, "after"));
                    roomChanges = before.Zip(after, (a, b) => new CollaborationRoomInstances.Change(
                        CollaborationRoomInstances.Read(a.Root, a.Resource.Name, allowLegacy: true, allowMissing: true),
                        CollaborationRoomInstances.Read(b.Root, b.Resource.Name))).ToArray();
                    mediaSnapshots = SnapshotGitResources(root, remote, media, Path.Combine(scratch, "media"));
                }
                else
                {
                    mediaSnapshots = SnapshotWorkspaceResources(root, media, Path.Combine(scratch, "media"));
                    if (fromDataFile)
                    {
                        roomSnapshots = SnapshotWorkspaceResources(root, rooms, Path.Combine(scratch, "rooms"));
                        foreach (var item in mediaSnapshots.Concat(roomSnapshots))
                        {
                            var expected = reviewedDataFile.Single(bundle => bundle.Key + "/" == item.Resource.Prefix).WorkspaceFiles;
                            if (expected.Count != item.SourceHashes.Count || item.SourceHashes.Any(pair =>
                                !expected.TryGetValue(pair.Key, out string hash) || hash != pair.Value))
                                throw new InvalidOperationException("Refresh and retry.");
                        }
                        roomChanges = roomSnapshots.Select(item => new CollaborationRoomInstances.Change(
                            CollaborationRoomInstances.Read(reviewedProjection, item.Resource.Name, allowMissing: true),
                            CollaborationRoomInstances.Read(item.Root, item.Resource.Name))).ToArray();
                    }
                    else if (mediaSnapshots.SelectMany(item => item.SourceHashes.Keys).Any(path => !reviewedMinePaths.Contains(path, StringComparer.Ordinal)))
                        throw new InvalidOperationException("Mine changed since the last review. Refresh Collaboration first.");
                }
                CheckWorkspace();
                string winPath = main.FilePath;
                string originalFile = Path.Combine(scratch, "original.win");
                using (var output = File.Create(originalFile)) UndertaleIO.Write(output, data);
                UndertaleData copy;
                using (var input = File.OpenRead(originalFile)) copy = UndertaleIO.Read(input, (message, important) =>
                {
                    if (important) throw new InvalidDataException(message);
                });
                bool disposeCopy = true;
                try
                {
                    copy.ToolInfo.DecompilerSettings = data.ToolInfo.DecompilerSettings;
                    Mewsrc.remember_loaded_records(copy, data);
                    var transaction = new ResourceTransaction();
                    var labels = new List<string>();
                    int already = 0;
                    foreach (var snapshot in mediaSnapshots)
                    {
                        object changed = ApplyOne(copy, root, snapshot, false);
                        if (changed != null) labels.Add(snapshot.Resource.Label);
                        else already++;
                    }
                    if (resolvedRoom)
                        check_room_ws(roomReview, data: copy);
                    var reserved = CollaborationRoomInstances.ReserveNewRooms(copy, roomChanges, transaction);
                    GmlWorkspaceApply.ApplyResult codeResult = null;
                    if (codePaths.Count != 0)
                        codeResult = resolvedGml
                            ? await GmlWorkspaceApply.ApplyMergedAsync(copy, mergedReview, mergedItem, mergedSource, explicitlyResolved, transaction)
                            : fromIncoming
                                ? await GmlWorkspaceApply.ApplyIncomingAsync(copy, root, upstreamRef, remote, codePaths, transaction)
                                : await GmlWorkspaceApply.ApplyAsync(copy, root, codePaths, transaction, reviewedHashes);
                    CheckWorkspace();
                    var changedRooms = CollaborationRoomInstances.Apply(copy, root, roomChanges, transaction, resolvedRoom || fromDataFile, reserved);
                    labels.AddRange(changedRooms.Select(r => "Room " + r.Name.Content));
                    already += rooms.Length - changedRooms.Count;
                    Mewsrc.verify_protected_records(copy, retain_unmodified_stale: true);
                    transaction.Complete();
                    bool existingCodeOnly = fromIncoming && !resolvedMerge && reviewedConflict == null &&
                        media.Length == 0 && rooms.Length == 0 && codeResult != null &&
                        codeResult.Changes.All(change => !change.NewResource &&
                            !CollaborationCodeMetadataSync.IsCodeMetadataPath(change.Path));
                    UndertaleData verified;
                    if (existingCodeOnly)
                    {
                        verified = copy;
                        disposeCopy = false;
                    }
                    else
                    {
                        string verifiedFile = Path.Combine(scratch, "verified.win");
                        using (var output = File.Create(verifiedFile)) UndertaleIO.Write(output, copy);
                        using var input = File.OpenRead(verifiedFile);
                        verified = UndertaleIO.Read(input, (message, important) =>
                        {
                            if (important) throw new InvalidDataException(message);
                        });
                    }
                    CollaborationValidatedWinSwap.Session swap = null;
                    try
                    {
                        verified.ToolInfo.DecompilerSettings = data.ToolInfo.DecompilerSettings;
                        CollaborationRoomInstances.VerifyState(verified, roomChanges.Select(c => c.After), root);
                        if (!existingCodeOnly)
                            Mewsrc.remember_loaded_records(verified, copy);
                        if (codeResult != null)
                            CollaborationCodeMetadataSync.Verify(verified, codeResult.Changes);
                        if (codeResult != null && !existingCodeOnly)
                        {
                            var originalEntries = IncomingInventory.ByPath(copy);
                            var verifiedEntries = IncomingInventory.ByPath(verified);
                            var copyContext = new GlobalDecompileContext(copy);
                            var verifiedContext = new GlobalDecompileContext(verified);
                            var copyIndex = new Mewsrc.SourceIndex(copy);
                            var verifiedIndex = new Mewsrc.SourceIndex(verified);
                            foreach (string path in codePaths.Where(path => !CollaborationCodeMetadataSync.IsCodeMetadataPath(path)))
                            {
                                if (!originalEntries.TryGetValue(path, out var expected) ||
                                    !verifiedEntries.TryGetValue(path, out var actual))
                                    throw new InvalidDataException(path);
                                string beforeSource = new Underanalyzer.Decompiler.DecompileContext(copyContext, expected.Code, copy.ToolInfo.DecompilerSettings).DecompileToString();
                                string afterSource = new Underanalyzer.Decompiler.DecompileContext(verifiedContext, actual.Code, verified.ToolInfo.DecompilerSettings).DecompileToString();
                                Mewsrc.require_decompiled(beforeSource, expected.CodeName);
                                Mewsrc.require_decompiled(afterSource, actual.CodeName);
                                if (Mewsrc.ResolveDecompiled(expected.CodeName, beforeSource, copyIndex) !=
                                    Mewsrc.ResolveDecompiled(actual.CodeName, afterSource, verifiedIndex))
                                    throw new InvalidDataException(path);
                            }
                        }
                        CheckWorkspace();
                        void Install()
                        {
                            if (fromIncoming)
                            {
                                check_owner(main, root, data);
                                if (git_commit(root, upstreamRef) != remote || git_commit(root, "HEAD") != head)
                                    throw new InvalidOperationException("Incoming changed during validation. Review the updated Repository changes before applying.");
                                if (reviewedConflict != null && RunGitText(root, "branch", "--show-current").Trim() != reviewedConflict.Branch)
                                    throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
                                if (resolvedGml)
                                    GmlWorkspaceApply.VerifyMergedReview(root, data, mergedReview, mergedItem, checkWorkspace: false);
                                if (resolvedRoom)
                                    check_room_ws(roomReview, checkWorkspace: false, data: data);
                            }
                            else
                                CheckWorkspace();
                            main.IsEnabled = true;
                            main.IsSaving = false;
                            locked = false;
                            swap = CollaborationValidatedWinSwap.Begin(main, data, verified, labels.Count != 0 || (codeResult?.Applied ?? 0) != 0, winPath,
                                "The Collaboration apply target is not the currently loaded WIN.");
                            locked = true;
                            main.IsEnabled = false;
                            if (resolvedMerge)
                                (resolvedGml ? mergedItem.Bridge : roomReview.Bridge).Rebase(baselineTransaction);
                        }
                        if (resolvedMerge)
                            await Task.Run(() => IncomingFiles.accept_async(root, upstreamRef, remote, head, acceptedPaths,
                                () => main.Dispatcher.Invoke(CheckWorkspace), () => main.Dispatcher.InvokeAsync(Install).Task,
                                resolvedFiles));
                        else if (reviewedConflict != null)
                            await Task.Run(() => IncomingFiles.AcceptConflictsAsync(root, upstreamRef, remote, acceptedPaths,
                                () => main.Dispatcher.InvokeAsync(Install).Task, reviewedConflict.Head,
                                () => main.Dispatcher.Invoke(CheckWorkspace)));
                        else if (fromIncoming)
                            await Task.Run(() => IncomingFiles.AcceptUnifiedAsync(root, upstreamRef, remote, acceptedPaths,
                                chapterDirectory, () => main.Dispatcher.InvokeAsync(Install).Task));
                        else
                            Install();
                        accepted = true;
                        baselineTransaction?.Complete();
                        swap.Complete();
                        return new ApplyResult(labels.Count + (codeResult?.Applied ?? 0), already + (codeResult?.AlreadyApplied ?? 0), labels);
                    }
                    finally
                    {
                        if (swap != null) swap.Dispose();
                        else if (!ReferenceEquals(main.Data, verified)) verified.Dispose();
                    }
                }
                finally
                {
                    if (disposeCopy)
                        copy.Dispose();
                }
            }
            catch (Exception error)
            {
                Exception failure = !accepted && baselineTransaction != null ? baselineTransaction.Rollback(error) : error;
                if (accepted || failure is AggregateException)
                {
                    main.CanSave = false;
                    main.CanSafelySave = false;
                    if (main.Data != null)
                        main.Data.ToolInfo.rollback_failed = true;
                }
                if (!ReferenceEquals(error, failure))
                    throw failure;
                throw;
            }
            finally
            {
                if (locked)
                {
                    main.IsSaving = false;
                    main.IsEnabled = true;
                }
                del_dir(scratch);
            }
        }
    }
}
