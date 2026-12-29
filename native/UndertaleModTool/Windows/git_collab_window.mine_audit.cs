using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public sealed partial class GitCollaborationWindow
    {
        private sealed record AuditGroup(string GroupKey, string DisplayName, string Kind, string Status,
            string Category, bool Displayed, bool Hidden, bool MatchesSearch, string[] ResourceAliases, string[] SelectableAliases,
            string[] AmbiguousAliases, bool SelectorEligible, string[] ChangedPaths, string[] DependencyPaths,
            string[] DependencyGroupKeys, string[] ExistingChangeGroupIds, string AssignmentState,
            bool CanNameChanges, string DependencyError);

        private async Task ExportMineAudit()
        {
            if (!PrivateConfiguration.IsOsmo || busy || snapshot?.HasHead != true || tabs.SelectedIndex != 0)
                return;
            var reviewed = snapshot;
            var dialog = new SaveFileDialog
            {
                Title = "Export Mine audit", Filter = "JSON (*.json)|*.json", DefaultExt = ".json",
                AddExtension = true, OverwritePrompt = true, FileName = "MMMT-Mine-audit.json"
            };
            if (dialog.ShowDialog(this) != true || busy || workspaceClosed || !ReferenceEquals(snapshot, reviewed))
                return;
            var groups = GroupChanges(reviewed.Mine).ToArray();
            var displayed = mineResources.Where(row => MatchesResourceSearch(row, resourceSearch.Text.Trim())).Select(row => row.BundleKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var filters = new { Code = showCode.IsChecked == true, Sprites = showSprites.IsChecked == true,
                Sounds = showSounds.IsChecked == true, Rooms = showRooms.IsChecked == true, Other = showOther.IsChecked == true,
                Search = resourceSearch.Text };
            var openedData = (Application.Current?.MainWindow as UndertaleModTool.MainWindow)?.Data;
            var paths = reviewed.Mine.Select(part => part.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var metadataPaths = paths.Select(CollaborationMineAudit.CompanionMetadata).Where(path => path != null)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var identityPaths = paths.Concat(metadataPaths).ToArray();
            SetBusy(true);
            try
            {
                SetStatus("Exporting Mine audit…");
                var start = await Task.Run(() => CollaborationMineAudit.Capture(reviewed.Root, reviewed.Upstream, identityPaths));
                var inspected = await Task.Run(() => Inspect(reviewed.Root, readOnly: true));
                string Inventory(Snapshot value) => JsonSerializer.Serialize(new
                {
                    value.Branch, value.HeadRevision, value.Upstream, value.UpstreamRevision,
                    Mine = value.Mine.Select(part => new { part.Path, part.Status }).ToArray(),
                    value.LocalRenames, value.LocalBundles,
                    Hidden = value.HiddenMine.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray()
                });
                if (workspaceClosed || !ReferenceEquals(snapshot, reviewed) || Inventory(inspected) != Inventory(reviewed) ||
                    start.Head != inspected.HeadRevision || start.Upstream != (inspected.UpstreamRevision ?? ""))
                    throw new IOException("Mine changed since the last review. Refresh Collaboration first.");
                var drafts = CollaborationDraftStore.Read(reviewed.Root);
                var byPath = groups.SelectMany(row => PartChanges(row).Select(part => (part.Path, row.BundleKey)))
                    .ToDictionary(pair => pair.Path, pair => pair.BundleKey, StringComparer.OrdinalIgnoreCase);
                bool renameManifestPresent = reviewed.Mine.Any(c => BridgeResourceBundleApply.IsRenameManifestPath(c.Path) && c.Status != "Deleted");
                bool Draftable(Change part) => IsDraftableMineChange(part, renameManifestPresent);
                var available = reviewed.Mine.Where(Draftable).ToArray();
                var aliases = groups.ToDictionary(row => row.BundleKey,
                    row => MineResourceAliases(row, reviewed).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), StringComparer.OrdinalIgnoreCase);
                var aliasIndex = aliases.SelectMany(pair => pair.Value.Select(name => (Name: name, Key: pair.Key)))
                    .ToLookup(pair => pair.Name, pair => pair.Key, StringComparer.OrdinalIgnoreCase);
                var auditGroups = new List<AuditGroup>();
                foreach (Change row in groups)
                {
                    Change[] parts = PartChanges(row);
                    bool hidden = reviewed.HiddenMine.ContainsKey(row.BundleKey);
                    string[] ownPaths = parts.Select(part => part.Path).ToArray();
                    bool selectable = parts.All(part => Draftable(part) && !IsHiddenMinePath(part.Path));
                    string error = null;
                    string[] closure = Array.Empty<string>();
                    var explicitParts = parts.Where(part => Draftable(part) && !IsHiddenMinePath(part.Path)).ToArray();
                    if (explicitParts.Length != 0)
                    {
                        try
                        {
                            closure = ExpandMineDraftSelection(explicitParts, available, reviewed.Root, readOnly: true)
                                .Select(part => part.Path).ToArray();
                        }
                        catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
                    }
                    var closureSet = closure.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var membership = drafts.Where(draft => (draft.Resources ?? Array.Empty<string>())
                        .Any(path => closureSet.Contains(path) || ownPaths.Contains(path, StringComparer.OrdinalIgnoreCase))).ToArray();
                    bool canName = error == null && closure.Length > 0 && !closure.Any(IsHiddenMinePath) &&
                        (membership.Length == 0 || (membership.Length == 1 && closure.All(path => membership[0].Resources.Contains(path, StringComparer.OrdinalIgnoreCase))));
                    string assignment = membership.Length == 0 ? (parts.Any(Draftable) ? "Unassigned" : "NotEligible") : membership.Length == 1 &&
                        ownPaths.All(path => membership[0].Resources.Contains(path, StringComparer.OrdinalIgnoreCase)) ? "Assigned" : "Mixed";
                    auditGroups.Add(new AuditGroup(row.BundleKey, row.DisplayName,
                        row.CustomKey == null ? CollaborationResourceBundles.KindForKey(row.BundleKey) : "Bundle", row.Status,
                        VisibilityCategory(row).ToString(), displayed.Contains(row.BundleKey), hidden,
                        MatchesResourceSearch(row, filters.Search.Trim()), aliases[row.BundleKey],
                        aliases[row.BundleKey].Where(name => selectable && aliasIndex[name].Count() == 1).ToArray(),
                        aliases[row.BundleKey].Where(name => aliasIndex[name].Count() != 1).ToArray(), selectable && aliases[row.BundleKey].Any(name => aliasIndex[name].Count() == 1), ownPaths, closure,
                        closure.Select(path => byPath[path]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                        membership.Select(draft => draft.Id).ToArray(), assignment, canName, error));
                }
                await Task.Run(() =>
                {
                    string committedBase = reviewed.Mine.Any(part => part.Status == "Committed")
                        ? CollaborationMineAudit.RequireGit(reviewed.Root, "merge-base", start.Upstream, start.Head).Trim() : start.Head;
                    var headTree = CollaborationIncomingAcceptance.ReadTree(reviewed.Root, start.Head, identityPaths, includeSize: true);
                    var baseTree = committedBase == start.Head ? headTree : CollaborationIncomingAcceptance.ReadTree(reviewed.Root, committedBase, identityPaths, includeSize: true);
                    CollaborationMineAudit.FileComparison Compare(string path, string status)
                    {
                        bool committed = status == "Committed";
                        var before = (committed ? baseTree : headTree).GetValueOrDefault(path);
                        return CollaborationMineAudit.Compare(reviewed.Root, path, status, committed ? committedBase : start.Head,
                            committed ? start.Head : null, before, committed ? headTree.GetValueOrDefault(path) : null);
                    }
                    var files = reviewed.Mine.Select(part => Compare(part.Path, part.Status)).ToArray();
                    var binaryMetadata = reviewed.Mine.Where(part => CollaborationMineAudit.CompanionMetadata(part.Path) != null &&
                        !part.Path.EndsWith(".yy", StringComparison.OrdinalIgnoreCase))
                        .Select(part => (Path: CollaborationMineAudit.CompanionMetadata(part.Path), Committed: part.Status == "Committed"))
                        .Distinct().Select(pair =>
                        {
                            var before = (pair.Committed ? baseTree : headTree).GetValueOrDefault(pair.Path);
                            var after = headTree.GetValueOrDefault(pair.Path);
                            string afterPath = CollaborationMineAudit.SafePath(reviewed.Root, pair.Path);
                            string previous = before?.Type == "blob" && before.Mode != "120000" ?
                                CollaborationMineAudit.RequireGit(reviewed.Root, "cat-file", "blob", before.Blob) : null;
                            string next = pair.Committed ? (after?.Type == "blob" && after.Mode != "120000" ?
                                CollaborationMineAudit.RequireGit(reviewed.Root, "cat-file", "blob", after.Blob) : null) :
                                File.Exists(afterPath) ? File.ReadAllText(afterPath) : null;
                            return new { pair.Path, pair.Committed, Before = previous, After = next };
                        }).ToArray();
                    var end = CollaborationMineAudit.Capture(reviewed.Root, reviewed.Upstream, identityPaths);
                    if (start != end)
                        throw new IOException("Mine changed during audit export. Refresh Collaboration first.");
                    var document = new
                    {
                        SchemaVersion = 1, MewMewVersion = typeof(GitCollaborationWindow).Assembly.GetName().Version.ToString(),
                        ExportedUtc = DateTimeOffset.UtcNow, Snapshot = start, reviewed.Upstream, CommittedBase = committedBase,
                        DisplayedMineCount = displayed.Count, NonHiddenGroupCount = auditGroups.Count(group => !group.Hidden),
                        TotalGroupCount = auditGroups.Count, ChangedFileCount = files.Length, Visibility = filters,
                        DisplayedGroupKeys = groups.Where(group => displayed.Contains(group.BundleKey)).Select(group => group.BundleKey).ToArray(),
                        ResourceGroups = auditGroups, Files = files, BinaryResourceMetadata = binaryMetadata,
                        AssetRenames = reviewed.LocalRenames, CustomBundles = reviewed.LocalBundles,
                        ExistingChangeGroups = drafts
                    };
                    CollaborationMineAudit.WriteOutsideWorkspace(dialog.FileName, reviewed.Root, document);
                });
                if (workspaceClosed)
                    return;
                if (!ReferenceEquals(snapshot, reviewed) || !ReferenceEquals(openedData,
                    (Application.Current?.MainWindow as UndertaleModTool.MainWindow)?.Data))
                    SetStatus("Mine audit exported. The open data file or review has changed.");
                else
                    SetStatus("Mine audit exported.");
            }
            catch (Exception ex)
            {
                if (workspaceClosed)
                    return;
                SetStatus("Mine audit export failed: " + ex.Message);
                ShowCollaborationMessage(this, "Mine audit export failed", ex.Message);
            }
            finally { SetBusy(false); }
        }
    }
}
