using System.Collections;
using System.Collections.Specialized;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace UndertaleModLibTests.AssetBrowser;

public class NativeAssetFolderProjectionSmoke
{
    [Fact]
    public void Main()
    {
        static void Check(bool ok, string label)
        {
            if (!ok)
                throw new Exception("FAIL: " + label);
            Console.WriteLine("PASS " + label);
        }
        static AssetCollectionStore.Entry Entry(string kind, string name) => new() { Type = kind, Name = name };
        static AssetCollectionStore.Definition Folder(string name, params AssetCollectionStore.Entry[] entries) =>
            new()
            {
                Name = name,
                Entries = entries.ToList()
            };

        var hurt = Entry("Script", "scr_hurtplayer");
        var heal = Entry("Script", "scr_healplayer");
        var entrance = Entry("Room", "entrance_1");
        var sprite = Entry("Sprite", "spr_player");
        var definitions = new[] {
            Folder("Scripts/Player Scripts", hurt, heal, entrance),
            Folder("Rooms/Levels/John Gutter", entrance, hurt),
            Folder("Scripts/Player Scripts/Combat", hurt),
            Folder("Sprites/Characters", sprite),
            Folder("Collections/Legacy", hurt),
            Folder("Sounds/Voices"),
            Folder("Scripts/Player Scripts", hurt)
        };
        var membership = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Scripts"] = new(StringComparer.OrdinalIgnoreCase) { "Script\0scr_hurtplayer", "Script\0scr_healplayer" },
            ["Rooms"] = new(StringComparer.OrdinalIgnoreCase) { "Room\0entrance_1" },
            ["Sprites"] = new(StringComparer.OrdinalIgnoreCase) { "Sprite\0spr_player" },
            ["Sounds"] = new(StringComparer.OrdinalIgnoreCase)
        };
        var originalDefinitions = definitions.Select(d => (d.Name, Count: d.Entries.Count)).ToArray();
        var plan = asset_folders.make(
            new[] { "Scripts", "ROOMS", "sprites", "Sounds", "scripts" },
            definitions, (category, entry) =>
                membership[category].Contains(asset_folders.ResourceKey(entry)));

        Check(plan.Categories.Count == 4, "case-insensitive native headings deduplicated");
        Check(plan.GetCategory("scripts").Folders[0].Name == "Player Scripts", "Scripts > Player Scripts");
        Check(plan.GetCategory("Scripts").Folders[0].Resources.Count == 2, "Script resources assigned to Scripts");
        Check(plan.GetCategory("Scripts").Folders[0].Children[0].Name == "Combat", "nested Script folder");
        Check(plan.GetCategory("Scripts").Folders[0].Children[0].Resources.Count == 0, "one display assignment per resource");
        Check(plan.GetCategory("Rooms").Folders[0].Name == "Levels", "Rooms > Levels");
        Check(plan.GetCategory("Rooms").Folders[0].Children[0].Name == "John Gutter", "Rooms > Levels > John Gutter");
        Check(plan.GetCategory("Rooms").Folders[0].Children[0].Resources.Single().Name == "entrance_1", "room assigned to correct category");
        Check(plan.GetCategory("Sprites").Folders[0].Resources.Single().Name == "spr_player", "Sprite assignment");
        Check(plan.GetCategory("Sounds").Folders[0].Resources.Count == 0, "empty native category folder preserved");
        Check(plan.SkippedLegacyPaths.SequenceEqual(new[] { "Collections/Legacy" }), "legacy free-form collection preserved");
        Check(plan.GetCategory("Scripts").Contains(Entry("Script", "SCR_HURTPLAYER")), "resource matching case-insensitive");
        Check(plan.GetCategory("Scripts").IsAssignedTo(hurt, "Scripts/Player Scripts"),
            "script entry resolves to its first native folder");
        Check(!plan.GetCategory("Scripts").IsAssignedTo(hurt, "Scripts/Player Scripts/Combat"),
            "duplicate entry does not appear in a later folder");
        Check(plan.GetCategory("Rooms").IsAssignedTo(entrance, "rooms/levels/john gutter"),
            "native folder path lookup ignores heading case");
        Check(!plan.GetCategory("Rooms").IsAssignedTo(hurt, "Rooms/Levels/John Gutter"),
            "invalid cross-category entry cannot be assigned");
        Check(!plan.GetCategory("Rooms").Contains(hurt), "cross-category resource rejected");

