using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public sealed partial class GitCollaborationWindow
    {
        private readonly Button acceptIncoming = new() { Content = "Accept incoming", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };
        private readonly Button keepMine = new() { Content = "Keep Mine", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };

        private readonly Button changeDatafileDestination = new()
        {
            Content = "Change destination…",
            Margin = new Thickness(4),
            Padding = new Thickness(10, 4, 10, 4)
        };
        private readonly Button rejectAllIncoming = new() { Content = "Reject all Incoming…", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };

        private readonly Button mergeIncomingFolders = new() { Content = "Merge incoming folders…", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };

        private async Task MergeSelectedIncomingFolders()
        {
            if (busy || snapshot == null || tabs.SelectedIndex != 1 ||
                incoming.SelectedItems.Count != 1 ||
                incoming.SelectedItem is not Change selected ||
                !ProjectState.IsNativeFolderLayoutPath(selected.Path))
                return;
            Snapshot reviewed = snapshot;
            string root = reviewed.Root;
            string upstream = reviewed.Upstream;
            mutationBusy = true;
            SetBusy(true);
            try
            {
                SetStatus("Validating incoming folder layout…");
                string winPath = (Application.Current?.MainWindow as MainWindow)?.FilePath;
                if (!AssetCollections.can_sync_folders(winPath, root))
                    return;
                string acceptedCommit = WinTracking.LastIncomingNativeFolderCommit(winPath);
                var layout = await Task.Run(() =>
                    IncomingFolders.Read(root, upstream, acceptedCommit,
                        reviewed.UpstreamRevision, reviewed.HeadRevision, reviewed.Branch));
                if (!ReferenceEquals(snapshot, reviewed) || !AssetCollections.can_sync_folders(winPath, root))
                    return;
                if (layout == null)
                {
                    ShowCollaborationMessage(this, "No incoming folder layout",
                        "The incoming branch does not contain a shared folder-layout file.");
                    return;
                }
                if (AssetCollections.MergeIncomingNativeFolders(
                    this, root, upstream, layout))
                    SetStatus("Incoming folder metadata merged.");
            }
            catch (Exception ex)
            {
                SetStatus("Incoming folder review failed: " + ex.Message);
                ShowCollaborationMessage(this, "Incoming folder review failed", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
        }

        private async Task RejectAllIncoming()
        {
            if (busy || snapshot == null || tabs.SelectedIndex != 1 ||
                snapshot.IncomingCommits.Count == 0)
                return;

            Snapshot reviewed = snapshot;
            int incomingCommits = reviewed.IncomingCommits.Count;
            int incomingFiles = snapshot.Incoming.Count;
            string confirmation =
                "Reject all incoming changes (" + incomingCommits + " commits, " +
                incomingFiles + " changed resources)?\n\n" +
                "Your files and uncommitted changes will be kept. When you push, " +
                "your versions will replace rejected incoming versions.\n\n" +
                "Changes already applied to the open data file will not be undone.";
            if (!ShowCollaborationQuestion(this,
                    "Reject all incoming", confirmation, "Reject all incoming"))
                return;

            if (workspaceClosed || busy || !ReferenceEquals(snapshot, reviewed))
                return;
            string root = reviewed.Root;
            string upstream = reviewed.Upstream;
            string revision = reviewed.UpstreamRevision;
            mutationBusy = true;
            SetBusy(true);
            SetStatus("Rejecting Incoming changes…");
            int rejectedCommitCount = 0;
            bool rejected = false;
            try
            {
                rejectedCommitCount = await Task.Run(() =>
                {
                    int count = int.Parse(Git(root, "rev-list", "--count",
                        reviewed.HeadRevision + ".." + revision).Output.Trim());
                    CollaborationIncomingCommitRejection.RejectRemaining(root, upstream, revision, reviewed.HeadRevision, reviewed.Branch);
                    return count;
                });
                rejected = true;
            }
            catch (Exception ex)
            {
                SetStatus("Cannot reject Incoming: " + ex.Message);
                ShowCollaborationMessage(this, "Cannot reject Incoming", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
            if (!rejected)
                return;

            await Reload();
            SetStatus("Rejected incoming changes.");
            ShowCollaborationMessage(this, "Incoming rejected",
                "Integrated " + rejectedCommitCount +
                " incoming commits without applying their file changes. " +
                "Your local files remain active. You can now push your own commits.");
        }


        private async Task RejectSelectedIncomingCommit()
        {
            if (busy || snapshot == null || tabs.SelectedIndex != 1 ||
                incomingCommits.SelectedItems.Count != 1 ||
                incomingCommits.SelectedItem is not CommitSummary selected)
                return;
            Snapshot reviewed = snapshot;
            if (!ShowCollaborationQuestion(this, "Reject selected commit",
                    "Reject the changes from " + selected.Id + " (" + selected.Title + ")? " +
                    "Other independent incoming commits will remain available.",
                    "Reject commit"))
                return;

            if (workspaceClosed || busy || !ReferenceEquals(snapshot, reviewed))
                return;
            string root = reviewed.Root;
            string upstream = reviewed.Upstream;
            string revision = reviewed.UpstreamRevision;
            mutationBusy = true;
            SetBusy(true);
            try
            {
                await Task.Run(() => CollaborationIncomingCommitRejection.Reject(
                    root, upstream, revision, selected.Id, reviewed.HeadRevision, reviewed.Branch));
                Snapshot refreshed = await InspectAndFinalizeIncoming(root, reviewed);
                if (string.Equals(snapshot.Root, root, StringComparison.OrdinalIgnoreCase))
                {
                    snapshot = refreshed;
                    DisplaySnapshot();
                    SetStatus("Selected incoming commit rejected.");
                }
            }
            catch (Exception ex)
            {
                ShowCollaborationMessage(this, "Cannot reject incoming commit", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
        }

        private void set_incoming_dest()
        {
            if (busy || snapshot == null)
                return;
            Snapshot reviewed = snapshot;
            mutationBusy = true;
            try
            {
                SetBusy(true);
                string root = reviewed.Root;
                string openDataFile = (Application.Current?.MainWindow as MainWindow)?.FilePath;
                string manual = CollaborationDatafileInstaller.ReadOverride(root);
                string detected = CollaborationDatafileInstaller.InferChapterDirectory(openDataFile);
                string current = manual ?? detected;
                if (!string.IsNullOrWhiteSpace(manual) &&
                    !string.IsNullOrWhiteSpace(detected) &&
                    ShowCollaborationQuestion(this, "Use detected destination",
                        "Use the chapter folder beside the open data file?\n\n" +
                        detected + "\n\nChoose No to browse for another folder.",
                        "Use detected folder"))
                {
                    if (!ReferenceEquals(snapshot, reviewed) || (Application.Current?.MainWindow as MainWindow)?.FilePath != openDataFile)
                        return;
                    CollaborationDatafileInstaller.SetOverride(root, null);
                    SetStatus("Datafile destination: " + detected);
                    return;
                }
                var folder = new OpenFolderDialog
                {
                    Title = "Choose DELTARUNE chapter folder (chapterN_windows)"
                };
                if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
                    folder.InitialDirectory = current;
                if (folder.ShowDialog(this) != true)
                    return;
                string selected = CollaborationDatafileInstaller.ValidateChapterDirectory(folder.FolderName);
                if (!ReferenceEquals(snapshot, reviewed) || (Application.Current?.MainWindow as MainWindow)?.FilePath != openDataFile)
                    return;
                CollaborationDatafileInstaller.SetOverride(root, selected);
                SetStatus("Datafile destination: " + selected);
            }
            catch (Exception ex)
            {
                ShowCollaborationMessage(this, "Cannot change destination", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
        }

        private async Task RejectSelectedIncomingChanges(bool confirm = true)
        {
            if (busy || snapshot == null || tabs.SelectedIndex != 1)
                return;
            string[] paths = incoming.SelectedItems.Cast<Change>()
                .SelectMany(PartChanges).Select(change => change.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length == 0)
                return;
            Snapshot reviewed = snapshot;
            if (confirm && !ShowCollaborationQuestion(this, "Reject selected changes",
                "The open data file will not be changed.", "Reject changes"))
                return;
            if (workspaceClosed || busy || !ReferenceEquals(snapshot, reviewed))
                return;
            string root = reviewed.Root;
            string upstream = reviewed.Upstream;
            string revision = reviewed.UpstreamRevision;
            mutationBusy = true;
            SetBusy(true);
            try
            {
                await Task.Run(() => CollaborationIncomingCommitRejection.RejectPaths(
                    root, upstream, revision, paths, reviewed.HeadRevision, reviewed.Branch));
                snapshot = await InspectAndFinalizeIncoming(root, reviewed);
                DisplaySnapshot();
                SetStatus("Kept your version.");
            }
            catch (Exception ex)
            {
                ShowCollaborationMessage(this, "Cannot reject Incoming", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
        }

        private static bool can_open_merge(Change[] parts) => parts.Length != 0 &&
            (parts.All(change => ProjectState.IsRoomResourcePath(change.Path) && change.CanApplyToWin) ||
             (parts.Length == 1 && parts[0].Status != "Deleted" && parts[0].CanApplyToWin && IsApplicableGmlPath(parts[0].Path)));

        private async Task ShowIncomingGmlMergePreview()
        {
            if (busy || workspaceClosed || snapshot == null || tabs.SelectedIndex != 1)
                return;
            var parts = incoming.SelectedItems.Cast<Change>().SelectMany(PartChanges).ToArray();
            if (!can_open_merge(parts)) return;
            if (Application.Current?.MainWindow is not UndertaleModTool.MainWindow main || main.Data == null)
            {
                SetStatus("Open a data file before importing code metadata.");
                return;
            }
            if (WinEditorSafety.has_pending_changes(main) || main.IsSaving)
            {
                SetStatus("The Code Editor has uncompiled changes. Compile or discard them first.");
                return;
            }
            string[] paths = parts.Select(change => change.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            Snapshot reviewed = snapshot;
            mutationBusy = true;
            SetBusy(true);
            try
            {
                await main.open_resolve_changes(this, reviewed.Root, reviewed.Upstream, reviewed.UpstreamRevision,
                    main.Data, paths, reviewed.HeadRevision, reviewed.Branch, async () =>
                    {
                        var current = await Task.Run(() => Inspect(reviewed.Root, readOnly: true));
                        snapshot = current.UpstreamRevision == reviewed.UpstreamRevision && current.Branch == reviewed.Branch &&
                            current.Incoming.Count == 0 && !current.HeadsMatch
                            ? await InspectAndFinalizeIncoming(reviewed.Root, current) : current;
                        DisplaySnapshot();
                    });
            }
            catch (Exception ex)
            {
                ShowCollaborationMessage(this, "Conflict resolution failed", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
        }

        private static bool IsResolvableCodePart(Change part) =>
            part.Status != "Deleted" && part.CanApplyToWin &&
            (IsApplicableGmlPath(part.Path) || IsCodeMetadataPath(part.Path));

        private static bool can_merge_code(Change[] parts) =>
            parts.Length > 0 && parts.Any(part => part.ConflictRisk) &&
            parts.All(IsResolvableCodePart);

        private async Task merge_conflicts(bool acceptRepositoryVersion)
        {
            if (busy || workspaceClosed || snapshot == null || tabs.SelectedIndex != 1)
                return;

            Change[] selectedBundles = incoming.SelectedItems.Cast<Change>().ToArray();
            Change[] selected = selectedBundles.SelectMany(PartChanges).ToArray();
            bool acceptRooms = acceptRepositoryVersion && snapshot.HasHead &&
                selectedBundles.All(bundle => bundle.CustomKey == null && bundle.BundleKey != CollaborationCustomBundles.RenameBundleKey) &&
                selected.Any(part => part.ConflictRisk) &&
                selected.All(part => ProjectState.IsRoomResourcePath(part.Path) && part.CanApplyToWin);
            if (!acceptRooms && !can_merge_code(selected))
            {
                SetStatus("Select the Incoming conflict you want to resolve.");
                return;
            }

            if (Application.Current?.MainWindow is not UndertaleModTool.MainWindow main ||
                main.Data == null)
            {
                ShowCollaborationMessage(this, "Conflict resolution failed",
                    "MMMT's main window is unavailable.");
                return;
            }
            if (WinEditorSafety.has_pending_changes(main) || main.IsSaving)
            {
                SetStatus("The Code Editor has uncompiled changes. Compile or discard them first.");
                return;
            }

            Snapshot reviewed = snapshot;
            var data = main.Data;
            string winPath = main.FilePath;
            string root = reviewed.Root;
            string upstream = reviewed.Upstream;
            string revision = reviewed.UpstreamRevision;
            string[] selectedPaths = selected.Select(change => change.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string[] paths = selectedPaths;
            mutationBusy = true;
            SetBusy(true);
            bool oldMainEnabled = main.IsEnabled, locked = false;
            try
            {
                win_owner.check_owner(main, root, data);
                main.IsSaving = true;
                main.IsEnabled = false;
                locked = true;
                if (acceptRooms)
                {
                    var roomReview = await Task.Run(() => BridgeResourceBundleApply.ReviewRooms(root, upstream,
                        revision, data, selectedPaths, System.Threading.CancellationToken.None,
                        reviewed.HeadRevision, reviewed.Branch, wholeRoom: true));
                    if (workspaceClosed || !ReferenceEquals(snapshot, reviewed) || !ReferenceEquals(main.Data, data) || main.FilePath != winPath)
                        throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
                    string question = "Replace the selected rooms with Incoming?\n\n" +
                        "Your changes will be discarded\n\n" + string.Join("\n", roomReview.Names);
                    if (!ShowCollaborationQuestion(this, "Accept incoming", question, "Accept incoming"))
                        return;
                    if (workspaceClosed || !ReferenceEquals(snapshot, reviewed) || !ReferenceEquals(main.Data, data) || main.FilePath != winPath)
                        throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
                    SetStatus("Applying...");
                    main.IsSaving = false;
                    main.IsEnabled = oldMainEnabled;
                    locked = false;
                    if (WinEditorSafety.has_pending_changes(main))
                        throw new InvalidOperationException("The Code Editor has uncompiled changes. Compile or discard them first.");
                    var outcome = await BridgeResourceBundleApply.apply_rooms_async(main, roomReview, null);
                    var roomCurrent = await Task.Run(() => Inspect(root, readOnly: true));
                    snapshot = roomCurrent.UpstreamRevision == revision && roomCurrent.Branch == reviewed.Branch &&
                        roomCurrent.Incoming.Count == 0 && !roomCurrent.HeadsMatch
                        ? await InspectAndFinalizeIncoming(root, roomCurrent) : roomCurrent;
                    DisplaySnapshot();
                    SetStatus(outcome.Applied == 0
                        ? "The selected resource" + (outcome.AlreadyApplied == 1 ? " already matches" : "s already match") + " the data file."
                        : "Applied " + outcome.Applied + " resource" + (outcome.Applied == 1 ? "" : "s") + " to the open data file.");
                    return;
                }
                if (acceptRepositoryVersion)
                {
                    paths = GmlWorkspaceApply.ExpandIncomingNewObjectEvents(
                        data, root, revision, selectedPaths, includeUnselectedScripts: false);
                    var selectedSet = selectedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var expanded = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (reviewed.Incoming.Any(change => expanded.Contains(change.Path) &&
                        !selectedSet.Contains(change.Path) &&
                        (change.ConflictRisk || !IsResolvableCodePart(change))))
                    {
                        SetStatus("Some required object events have unresolved changes. Review them before accepting.");
                        return;
                    }
                }
                var identity = await Task.Run(() => CollaborationMineAudit.Capture(root, upstream, paths));
                if (identity.Head != reviewed.HeadRevision || identity.Upstream != revision || identity.Branch != reviewed.Branch)
                    throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
                if (acceptRepositoryVersion)
                {
                    string pathSummary = paths.Length == 1 ? paths[0] : paths.Length + " selected conflicts";
                    string[] extraPaths = paths.Except(selectedPaths, StringComparer.OrdinalIgnoreCase).ToArray();
                    string question = "Accept the Repository version of " + pathSummary + "?\n\n" +
                        "Overwrite this GML with the incoming GML?";
                    if (extraPaths.Length > 0)
                        question += "\n\n" + string.Join("\n", extraPaths.Take(15)) +
                            (extraPaths.Length > 15 ? "\n…" : "");
                    if (!ShowCollaborationQuestion(this, "Accept incoming", question, "Accept incoming"))
                        return;
                }

                if (workspaceClosed || !ReferenceEquals(snapshot, reviewed) || !ReferenceEquals(main.Data, data) || main.FilePath != winPath)
                    throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
                SetStatus(acceptRepositoryVersion ? "Overwriting..." : "Keeping conflict...");
                if (acceptRepositoryVersion)
                {
                    main.IsSaving = false;
                    main.IsEnabled = oldMainEnabled;
                    locked = false;
                    await BridgeResourceBundleApply.ApplyMixedIncomingAsync(main, root, upstream, revision,
                        Array.Empty<string>(), paths, paths, null, reviewedConflict: identity);
                }
                else
                    await Task.Run(() => CollaborationIncomingAcceptance.RecordKept(root, upstream, revision, paths, identity));
                var current = await Task.Run(() => Inspect(root, readOnly: true));
                snapshot = current.UpstreamRevision == revision && current.Branch == reviewed.Branch &&
                    current.Incoming.Count == 0 && !current.HeadsMatch
                    ? await InspectAndFinalizeIncoming(root, current) : current;
                DisplaySnapshot();
                SetStatus(acceptRepositoryVersion ? "Overwrote GML." : "Kept your version.");
            }
            catch (Exception ex)
            {
                SetStatus("Conflict resolution failed: " + ex.Message);
                ShowCollaborationMessage(this, "Conflict resolution failed", ex.Message);
            }
            finally
            {
                if (locked)
                {
                    main.IsSaving = false;
                    main.IsEnabled = oldMainEnabled;
                }
                mutationBusy = false;
                SetBusy(false);
            }
        }

        private async Task<Snapshot> InspectAndFinalizeIncoming(string root, Snapshot resolvedReview)
        {
            try
            {
                await Task.Run(() => CollaborationIncomingCommitRejection.accept_merge(
                    root, resolvedReview.Upstream, resolvedReview.UpstreamRevision,
                    resolvedReview.HeadRevision, resolvedReview.Branch));
            }
            catch (Exception ex)
            {
                CollaborationExportLog.Write("UI REVIEW pre-inspection reconciliation deferred: " + ex.Message);
                ShowCollaborationMessage(this, "Merge failed", ex.Message);
            }
            return await Task.Run(() => Inspect(root, readOnly: true));
        }
    }
}
