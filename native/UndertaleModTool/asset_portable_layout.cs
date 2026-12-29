using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

internal static class NativeAssetFolderPortableLayout
{
    internal const int FormatVersion = 1;
    internal const int CompleteFormatVersion = 2;
    internal const int MaximumPortableBytes = 64 * 1024 * 1024;
    private const int MaximumFolders = 5000;
    private const int MaximumEntries = 200000;
    private const int MaximumJsonCharacters = 8 * 1024 * 1024;

    internal sealed class Layout
    {
        public int Version { get; set; } = FormatVersion;
        public List<Folder> Folders { get; set; } = new();
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<Folder> Collections { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<AssetCollectionStore.Entry> Favorites { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<Folder> Inventory { get; set; }
    }

    internal sealed class Folder
    {
        public string Path { get; set; }
        public List<AssetCollectionStore.Entry> Entries { get; set; } = new();
    }

    internal enum ImportMode { Merge, Replace }
    internal enum ConflictMode { Stop, KeepLocal, UseImported }
    internal enum Problem { MissingCategory, MissingResource, WrongCategory, ConflictingAssignment }

    internal sealed class Issue
    {
        internal Problem Kind { get; init; }
        internal string FolderPath { get; init; }
        internal AssetCollectionStore.Entry Resource { get; init; }
        internal string ExistingPath { get; init; }
    }

    internal sealed class Preview
    {
        internal AssetCollectionStore.Document Candidate { get; init; }
        internal IReadOnlyList<Issue> Issues { get; init; }
        internal int ImportedFolders { get; init; }
        internal int ImportedEntries { get; init; }
        internal int ImportedCollections { get; init; }
        internal int ImportedFavorites { get; init; }
        internal bool HasUnresolvedConflicts { get; init; }
        internal bool CanApply => !HasUnresolvedConflicts;
        internal ImportMode Mode { get; init; }
    }

    internal static Layout Export(asset_folders.Plan projection)
    {
        if (projection == null)
            throw new ArgumentNullException(nameof(projection));
        var result = new Layout();
        void Visit(asset_folders.Folder source)
        {
            result.Folders.Add(new Folder
            {
                Path = source.Path,
                Entries = source.Resources.Select(CloneEntry).ToList()
            });
            foreach (var child in source.Children)
                Visit(child);
        }
        foreach (var category in projection.Categories)
            foreach (var folder in category.Folders)
                Visit(folder);
        return result;
    }

    internal static Layout RemapResourceNames(Layout layout,
        IReadOnlyDictionary<string, AssetCollectionStore.Entry> replacements)
    {
        if (layout == null || replacements == null || replacements.Count == 0)
            return null;
        var candidate = Parse(Serialize(layout));
        var occupied = candidate.Folders.SelectMany(folder => folder.Entries)
            .ToLookup(asset_folders.ResourceKey, StringComparer.OrdinalIgnoreCase);
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        foreach (var folder in candidate.Folders)
        {
            for (int i = 0; i < folder.Entries.Count; i++)
            {
                var entry = folder.Entries[i];
                if (!replacements.TryGetValue(asset_folders.ResourceKey(entry), out var replacement) ||
                    replacement == null ||
                    !string.Equals(entry.Type, replacement.Type, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entry.Name, replacement.Name, StringComparison.Ordinal))
                    continue;
                string source = asset_folders.ResourceKey(entry);
                string destination = asset_folders.ResourceKey(replacement);
                if (occupied[source].Count() != 1 ||
                    (!string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) &&
                     occupied.Contains(destination)) || !destinations.Add(destination))
                    throw new FormatException("Duplicate folder resource assignment.");
                folder.Entries[i] = CloneEntry(replacement);
                changed = true;
            }
        }
        return changed ? Parse(Serialize(candidate)) : null;
    }