        var playerFolder = plan.GetCategory("Scripts").Folders[0];
        var combatFolder = playerFolder.Children[0];
        var searchRoots = new object[] { playerFolder, entrance };
        IEnumerable<object> SearchChildren(object value) =>
            value is asset_folders.Folder folder
                ? folder.Children.Cast<object>().Concat(folder.Resources) : null;
        asset_folders.SearchResult Search(string query) =>
            asset_folders.Search(searchRoots, SearchChildren, value =>
                (value is asset_folders.Folder folder ? folder.Name :
                    (value as AssetCollectionStore.Entry)?.Name ?? "").Contains(query, StringComparison.OrdinalIgnoreCase));

        var emptyFolderMatch = Search("Combat");
        Check(emptyFolderMatch.Visible.Contains(combatFolder) &&
            emptyFolderMatch.Visible.Contains(playerFolder) &&
            emptyFolderMatch.Expanded.Contains(playerFolder) &&
            !emptyFolderMatch.Visible.Contains(hurt), "empty folder name matches and reveals ancestors");
        var resourceMatch = Search("HURTPLAYER");
        Check(resourceMatch.Visible.Contains(hurt) && resourceMatch.Visible.Contains(playerFolder) &&
            !resourceMatch.Visible.Contains(heal) && !resourceMatch.Visible.Contains(combatFolder),
            "resource search preserves ancestors without unrelated siblings");
        var folderMatch = Search("Player Scripts");
        Check(folderMatch.Visible.Contains(hurt) && folderMatch.Visible.Contains(heal) &&
            folderMatch.Visible.Contains(combatFolder) && !folderMatch.Visible.Contains(entrance),
            "folder name match exposes its subtree without unrelated root resources");
        Check(Search("no_match").Visible.Count == 0, "changing query never retains stale matches");
        Check(playerFolder.Resources.Count == 2 && playerFolder.Children.Count == 1,
            "search does not change projected metadata or folder ordering");

        var scripts = new[] { Entry("Script", "scr_misc"), hurt, Entry("Script", "scr_other"), heal };
        var looseScripts = plan.GetCategory("Scripts").GetUnassigned(scripts, resource => resource);
        Check(looseScripts.Select(e => e.Name).SequenceEqual(new[] { "scr_misc", "scr_other" }),
            "unassigned resources preserve native order");
        Check(scripts.Length == 4 && ReferenceEquals(scripts[1], hurt), "native source list untouched");
        Check(definitions.Select(d => (d.Name, Count: d.Entries.Count)).SequenceEqual(originalDefinitions),
            "saved collection definitions untouched");
        Check(plan.Categories.SelectMany(c => c.Folders).Count() == 4, "category folder order stable");
        var missingCategories = asset_folders.make(Array.Empty<string>(), definitions, (_, _) => true);
        Check(missingCategories.Categories.Count == 0 &&
              missingCategories.SkippedLegacyPaths.Count == definitions.Length,
            "missing native headings do not invent categories");
        var firstResource = new object();
        var unrelatedResource = new object();
        var original = new ObservableResourceList(firstResource);
        using var cache = new NativeAssetCategoryMembershipCache();
        Check(cache.Contains("Scripts", original, original, firstResource), "cached membership accepts original resource");
        Check(cache.Contains("Scripts", original, original, firstResource) &&
              original.Enumerations == 1, "repeated drag-over does not rescan chapter-sized collections");
        Check(!cache.Contains("Scripts", original, original, unrelatedResource),
            "membership uses object reference, not merely resource name or type");
        original.Add(unrelatedResource);
        Check(cache.Contains("Scripts", original, original, unrelatedResource) &&
              original.Enumerations == 2, "adding an asset invalidates the category cache");
        original.Remove(firstResource);
        Check(!cache.Contains("Scripts", original, original, firstResource) &&
              original.Enumerations == 3, "removing an asset invalidates the category cache");
        var second = new ObservableResourceList(firstResource);
        Check(cache.Contains("Scripts", second, second, firstResource) &&
              original.Subscribers == 0 && second.Subscribers == 1,
            "replacing the category source unsubscribes previous resource list");
        cache.Clear();
        Check(second.Subscribers == 0 &&
              cache.Contains("Scripts", second, second, firstResource) &&
              second.Enumerations == 2, "switching WIN clears resource membership and event handlers");
        Check(!cache.Contains("Rooms", second, second, new object()) &&
              second.Subscribers == 2, "independent category buckets cannot accept foreign references");
        cache.Clear();
        Check(second.Subscribers == 0, "closing the data file releases all collection subscriptions");

