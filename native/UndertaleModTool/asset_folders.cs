using System;
using System.Collections.Generic;
using System.Linq;

internal static class asset_folders
{
    internal sealed class Folder
    {
        internal string Name { get; }
        internal string Path { get; }
        internal List<Folder> Children { get; } = new();
        internal List<AssetCollectionStore.Entry> Resources { get; } = new();

        internal Folder(string name, string path)
        {
            Name = name;
            Path = path;
        }
    }

    internal sealed class Category
    {
        internal string Name { get; }
        internal List<Folder> Folders { get; } = new();
        internal HashSet<string> AssignedResourceKeys { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, string> AssignedPaths { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        internal Category(string name) => Name = name;

        internal bool Contains(AssetCollectionStore.Entry entry) =>
            entry != null && AssignedResourceKeys.Contains(ResourceKey(entry));

        internal bool IsAssignedTo(AssetCollectionStore.Entry entry, string folderPath) =>
            entry != null && folderPath != null &&
            AssignedPaths.TryGetValue(ResourceKey(entry), out string assigned) &&
            string.Equals(assigned, folderPath, StringComparison.OrdinalIgnoreCase);

        internal IReadOnlyList<T> GetUnassigned<T>(IEnumerable<T> nativeResources,
            Func<T, AssetCollectionStore.Entry> describe)
        {
            if (describe == null)
                throw new ArgumentNullException(nameof(describe));
            return (nativeResources ?? Enumerable.Empty<T>())
                .Where(item => !Contains(describe(item))).ToArray();
        }
    }

    internal sealed class Plan
    {
        internal IReadOnlyList<Category> Categories { get; }
        internal IReadOnlyList<string> SkippedLegacyPaths { get; }

        internal Plan(IReadOnlyList<Category> categories, IReadOnlyList<string> skipped)
        {
            Categories = categories;
            SkippedLegacyPaths = skipped;
        }

        internal Category GetCategory(string category) =>
            Categories.FirstOrDefault(c => string.Equals(c.Name, category, StringComparison.OrdinalIgnoreCase));
    }

    internal sealed class SearchResult
    {
        internal HashSet<object> Visible { get; } = new(ReferenceEqualityComparer.Instance);
        internal HashSet<object> Expanded { get; } = new(ReferenceEqualityComparer.Instance);
    }

    internal static SearchResult Search(IEnumerable<object> roots,
        Func<object, IEnumerable<object>> getChildren, Func<object, bool> matches)
    {
        var result = new SearchResult();
        bool Visit(object item, bool inherited)
        {
            if (item == null)
                return false;

            bool ownMatch = matches(item);
            bool descendantMatch = false;
            IEnumerable<object> children = getChildren(item);
            if (children != null)
            {
                foreach (object child in children)
                    descendantMatch |= Visit(child, inherited || ownMatch);
                if (ownMatch || descendantMatch)
                    result.Expanded.Add(item);
            }

            if (inherited || ownMatch || descendantMatch)
                result.Visible.Add(item);
            return ownMatch || descendantMatch;
        }

        foreach (object root in roots)
            Visit(root, false);
        return result;
    }

    internal static string ResourceKey(AssetCollectionStore.Entry entry) =>
        (entry?.Type ?? string.Empty) + "\0" + (entry?.Name ?? string.Empty);

    internal static Plan make(
        IEnumerable<string> nativeCategoryNames,
        IEnumerable<AssetCollectionStore.Definition> definitions,
        Func<string, AssetCollectionStore.Entry, bool> isMember)
    {
        if (isMember == null)
            throw new ArgumentNullException(nameof(isMember));

        var categories = new List<Category>();
        var lookup = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in nativeCategoryNames ?? Enumerable.Empty<string>())
        {
            string category = raw?.Trim();
            if (string.IsNullOrEmpty(category) || category.Contains('/') ||
                category.Contains('\\') || lookup.ContainsKey(category))
                continue;
            var item = new Category(category);
            categories.Add(item);
            lookup.Add(category, item);
        }

        var skipped = new List<string>();
        var folders = new Dictionary<string, Folder>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in definitions ?? Enumerable.Empty<AssetCollectionStore.Definition>())
        {
            string full = definition?.Name?.Trim();
            if (string.IsNullOrEmpty(full))
                continue;
            string[] segments = full.Split('/');
            if (segments.Length < 2 || !lookup.TryGetValue(segments[0], out Category category) ||
                segments.Skip(1).Any(s => string.IsNullOrWhiteSpace(s)))
            {
                skipped.Add(full);
                continue;
            }

            string path = category.Name;
            List<Folder> children = category.Folders;
            Folder leaf = null;
            foreach (string segment in segments.Skip(1))
            {
                path += "/" + segment;
                if (!folders.TryGetValue(path, out Folder folder))
                {
                    folder = new Folder(segment, path);
                    folders.Add(path, folder);
                    children.Add(folder);
                }
                leaf = folder;
                children = folder.Children;
            }

            foreach (var entry in definition.Entries ?? Enumerable.Empty<AssetCollectionStore.Entry>())
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Type) ||
                    string.IsNullOrWhiteSpace(entry.Name) || !isMember(category.Name, entry))
                    continue;
                if (category.AssignedResourceKeys.Add(ResourceKey(entry)))
                {
                    category.AssignedPaths.Add(ResourceKey(entry), leaf.Path);
                    leaf.Resources.Add(entry);
                }
            }
        }
        return new Plan(categories, skipped);
    }
}