    internal static Layout ExportComplete(asset_folders.Plan projection,
        AssetCollectionStore.Document local, IEnumerable<Folder> inventory,
        Func<string, AssetCollectionStore.Entry, bool> isMember)
    {
        var layout = Export(projection);
        layout.Version = CompleteFormatVersion;
        layout.Inventory = inventory.Select(folder => new Folder
        {
            Path = folder.Path,
            Entries = folder.Entries.Select(CloneEntry).ToList()
        }).ToList();
        layout.Favorites = local.Favorites.Select(CloneEntry).ToList();
        layout.Collections = new();
        var categories = new HashSet<string>(projection.Categories.Select(category => category.Name),
            StringComparer.OrdinalIgnoreCase);
        foreach (var definition in local.Collections)
        {
            bool native = get_category(definition.Name, categories, out string category);
            var entries = definition.Entries.Where(entry => !native || !isMember(category, entry))
                .Select(CloneEntry).ToList();
            if (!native || entries.Count != 0)
                layout.Collections.Add(new Folder { Path = definition.Name, Entries = entries });
        }
        return layout;
    }

    internal static bool has_missing_assigns(Layout layout, IEnumerable<string> nativeCategories,
        Func<AssetCollectionStore.Entry, bool> exists,
        Func<string, AssetCollectionStore.Entry, bool> isMember)
    {
        if (layout == null)
            return false;
        var categories = new HashSet<string>(nativeCategories, StringComparer.OrdinalIgnoreCase);
        foreach (var folder in layout.Folders)
        {
            if (!get_category(folder.Path, categories, out string category))
                return true;
            if (folder.Entries.Any(entry => !exists(entry) || !isMember(category, entry)))
                return true;
        }
        return false;
    }

    internal static string Serialize(Layout layout) =>
        JsonSerializer.Serialize(layout, new JsonSerializerOptions { WriteIndented = true });

    internal static Layout Parse(string json) => ParseCore(json, false);

    internal static Layout ParsePortable(string json) => ParseCore(json, true);

