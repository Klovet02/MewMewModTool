using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public sealed partial class GitCollaborationWindow
    {
        private readonly Button hideFromMine = new() { Content = "Hide from Mine", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };
        private readonly Button showHiddenChanges = new() { Content = "Show hidden changes", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };
        private readonly Button resourceHistory = new() { Content = "View history…", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };
        private readonly Button initialSnapshot = new() { Content = "Create local commit…", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };
        private readonly Button publish = new() { Content = "Push changes…", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };
        private readonly Button exportMineAudit = new() { Content = "Export Mine audit…", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4), Visibility = Visibility.Collapsed };
        private bool mutationBusy;

        private static bool ShowCollaborationQuestion(Window owner, string title,
            string message, string confirmText = "Yes")
        {
            ActivateDialogOwner(owner);
            return MessageBoxExtensions.ShowMewMewDialog(owner, message, title,
                MessageBoxButton.OKCancel, MessageBoxImage.Question, okText: confirmText) == MessageBoxResult.OK;
        }

        private static void ShowCollaborationMessage(Window owner, string title, string message)
        {
            ActivateDialogOwner(owner);
            MessageBoxExtensions.ShowMewMewDialog(owner, message, title);
        }

        private async Task RejectSelectedMine()
        {
            if (busy || snapshot == null || !snapshot.HasHead || tabs.SelectedIndex != 0)
                return;
            Change[] selected = mine.SelectedItems.Cast<Change>().ToArray();
            if (selected.Length == 0 || selected.SelectMany(PartChanges)
                .Any(part => part.Status is not ("Modified" or "Deleted" or "Untracked")))
                return;

            Snapshot reviewed = snapshot;
            string[] paths = selected.SelectMany(PartChanges).Select(part => part.Path).ToArray();
            CollaborationMineAudit.Identity identity;
            SetBusy(true);
            try
            {
                identity = await Task.Run(() => CollaborationMineAudit.Capture(reviewed.Root, reviewed.Upstream, paths));
                if (identity.Head != reviewed.HeadRevision || identity.Upstream != (reviewed.UpstreamRevision ?? ""))
                    throw new InvalidOperationException("Mine changed since the last review. Refresh Collaboration first.");
            }
            catch (Exception ex)
            {
                if (!workspaceClosed)
                    ShowCollaborationMessage(this, "Cannot reject Mine changes", ex.Message);
                return;
            }
            finally
            {
                SetBusy(false);
            }
            if (workspaceClosed || !ReferenceEquals(snapshot, reviewed))
                return;
            int count = paths.Length;
            if (!ShowCollaborationQuestion(this, "Reject selected changes",
                    "Discard the selected " + count + " exported file changes? " +
                    "Identical changes reproduced by future exports will also be discarded. " +
                    "The open data file will not be changed.", "Reject changes"))
                return;

            string root = snapshot.Root;
            var resources = selected.Select(bundle => new CollaborationMineRejection.Resource(
                bundle.BundleKey, PartChanges(bundle)
                    .Select(part => (part.Path, part.Status)).ToArray())).ToArray();
            mutationBusy = true;
            SetBusy(true);
            try
            {
                await Task.Run(() =>
                {
                    if (CollaborationMineAudit.Capture(root, reviewed.Upstream, paths) != identity)
                        throw new InvalidOperationException("Mine changed since the last review. Refresh Collaboration first.");
                    CollaborationMineRejection.Reject(root, resources);
                });
                Snapshot refreshed = await Task.Run(() => Inspect(root));
                if (string.Equals(snapshot.Root, root, StringComparison.OrdinalIgnoreCase))
                {
                    snapshot = refreshed;
                    DisplaySnapshot();
                    SetStatus("Rejected selected Mine changes.");
                }
            }
            catch (Exception ex)
            {
                ShowCollaborationMessage(this, "Cannot reject Mine changes", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
        }

        private async Task HideSelectedMine()
        {
            if (busy || snapshot == null || !snapshot.HasHead || tabs.SelectedIndex != 0)
                return;
            Change[] selected = mine.SelectedItems.Cast<Change>().ToArray();
            if (selected.Length == 0 || selected.SelectMany(PartChanges).Any(part =>
                part.Status is not ("Modified" or "Deleted" or "Untracked") ||
                IsHiddenMinePath(part.Path)))
                return;

            string root = snapshot.Root;
            mutationBusy = true;
            SetBusy(true);
            try
            {
                Snapshot refreshed = await Task.Run(() =>
                {
                    Snapshot current = Inspect(root);
                    var currentMap = current.Mine.ToDictionary(c => c.Path, StringComparer.OrdinalIgnoreCase);
                    var groups = CollaborationCustomBundles.Group(currentMap.Keys, current.LocalBundles, current.LocalRenames)
                        .ToDictionary(group => group.Key, group => group.Paths.Select(path => currentMap[path]).ToArray(),
                            StringComparer.OrdinalIgnoreCase);
                    foreach (Change bundle in selected)
                    {
                        if (!groups.TryGetValue(bundle.BundleKey, out Change[] now))
                            throw new InvalidOperationException("Hide from Mine");
                        string[] expected = PartChanges(bundle)
                            .Select(part => part.Path + "\0" + part.Status)
                            .OrderBy(x => x, StringComparer.Ordinal).ToArray();
                        string[] found = now.Select(part => part.Path + "\0" + part.Status)
                            .OrderBy(x => x, StringComparer.Ordinal).ToArray();
                        if (!expected.SequenceEqual(found, StringComparer.Ordinal))
                            throw new InvalidOperationException("Hide from Mine");
                    }
                    CollaborationMineHidden.Hide(root, selected.Select(AsHiddenResource).ToArray());
                    return Inspect(root);
                });
                if (!string.Equals(snapshot.Root, root, StringComparison.OrdinalIgnoreCase))
                    return;
                snapshot = refreshed;
                DisplaySnapshot();
            }
            catch (Exception ex)
            {
                ShowCollaborationMessage(this, "Hide from Mine", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
        }

        private void ShowHiddenMine()
        {
            if (busy || snapshot == null || tabs.SelectedIndex != 0)
                return;
            Change[] hidden = GroupChanges(snapshot.Mine)
                .Where(bundle => snapshot.HiddenMine.ContainsKey(bundle.BundleKey))
                .OrderBy(bundle => bundle.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
            if (hidden.Length == 0)
                return;

            string root = snapshot.Root;
            var dialog = new MewWindow
            {
                Title = "Show hidden changes",
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 560,
                Height = 420,
                MinWidth = 380,
                MinHeight = 250
            };
            var panel = new DockPanel { Margin = new Thickness(12) };
            dialog.Content = panel;
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(buttons, Dock.Bottom);
            panel.Children.Add(buttons);
            var restore = new Button
            {
                Content = "Restore",
                Margin = new Thickness(4),
                Padding = new Thickness(12, 5, 12, 5),
                IsEnabled = false
            };
            var close = new Button
            {
                Content = "Close",
                Margin = new Thickness(4),
                Padding = new Thickness(12, 5, 12, 5)
            };
            ThemeButton(restore);
            ThemeButton(close);
            buttons.Children.Add(restore);
            buttons.Children.Add(close);
            var list = new ListBox
            {
                ItemsSource = hidden,
                SelectionMode = SelectionMode.Extended
            };
            ThemeListBox(list);
            ApplyChangeItemTemplate(list);
            panel.Children.Add(list);
            list.SelectionChanged += (_, _) =>
                restore.IsEnabled = list.SelectedItems.Count > 0;
            close.Click += (_, _) => dialog.Close();
            bool restoring = false;
            dialog.Closing += (_, e) =>
            {
                if (restoring)
                    e.Cancel = true;
            };
            restore.Click += async (_, _) =>
            {
                if (list.SelectedItems.Count == 0 || snapshot?.Root != root)
                    return;
                restoring = true;
                string[] keys = list.SelectedItems.Cast<Change>()
                    .Select(bundle => bundle.BundleKey).ToArray();
                restore.IsEnabled = false;
                list.IsEnabled = false;
                close.IsEnabled = false;
                mutationBusy = true;
                SetBusy(true);
                try
                {
                    Snapshot refreshed = await Task.Run(() =>
                    {
                        CollaborationMineHidden.Restore(root, keys);
                        return Inspect(root);
                    });
                    snapshot = refreshed;
                    restoring = false;
                    dialog.DialogResult = true;
                    DisplaySnapshot();
                }
                catch (Exception ex)
                {
                    ShowCollaborationMessage(dialog, "Show hidden changes", ex.Message);
                }
                finally
                {
                    restoring = false;
                    mutationBusy = false;
                    SetBusy(false);
                    list.IsEnabled = true;
                    close.IsEnabled = true;
                    restore.IsEnabled = list.SelectedItems.Count > 0;
                }
            };
            ShowOwnedDialog(dialog);
        }

        private async Task CommitInitialSnapshot()
        {
            if (busy || snapshot == null || snapshot.HasHead)
            {
                SetStatus("Select and refresh a Git workspace first.");
                return;
            }
            string root = snapshot.Root;
            InitialSnapshot.Plan plan;
            mutationBusy = true;
            SetBusy(true);
            SetStatus("Checking files for local commit…");
            try
            {
                plan = await Task.Run(() => InitialSnapshot.Inspect(root));
            }
            catch (Exception ex)
            {
                SetStatus("Cannot create initial snapshot: " + ex.Message);
                mutationBusy = false;
                SetBusy(false);
                ShowCollaborationMessage(this, "Cannot create initial snapshot", ex.Message);
                return;
            }
            if (!ShowCollaborationQuestion(this, "Commit initial snapshot",
                "Commit the initial GameMaker project snapshot?\n\n" +
                plan.Paths.Length + " project files will be included. " +
                ".mmmt-bridge stays outside Git.", "Commit"))
            {
                mutationBusy = false;
                SetBusy(false);
                return;
            }
            SetStatus("Creating local commit…");
            try
            {
                string revision = await Task.Run(() =>
                    InitialSnapshot.Commit(plan));
                SetStatus("Created local commit.");
                ShowCollaborationMessage(this, "Created local commit",
                    "Commit created:\n" + revision);
            }
            catch (Exception ex)
            {
                SetStatus("Initial commit failed: " + ex.Message);
                ShowCollaborationMessage(this, "Initial commit failed", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
            await Reload();
        }

        private async Task PublishCommits()
        {
            if (busy || snapshot == null)
            {
                SetStatus("Choose a Git workspace first.");
                return;
            }
            Snapshot reviewed = snapshot;
            string root = reviewed.Root;
            mutationBusy = true;
            SetBusy(true);
            SetStatus("Checking Repository…");
            CollaborationPublish.PublishPlan plan;
            try
            {
                plan = await Task.Run(() => CollaborationPublish.Plan(root));
                if (plan.LocalHead != reviewed.HeadRevision || plan.RemoteHead != (reviewed.UpstreamRevision ?? ""))
                    throw new InvalidOperationException("The local branch changed after confirmation. Review and confirm again.");
            }
            catch (Exception ex)
            {
                SetStatus("Cannot push: " + ex.Message);
                mutationBusy = false;
                SetBusy(false);
                ShowCollaborationMessage(this, "Cannot push", ex.Message);
                return;
            }
            SetStatus(string.Empty);
            if (!ShowCollaborationQuestion(this, "Push changes",
                "Push " + plan.CommitSummaries.Length +
                (plan.CommitSummaries.Length == 1 ? " commit" : " commits") + " to " +
                RepositoryDisplayName(snapshot.RepositoryUrl) + "?\n\n" +
                string.Join("\n", plan.CommitSummaries.Take(25)) +
                (plan.CommitSummaries.Length > 25 ? "\n… and more" : ""), "Push"))
            {
                mutationBusy = false;
                SetBusy(false);
                return;
            }
            SetStatus("Pushing changes…");
            try
            {
                var dispatcher = Dispatcher;
                await Task.Run(() =>
                {
                    if (Git(root, "remote", "get-url", "origin").Output.Trim() != reviewed.RepositoryUrl)
                        throw new InvalidOperationException("The tracking branch changed after confirmation. Refresh and review again.");
                    return CollaborationPublish.Publish(plan, message =>
                    {
                        dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (busy)
                                SetStatus("Pushing changes… " + message);
                        }));
                    });
                });
                ShowCollaborationMessage(this, "Push complete",
                    "Commits pushed to " + RepositoryDisplayName(snapshot.RepositoryUrl) + ".");
            }
            catch (Exception ex)
            {
                SetStatus("Push failed: " + ex.Message);
                ShowCollaborationMessage(this, "Push failed", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
            await Reload();
        }

        private void UpdateContextualActions()
        {
            bool hasSnapshot = snapshot != null;
            browse.IsEnabled = !busy;
            connectRepository.IsEnabled = !busy;
            connectRepository.Visibility = !IsDataFileTab && hasSnapshot && string.IsNullOrWhiteSpace(snapshot.RepositoryUrl)
                ? Visibility.Visible : Visibility.Collapsed;
            bool mineTab = tabs.SelectedIndex == 0;
            Change[] mineSelection = mine.SelectedItems.OfType<Change>().ToArray();
            bool canHide = mineTab && snapshot?.HasHead == true && mineSelection.Length > 0 &&
                mineSelection.SelectMany(PartChanges).All(change =>
                    (change.Status is "Modified" or "Deleted" or "Untracked") && !IsHiddenMinePath(change.Path));
            hideFromMine.Visibility = mineTab && mineSelection.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            showHiddenChanges.Visibility = mineTab && snapshot?.HiddenMine.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool renameManifestPresent = hasSnapshot && snapshot.Mine.Any(change =>
                BridgeResourceBundleApply.IsRenameManifestPath(change.Path) && change.Status != "Deleted");
            createDraft.Visibility = mineTab && hasSnapshot && snapshot.HasHead && snapshot.Mine.Any(change =>
                !IsHiddenMinePath(change.Path) && IsDraftableMineChange(change, renameManifestPresent))
                ? Visibility.Visible : Visibility.Collapsed;
            createDraft.IsEnabled = !busy;
            commitDraft.Visibility = mineTab && hasSnapshot && snapshot.HasHead && CollaborationDraftStore.Read(snapshot.Root).Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
            commitDraft.IsEnabled = !busy;
            exportMineAudit.Visibility = PrivateConfiguration.IsOsmo && mineTab && hasSnapshot && snapshot.HasHead
                ? Visibility.Visible : Visibility.Collapsed;
            exportMineAudit.IsEnabled = !busy;
            initialSnapshot.Visibility = mineTab && hasSnapshot && !snapshot.HasHead ? Visibility.Visible : Visibility.Collapsed;
            publish.Visibility = mineTab && hasSnapshot && !string.IsNullOrWhiteSpace(snapshot.RepositoryUrl) && snapshot.AheadCommits > 0
                ? Visibility.Visible : Visibility.Collapsed;
            initialSnapshot.IsEnabled = !busy;
            publish.IsEnabled = !busy;
            bool incomingTab = tabs.SelectedIndex == 1;
            Change[] incomingSelection = incoming.SelectedItems.Cast<Change>().ToArray();
            Change[] activeBundles = incomingTab ? incomingSelection : mineSelection;
            Change[] activeParts = activeBundles.SelectMany(PartChanges).ToArray();
            var dataSelection = dataFileList.SelectedItems.Cast<DataComparison.Bundle>().ToArray();
            string apply_blocker = null;
            if (busy)
                apply_blocker = "Another Collaboration operation is in progress.";
            else if (!hasSnapshot)
                apply_blocker = "Refresh the comparison before applying.";
            else if (!snapshot.HasHead)
                apply_blocker = "Create an initial commit before applying.";
            else if (IsDataFileTab)
            {
                if (!CanUseDataFileReview)
                    apply_blocker = "Refresh the comparison before applying.";
                else if (dataSelection.Length == 0)
                    apply_blocker = "Select resources to apply.";
                else if (dataSelection.Any(item => item.Kind == "Room") && dataSelection.Any(item => item.Kind != "Room"))
                    apply_blocker = "Apply room changes separately from other resources.";
                else if (dataSelection.Any(item => !item.CanApply))
                    apply_blocker = "The selected resources cannot be applied.";
            }
            else if (!mineTab && !incomingTab)
                apply_blocker = "The selected resources cannot be applied.";
            else if (activeBundles.Length == 0)
                apply_blocker = "Select resources to apply.";
            else if (activeParts.Any(part => part.ConflictRisk))
                apply_blocker = "Resolve conflicts before applying.";
            else if ((activeParts.Length != 1 && activeParts.Any(part => RenameJournal.IsManifestPath(part.Path))) ||
                (activeParts.Any(part => BridgeResourceBundleApply.IsRenameManifestPath(part.Path)) &&
                    (activeBundles.Length != 1 || activeBundles[0].BundleKey != CollaborationCustomBundles.RenameBundleKey)))
                apply_blocker = "Apply rename bundles separately.";
            else if (activeBundles.Any(bundle => !CanApplyBundle(bundle, incomingTab)))
                apply_blocker = "The selected resources cannot be applied.";
            applyToWin.Visibility = hasSnapshot && (IsDataFileTab ? dataFileResources.Length > 0 : incomingTab ? snapshot.Incoming.Count > 0 : snapshot.Mine.Count > 0)
                ? Visibility.Visible : Visibility.Collapsed;
            applyToWin.IsEnabled = apply_blocker == null;
            applyToWin.ToolTip = apply_blocker;
            ToolTipService.SetShowOnDisabled(applyToWin, true);
            bool selectedGmlConflict = incomingTab && activeParts.Any(change => change.ConflictRisk &&
                (IsApplicableGmlPath(change.Path) || IsCodeMetadataPath(change.Path)));
            bool canResolveIncoming = incomingTab && can_merge_code(activeParts);
            bool canAcceptRooms = incomingTab && hasSnapshot && snapshot.HasHead &&
                incomingSelection.All(bundle => bundle.CustomKey == null && bundle.BundleKey != CollaborationCustomBundles.RenameBundleKey) &&
                activeParts.Any(part => part.ConflictRisk) &&
                activeParts.All(part => ProjectState.IsRoomResourcePath(part.Path) && part.CanApplyToWin);
            acceptIncoming.Visibility = selectedGmlConflict || canAcceptRooms ? Visibility.Visible : Visibility.Collapsed;
            keepMine.Visibility = selectedGmlConflict ? Visibility.Visible : Visibility.Collapsed;
            acceptIncoming.ToolTip = canAcceptRooms ? "Replace the selected rooms with their incoming versions." :
                canResolveIncoming ? "Use the incoming GML version for these conflicts." : null;
            keepMine.ToolTip = canResolveIncoming ? "Keep your local GML version for these conflicts." : null;
            acceptIncoming.IsEnabled = !busy && (canResolveIncoming || canAcceptRooms);
            keepMine.IsEnabled = !busy && canResolveIncoming;
            changeDatafileDestination.Visibility = incomingTab && hasSnapshot && incoming.SelectedItems.Cast<Change>()
                .SelectMany(PartChanges).Any(part => IncomingFiles.IsSupportedPath(part.Path)) ? Visibility.Visible : Visibility.Collapsed;
            changeDatafileDestination.ToolTip = "Choose the chapterN_windows folder for game datafiles.";
            rejectAllIncoming.Visibility = incomingTab && hasSnapshot && !string.IsNullOrWhiteSpace(snapshot.RepositoryUrl) &&
                snapshot.IncomingCommits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            mergeIncomingFolders.Visibility = incomingTab && hasSnapshot && incomingSelection.Length == 1 &&
                ProjectState.IsNativeFolderLayoutPath(incomingSelection[0].Path) &&
                AssetCollections.can_sync_folders((Application.Current?.MainWindow as MainWindow)?.FilePath, snapshot.Root)
                ? Visibility.Visible : Visibility.Collapsed;
            mergeIncomingFolders.IsEnabled = !busy;
            changeDatafileDestination.IsEnabled = !busy;
            rejectAllIncoming.IsEnabled = !busy;
            resourceHistory.Visibility = !IsDataFileTab && hasSnapshot && snapshot.HasHead ? Visibility.Visible : Visibility.Collapsed;
            resourceHistory.ToolTip = "View resource history or browse all tracked resources.";
            hideFromMine.IsEnabled = !busy && canHide;
            showHiddenChanges.IsEnabled = !busy;
            dataFileList.IsEnabled = !busy;
            resourceHistory.IsEnabled = !IsDataFileTab && !busy && hasSnapshot && snapshot.HasHead;
            actionBar.Visibility = new[] { createDraft, commitDraft, hideFromMine, initialSnapshot, publish, resourceHistory, exportMineAudit, changeDatafileDestination, rejectAllIncoming, applyToWin, mergeIncomingFolders, keepMine, acceptIncoming }.Any(button => button.Visibility == Visibility.Visible)
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
