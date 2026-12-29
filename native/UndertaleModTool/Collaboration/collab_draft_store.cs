using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationDraftStore
    {
        internal const string DeletedResourceHash = "MMMT:tracked-deletion:v1";

        internal sealed record Draft(string Id, string Title, string Description,
            string Category, string[] Resources, DateTimeOffset CreatedAt,
            Dictionary<string, string> ResourceHashes);
        internal static readonly string[] Categories =
            { "Translation", "Gameplay", "Assets", "Bug fix", "Adjustment", "Other" };

        private static string StorePath(string root)
        {
            string dotGit = Path.Combine(root, ".git");
            if (Directory.Exists(dotGit))
                return Path.Combine(dotGit, "mmmt-collaboration", "drafts.json");
            if (File.Exists(dotGit))
            {
                string marker = File.ReadAllText(dotGit).Trim();
                if (!marker.StartsWith("gitdir: ", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Unsupported Git workspace layout.");
                string gitdir = marker.Substring(8).Trim();
                string resolved = Path.GetFullPath(Path.IsPathRooted(gitdir)
                    ? gitdir : Path.Combine(root, gitdir));
                if (!Directory.Exists(resolved))
                    throw new InvalidOperationException("Git metadata directory is missing.");
                return Path.Combine(resolved, "mmmt-collaboration", "drafts.json");
            }
            throw new InvalidOperationException("Git workspace metadata was not found.");
        }

        internal static IReadOnlyList<Draft> Read(string root)
        {
            string path = StorePath(root);
            if (!File.Exists(path))
                return Array.Empty<Draft>();
            var drafts = JsonSerializer.Deserialize<List<Draft>>(File.ReadAllText(path, Encoding.UTF8));
            if (drafts == null)
                return Array.Empty<Draft>();
            return drafts.Select(draft =>
            {
                string category = draft.Category == "Refactor" ? "Adjustment" : draft.Category;
                return draft.Category == category ? draft : draft with { Category = category };
            }).ToArray();
        }

        internal static Draft Save(string root, string title, string description,
            string category, IEnumerable<string> resources)
        {
            if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > 120 ||
                title.Contains('\n') || title.Contains('\r'))
                throw new ArgumentException("A single-line title of 1-120 characters is required.");
            if (!Categories.Contains(category, StringComparer.Ordinal))
                throw new ArgumentException("Unknown change category.");
            var paths = resources.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            if (paths.Length == 0)
                throw new ArgumentException("Select at least one resource.");
            if (paths.Any(x => !ProjectState.IsReviewablePath(x)))
                throw new ArgumentException("Draft includes an invalid project path.");
            var drafts = Read(root).ToList();
            var occupied = new HashSet<string>(drafts.SelectMany(d => d.Resources), StringComparer.OrdinalIgnoreCase);
            if (paths.Any(occupied.Contains))
                throw new InvalidOperationException("A selected resource already belongs to a draft group.");
            var hashes = CaptureHashes(root, paths);
            var draft = new Draft(Guid.NewGuid().ToString("N"), title.Trim(),
                (description ?? "").Trim(), category, paths, DateTimeOffset.UtcNow, hashes);
            drafts.Add(draft);
            Write(root, drafts);
            return draft;
        }

        internal sealed record FileUpdatePlan(Draft Original, Draft Replacement,
            string[] Added, string[] Removed, string[] Updated);

        internal static int PruneCleanTrackedMembers(string root)
        {
            var drafts = Read(root).ToList();
            var clean = CollaborationCommit.FindCleanTrackedResources(root,
                drafts.SelectMany(draft => draft.Resources ?? Array.Empty<string>()));
            if (clean.Count == 0)
                return 0;

            int removed = 0;
            for (int i = 0; i < drafts.Count; i++)
            {
                var draft = drafts[i];
                if (draft.Resources == null || draft.ResourceHashes == null ||
                    draft.Resources.Length == 0)
                    continue;
                string[] stale = draft.Resources.Where(clean.Contains).ToArray();
                if (stale.Length == 0 || stale.Length == draft.Resources.Length)
                    continue;

                string[] remaining = draft.Resources.Where(path => !clean.Contains(path)).ToArray();
                var hashes = new Dictionary<string, string>(draft.ResourceHashes, StringComparer.Ordinal);
                foreach (string path in stale)
                    hashes.Remove(path);
                drafts[i] = draft with { Resources = remaining, ResourceHashes = hashes };
                removed += stale.Length;
            }
            if (removed > 0)
                Write(root, drafts);
            return removed;
        }

        private static bool SameDraft(Draft left, Draft right)
        {
            if (left == null || right == null ||
                left.Id != right.Id || left.Title != right.Title ||
                left.Description != right.Description || left.Category != right.Category ||
                left.CreatedAt != right.CreatedAt ||
                left.Resources == null || right.Resources == null ||
                !left.Resources.SequenceEqual(right.Resources) ||
                left.ResourceHashes == null || right.ResourceHashes == null ||
                left.ResourceHashes.Count != right.ResourceHashes.Count)
                return false;
            return left.ResourceHashes.All(pair =>
                right.ResourceHashes.TryGetValue(pair.Key, out string hash) &&
                string.Equals(hash, pair.Value, StringComparison.Ordinal));
        }

        private static Dictionary<string, string> CaptureHashes(string root, string[] paths)
        {
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string relative in paths)
            {
                if (!ProjectState.IsReviewablePath(relative))
                    throw new ArgumentException("Draft includes an invalid project path.");
                string absolute = baseline_check.SafePath(root, relative);
                if (!File.Exists(absolute))
                {
                    if (Directory.Exists(absolute) ||
                        !CollaborationCommit.IsTrackedDeletion(root, relative))
                        throw new InvalidOperationException("Resource is missing or unsafe: " + relative);
                    hashes.Add(relative, DeletedResourceHash);
                    continue;
                }
                if ((File.GetAttributes(absolute) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Resource is missing or unsafe: " + relative);
                hashes.Add(relative, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(absolute))));
            }
            return hashes;
        }

        internal static FileUpdatePlan PreviewFileUpdate(string root, Draft original,
            IEnumerable<string> selectedPaths)
        {
            ArgumentNullException.ThrowIfNull(original);
            ArgumentNullException.ThrowIfNull(selectedPaths);
            string[] paths = selectedPaths.Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
            var clean = CollaborationCommit.FindCleanTrackedResources(root, paths);
            paths = paths.Where(path => !clean.Contains(path)).ToArray();
            if (paths.Length == 0)
                throw new ArgumentException("Select at least one uncommitted resource.");
            var drafts = Read(root);
            Draft current = drafts.FirstOrDefault(d => d.Id == original.Id);
            if (current == null)
                throw new InvalidOperationException("Draft no longer exists.");
            if (!SameDraft(current, original))
                throw new InvalidOperationException(
                    "A selected change group changed or was deleted. Refresh before committing.");
            var occupied = drafts.Where(d => d.Id != current.Id)
                .SelectMany(d => d.Resources ?? Array.Empty<string>())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (paths.Any(occupied.Contains))
                throw new InvalidOperationException("A selected resource already belongs to a draft group.");
            var hashes = CaptureHashes(root, paths);
            var oldPaths = new HashSet<string>(current.Resources, StringComparer.OrdinalIgnoreCase);
            var newPaths = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            string[] added = paths.Where(path => !oldPaths.Contains(path)).ToArray();
            string[] removed = current.Resources.Where(path => !newPaths.Contains(path)).ToArray();
            string[] updated = paths.Where(path =>
                oldPaths.Contains(path) &&
                (!current.ResourceHashes.TryGetValue(path, out string oldHash) ||
                 !string.Equals(oldHash, hashes[path], StringComparison.Ordinal))).ToArray();
            var replacement = current with { Resources = paths, ResourceHashes = hashes };
            return new FileUpdatePlan(current, replacement, added, removed, updated);
        }

        internal static void UpdateFiles(string root, FileUpdatePlan preview)
        {
            ArgumentNullException.ThrowIfNull(preview);
            FileUpdatePlan verified = PreviewFileUpdate(root, preview.Original,
                preview.Replacement.Resources);
            if (!SameDraft(verified.Replacement, preview.Replacement))
                throw new InvalidOperationException(
                    "A selected change group changed or was deleted. Refresh before committing.");
            var drafts = Read(root).ToList();
            int index = drafts.FindIndex(d => d.Id == preview.Original.Id);
            if (index < 0 || !SameDraft(drafts[index], preview.Original))
                throw new InvalidOperationException(
                    "A selected change group changed or was deleted. Refresh before committing.");
            drafts[index] = verified.Replacement;
            Write(root, drafts);
        }

        internal static void Rename(string root, string id, string title, string description, string category)
        {
            if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > 120 ||
                title.Contains('\n') || title.Contains('\r'))
                throw new ArgumentException("A single-line title of 1-120 characters is required.");
            if (!Categories.Contains(category, StringComparer.Ordinal))
                throw new ArgumentException("Unknown change category.");
            var drafts = Read(root).ToList();
            int index = drafts.FindIndex(d => d.Id == id);
            if (index < 0)
                throw new InvalidOperationException("Draft no longer exists.");
            drafts[index] = drafts[index] with
            {
                Title = title.Trim(),
                Description = (description ?? "").Trim(),
                Category = category
            };
            Write(root, drafts);
        }

        internal static void Delete(string root, string id)
        {
            var drafts = Read(root).ToList();
            if (drafts.RemoveAll(d => d.Id == id) == 0)
                throw new InvalidOperationException("Draft no longer exists.");
            Write(root, drafts);
        }

        private static void Write(string root, List<Draft> drafts)
        {
            string path = StorePath(root);
            AtomicFileWrite.WriteText(path, JsonSerializer.Serialize(drafts,
                new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
        }
    }
}
