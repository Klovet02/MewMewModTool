using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public sealed partial class GitCollaborationWindow
    {
        private readonly Button applyToWin = new() { Content = "Apply to data file", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };

        private async Task ApplySelectedToWin()
        {
            if (busy || snapshot == null || tabs.SelectedIndex is not (0 or 1))
            {
                status.Text = "Choose a Git workspace first.";
                return;
            }

            Snapshot reviewed = snapshot;
            bool fromIncoming = tabs.SelectedIndex == 1;
            Change[] selectedBundles = (fromIncoming ? incoming : mine).SelectedItems.Cast<Change>().ToArray();
            var selection = selectedBundles.SelectMany(PartChanges).ToArray();
            if (selection.Length == 0)
            {
                SetStatus(fromIncoming ? "Select one or more GML, Sprite, Sound, or Shader changes in Incoming." :
                    "Select one or more modified GML, Sprite, Sound, or Shader changes in Mine.");
                return;
            }

            if (fromIncoming && selection.Any(change =>
                string.Equals(change.Path, RenameJournal.Path,
                    StringComparison.OrdinalIgnoreCase)))
            {
                if (selection.Length != 1 || selection[0].ConflictRisk ||
                    selection[0].Status == "Deleted")
                {
                    status.Text = "The incoming function renames do not match this data file. No changes were applied.";
                    return;
                }
                await ApplySelectedFunctionRename();
                return;
            }

            if (selectedBundles.Any(bundle => !CanApplyBundle(bundle, fromIncoming)))
            {
                status.Text = "Select applicable resource bundles.";
                return;
            }

            bool rename = selection.Any(change => BridgeResourceBundleApply.IsRenameManifestPath(change.Path));
            if (rename && (selectedBundles.Length != 1 || selectedBundles[0].BundleKey != CollaborationCustomBundles.RenameBundleKey))
            {
                SetStatus("Select applicable resource bundles.");
                return;
            }
            if (selection.Any(change => change.ConflictRisk))
            {
                SetStatus("Incoming files with conflicts cannot be applied.");
                return;
            }
            if (fromIncoming && !rename && selection.Any(change => !change.CanApplyToWin &&
                !IncomingFiles.IsSupportedPath(change.Path) &&
                !CollaborationCodeTooltips.IsResourcePath(change.Path) &&
                !CollaborationCustomBundles.IsDefinitionPath(change.Path) &&
                !IsCodeMetadataPath(change.Path)))
            {
                SetStatus("Incoming selection contains a deleted or unsupported resource.");
                return;
            }
            if (Application.Current?.MainWindow is not MainWindow main || main.Data == null)
            {
                ShowCollaborationMessage(this, "Apply failed", "MMMT's main window is unavailable.");
                return;
            }
            if (WinEditorSafety.has_pending_changes(main))
            {
                SetStatus("Compile or discard the current code edit before applying Collaboration GML.");
                ShowCollaborationMessage(this, "Apply paused",
                    "MMMT's code editor has uncompiled changes. Compile or discard them first.");
                return;
            }
            var originalData = main.Data;
            string winPath = main.FilePath;
            string root = reviewed.Root;
            string upstream = reviewed.Upstream;
            string reviewedRevision = reviewed.UpstreamRevision;
            try
            {
                win_owner.check_owner(main, root, originalData);
            }
            catch (Exception ex)
            {
                ShowCollaborationMessage(this, "Apply failed", ex.Message);
                return;
            }

            string[] applyPaths = selection.Select(change => change.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string[] codePaths = applyPaths.Where(path => IsApplicableGmlPath(path) ||
                CollaborationCodeMetadataSync.IsCodeMetadataPath(path)).ToArray();
            string[] bridgePaths = applyPaths.Where(BridgeResourceBundleApply.IsApplicableResourcePath).ToArray();
            string[] externalPaths = fromIncoming ? applyPaths.Where(IncomingFiles.IsSupportedPath).ToArray() : Array.Empty<string>();
            string[] tooltipPaths = fromIncoming ? applyPaths.Where(CollaborationCodeTooltips.IsResourcePath).ToArray() : Array.Empty<string>();
            string chapterDirectory = null;
            string[] listing = Array.Empty<string>();
            if (externalPaths.Length != 0)
            {
                try
                {
                    string openDataFile = winPath;
                    chapterDirectory = CollaborationDatafileInstaller.find_chapter_dir(root, openDataFile);
                    listing = CollaborationDatafileInstaller.Preview(chapterDirectory, externalPaths)
                        .Select(target => target.Source + "\n    → " + target.Destination +
                            (target.ReplacesFile ? "  (replace)" : "  (create)")).ToArray();
                }
                catch (Exception ex)
                {
                    SetStatus("Choose a DELTARUNE destination: " + ex.Message);
                    ShowCollaborationMessage(this, "Destination unavailable",
                        ex.Message + "\n\nUse Change destination to select the correct chapter folder.");
                    return;
                }
            }

            string[] metadataMissing = Array.Empty<string>();
            if (fromIncoming && !rename && codePaths.Any(path => IsApplicableGmlPath(path) ||
                    CollaborationNewGmlImport.ObjectNameForMetadataPath(path) != null))
            {
                try
                {
                    codePaths = GmlWorkspaceApply.ExpandIncomingNewObjectEvents(
                        originalData, root, reviewedRevision, codePaths);
                    metadataMissing = GmlWorkspaceApply.MissingIncomingObjectDefinitions(
                        originalData, root, reviewedRevision, codePaths);
                    applyPaths = applyPaths.Concat(codePaths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    var approved = new HashSet<string>(codePaths, StringComparer.OrdinalIgnoreCase);
                    if (reviewed.Incoming.Any(change => approved.Contains(change.Path) &&
                        (change.ConflictRisk || (!change.CanApplyToWin && !IsCodeMetadataPath(change.Path)))))
                    {
                        status.Text = "Some required object events have unresolved changes. Review them before applying.";
                        return;
                    }
                }
                catch (Exception ex)
                {
                    status.Text = "Cannot prepare incoming object: " + ex.Message;
                    ShowCollaborationMessage(this, "Apply failed", ex.Message);
                    return;
                }
            }

            CollaborationMineAudit.Identity reviewedMine = null;
            string[] reviewedMinePaths = null;
            if (!fromIncoming)
            {
                try
                {
                    var paths = new HashSet<string>(applyPaths, StringComparer.Ordinal);
                    if (!rename)
                    {
                        foreach (string path in codePaths)
                        {
                            string[] parts = path.Split('/');
                            paths.Add(parts[0] + "/" + parts[1] + "/" + parts[1] + ".yy");
                        }
                        foreach (string prefix in bridgePaths.Select(path => string.Join("/", path.Split('/').Take(2)) + "/").Distinct(StringComparer.Ordinal))
                            paths.UnionWith(CollaborationMineAudit.RequireGit(root, "ls-files", "--cached", "--others", "--exclude-standard", "-z", "--", prefix)
                                .Split('\0', StringSplitOptions.RemoveEmptyEntries));
                    }
                    reviewedMinePaths = paths.ToArray();
                    reviewedMine = CollaborationMineAudit.Capture(root, upstream, reviewedMinePaths);
                    if (reviewedMine.Head != reviewed.HeadRevision || reviewedMine.Upstream != (reviewedRevision ?? "") || reviewedMine.Branch != reviewed.Branch)
                        throw new InvalidOperationException("Mine changed since the last review. Refresh Collaboration first.");
                }
                catch (Exception ex)
                {
                    ShowCollaborationMessage(this, "Apply failed", ex.Message);
                    return;
                }
            }
            string applyTitle = fromIncoming ? "Apply incoming to data file" : "Apply to data file";
            int resourceCount = CollaborationResourceBundles.GroupPaths(applyPaths).Count;
            string logicalDescription = resourceCount + (resourceCount == 1 ? " resource" : " resources");
            string[] extraPaths = applyPaths.Except(selection.Select(change => change.Path),
                StringComparer.OrdinalIgnoreCase).ToArray();
            string question = "Apply " + logicalDescription + " to the open data file?";
            if (rename)
                question = "Apply the resource renames to the open data file?";
            if (extraPaths.Length > 0)
                question += "\n\n" + string.Join("\n", extraPaths.Take(15)) +
                    (extraPaths.Length > 15 ? "\n…" : "");
            if (metadataMissing.Length > 0)
                question += "\n\nNo object .yy definition was shared for: " +
                    string.Join(", ", metadataMissing) +
                    "\nMMMT can recreate these objects and events with default settings, " +
                    "but original sprite, parent, and other object properties cannot be recovered.";
            if (listing.Length > 0)
                question += "\n\nCopy to:\n" + string.Join("\n", listing.Take(20)) +
                    (listing.Length > 20 ? "\n… and more" : "");
            if (!ShowCollaborationQuestion(this, applyTitle, question, "Apply"))
                return;

            if (workspaceClosed || busy || !ReferenceEquals(snapshot, reviewed) ||
                !ReferenceEquals(main.Data, originalData) || main.FilePath != winPath)
                return;
            mutationBusy = true;
            try
            {
                SetBusy(true);
                SetStatus("Applying...");
                if (fromIncoming && (Git(root, "rev-parse", "HEAD").Output.Trim() != reviewed.HeadRevision ||
                    Git(root, "rev-parse", "--verify", upstream).Output.Trim() != reviewedRevision ||
                    Git(root, "branch", "--show-current").Output.Trim() != reviewed.Branch))
                    throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
                if (!fromIncoming && CollaborationMineAudit.Capture(root, upstream, reviewedMinePaths) != reviewedMine)
                    throw new InvalidOperationException("Mine changed since the last review. Refresh Collaboration first.");
                win_owner.check_owner(main, root, originalData);
                if (WinEditorSafety.has_pending_changes(main))
                    throw new InvalidOperationException("The Code Editor has uncompiled changes. Compile or discard them first.");
                if (externalPaths.Length > 0 && CollaborationDatafileInstaller.find_chapter_dir(root, winPath) != chapterDirectory)
                    throw new InvalidOperationException("Choose the destination chapter folder first.");
                int applied;
                int alreadyApplied;
                if (rename)
                {
                    var result = await BridgeResourceBundleApply.ApplyRenameManifestAsync(main, root, upstream,
                        fromIncoming, reviewedRevision, applyPaths);
                    applied = result.Applied;
                    alreadyApplied = result.AlreadyApplied;
                }
                else if (codePaths.Length > 0 || bridgePaths.Length > 0)
                {
                    var result = await BridgeResourceBundleApply.ApplyMixedIncomingAsync(main, root, upstream,
                        reviewedRevision, bridgePaths, codePaths, applyPaths, chapterDirectory, reviewedMine, reviewedMinePaths);
                    applied = result.Applied + externalPaths.Length + tooltipPaths.Length;
                    alreadyApplied = result.AlreadyApplied;
                }
                else
                {
                    if (applyPaths.Any(path => !IncomingFiles.IsSupportedPath(path) &&
                        !CollaborationCodeTooltips.IsResourcePath(path) && !CollaborationCustomBundles.IsDefinitionPath(path)))
                        throw new InvalidOperationException("The selected incoming changes include unsupported files.");
                    bool oldMainEnabled = main.IsEnabled;
                    main.IsEnabled = false;
                    try
                    {
                        var result = await Task.Run(() => IncomingFiles.AcceptUnifiedAsync(root, upstream,
                            reviewedRevision, applyPaths, chapterDirectory));
                        applied = result.FileCount;
                        alreadyApplied = applyPaths.Length - applied;
                    }
                    finally
                    {
                        main.IsEnabled = oldMainEnabled;
                    }
                }
                string completionStatus = applied == 0
                    ? "The selected resource" + (alreadyApplied == 1 ? " already matches" : "s already match") + " the data file."
                    : "Applied " + applied + " resource" + (applied == 1 ? "" : "s") + " to the open data file.";
                var current = await Task.Run(() => Inspect(root, readOnly: true));
                snapshot = fromIncoming && current.UpstreamRevision == reviewedRevision && current.Branch == reviewed.Branch &&
                    current.Incoming.Count == 0 && !current.HeadsMatch
                    ? await InspectAndFinalizeIncoming(root, current) : current;
                DisplaySnapshot();
                SetStatus(completionStatus);
            }
            catch (Exception ex)
            {
                SetStatus("Apply failed: " + ex.Message);
                ShowCollaborationMessage(this, "Apply failed", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
        }

        private async Task ApplySelectedFunctionRename()
        {
            if (snapshot == null ||
                Application.Current?.MainWindow is not UndertaleModTool.MainWindow main)
                return;
            Snapshot reviewed = snapshot;
            var original = main.Data;
            string winPath = main.FilePath;
            if (!ShowCollaborationQuestion(this, "Apply incoming to data file",
                "Apply 1 resource to the open data file?", "Apply"))
                return;
            if (workspaceClosed || busy || !ReferenceEquals(snapshot, reviewed) ||
                !ReferenceEquals(main.Data, original) || main.FilePath != winPath)
                return;
            string root = reviewed.Root;
            string upstream = reviewed.Upstream;
            string revision = reviewed.UpstreamRevision;
            mutationBusy = true;
            SetBusy(true);
            SetStatus("Applying...");
            try
            {
                if (Git(root, "rev-parse", "HEAD").Output.Trim() != reviewed.HeadRevision ||
                    Git(root, "rev-parse", "--verify", upstream).Output.Trim() != revision ||
                    Git(root, "branch", "--show-current").Output.Trim() != reviewed.Branch)
                    throw new InvalidOperationException("Incoming changed since review. Refresh and retry.");
                var outcome = await IncomingRename.ApplyAsync(
                    main, root, upstream, revision,
                    new[] { RenameJournal.Path });
                int applied = outcome.Applied;
                if (applied == 0)
                    SetStatus("The selected resource already matches the data file.");
                else
                    SetStatus("Applied " + applied + " " +
                        (applied == 1 ? "resource" : "resources") +
                        " to the open data file.");
                string completionStatus = status.Text;
                var current = await Task.Run(() => Inspect(root, readOnly: true));
                snapshot = current.UpstreamRevision == revision && current.Branch == reviewed.Branch &&
                    current.Incoming.Count == 0 && !current.HeadsMatch
                    ? await InspectAndFinalizeIncoming(root, current) : current;
                DisplaySnapshot();
                SetStatus(completionStatus);
            }
            catch (Exception ex)
            {
                status.Text = "Apply failed: " + ex.Message;
                ShowCollaborationMessage(this, "Apply failed", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
        }

    }
}