        var movedScript = Entry("Script", "scr_hurtplayer");
        var unrelatedScript = Entry("Script", "scr_other");
        var nativeHomes = new[] {
            Folder("Scripts/Player Scripts", movedScript, unrelatedScript),
            Folder("Scripts/Combat", movedScript),
            Folder("Rooms/Levels", Entry("Room", "entrance_1")),
            Folder("Collections/Legacy", movedScript)
        };
        string GetCategory(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            var parts = path.Split('/');
            return parts.Length > 1 &&
                (parts[0].Equals("Scripts", StringComparison.OrdinalIgnoreCase) ||
                 parts[0].Equals("Rooms", StringComparison.OrdinalIgnoreCase))
                    ? parts[0] : null;
        }
        NativeAssetFolderAssignment.ClearExistingHomes(
            nativeHomes, Entry("script", "SCR_HURTPLAYER"), "Scripts/Combat", GetCategory);
        Check(nativeHomes[0].Entries.Count == 1 && nativeHomes[0].Entries[0].Name == "scr_other",
            "native folder move preserves unrelated scripts");
        Check(nativeHomes[1].Entries.Count == 0,
            "native folder move removes duplicate matching resource from target too");
        Check(nativeHomes[2].Entries.Single().Name == "entrance_1",
            "native folder move never alters another category");
        Check(nativeHomes[3].Entries.Single().Name == "scr_hurtplayer",
            "legacy Collections remain independent shortcuts");
        nativeHomes[1].Entries.Add(movedScript);
        Check(nativeHomes[0].Entries.Count == 1 && nativeHomes[1].Entries.Count == 1,
            "placing moved Script in target creates exactly one native home");
        NativeAssetFolderAssignment.ClearExistingHomes(
            nativeHomes, movedScript, "Collections/Legacy", GetCategory);
        Check(nativeHomes[1].Entries.Count == 1,
            "adding a legacy shortcut never clears a native home");
        NativeAssetFolderAssignment.ClearExistingHomes(
            null, movedScript, "Scripts/Combat", GetCategory);
        Check(nativeHomes[1].Entries.Count == 1,
            "missing folder metadata is a safe no-op");
        NativeAssetFolderAssignment.ClearExistingHomes(
            nativeHomes, movedScript, "Scripts/Combat", GetCategory);
        Check(nativeHomes[0].Entries.Single().Name == "scr_other" &&
            nativeHomes[1].Entries.Count == 0 &&
            nativeHomes[2].Entries.Single().Name == "entrance_1" &&
            nativeHomes[3].Entries.Single().Name == "scr_hurtplayer",
            "return to native category removes only native homes and preserves independent shortcuts");

        var appendedResources = new System.Collections.ArrayList { unrelatedScript };
        Check(NativeAssetFolderAssignment.GetSingleAppendedResource(appendedResources, 1) == null,
            "cancelled native Add has no new resource");
        appendedResources.Add(movedScript);
        Check(ReferenceEquals(NativeAssetFolderAssignment.GetSingleAppendedResource(appendedResources, 1), movedScript),
            "native Add identifies the exact appended resource instance");
        appendedResources.Add(entrance);
        Check(NativeAssetFolderAssignment.GetSingleAppendedResource(appendedResources, 1) == null,
            "multiple appended resources are not assigned ambiguously");
        Check(NativeAssetFolderAssignment.GetSingleAppendedResource(appendedResources, -1) == null,
            "invalid native Add snapshot does not identify a resource");

        var beforeImport = new HashSet<object>(ReferenceEqualityComparer.Instance) { unrelatedScript };
        var importedResources = new ArrayList { unrelatedScript, movedScript, entrance, movedScript };
        var newlyImported = NativeAssetFolderAssignment.GetNewResources(importedResources, beforeImport);
        Check(newlyImported.Count == 2 && ReferenceEquals(newlyImported[0], movedScript) &&
            ReferenceEquals(newlyImported[1], entrance),
            "folder import assigns only newly added resource identities once");
        Check(beforeImport.Count == 1 && beforeImport.Contains(unrelatedScript),
            "folder import snapshot remains unchanged");
        Check(NativeAssetFolderAssignment.GetNewResources(new ArrayList { unrelatedScript }, beforeImport).Count == 0,
            "in-place import replacement does not move the existing resource");

        var playerObj = Entry("Object", "obj_tomotimesup");
        var otherObj = Entry("Object", "obj_unrelated");
        var categoryPlan = asset_folders.make(
            new[] { "Game objects" },
            new[] {
                Folder("Game objects/Player", playerObj),
                Folder("Game objects/Enemy", playerObj)
            },
            (_, entry) => entry.Type.Equals("Object", StringComparison.OrdinalIgnoreCase));
        var objectCategory = categoryPlan.GetCategory("Game objects");
        var nativeObjectOrder = new[] { otherObj, playerObj };
        var looseObjects = objectCategory.GetUnassigned(nativeObjectOrder, entry => entry);
        Check(looseObjects.Count == 1 && ReferenceEquals(looseObjects[0], otherObj),
            "assigned Game object is removed from native loose rows");
        Check(objectCategory.Folders.Sum(folder => folder.Resources.Count) == 1,
            "Game object appears in precisely one native folder");
        Check(objectCategory.Folders[0].Resources.Single().Name == "obj_tomotimesup",
            "Player folder exposes the actual resource identity");
        Check(nativeObjectOrder.Length == 2 && ReferenceEquals(nativeObjectOrder[1], playerObj),
            "native WIN resource ordering remains unchanged");
        Check(!objectCategory.Folders[1].Resources.Any(),
            "old duplicate folder entries cannot make a second visible object");

