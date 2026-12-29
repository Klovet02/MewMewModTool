using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static partial class AssetCollections
{
    private static Dictionary<string, IEnumerable> GetSharedFolderCategorySources(
        AssetCollectionTreeState state)
    {
        var sources = new Dictionary<string, IEnumerable>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in AssetBrowserOtherSection.sections(state.Root))
        {
            if (section is not UndertaleModTool.ResourceListTreeViewItem)
                continue;
            string category = GetResourceSectionName(section)?.Trim();
            if (string.IsNullOrWhiteSpace(category) || sources.ContainsKey(category))
                continue;
            IEnumerable source = state.NativeCategoryViews.TryGetValue(section, out var projected)
                ? projected.OriginalSourceCollection
                : (section.ItemsSource as System.ComponentModel.ICollectionView)?.SourceCollection as IEnumerable;
            if (source != null)
                sources.Add(category, source);
        }
        return sources;
    }

    private static asset_folders.Plan make_folder_plan(
        AssetCollectionTreeState state)
    {
        var sources = GetSharedFolderCategorySources(state);
        var lookup = AssetCollectionStore.make_lookup(state.Data, StoreServices);
        state.NativeCategoryCache.Clear();
        return asset_folders.make(sources.Keys, state.Document.Collections,
            (category, entry) =>
            {
                if (!sources.TryGetValue(category, out IEnumerable source))
                    return false;
                object resource = AssetCollectionStore.find_entry(lookup, entry);
                return resource is UndertaleNamedResource &&
                    state.NativeCategoryCache.Contains(category, source, source, resource);
            });
    }

    internal static void repair_folder_renames(UndertaleData data, string winPath,
        string workspace, string manifest)
    {
        if (!ReferenceEquals(data, GetMainWindow()?.Data) || !can_sync_folders(winPath, workspace))
            return;
        if (!Collaboration.RenameManifest.already_applied(manifest,
            Collaboration.AssetRename.Inventory(data), out var targets))
            return;
        apply_resource_renames(data, targets.Select(target =>
            (Collaboration.AssetRename.ResourceAt(data, target.Kind, target.Index),
                target.From, target.To)), committedWorkspace: workspace);
    }

    internal static bool can_sync_folders(string winPath, string workspace)
    {
        if (!PrivateConfiguration.PrivateMode || !EnableNativeCategoryFolderPresentation || string.IsNullOrWhiteSpace(winPath) ||
            string.IsNullOrWhiteSpace(workspace) ||
            !string.Equals(winPath, GetOpenedGameFilePath(), StringComparison.OrdinalIgnoreCase) ||
            !Collaboration.WinTracking.AreNativeFoldersShared(winPath))
            return false;

        var state = GetActiveAssetCollectionState();
        if (state?.Document == null || state.Root == null ||
            !ReferenceEquals(state.Data, GetMainWindow()?.Data) ||
            !string.Equals(state.StoragePath, AssetCollectionStore.GetStoragePath(StoreServices),
                StringComparison.OrdinalIgnoreCase))
            return false;

        string expected = Collaboration.WinTracking.GetWorkspace(winPath);
        if (string.IsNullOrWhiteSpace(expected))
            return false;
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    private static void PublishSharedFolderChanges(AssetCollectionTreeState state, bool automatic = false)
    {
        string winPath = GetOpenedGameFilePath();
        string workspace = Collaboration.WinTracking.GetWorkspace(winPath);
        if (!ReferenceEquals(state, GetActiveAssetCollectionState()) ||
            !can_sync_folders(winPath, workspace))
            return;
        var expected = Collaboration.WinTracking.GetNativeFolderBaseline(winPath);
        if (FolderSync.HasChanged(expected, FolderSync.Capture(workspace)))
            throw new IOException("Shared folder layout changed. Review the incoming layout before sharing new folder changes.");
        if (automatic && !File.Exists(state.StoragePath))
            return;
        var localStamp = NativeAssetFolderPortableIO.Capture(state.StoragePath);
        if (!string.Equals(JsonSerializer.Serialize(AssetCollectionStore.Load(state.StoragePath, strict: true)),
                JsonSerializer.Serialize(state.Document), StringComparison.Ordinal))
            throw new IOException("Asset collection metadata changed after the import preview.");
        var sources = GetSharedFolderCategorySources(state);
        var lookup = AssetCollectionStore.make_lookup(state.Data, StoreServices);
        state.NativeCategoryCache.Clear();
        var previous = FolderSync.Read(workspace);
        if (NativeAssetFolderPortableLayout.has_missing_assigns(previous, sources.Keys,
            entry => AssetCollectionStore.find_entry(lookup, entry) is UndertaleNamedResource,
            (category, entry) => sources.TryGetValue(category, out IEnumerable source) &&
                AssetCollectionStore.find_entry(lookup, entry) is object resource &&
                state.NativeCategoryCache.Contains(category, source, source, resource)))
            throw new IOException("The team folder layout changed, but some assignments need review.");

        var layout = NativeAssetFolderPortableLayout.Export(make_folder_plan(state));
        if (!can_sync_folders(winPath, workspace) ||
            FolderSync.HasChanged(localStamp, NativeAssetFolderPortableIO.Capture(state.StoragePath)))
            throw new IOException("Asset collection metadata changed after the import preview.");
        FolderSync.Publish(workspace, layout, expected, out var current);
        Collaboration.WinTracking.MarkNativeFolderPublished(
            winPath, expected, current, workspace);
    }

    internal static bool ConfigureNativeFolderSharing(Window owner, bool shared)
    {
        if (!PrivateConfiguration.PrivateMode || !PrivateConfiguration.IsOsmo ||
            GetMainWindow() is not MainWindow main || main.IsSaving || main.has_uncompiled_code)
            return false;
        var state = GetActiveAssetCollectionState();
        string winPath = GetOpenedGameFilePath();
        if (state?.Document == null || state.Data == null ||
            string.IsNullOrWhiteSpace(winPath))
            return false;
        bool wasShared = Collaboration.WinTracking.AreNativeFoldersShared(
            winPath);
        bool enabledDuringThisAttempt = false;
        try
        {
            if (!shared)
            {
                Collaboration.WinTracking.SetNativeFolderSharing(
                    winPath, false);
                return true;
            }
            if (!EnableNativeCategoryFolderPresentation ||
                !Collaboration.WinTracking.IsEnabled(winPath))
                throw new InvalidOperationException(
                    "Enable native folders and Collaboration for this WIN first.");
            string workspace = Collaboration.WinTracking.GetWorkspace(winPath);
            var sharedStamp = FolderSync.Capture(workspace);
            var localStamp = NativeAssetFolderPortableIO.Capture(state.StoragePath);
            var reviewedDocument = state.Document;
            var reviewedData = state.Data;
            string reviewedLocal = JsonSerializer.Serialize(reviewedDocument);
            if (!string.Equals(reviewedLocal, JsonSerializer.Serialize(AssetCollectionStore.Load(state.StoragePath, strict: true)),
                    StringComparison.Ordinal))
                throw new IOException("Asset collection metadata changed after the import preview.");
            var previous = Collaboration.WinTracking.GetNativeFolderBaseline(winPath);
            var baseline = wasShared ? Collaboration.WinTracking
                .GetAcceptedNativeFolderLayout(winPath) : null;
            var incoming = FolderSync.Read(workspace);
            if (incoming != null && FolderSync.HasChanged(sharedStamp, FolderSync.CaptureMatchingLayout(workspace, incoming)))
                throw new IOException("The team folder layout changed during review. Reopen sharing to merge the latest version.");
            if (wasShared && previous?.Exists == true && incoming == null)
                throw new IOException("The shared folder-layout file is missing.");
            NativeAssetFolderPortableLayout.Preview preview = null;
            if (incoming != null)
            {
                var categoryResources = GetSharedFolderCategorySources(state);
                var categoryNames = categoryResources.Keys.ToArray();
                state.NativeCategoryCache.Clear();
                var lookup = AssetCollectionStore.make_lookup(state.Data, StoreServices);
                bool Exists(AssetCollectionStore.Entry entry) =>
                    AssetCollectionStore.find_entry(lookup, entry) is UndertaleNamedResource;
                bool IsMember(string category, AssetCollectionStore.Entry entry) =>
                    categoryResources.TryGetValue(category, out IEnumerable source) && source != null &&
                    AssetCollectionStore.find_entry(lookup, entry) is object resource &&
                    state.NativeCategoryCache.Contains(category, source, source, resource);

                preview = PrepareReviewedIncomingFolders(incoming, baseline,
                    reviewedDocument, categoryNames, Exists, IsMember);
                if (preview.HasUnresolvedConflicts)
                {
                    var conflicts = preview.Issues.Where(issue =>
                        issue.Kind == NativeAssetFolderPortableLayout.Problem.ConflictingAssignment).ToArray();
                    string examples = string.Join("\n", conflicts.Take(8).Select(issue =>
                        issue.Resource?.Name + ": " + issue.ExistingPath + " / " + issue.FolderPath));
                    var resolve = ShowMewMewDialog(owner,
                        conflicts.Length + " folder assignment conflicts were found.\n\n" +
                        examples + "\n\nYes: Keep the local assignments.\n" +
                        "No: Use the team assignments.\nCancel: Do not enable sharing.",
                        "Review folder conflicts", MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Warning);
                    if (resolve is not (MessageBoxResult.Yes or MessageBoxResult.No))
                        return false;
                    preview = PrepareReviewedIncomingFolders(incoming, baseline,
                        reviewedDocument, categoryNames, Exists, IsMember,
                        resolve == MessageBoxResult.Yes
                            ? NativeAssetFolderPortableLayout.ConflictMode.KeepLocal
                            : NativeAssetFolderPortableLayout.ConflictMode.UseImported);
                }
                if (preview.Issues.Any(issue => issue.Kind !=
                    NativeAssetFolderPortableLayout.Problem.ConflictingAssignment))
                {
                    int skipped = preview.Issues.Count(issue => issue.Kind !=
                        NativeAssetFolderPortableLayout.Problem.ConflictingAssignment);
                    ShowMewMewMessage(owner,
                        skipped + " incoming assignments cannot be resolved.\n" +
                        "Your local folders were not overwritten.",
                        "Review missing resources", MessageBoxImage.Warning);
                    return false;
                }
            }
            if (!EnableNativeCategoryFolderPresentation || main.IsSaving || main.has_uncompiled_code ||
                wasShared != Collaboration.WinTracking.AreNativeFoldersShared(winPath) ||
                (wasShared && FolderSync.HasChanged(previous, Collaboration.WinTracking.GetNativeFolderBaseline(winPath))) ||
                !ReferenceEquals(state.Data, reviewedData) ||
                !ReferenceEquals(state.Document, reviewedDocument) ||
                !ReferenceEquals(GetMainWindow()?.Data, reviewedData) ||
                !string.Equals(winPath, GetOpenedGameFilePath(), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(reviewedLocal, JsonSerializer.Serialize(state.Document), StringComparison.Ordinal) ||
                !string.Equals(workspace, Collaboration.WinTracking.GetWorkspace(winPath),
                    StringComparison.OrdinalIgnoreCase) ||
                FolderSync.HasChanged(localStamp,
                    NativeAssetFolderPortableIO.Capture(state.StoragePath)) ||
                FolderSync.HasChanged(sharedStamp,
                    FolderSync.Capture(workspace)))
                throw new IOException("The team folder layout changed during review. Reopen sharing to merge the latest version.");

            if (preview != null)
            {
                NativeAssetFolderPortableIO.CommitImport(state.StoragePath, preview,
                    localStamp, true, false);
                state.Document = preview.Candidate;
            }
            if (wasShared)
                Collaboration.WinTracking.MarkNativeFolderPublished(
                    winPath, previous, sharedStamp, workspace);
            else
            {
                Collaboration.WinTracking.SetNativeFolderSharing(
                    winPath, true, sharedStamp);
                enabledDuringThisAttempt = true;
            }
            if (preview != null)
                RefreshAssetCollectionTree(state);
            PublishSharedFolderChanges(state);
            return true;
        }
        catch (Exception ex)
        {
            if (enabledDuringThisAttempt && !wasShared)
                try
                {
                    Collaboration.WinTracking.SetNativeFolderSharing(
                        winPath, false);
                }
                catch (Exception rollbackError)
                {
                    error_log.Report(nameof(ConfigureNativeFolderSharing) + ": ", rollbackError, showInOutput: true);
                }
            ShowMewMewMessage(owner, ex.Message,
                "Folder sharing unavailable", MessageBoxImage.Warning);
            return false;
        }
    }


    internal static bool MergeIncomingNativeFolders(Window owner, string root,
        string upstream, IncomingFolders.Incoming reviewed,
        bool automatic = false)
    {
        var state = GetActiveAssetCollectionState();
        string winPath = GetOpenedGameFilePath();
        if (reviewed == null || state?.Document == null || state.Root == null ||
            GetMainWindow() is not MainWindow main || main.IsSaving || main.has_uncompiled_code ||
            !EnableNativeCategoryFolderPresentation ||
            !Collaboration.WinTracking.AreNativeFoldersShared(winPath))
        {
            if (!automatic)
                ShowMewMewMessage(owner,
                    "Open the correct data file with Shared native folders enabled before reviewing Incoming.",
                    "Incoming folder layout", MessageBoxImage.Warning);
            return false;
        }
        if (!can_sync_folders(winPath, root))
        {
            if (!automatic)
                ShowMewMewMessage(owner,
                    "The selected Collaboration repository belongs to a different data file.",
                    "Incoming folder layout", MessageBoxImage.Warning);
            return false;
        }
        try
        {
            var sources = GetSharedFolderCategorySources(state);
            var categories = sources.Keys.ToArray();
            state.NativeCategoryCache.Clear();
            var lookup = AssetCollectionStore.make_lookup(state.Data, StoreServices);
            bool Exists(AssetCollectionStore.Entry entry) =>
                AssetCollectionStore.find_entry(lookup, entry) is UndertaleNamedResource;
            bool IsMember(string category, AssetCollectionStore.Entry entry) =>
                sources.TryGetValue(category, out IEnumerable source) &&
                AssetCollectionStore.find_entry(lookup, entry) is object resource &&
                state.NativeCategoryCache.Contains(category, source, source, resource);

            if (Collaboration.WinTracking
                .LastIncomingNativeFolderCommit(winPath) == reviewed.RemoteCommit)
                return false;
            var localStamp = NativeAssetFolderPortableIO.Capture(state.StoragePath);
            var reviewedDocument = state.Document;
            var reviewedData = state.Data;
            string reviewedLocal = JsonSerializer.Serialize(reviewedDocument);
            if (!string.Equals(reviewedLocal, JsonSerializer.Serialize(AssetCollectionStore.Load(state.StoragePath, strict: true)),
                StringComparison.Ordinal) || FolderSync.HasChanged(localStamp, NativeAssetFolderPortableIO.Capture(state.StoragePath)))
                throw new IOException("Asset collection metadata changed after the import preview.");
            var preview = PrepareReviewedIncomingFolders(
                reviewed.Layout, reviewed.Baseline, reviewedDocument, categories, Exists, IsMember);
            if (automatic && preview.Issues.Count != 0)
                return false;
            if (preview.HasUnresolvedConflicts)
            {
                var conflicts = preview.Issues.Where(x =>
                    x.Kind == NativeAssetFolderPortableLayout.Problem.ConflictingAssignment).ToArray();
                string examples = string.Join("\n", conflicts.Take(8).Select(x =>
                    x.Resource?.Name + ": " + x.ExistingPath + " / " + x.FolderPath));
                var decision = ShowMewMewDialog(owner,
                    conflicts.Length + " folder assignments need a decision.\n\n" + examples +
                    "\n\nYes: Keep local locations.\nNo: Use incoming locations.\n" +
                    "Cancel: Do not merge.",
                    "Review incoming folder conflicts", MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Warning);
                if (decision is not (MessageBoxResult.Yes or MessageBoxResult.No))
                    return false;
                preview = PrepareReviewedIncomingFolders(
                    reviewed.Layout, reviewed.Baseline, reviewedDocument, categories, Exists, IsMember,
                    decision == MessageBoxResult.Yes
                        ? NativeAssetFolderPortableLayout.ConflictMode.KeepLocal
                        : NativeAssetFolderPortableLayout.ConflictMode.UseImported);
            }
            int unresolved = preview.Issues.Count(x =>
                x.Kind != NativeAssetFolderPortableLayout.Problem.ConflictingAssignment);
            if (unresolved > 0)
            {
                ShowMewMewMessage(owner,
                    unresolved + " incoming entries cannot be resolved in this data file. " +
                    "Your local folders were not overwritten.",
                    "Missing incoming resources", MessageBoxImage.Warning);
                return false;
            }

            var latest = IncomingFolders.Read(root, upstream, reviewed.LastAcceptedCommit,
                reviewed.RemoteCommit, reviewed.LocalCommit, reviewed.Branch);
            if (latest == null || latest.RemoteCommit != reviewed.RemoteCommit ||
                main.IsSaving || main.has_uncompiled_code ||
                Collaboration.WinTracking.LastIncomingNativeFolderCommit(winPath) != reviewed.LastAcceptedCommit ||
                !can_sync_folders(winPath, root) ||
                !ReferenceEquals(state, GetActiveAssetCollectionState()) ||
                !ReferenceEquals(state.Data, reviewedData) ||
                !ReferenceEquals(state.Document, reviewedDocument) ||
                !ReferenceEquals(GetMainWindow()?.Data, reviewedData) ||
                !string.Equals(winPath, GetOpenedGameFilePath(), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(reviewedLocal, JsonSerializer.Serialize(state.Document), StringComparison.Ordinal) ||
                FolderSync.HasChanged(localStamp,
                    NativeAssetFolderPortableIO.Capture(state.StoragePath)))
                throw new IOException("The incoming branch changed during review. Refresh and try again.");
            bool metadataChanged = !string.Equals(
                JsonSerializer.Serialize(state.Document),
                JsonSerializer.Serialize(preview.Candidate), StringComparison.Ordinal);
            if (metadataChanged)
            {
                NativeAssetFolderPortableIO.CommitImport(state.StoragePath, preview,
                    localStamp, preview.Issues.Count > 0, false);
                state.Document = preview.Candidate;
                RefreshAssetCollectionTree(state);
            }
            Collaboration.WinTracking
                .MarkIncomingNativeFolderCommit(winPath, reviewed.RemoteCommit);
            if (!automatic)
                ShowMewMewMessage(owner,
                    asset_browser_text.format("Incoming folders were merged into the Asset Browser. ") +
                    "Git history is still Incoming and must be added separately before sharing changes.",
                    "Incoming folders merged", MessageBoxImage.Information);
            return true;
        }
        catch (Exception ex)
        {
            if (!automatic)
                ShowMewMewMessage(owner, ex.Message,
                    "Incoming folder merge failed", MessageBoxImage.Error);
            return false;
        }
    }

    internal static void import_shared_folders(MainWindow main)
    {
        var state = GetActiveAssetCollectionState();
        string winPath = GetOpenedGameFilePath();
        string workspace = Collaboration.WinTracking.GetWorkspace(winPath);
        if (!ReferenceEquals(main, GetMainWindow()) || state?.Document == null || main.IsSaving || main.has_uncompiled_code ||
            !can_sync_folders(winPath, workspace))
            return;
        bool localCommitted = false;
        try
        {
            var known = Collaboration.WinTracking.GetNativeFolderBaseline(winPath);
            var current = FolderSync.Capture(workspace);
            if (!FolderSync.HasChanged(known, current))
                return;
            var expectedLocal = NativeAssetFolderPortableIO.Capture(state.StoragePath);
            if (!string.Equals(JsonSerializer.Serialize(state.Document), JsonSerializer.Serialize(AssetCollectionStore.Load(state.StoragePath, strict: true)), StringComparison.Ordinal))
                throw new IOException("Asset collection metadata changed after the import preview.");
            var incoming = FolderSync.Read(workspace);
            if (incoming == null)
                throw new IOException("The shared folder-layout file is missing.");

            var sources = GetSharedFolderCategorySources(state);
            var categoryNames = sources.Keys.ToArray();
            state.NativeCategoryCache.Clear();
            var lookup = AssetCollectionStore.make_lookup(state.Data, StoreServices);
            var acceptedBase = Collaboration.WinTracking
                .GetAcceptedNativeFolderLayout(winPath);
            if (known?.Exists == true && acceptedBase == null)
                throw new IOException("The accepted shared layout is unavailable. Review it manually.");
            var preview = PrepareReviewedIncomingFolders(incoming, acceptedBase,
                state.Document, categoryNames,
                entry => AssetCollectionStore.find_entry(lookup, entry) is UndertaleNamedResource,
                (category, entry) =>
                    sources.TryGetValue(category, out IEnumerable source) &&
                    AssetCollectionStore.find_entry(lookup, entry) is object resource &&
                    state.NativeCategoryCache.Contains(category, source, source, resource));
            if (preview.Issues.Count > 0)
            {
                ShowMewMewMessage(GetMainWindow() as Window,
                    "The group folder layout changed, but some assignments need review. " +
                    "Open the folder-sharing setting to merge them. " +
                    "Your local folders were not overwritten.",
                    "Review shared folders", MessageBoxImage.Warning);
                return;
            }
            if (!can_sync_folders(winPath, workspace) ||
                FolderSync.HasChanged(known, Collaboration.WinTracking.GetNativeFolderBaseline(winPath)) ||
                FolderSync.HasChanged(current, FolderSync.CaptureMatchingLayout(workspace, incoming)))
                throw new IOException("The shared layout changed while it was being reviewed.");
            NativeAssetFolderPortableIO.CommitImport(state.StoragePath, preview,
                expectedLocal, false, false);
            state.Document = preview.Candidate;
            localCommitted = true;
            RefreshAssetCollectionTree(state);
            Collaboration.WinTracking.MarkNativeFolderPublished(
                winPath, known, current, workspace);
        }
        catch (Exception ex)
        {
            ShowMewMewMessage(GetMainWindow() as Window,
                "The group folder layout could not be merged automatically.\n\n" +
                ex.Message + (localCommitted ? "\n\nThe nonconflicting local merge was saved; review sharing before publishing." : "\n\nLocal folders were not overwritten."),
                "Shared folder synchronization", MessageBoxImage.Warning);
        }
    }


    private static NativeAssetFolderPortableLayout.Preview PrepareReviewedIncomingFolders(
        NativeAssetFolderPortableLayout.Layout incoming,
        NativeAssetFolderPortableLayout.Layout baseline,
        AssetCollectionStore.Document local,
        IEnumerable<string> categories,
        Func<AssetCollectionStore.Entry, bool> exists,
        Func<string, AssetCollectionStore.Entry, bool> isMember,
        NativeAssetFolderPortableLayout.ConflictMode policy =
            NativeAssetFolderPortableLayout.ConflictMode.Stop)
    {
        if (baseline == null)
            return NativeAssetFolderPortableLayout.PrepareImport(
                incoming, local, categories, exists, isMember,
                NativeAssetFolderPortableLayout.ImportMode.Merge, policy);

        var three = FolderMerge.Prepare(
            baseline, incoming, local, categories, exists, isMember,
            policy switch
            {
                NativeAssetFolderPortableLayout.ConflictMode.KeepLocal =>
                    FolderMerge.ConflictMode.KeepLocal,
                NativeAssetFolderPortableLayout.ConflictMode.UseImported =>
                    FolderMerge.ConflictMode.UseIncoming,
                _ => FolderMerge.ConflictMode.Stop
            });
        var issues = three.Issues.Select(issue =>
            new NativeAssetFolderPortableLayout.Issue
            {
                Kind = issue.Kind switch
                {
                    FolderMerge.IssueKind.MissingCategory =>
                        NativeAssetFolderPortableLayout.Problem.MissingCategory,
                    FolderMerge.IssueKind.MissingResource =>
                        NativeAssetFolderPortableLayout.Problem.MissingResource,
                    FolderMerge.IssueKind.WrongCategory =>
                        NativeAssetFolderPortableLayout.Problem.WrongCategory,
                    _ => NativeAssetFolderPortableLayout.Problem.ConflictingAssignment
                },
                FolderPath = issue.IncomingPath ?? "(category root)",
                ExistingPath = issue.LocalPath,
                Resource = string.IsNullOrWhiteSpace(issue.ResourceName) ? null :
                    new AssetCollectionStore.Entry
                    {
                        Name = issue.ResourceName,
                        Type = string.Empty
                    }
            }).ToArray();
        return new NativeAssetFolderPortableLayout.Preview
        {
            Candidate = three.Candidate,
            Issues = issues,
            HasUnresolvedConflicts = three.HasUnresolvedConflicts,
            ImportedEntries = three.ChangedAssignments,
            ImportedFolders = incoming.Folders.Count,
            Mode = NativeAssetFolderPortableLayout.ImportMode.Merge
        };
    }


    internal static void PublishSharedFolderChanges(MainWindow main, string winPath, string workspace)
    {
        if (!ReferenceEquals(main, GetMainWindow()) || main.has_uncompiled_code ||
            !can_sync_folders(winPath, workspace))
            return;
        try
        {
            PublishSharedFolderChanges(GetActiveAssetCollectionState(), automatic: true);
        }
        catch (Exception ex)
        {
            ShowMewMewMessage(main, ex.Message, "Folder sharing", MessageBoxImage.Warning);
        }
    }
}
