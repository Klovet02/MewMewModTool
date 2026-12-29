using System;
using System.Collections.Generic;
using System.Linq;

internal static class FolderMerge
{
    internal enum IssueKind { ConflictingAssignment, MissingResource, WrongCategory, MissingCategory }
    internal sealed record Issue(IssueKind Kind, string ResourceName, string BasePath,
        string LocalPath, string IncomingPath);
    internal enum ConflictMode { Stop, KeepLocal, UseIncoming }
    internal sealed record Preview(AssetCollectionStore.Document Candidate,
        IReadOnlyList<Issue> Issues, int ChangedAssignments, int RemovedFolders, bool HasUnresolvedConflicts)
    {
        internal bool CanApply => !HasUnresolvedConflicts;
    }

    private sealed record Home(string Category, AssetCollectionStore.Entry Entry, string Path);

    internal static Preview Prepare(
        NativeAssetFolderPortableLayout.Layout baseline,
        NativeAssetFolderPortableLayout.Layout incoming,
        AssetCollectionStore.Document local,
        IEnumerable<string> nativeCategories,
        Func<AssetCollectionStore.Entry, bool> exists,
        Func<string, AssetCollectionStore.Entry, bool> isCategoryMember,
        ConflictMode resolution = ConflictMode.Stop)
    {
        if (baseline == null || incoming == null || local == null || exists == null || isCategoryMember == null)
            throw new ArgumentNullException("A common baseline, incoming layout, local metadata and resource checks are required.");
        baseline = NativeAssetFolderPortableLayout.Parse(NativeAssetFolderPortableLayout.Serialize(baseline));
        incoming = NativeAssetFolderPortableLayout.Parse(NativeAssetFolderPortableLayout.Serialize(incoming));
        var categories = new HashSet<string>(nativeCategories ?? Array.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);
        var issues = new List<Issue>();
        var baseHomes = make_homes(baseline, categories, exists, isCategoryMember, issues, validate: false);
        var incomingHomes = make_homes(incoming, categories, exists, isCategoryMember, issues, validate: true);

        var candidate = new AssetCollectionStore.Document
        {
            Version = local.Version,
            Favorites = (local.Favorites ?? new()).Select(Clone).ToList(),
            Recent = (local.Recent ?? new()).Select(Clone).ToList(),
            Collections = (local.Collections ?? new()).Select(f => new AssetCollectionStore.Definition
            {
                Name = f.Name,
                Entries = (f.Entries ?? new()).Select(Clone).ToList()
            }).ToList()
        };
        var localHomes = new Dictionary<string, Home>(StringComparer.OrdinalIgnoreCase);
        var locations = new Dictionary<string,
            List<(AssetCollectionStore.Definition Folder, AssetCollectionStore.Entry Entry)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in candidate.Collections)
        {
            if (folder?.Name == null)
                continue;
            string category = Category(folder.Name, categories);
            if (category == null)
                continue;
            foreach (var entry in folder.Entries ?? new())
            {
                if (entry == null)
                    continue;
                string key = Key(category, entry);
                if (!isCategoryMember(category, entry) &&
                    (exists(entry) || !baseHomes.ContainsKey(key)))
                    continue;
                localHomes.TryAdd(key, new Home(category, Clone(entry), folder.Name));
                if (!locations.TryGetValue(key, out var occupied))
                    locations.Add(key, occupied = new());
                occupied.Add((folder, entry));
            }
        }
        var targetFolders = new Dictionary<string, AssetCollectionStore.Definition>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in candidate.Collections)
            if (f?.Name != null)
                targetFolders.TryAdd(f.Name, f);
        var baselinePaths = new HashSet<string>(
            baseline.Folders.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);

        AssetCollectionStore.Definition make_folder_node(string path)
        {
            if (!targetFolders.TryGetValue(path, out var target))
            {
                target = new AssetCollectionStore.Definition { Name = path };
                candidate.Collections.Add(target);
                targetFolders.Add(path, target);
            }
            return target;
        }

        foreach (var f in incoming.Folders)
            if (Category(f.Path, categories) != null && !baselinePaths.Contains(f.Path))
                make_folder_node(f.Path);

        int changed = 0;
        foreach (var key in baseHomes.Keys.Union(incomingHomes.Keys, StringComparer.OrdinalIgnoreCase))
        {
            baseHomes.TryGetValue(key, out Home b);
            incomingHomes.TryGetValue(key, out Home remote);
            if (Same(b?.Path, remote?.Path))
                continue;
            Home subject = remote ?? b;
            bool present = exists(subject.Entry);
            if (remote != null && (!present || !isCategoryMember(subject.Category, subject.Entry)))
                continue;

            localHomes.TryGetValue(key, out Home current);
            if (Same(current?.Path, remote?.Path))
                continue;
            if (present && !isCategoryMember(subject.Category, subject.Entry))
            {
                issues.Add(new Issue(IssueKind.WrongCategory, subject.Entry.Name,
                    b?.Path, current?.Path, remote?.Path));
                continue;
            }
            bool localUnchanged = Same(current?.Path, b?.Path);
            if (!localUnchanged)
            {
                issues.Add(new Issue(IssueKind.ConflictingAssignment, subject.Entry.Name,
                    b?.Path, current?.Path, remote?.Path));
                if (resolution != ConflictMode.UseIncoming)
                    continue;
            }
            if (locations.TryGetValue(key, out var occupied))
                foreach (var location in occupied)
                    location.Folder.Entries.Remove(location.Entry);
            if (remote != null)
            {
                var added = Clone(subject.Entry);
                var target = make_folder_node(remote.Path);
                target.Entries.Add(added);
                locations[key] = new() { (target, added) };
            }
            else
                locations.Remove(key);
            changed++;
        }

        var incomingPaths = new HashSet<string>(incoming.Folders.Select(x => x.Path),
            StringComparer.OrdinalIgnoreCase);
        int removed = 0;
        foreach (var b in baseline.Folders.OrderByDescending(x => x.Path.Length))
        {
            if (incomingPaths.Contains(b.Path))
                continue;
            string category = Category(b.Path, categories);
            if (category == null)
                continue;
            var folder = candidate.Collections.FirstOrDefault(x =>
                string.Equals(x.Name, b.Path, StringComparison.OrdinalIgnoreCase));
            if (folder == null || folder.Entries.Count != 0)
                continue;
            bool childExists = candidate.Collections.Any(x => !ReferenceEquals(x, folder) &&
                x.Name.StartsWith(b.Path + "/", StringComparison.OrdinalIgnoreCase));
            if (childExists)
                continue;
            candidate.Collections.Remove(folder);
            removed++;
        }
        MergeOrdering(baseline, incoming, local, candidate, categories, isCategoryMember,
            resolution, issues);
        return new Preview(candidate, issues, changed, removed,
            resolution == ConflictMode.Stop && issues.Any(i => i.Kind == IssueKind.ConflictingAssignment));
    }

    private static readonly StringComparer OrderComparer = StringComparer.OrdinalIgnoreCase;

    private static Dictionary<string, List<string>> FolderOrders(IEnumerable<string> paths,
        HashSet<string> categories)
    {
        var orders = new Dictionary<string, List<string>>(OrderComparer);
        var seen = new HashSet<string>(OrderComparer);
        foreach (string path in paths)
        {
            string category = Category(path, categories);
            if (category == null)
                continue;
            string parent = category;
            foreach (string segment in path.Split('/').Skip(1))
            {
                string child = parent + "/" + segment;
                if (seen.Add(child))
                {
                    if (!orders.TryGetValue(parent, out var siblings))
                        orders.Add(parent, siblings = new());
                    siblings.Add(child);
                }
                parent = child;
            }
        }
        return orders;
    }

    private static List<string> MergeOrder(IEnumerable<string> baseline,
        IEnumerable<string> incoming, IEnumerable<string> local, List<string> candidate,
        string path, ConflictMode resolution, List<Issue> issues)
    {
        var b = baseline.Distinct(OrderComparer).ToArray();
        var r = incoming.Distinct(OrderComparer).ToArray();
        var l = local.Distinct(OrderComparer).ToArray();
        var common = new HashSet<string>(b, OrderComparer);
        common.IntersectWith(r);
        common.IntersectWith(l);
        var baseOrder = b.Where(common.Contains).ToArray();
        var remoteOrder = r.Where(common.Contains).ToArray();
        var localOrder = l.Where(common.Contains).ToArray();
        bool remoteChanged = !baseOrder.SequenceEqual(remoteOrder, OrderComparer);
        bool localChanged = !baseOrder.SequenceEqual(localOrder, OrderComparer);
        if (localChanged && !localOrder.SequenceEqual(remoteOrder, OrderComparer))
        {
            if (!remoteChanged)
                return candidate;
            string Describe(IEnumerable<string> keys) =>
                string.Join(", ", keys.Take(8).Select(key =>
                    key.Substring(Math.Max(key.LastIndexOf('/'), key.LastIndexOf('\0')) + 1))) +
                (keys.Skip(8).Any() ? " …" : "");
            issues.Add(new Issue(IssueKind.ConflictingAssignment, path,
                Describe(baseOrder), Describe(localOrder), Describe(remoteOrder)));
            if (resolution != ConflictMode.UseIncoming)
                return candidate;
        }

        var candidateKeys = new HashSet<string>(candidate, OrderComparer);
        var ordered = r.Where(candidateKeys.Contains).ToArray();
        var orderedKeys = new HashSet<string>(ordered, OrderComparer);
        int index = 0;
        return candidate.Select(key => orderedKeys.Contains(key) ? ordered[index++] : key).ToList();
    }

    private static void MergeOrdering(NativeAssetFolderPortableLayout.Layout baseline,
        NativeAssetFolderPortableLayout.Layout incoming, AssetCollectionStore.Document local,
        AssetCollectionStore.Document candidate, HashSet<string> categories,
        Func<string, AssetCollectionStore.Entry, bool> isMember,
        ConflictMode resolution, List<Issue> issues)
    {
        var baseFolders = baseline.Folders.ToDictionary(x => x.Path, OrderComparer);
        var remoteFolders = incoming.Folders.ToDictionary(x => x.Path, OrderComparer);
        var localFolders = local.Collections.ToDictionary(x => x.Name, OrderComparer);

        foreach (var folder in candidate.Collections)
        {
            string category = Category(folder.Name, categories);
            if (category == null || !remoteFolders.TryGetValue(folder.Name, out var remote))
                continue;
            baseFolders.TryGetValue(folder.Name, out var old);
            localFolders.TryGetValue(folder.Name, out var original);
            string[] Keys(IEnumerable<AssetCollectionStore.Entry> entries) =>
                (entries ?? Enumerable.Empty<AssetCollectionStore.Entry>())
                    .Where(e => e != null && isMember(category, e))
                    .Select(asset_folders.ResourceKey).ToArray();

            var entries = folder.Entries.Where(e => e != null && isMember(category, e)).ToList();
            var keys = entries.Select(asset_folders.ResourceKey).ToList();
            if (keys.Distinct(OrderComparer).Count() != keys.Count)
                continue;
            var merged = MergeOrder(Keys(old?.Entries), Keys(remote.Entries),
                Keys(original?.Entries), keys, folder.Name, resolution, issues);
            var byKey = entries.ToDictionary(asset_folders.ResourceKey, OrderComparer);
            int index = 0;
            for (int i = 0; i < folder.Entries.Count; i++)
                if (folder.Entries[i] != null && isMember(category, folder.Entries[i]))
                    folder.Entries[i] = byKey[merged[index++]];
        }

        var before = FolderOrders(baseline.Folders.Select(x => x.Path), categories);
        var remoteOrders = FolderOrders(incoming.Folders.Select(x => x.Path), categories);
        var localOrders = FolderOrders(local.Collections.Select(x => x.Name), categories);
        var final = FolderOrders(candidate.Collections.Select(x => x.Name), categories);
        var changedCategories = new HashSet<string>(OrderComparer);
        foreach (var pair in remoteOrders)
        {
            if (!final.TryGetValue(pair.Key, out var current))
                continue;
            before.TryGetValue(pair.Key, out var old);
            localOrders.TryGetValue(pair.Key, out var original);
            var merged = MergeOrder(old ?? new(), pair.Value, original ?? new(),
                current, pair.Key, resolution, issues);
            if (!current.SequenceEqual(merged, OrderComparer))
            {
                final[pair.Key] = merged;
                changedCategories.Add(pair.Key.Split('/')[0]);
            }
        }

        var byPath = candidate.Collections.ToDictionary(x => x.Name, OrderComparer);
        foreach (string category in changedCategories)
        {
            var ordered = new List<AssetCollectionStore.Definition>();
            void Visit(string path)
            {
                if (byPath.TryGetValue(path, out var definition))
                    ordered.Add(definition);
                if (final.TryGetValue(path, out var children))
                    foreach (string child in children)
                        Visit(child);
            }
            if (final.TryGetValue(category, out var roots))
                foreach (string root in roots)
                    Visit(root);
            int index = 0;
            for (int i = 0; i < candidate.Collections.Count; i++)
                if (Same(Category(candidate.Collections[i].Name, categories), category))
                    candidate.Collections[i] = ordered[index++];
        }
    }

    private static Dictionary<string, Home> make_homes(NativeAssetFolderPortableLayout.Layout layout,
        HashSet<string> categories, Func<AssetCollectionStore.Entry, bool> exists,
        Func<string, AssetCollectionStore.Entry, bool> isMember,
        List<Issue> issues, bool validate)
    {
        var homes = new Dictionary<string, Home>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in layout.Folders)
        {
            string category = Category(folder.Path, categories);
            if (category == null)
            {
                if (validate)
                    issues.Add(new Issue(IssueKind.MissingCategory, null,
                                        null, null, folder.Path));
                continue;
            }
            foreach (var e in folder.Entries)
            {
                if (validate && !exists(e))
                {
                    issues.Add(new Issue(IssueKind.MissingResource, e.Name, null, null, folder.Path));
                }
                else if (validate && !isMember(category, e))
                {
                    issues.Add(new Issue(IssueKind.WrongCategory, e.Name, null, null, folder.Path));
                }
                var key = Key(category, e);
                if (!homes.TryAdd(key, new Home(category, Clone(e), folder.Path)))
                    throw new FormatException("Resource has more than one folder in a shared layout: " + e.Name);
            }
        }
        return homes;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string Key(string category, AssetCollectionStore.Entry e) => category + "\0" + asset_folders.ResourceKey(e);
    private static AssetCollectionStore.Entry Clone(AssetCollectionStore.Entry e) => new() { Type = e.Type, Name = e.Name };
    private static string Category(string path, HashSet<string> categories)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        int slash = path.IndexOf('/');
        if (slash < 1 || !categories.Contains(path.Substring(0, slash)))
            return null;
        return path.Substring(0, slash);
    }
}