        var legacySprite = Entry("Sprite", "spr_old_player");
        var mixedFolder = Folder("Game objects/Player", playerObj, legacySprite);
        var mixedPlan = asset_folders.make(new[] { "Game objects" },
            new[] { mixedFolder }, (_, entry) => entry.Type == "Object");
        var mixedCategory = mixedPlan.GetCategory("Game objects");
        var legacyShortcuts = mixedFolder.Entries.Where(entry => !mixedCategory.Contains(entry)).ToArray();
        Check(legacyShortcuts.Length == 1 && ReferenceEquals(legacyShortcuts[0], legacySprite),
            "cross-category shortcut survives native folder migration");
        Check(mixedCategory.Folders[0].Resources.Single().Name == "obj_tomotimesup",
            "mixed legacy folder projects real Game object only once");

        var rootFolder = Folder("Game objects/Player", playerObj);
        rootFolder.Entries.Clear();
        var rootPlan = asset_folders.make(new[] { "Game objects" },
            new[] { rootFolder }, (_, entry) => entry.Type == "Object");
        Check(rootPlan.GetCategory("Game objects")
            .GetUnassigned(nativeObjectOrder, entry => entry).Count == nativeObjectOrder.Length,
            "moving an object to category root restores its loose row");
        Check(ReferenceEquals(nativeObjectOrder[1], playerObj) &&
              rootPlan.GetCategory("Game objects").Folders[0].Resources.Count == 0,
            "moving to root preserves the original object and empties its folder");

        var renameEntries = new List<AssetCollectionStore.Entry> {
            Entry("Script", "scr_before"), Entry("Room", "scr_before"),
            Entry("Script", "scr_after"), Entry("Script", "scr_other")
        };
        var renameMap = new Dictionary<string, AssetCollectionStore.Entry>(StringComparer.OrdinalIgnoreCase)
        {
            [asset_folders.ResourceKey(Entry("Script", "scr_before"))] = Entry("Script", "scr_after")
        };
        Check(NativeAssetFolderAssignment.RemapEntries(renameEntries, renameMap) &&
            renameEntries.Select(e => e.Name).SequenceEqual(new[] { "scr_after", "scr_before", "scr_other" }),
            "verified rename preserves row position and removes duplicate destination shortcut");
        Check(renameEntries[1].Type == "Room", "resource rename never changes another resource type");
        Check(!NativeAssetFolderAssignment.RemapEntries(renameEntries, renameMap),
            "reapplying nonoverlapping verified rename is harmless");
        var caseEntries = new List<AssetCollectionStore.Entry> { Entry("Sprite", "spr_before") };
        Check(NativeAssetFolderAssignment.RemapEntries(caseEntries,
            new Dictionary<string, AssetCollectionStore.Entry>(StringComparer.OrdinalIgnoreCase)
            {
                [asset_folders.ResourceKey(caseEntries[0])] = Entry("Sprite", "SPR_BEFORE")
            }) && caseEntries[0].Name == "SPR_BEFORE", "case-only rename retains exact resource spelling");

        Console.WriteLine("Asset Browser folder and drag cache smoke tests passed.");
    }

    internal sealed class ObservableResourceList : IEnumerable, INotifyCollectionChanged
    {
        private readonly List<object> items = new();
        internal int Enumerations
        {
            get; private set;
        }
        internal int Subscribers => CollectionChanged?.GetInvocationList().Length ?? 0;
        public event NotifyCollectionChangedEventHandler CollectionChanged;

        internal ObservableResourceList(params object[] resources) => items.AddRange(resources);
        internal void Add(object item)
        {
            items.Add(item);
            CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(
                NotifyCollectionChangedAction.Add, item, items.Count - 1));
        }
        internal void Remove(object item)
        {
            int index = items.IndexOf(item);
            if (index < 0)
                return;
            items.RemoveAt(index);
            CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(
                NotifyCollectionChangedAction.Remove, item, index));
        }
        public IEnumerator GetEnumerator()
        {
            Enumerations++;
            return items.GetEnumerator();
        }
    }
}