    private static Layout ParseCore(string json, bool allowComplete)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > (allowComplete ? MaximumPortableBytes : MaximumJsonCharacters))
            throw new FormatException("Folder layout JSON is empty or too large.");
        using var parsed = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        var root = parsed.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Version", out var versionValue) ||
            versionValue.ValueKind != JsonValueKind.Number || !versionValue.TryGetInt32(out int version) ||
            (version != FormatVersion && !(allowComplete && version == CompleteFormatVersion)))
            throw new FormatException("Unsupported native folder layout version.");
        if (version == FormatVersion && json.Length > MaximumJsonCharacters)
            throw new FormatException("Folder layout JSON is empty or too large.");
        bool complete = version == CompleteFormatVersion;
        if (complete)
            RequireProperties(root, "Version", "Folders", "Collections", "Favorites", "Inventory");
        else
            RequireProperties(root, "Version", "Folders");
        int entryCount = 0;
        List<AssetCollectionStore.Entry> ReadEntries(JsonElement resources)
        {
            if (resources.ValueKind != JsonValueKind.Array ||
                (entryCount += resources.GetArrayLength()) > (complete ? MaximumEntries * 4 : MaximumEntries))
                throw new FormatException("Invalid number of folder entries.");
            var entries = new List<AssetCollectionStore.Entry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var resource in resources.EnumerateArray())
            {
                RequireProperties(resource, "Type", "Name");
                string type = RequiredString(resource.GetProperty("Type"), 512);
                string name = RequiredString(resource.GetProperty("Name"), 1024);
                if (!seen.Add(type + "\0" + name))
                    throw new FormatException("Duplicate folder resource assignment.");
                entries.Add(new AssetCollectionStore.Entry { Type = type, Name = name });
            }
            return entries;
        }
        List<Folder> ReadFolders(JsonElement folders, bool native, bool inventory = false)
        {
            if (folders.ValueKind != JsonValueKind.Array || folders.GetArrayLength() > MaximumFolders)
                throw new FormatException("Invalid number of folders.");
            var result = new List<Folder>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in folders.EnumerateArray())
            {
                RequireProperties(folder, "Path", "Entries");
                string path = RequiredString(folder.GetProperty("Path"), 4096);
                if (!IsValidPath(path, native ? 2 : 1) || !paths.Add(path) ||
                    (!native && !inventory && IsReservedCollectionName(path)))
                    throw new FormatException("Invalid or duplicate native folder path.");
                result.Add(new Folder { Path = path, Entries = ReadEntries(folder.GetProperty("Entries")) });
            }
            return result;
        }
        var layout = new Layout { Version = version, Folders = ReadFolders(root.GetProperty("Folders"), true) };
        if (complete)
        {
            layout.Collections = ReadFolders(root.GetProperty("Collections"), false);
            layout.Favorites = ReadEntries(root.GetProperty("Favorites"));
            layout.Inventory = ReadFolders(root.GetProperty("Inventory"), false, true);
        }
        return layout;
    }

    private static bool IsReservedCollectionName(string path) =>
        new[] { "Favorites", "★ Favorites", "Recent", "◷ Recent", "Collections" }
            .Contains(path, StringComparer.OrdinalIgnoreCase);

    internal static Preview PrepareImport(Layout incoming, AssetCollectionStore.Document local,
        IEnumerable<string> nativeCategories,
        Func<AssetCollectionStore.Entry, bool> resourceExists,
        Func<string, AssetCollectionStore.Entry, bool> isCategoryMember,
        ImportMode mode, ConflictMode conflicts = ConflictMode.Stop)
    {
        if (incoming == null || local == null || resourceExists == null || isCategoryMember == null)
            throw new ArgumentNullException("Import requires layout, local metadata and resource checks.");
        incoming = ParsePortable(Serialize(incoming));
        bool complete = incoming.Version == CompleteFormatVersion;
        var canonicalNames = (nativeCategories ?? Array.Empty<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(name => name, name => name, StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(canonicalNames.Keys, StringComparer.OrdinalIgnoreCase);
        var candidate = CloneDocument(local);
        var issues = new List<Issue>();
        var accepted = new List<(string Category, string Path, AssetCollectionStore.Entry Entry)>();
        var acceptedFolders = new List<string>();
        var incomingHomes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in incoming.Folders)
        {
            string categoryPrefix = folder.Path.Split('/')[0];
            if (!canonicalNames.TryGetValue(categoryPrefix, out string category))
            {
                issues.Add(new Issue { Kind = Problem.MissingCategory, FolderPath = folder.Path });
                continue;
            }
            acceptedFolders.Add(folder.Path);
            foreach (var entry in folder.Entries)
            {
                if (!resourceExists(entry))
                {
                    issues.Add(new Issue { Kind = Problem.MissingResource, FolderPath = folder.Path, Resource = CloneEntry(entry) });
                    continue;
                }
                if (!isCategoryMember(category, entry))
                {
                    issues.Add(new Issue { Kind = Problem.WrongCategory, FolderPath = folder.Path, Resource = CloneEntry(entry) });
                    continue;
                }
                string key = category + "\0" + asset_folders.ResourceKey(entry);
                if (incomingHomes.TryGetValue(key, out string earlier))
                {
                    if (!string.Equals(earlier, folder.Path, StringComparison.OrdinalIgnoreCase))
                        throw new FormatException("A resource is assigned to multiple incoming folders.");
                    continue;
                }
                incomingHomes.Add(key, folder.Path);
                accepted.Add((category, folder.Path, CloneEntry(entry)));
            }
        }

        var localHomes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in local.Collections ?? new List<AssetCollectionStore.Definition>())
        {
            if (!get_category(folder?.Name, names, out string category))
                continue;
            foreach (var entry in folder.Entries ?? new List<AssetCollectionStore.Entry>())
                if (entry != null && isCategoryMember(category, entry))
                {
                    string key = category + "\0" + asset_folders.ResourceKey(entry);
                    localHomes.TryAdd(key, folder.Name);
                }
        }
        var conflictsFound = false;
        foreach (var item in accepted)
        {
            string key = item.Category + "\0" + asset_folders.ResourceKey(item.Entry);
            if (!localHomes.TryGetValue(key, out string oldPath) ||
                string.Equals(oldPath, item.Path, StringComparison.OrdinalIgnoreCase))
                continue;
            issues.Add(new Issue
            {
                Kind = Problem.ConflictingAssignment,
                FolderPath = item.Path,
                ExistingPath = oldPath,
                Resource = CloneEntry(item.Entry)
            });
            if (mode == ImportMode.Merge && conflicts == ConflictMode.Stop)
                conflictsFound = true;
        }

        if (mode == ImportMode.Replace && complete)
        {
            candidate.Collections.Clear();
            candidate.Favorites.Clear();
        }
        else if (mode == ImportMode.Replace)
        {
            for (int i = candidate.Collections.Count - 1; i >= 0; i--)
            {
                var definition = candidate.Collections[i];
                if (!get_category(definition?.Name, names, out string category))
                    continue;
                definition.Entries.RemoveAll(entry => entry != null && isCategoryMember(category, entry));
                if (definition.Entries.Count == 0)
                    candidate.Collections.RemoveAt(i);
            }
        }
        var byPath = new Dictionary<string, AssetCollectionStore.Definition>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in candidate.Collections)
            if (folder?.Name != null)
                byPath.TryAdd(folder.Name, folder);
        foreach (string path in acceptedFolders)
            if (!byPath.ContainsKey(path))
            {
                var created = new AssetCollectionStore.Definition { Name = path };
                candidate.Collections.Add(created);
                byPath.Add(path, created);
            }

        var currentHomes = new Dictionary<string,
            List<(AssetCollectionStore.Definition Folder, AssetCollectionStore.Entry Entry)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in candidate.Collections)
        {
            if (!get_category(folder?.Name, names, out string category))
                continue;
            foreach (var entry in folder.Entries ?? new List<AssetCollectionStore.Entry>())
            {
                if (entry == null || !isCategoryMember(category, entry))
                    continue;
                string key = category + "\0" + asset_folders.ResourceKey(entry);
                if (!currentHomes.TryGetValue(key, out var locations))
                    currentHomes.Add(key, locations = new());
                locations.Add((folder, entry));
            }
        }
        int importedCount = 0;
        foreach (var item in accepted)
        {
            string key = item.Category + "\0" + asset_folders.ResourceKey(item.Entry);
            if (mode == ImportMode.Merge && conflicts == ConflictMode.KeepLocal &&
                localHomes.TryGetValue(key, out string oldPath) &&
                !string.Equals(oldPath, item.Path, StringComparison.OrdinalIgnoreCase))
                continue;
            if (currentHomes.TryGetValue(key, out var locations))
                foreach (var location in locations)
                    location.Folder.Entries.Remove(location.Entry);
            var target = byPath[item.Path];
            var added = CloneEntry(item.Entry);
            target.Entries.Add(added);
            currentHomes[key] = new() { (target, added) };
            importedCount++;
        }
        int importedCollections = 0;
        int importedFavorites = 0;
        if (complete)
        {
            foreach (var folder in incoming.Collections)
            {
                bool nativePath = get_category(folder.Path, names, out string category);
                if (nativePath && folder.Entries.Count == 0)
                    throw new FormatException("An empty collection path belongs to a native category: " + folder.Path);
                var entries = new List<AssetCollectionStore.Entry>();
                foreach (var entry in folder.Entries)
                {
                    if (!resourceExists(entry))
                        issues.Add(new Issue { Kind = Problem.MissingResource, FolderPath = folder.Path, Resource = CloneEntry(entry) });
                    else if (nativePath && isCategoryMember(category, entry))
                        issues.Add(new Issue { Kind = Problem.WrongCategory, FolderPath = folder.Path, Resource = CloneEntry(entry) });
                    else
                        entries.Add(entry);
                }
                if (folder.Entries.Count != 0 && entries.Count == 0)
                    continue;
                if (!byPath.TryGetValue(folder.Path, out var target))
                {
                    target = new AssetCollectionStore.Definition { Name = folder.Path };
                    candidate.Collections.Add(target);
                    byPath.Add(folder.Path, target);
                }
                var keys = new HashSet<string>(target.Entries.Select(asset_folders.ResourceKey),
                    StringComparer.OrdinalIgnoreCase);
                foreach (var entry in entries)
                    if (keys.Add(asset_folders.ResourceKey(entry)))
                        target.Entries.Add(CloneEntry(entry));
                importedCollections++;
            }
            var favoriteKeys = new HashSet<string>(candidate.Favorites.Select(asset_folders.ResourceKey),
                StringComparer.OrdinalIgnoreCase);
            foreach (var entry in incoming.Favorites)
            {
                if (!resourceExists(entry))
                {
                    issues.Add(new Issue { Kind = Problem.MissingResource, FolderPath = "Favorites", Resource = CloneEntry(entry) });
                    continue;
                }
                if (favoriteKeys.Add(asset_folders.ResourceKey(entry)))
                    candidate.Favorites.Add(CloneEntry(entry));
                importedFavorites++;
            }
        }
        return new Preview
        {
            Candidate = candidate,
            Issues = issues,
            Mode = mode,
            ImportedFolders = acceptedFolders.Count,
            ImportedEntries = importedCount,
            ImportedCollections = importedCollections,
            ImportedFavorites = importedFavorites,
            HasUnresolvedConflicts = conflictsFound
        };
    }

    private static AssetCollectionStore.Entry CloneEntry(AssetCollectionStore.Entry entry) =>
        new() { Type = entry.Type, Name = entry.Name };

    private static bool SameEntry(AssetCollectionStore.Entry left, AssetCollectionStore.Entry right) =>
        left != null && right != null &&
        string.Equals(left.Type, right.Type, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);

    private static AssetCollectionStore.Document CloneDocument(AssetCollectionStore.Document source) => new()
    {
        Version = source.Version,
        Favorites = (source.Favorites ?? new()).Select(CloneEntry).ToList(),
        Recent = (source.Recent ?? new()).Select(CloneEntry).ToList(),
        Collections = (source.Collections ?? new()).Select(folder => new AssetCollectionStore.Definition
        {
            Name = folder.Name,
            Entries = (folder.Entries ?? new()).Select(CloneEntry).ToList()
        }).ToList()
    };

    private static bool get_category(string path, HashSet<string> categories, out string category)
    {
        category = null;
        if (!IsValidPath(path))
            return false;
        string first = path.Split('/')[0];
        if (!categories.Contains(first))
            return false;
        category = first;
        return true;
    }

    private static bool IsValidPath(string path, int minimumSegments = 2)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4096 || path.Contains('\\'))
            return false;
        string[] segments = path.Split('/');
        return segments.Length >= minimumSegments && segments.Length <= 32 && segments.All(segment =>
            segment.Length is > 0 and <= 128 && segment == segment.Trim() &&
            segment != "." && segment != ".." && !segment.Any(char.IsControl));
    }

    private static string RequiredString(JsonElement value, int maxLength)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new FormatException("Expected a string.");
        string result = value.GetString();
        if (string.IsNullOrWhiteSpace(result) || result.Length > maxLength ||
            result != result.Trim() || result.Any(char.IsControl))
            throw new FormatException("Invalid string in native folder layout.");
        return result;
    }

    private static void RequireProperties(JsonElement value, params string[] expected)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new FormatException("Expected a JSON object.");
        var properties = value.EnumerateObject().Select(p => p.Name).ToArray();
        if (properties.Length != expected.Length ||
            expected.Any(name => properties.Count(property => property == name) != 1))
            throw new FormatException("Unrecognized or missing native folder layout fields.");
    }
}
