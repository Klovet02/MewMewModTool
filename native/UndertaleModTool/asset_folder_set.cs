using System;
using System.Collections;
using System.Collections.Generic;

internal static class NativeAssetFolderAssignment
{
    internal static object GetSingleAppendedResource(IList resources, int previousCount) =>
        resources != null && previousCount >= 0 && previousCount < resources.Count &&
        resources.Count - previousCount == 1 ? resources[previousCount] : null;

    internal static IReadOnlyList<object> GetNewResources(IList resources, HashSet<object> previous)
    {
        var added = new List<object>();
        if (resources == null || previous == null)
            return added;

        var seen = new HashSet<object>(previous, ReferenceEqualityComparer.Instance);
        foreach (object resource in resources)
            if (resource != null && seen.Add(resource))
                added.Add(resource);
        return added;
    }

    internal static bool RemapEntries(List<AssetCollectionStore.Entry> entries,
        IReadOnlyDictionary<string, AssetCollectionStore.Entry> replacements)
    {
        if (entries == null || replacements == null || replacements.Count == 0)
            return false;

        bool changed = false;
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry == null ||
                !replacements.TryGetValue(asset_folders.ResourceKey(entry), out var replacement) ||
                replacement == null ||
                !string.Equals(entry.Type, replacement.Type, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entry.Name, replacement.Name, StringComparison.Ordinal))
                continue;
            entries[i] = new AssetCollectionStore.Entry { Type = replacement.Type, Name = replacement.Name };
            changed = true;
        }
        if (changed)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            entries.RemoveAll(entry => entry != null &&
                !seen.Add(asset_folders.ResourceKey(entry)));
        }
        return changed;
    }

    internal static bool CanCopyToFolder(
        IEnumerable<AssetCollectionStore.Definition> definitions, AssetCollectionStore.Entry resource,
        string targetPath, Func<string, string> getNativeCategory)
    {
        if (definitions == null || resource == null || getNativeCategory == null)
            return false;
        if (getNativeCategory(targetPath) is not string category)
            return true;
        foreach (var folder in definitions)
        {
            if (folder?.Entries == null || string.Equals(folder.Name, targetPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(getNativeCategory(folder.Name), category, StringComparison.OrdinalIgnoreCase))
                continue;
            if (folder.Entries.Exists(entry => entry != null &&
                string.Equals(entry.Type, resource.Type, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.Name, resource.Name, StringComparison.OrdinalIgnoreCase)))
                return false;
        }
        return true;
    }

    internal static void ClearExistingHomes(
        IEnumerable<AssetCollectionStore.Definition> definitions,
        AssetCollectionStore.Entry resource,
        string targetPath,
        Func<string, string> getNativeCategory)
    {
        if (definitions == null || resource == null || getNativeCategory == null ||
            getNativeCategory(targetPath) is not string category)
            return;

        foreach (var folder in definitions)
        {
            if (folder?.Entries == null ||
                !string.Equals(getNativeCategory(folder.Name), category,
                    StringComparison.OrdinalIgnoreCase))
                continue;
            folder.Entries.RemoveAll(entry => entry != null &&
                string.Equals(entry.Type, resource.Type, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.Name, resource.Name, StringComparison.OrdinalIgnoreCase));
        }
    }
}
