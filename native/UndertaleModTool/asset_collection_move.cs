using System;
using System.Collections.Generic;
using System.Linq;

internal static class AssetCollectionHierarchyMove
{
    internal static bool plan(
        IEnumerable<string> existingPaths,
        string sourcePath,
        string destinationParent,
        Func<string, string> nativeCategoryForPath,
        out Dictionary<string, string> replacements,
        out string reason)
    {
        replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        reason = null;
        string[] paths = (existingPaths ?? Enumerable.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
        if (string.IsNullOrWhiteSpace(sourcePath) ||
            string.IsNullOrWhiteSpace(destinationParent))
        {
            reason = "Select two collections.";
            return false;
        }

        bool IsWithin(string path, string root) =>
            string.Equals(path, root, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);
        bool Exists(string path) => paths.Any(candidate => IsWithin(candidate, path));

        if (!Exists(sourcePath) || !Exists(destinationParent))
        {
            reason = "A collection was removed or renamed during the drag.";
            return false;
        }
        if (IsWithin(destinationParent, sourcePath))
        {
            reason = "A collection cannot be moved into itself or one of its children.";
            return false;
        }

        string segment = sourcePath.Substring(sourcePath.LastIndexOf('/') + 1);
        string targetRoot = destinationParent + "/" + segment;
        if (!ValidPath(targetRoot))
        {
            reason = "The resulting collection path is too long or invalid.";
            return false;
        }
        if (string.Equals(sourcePath, targetRoot, StringComparison.OrdinalIgnoreCase))
        {
            reason = "This collection is already inside the selected parent.";
            return false;
        }

        string[] moving = paths.Where(path => IsWithin(path, sourcePath)).ToArray();
        if (moving.Length == 0)
        {
            reason = "The dragged collection no longer exists.";
            return false;
        }
        string[] stationary = paths.Where(path => !IsWithin(path, sourcePath)).ToArray();
        if (stationary.Any(path => IsWithin(path, targetRoot)))
        {
            reason = "The destination already contains a collection with that name.";
            return false;
        }

        var category = nativeCategoryForPath ?? (_ => (string)null);
        foreach (string original in moving)
        {
            string proposed = targetRoot + original.Substring(sourcePath.Length);
            if (!ValidPath(proposed))
            {
                reason = "A child collection's resulting path is too long or invalid.";
                replacements.Clear();
                return false;
            }
            if (!string.Equals(category(original), category(proposed),
                StringComparison.OrdinalIgnoreCase))
            {
                reason = "This move would cross a native resource category boundary.";
                replacements.Clear();
                return false;
            }
            replacements.Add(original, proposed);
        }
        return true;
    }

    internal static string RemapExpandedPath(
        string expandedPath, string sourcePath, string replacementRoot)
    {
        if (string.IsNullOrEmpty(expandedPath) || string.IsNullOrEmpty(sourcePath))
            return expandedPath;
        return string.Equals(expandedPath, sourcePath, StringComparison.OrdinalIgnoreCase) ||
               expandedPath.StartsWith(sourcePath + "/", StringComparison.OrdinalIgnoreCase)
            ? replacementRoot + expandedPath.Substring(sourcePath.Length)
            : expandedPath;
    }

    private static bool ValidPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 240 ||
            path.Contains('\\'))
            return false;
        string[] parts = path.Split('/');
        return parts.Length <= 12 && parts.All(part =>
            !string.IsNullOrWhiteSpace(part) &&
            part == part.Trim() && part is not ("." or "..") &&
            !part.Any(char.IsControl));
    }
}
