using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public sealed partial class GitCollaborationWindow
    {
        private Snapshot snapshot;
        private readonly HashSet<string> appliedBundleKeys = new(StringComparer.OrdinalIgnoreCase);

        private static Change[] PartChanges(Change bundle) =>
            bundle.Parts.Count > 0 ? bundle.Parts.ToArray() : new[] { bundle };

        private static CollaborationMineHidden.Resource AsHiddenResource(Change bundle) =>
            new(bundle.BundleKey, PartChanges(bundle).Select(part => (part.Path, part.Status)).ToArray());

        private bool IsHiddenMinePath(string path)
        {
            if (snapshot == null || snapshot.HiddenMine.Count == 0)
                return false;
            if (snapshot.LocalRenames.Length > 0 && RenameManifest.IncludesPath(snapshot.LocalRenames, path))
                return snapshot.HiddenMine.ContainsKey(CollaborationCustomBundles.RenameBundleKey);
            string key = CollaborationResourceBundles.KeyForPath(path);
            var definition = snapshot.LocalBundles.FirstOrDefault(b => b.Path == path || b.Members.Contains(key, StringComparer.OrdinalIgnoreCase));
            return snapshot.HiddenMine.ContainsKey(definition?.Key ?? key);
        }

        private string ApplyMarkerKey(Change bundle) =>
            (snapshot?.Root ?? string.Empty) + "\0" +
            (bundle.Incoming ? snapshot?.UpstreamRevision : "mine") + "\0" + bundle.BundleKey;

        private List<Change> GroupChanges(IEnumerable<Change> files)
        {
            Change[] source = files.ToArray();
            bool fromIncoming = source.FirstOrDefault()?.Incoming == true;
            var definitions = fromIncoming ? snapshot?.IncomingBundles : snapshot?.LocalBundles;
            var renames = fromIncoming ? snapshot?.IncomingRenames : snapshot?.LocalRenames;
            var members = source.ToDictionary(change => change.Path, StringComparer.OrdinalIgnoreCase);
            var groups = new List<Change>();
            foreach (var bundle in CollaborationCustomBundles.Group(source.Select(x => x.Path), definitions, renames))
            {
                Change[] parts = bundle.Paths.Select(path => members[path]).ToArray();
                Change primary = parts.FirstOrDefault(x => IsApplicableGmlPath(x.Path)) ??
                    parts.FirstOrDefault(x => x.Path.EndsWith(".yy", StringComparison.OrdinalIgnoreCase)) ??
                    parts[0];
                string state = parts.Select(x => x.Status).Distinct(StringComparer.Ordinal).Count() == 1
                    ? parts[0].Status : "Changed";
                var grouped = new Change(primary.Path, state, primary.Incoming,
                    parts.Any(x => x.ConflictRisk), parts.Any(x => x.CanApplyToWin))
                {
                    Parts = parts,
                    CustomKey = bundle.Kind == "Bundle" ? bundle.Key : null,
                    CustomName = bundle.Kind == "Bundle" ? bundle.Name : null,
                    AppliedToDataFile = appliedBundleKeys.Contains(
                        (snapshot?.Root ?? string.Empty) + "\0" +
                        (primary.Incoming ? snapshot?.UpstreamRevision : "mine") + "\0" + bundle.Key)
                };
                groups.Add(grouped);
            }
            return groups;
        }

        private static bool CanApplyBundle(Change bundle, bool fromIncoming)
        {
            Change[] files = PartChanges(bundle);
            if (bundle.BundleKey == CollaborationCustomBundles.RenameBundleKey)
            {
                var manifest = files.FirstOrDefault(x => BridgeResourceBundleApply.IsRenameManifestPath(x.Path));
                return manifest != null && !files.Any(x => x.ConflictRisk) &&
                    (fromIncoming ? manifest.CanApplyToWin : manifest.Status is "Modified" or "Untracked");
            }
            if (bundle.CustomKey != null)
                return fromIncoming && files.Length != 0 && files.All(x => !x.ConflictRisk &&
                    (x.CanApplyToWin || CollaborationCodeTooltips.IsResourcePath(x.Path) ||
                     CollaborationCustomBundles.IsDefinitionPath(x.Path) || IsCodeMetadataPath(x.Path)));
            if (files.Length != 0 && files.All(x => ProjectState.IsRoomResourcePath(x.Path)))
                return fromIncoming && files.All(x => !x.ConflictRisk && x.CanApplyToWin);
            if (files.Length == 0 || files.Any(x => x.ConflictRisk || (x.Status == "Deleted" &&
                !(fromIncoming && x.CanApplyToWin && ProjectState.is_script_path(x.Path)))))
                return false;
            if (fromIncoming && files.All(part => IncomingFiles.IsSupportedPath(part.Path) ||
                CollaborationCodeTooltips.IsResourcePath(part.Path)))
                return true;
            if (files.Length == 1 &&
                string.Equals(files[0].Path, RenameJournal.Path,
                    StringComparison.OrdinalIgnoreCase))
                return fromIncoming;
            if (files.Length == 1 &&
                BridgeResourceBundleApply.IsRenameManifestPath(files[0].Path))
                return fromIncoming ? files[0].CanApplyToWin :
                    files[0].Status == "Modified" || files[0].Status == "Untracked";
            bool code = files.Any(x => IsApplicableGmlPath(x.Path)) ||
                files.All(x => CollaborationCodeMetadataSync.IsCodeMetadataPath(x.Path));
            bool resource = files.Any(x => BridgeResourceBundleApply.IsApplicableResourcePath(x.Path));
            if (code == resource)
                return false;
            if (!files.All(x => (code ? IsApplicableGmlPath(x.Path) || IsCodeMetadataPath(x.Path)
                                      : BridgeResourceBundleApply.IsApplicableResourcePath(x.Path))))
                return false;
            return files.All(x => fromIncoming
                ? x.CanApplyToWin || (code && IsCodeMetadataPath(x.Path))
                : x.Status == "Modified" || x.Status == "Untracked");
        }

        private static bool IsRelevantIncomingBundle(Change bundle)
        {
            Change[] parts = PartChanges(bundle);
            if (bundle.CustomKey != null || parts.All(p => ProjectState.IsRoomResourcePath(p.Path))) return true;
            if (parts.Length == 1 &&
                string.Equals(parts[0].Path, RenameJournal.Path,
                    StringComparison.OrdinalIgnoreCase))
                return !parts[0].ConflictRisk && parts[0].Status != "Deleted";
            if (parts.Length == 0 || parts.Any(part => part.Status == "Deleted" &&
                !(part.CanApplyToWin && ProjectState.is_script_path(part.Path))))
                return false;
            if (parts.All(part => !part.ConflictRisk &&
                (IncomingFiles.IsSupportedPath(part.Path) ||
                 CollaborationCodeTooltips.IsResourcePath(part.Path))))
                return true;
            if (parts.Length == 1 &&
                ProjectState.IsNativeFolderLayoutPath(parts[0].Path))
                return true;
            if (parts.Any(part => IsApplicableGmlPath(part.Path) || IsCodeMetadataPath(part.Path)) &&
                parts.All(part => IsApplicableGmlPath(part.Path) ||
                    IsCodeMetadataPath(part.Path)))
                return true;
            return CanApplyBundle(bundle, true);
        }

        private enum ReviewVisibilityCategory { Code, Sprites, Sounds, Rooms, Other }

        private static ReviewVisibilityCategory VisibilityCategory(Change bundle)
        {
            string key = bundle.BundleKey;
            if (key.StartsWith("sprites/", StringComparison.OrdinalIgnoreCase))
                return ReviewVisibilityCategory.Sprites;
            if (key.StartsWith("sounds/", StringComparison.OrdinalIgnoreCase))
                return ReviewVisibilityCategory.Sounds;
            if (key.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("objects/", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase))
                return ReviewVisibilityCategory.Code;

            Change[] parts = PartChanges(bundle);
            if (parts.Any(part =>
                part.Path.StartsWith("sprites/", StringComparison.OrdinalIgnoreCase)))
                return ReviewVisibilityCategory.Sprites;
            if (parts.Any(part =>
                part.Path.StartsWith("sounds/", StringComparison.OrdinalIgnoreCase)))
                return ReviewVisibilityCategory.Sounds;
            if (parts.Any(part =>
                IsCodePath(part.Path) ||
                part.Path.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) ||
                part.Path.StartsWith("objects/", StringComparison.OrdinalIgnoreCase) ||
                part.Path.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase) ||
                BridgeResourceBundleApply.IsRenameManifestPath(part.Path) ||
                string.Equals(part.Path, RenameJournal.Path,
                    StringComparison.OrdinalIgnoreCase)))
                return ReviewVisibilityCategory.Code;
            if (parts.Any(part => part.Path.StartsWith("rooms/", StringComparison.OrdinalIgnoreCase)))
                return ReviewVisibilityCategory.Rooms;
            return ReviewVisibilityCategory.Other;
        }

        private static bool MatchesResourceSearch(object item, string query)
        {
            if (query.Length == 0)
                return true;
            bool Matches(string value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
            return item switch
            {
                Change change => Matches(change.DisplayName) || Matches(change.BundleKey) ||
                    PartChanges(change).Any(part => Matches(part.Path)),
                DataComparison.Bundle bundle => Matches(bundle.Name) || Matches(bundle.Key) ||
                    bundle.Differences.Any(file => Matches(file.Path)),
                _ => false
            };
        }
    }
}
