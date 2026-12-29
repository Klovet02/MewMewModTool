using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace UndertaleModLibTests.AssetBrowser;

public class AssetCollectionHierarchyMoveSmoke
{
    [Fact]
    public void Main()
    {
        static void Check(bool okay, string name)
        {
            if (!okay)
                throw new InvalidOperationException(name);
        }

        string[] paths =
        {
            "Momo", "Playable Pink", "Playable Pink/Sprites",
            "Playable Pink/Sprites/Faces", "Kaizo Pink",
            "Other/Playable Pink"
        };
        bool Plan(string source, string parent, out Dictionary<string,string> moves,
            out string reason, Func<string,string> category = null) =>
            AssetCollectionHierarchyMove.plan(paths, source, parent,
                category, out moves, out reason);

        Check(Plan("Playable Pink", "Momo", out var first, out _) &&
            first["Playable Pink"] == "Momo/Playable Pink" &&
            first["Playable Pink/Sprites/Faces"] == "Momo/Playable Pink/Sprites/Faces" &&
            first.Count == 3, "moving a subtree preserves all descendants");
        Check(Plan("Kaizo Pink", "Momo", out var second, out _) &&
            second["Kaizo Pink"] == "Momo/Kaizo Pink", "moving a sibling collection");
        Check(AssetCollectionHierarchyMove.RemapExpandedPath(
            "Playable Pink/Sprites", "Playable Pink", "Momo/Playable Pink") ==
            "Momo/Playable Pink/Sprites", "expanded descendants follow the move");
        Check(AssetCollectionHierarchyMove.RemapExpandedPath(
            "Kaizo Pink", "Playable Pink", "Momo/Playable Pink") ==
            "Kaizo Pink", "unrelated expanded paths remain unchanged");

        Check(!Plan("Playable Pink", "Playable Pink/Sprites", out var cycle, out _) &&
            cycle.Count == 0, "cannot move into a descendant");
        Check(!Plan("Momo", "Momo", out _, out _), "cannot move into itself");
        Check(!Plan("Playable Pink", "Other", out var collision, out _) &&
            collision.Count == 0, "refuse existing destination path");
        Check(!Plan("Missing", "Momo", out _, out _), "refuse missing source");
        Check(!Plan("Kaizo Pink", "Missing", out _, out _), "refuse missing parent");

        string[] implicitPaths = { "Momo/Playable Pink/Small", "Standalone/Child", "Standalone/Child/Leaf" };
        Check(AssetCollectionHierarchyMove.plan(implicitPaths,
            "Standalone", "Momo", null, out var implicitMove, out _) &&
            implicitMove["Standalone/Child/Leaf"] == "Momo/Standalone/Child/Leaf",
            "implicit source parent is a moveable subtree");
        Check(!AssetCollectionHierarchyMove.plan(
            new[] { "Momo/A/Existing", "A/Child" }, "A", "Momo", null, out _, out _),
            "refuse collision with an implicit destination folder");

        Func<string,string> native = path => path.StartsWith("Scripts/", StringComparison.OrdinalIgnoreCase)
            ? "Scripts" : null;
        Check(!AssetCollectionHierarchyMove.plan(
            new[] { "Scripts/Foo", "Momo" }, "Scripts/Foo", "Momo", native,
            out _, out _), "native folders cannot move into free-form collections");
        Check(!AssetCollectionHierarchyMove.plan(
            new[] { "Scripts/A", "Scripts/A/Nested", "Momo" },
            "Scripts/A", "Momo", native, out _, out _),
            "native descendants cannot cross categories");
        Check(AssetCollectionHierarchyMove.plan(
            new[] { "Scripts/A", "Scripts/A/Nested", "Scripts/B" },
            "Scripts/A", "Scripts/B", native, out var sameNative, out _) &&
            sameNative["Scripts/A/Nested"] == "Scripts/B/A/Nested",
            "move within the same native category is safe");

        string overDeepParent = "A/B/C/D/E/F/G/H/I/J/K/L";
        Check(!AssetCollectionHierarchyMove.plan(
            new[] { "Root", overDeepParent }, "Root", overDeepParent, null,
            out _, out _), "reject a destination deeper than twelve collection segments");

        Check(!AssetCollectionHierarchyMove.plan(
            new[] { "Momo/Playable Pink", "Momo" },
            "Momo/Playable Pink", "Momo", null, out _, out _),
            "reparenting to the existing parent is a no-op");
        Check(AssetCollectionHierarchyMove.plan(
            new[] { "Momo2", "Momo/Playable Pink", "Other" },
            "Momo2", "Other", null, out var similarlyNamed, out _) &&
            similarlyNamed["Momo2"] == "Other/Momo2",
            "similarly prefixed collections are not mistaken for descendants");


        var sourceShortcuts = new List<Shortcut> { new("sprite/pink"), new("sound/confirm") };
        var destinationShortcuts = new List<Shortcut>();
        Shortcut movedShortcut = sourceShortcuts[0];
        Func<Shortcut, Shortcut, bool> sameShortcut = (left, right) =>
            string.Equals(left.Key, right.Key, StringComparison.OrdinalIgnoreCase);
        Check(AssetCollectionShortcutMove.move(
            sourceShortcuts, destinationShortcuts, movedShortcut, sameShortcut) &&
            sourceShortcuts.Count == 1 && sourceShortcuts[0].Key == "sound/confirm" &&
            destinationShortcuts.Count == 1 &&
            ReferenceEquals(destinationShortcuts[0], movedShortcut),
            "cross-collection drag moves existing shortcut identity without copying");

        var existingShortcut = new Shortcut("SPRITE/PINK");
        sourceShortcuts.Add(movedShortcut);
        destinationShortcuts.Clear();
        destinationShortcuts.Add(existingShortcut);
        Check(AssetCollectionShortcutMove.move(
            sourceShortcuts, destinationShortcuts, movedShortcut, sameShortcut) &&
            sourceShortcuts.Count == 1 && destinationShortcuts.Count == 1 &&
            ReferenceEquals(destinationShortcuts[0], existingShortcut),
            "moving a previously copied shortcut removes source without duplicating target");

        Check(!AssetCollectionShortcutMove.move(
            destinationShortcuts, destinationShortcuts, existingShortcut, sameShortcut) &&
            destinationShortcuts.Count == 1, "a drop onto the source collection does nothing");
        Check(!AssetCollectionShortcutMove.move(
            sourceShortcuts, destinationShortcuts, new Shortcut("sound/missing"), sameShortcut) &&
            sourceShortcuts.Count == 1 && sourceShortcuts[0].Key == "sound/confirm" &&
            destinationShortcuts.Count == 1 && ReferenceEquals(destinationShortcuts[0], existingShortcut),
            "missing source shortcuts cannot remove or replace unrelated entries");

        var recreatedSource = new Shortcut("script/scr_pink");
        var staleDraggedRow = new Shortcut("script/scr_pink");
        var duplicatedSource = new List<Shortcut> { recreatedSource, new("script/scr_pink"), new("script/scr_other") };
        var newDestination = new List<Shortcut>();
        var unrelatedCollection = new List<Shortcut> { new("script/scr_pink") };
        Check(AssetCollectionShortcutMove.move(duplicatedSource, newDestination, staleDraggedRow, sameShortcut),
            "drag survives a collection tree rebuild");
        Check(duplicatedSource.Count == 1 && duplicatedSource[0].Key == "script/scr_other",
            "all duplicate source entries removed");
        Check(newDestination.Count == 1 && ReferenceEquals(newDestination[0], recreatedSource),
            "destination receives current source entry once");
        Check(unrelatedCollection.Count == 1, "unrelated collection is not modified");

        var nativeSource = new List<Shortcut> { new("object/obj_pink") };
        var nativeDestination = new List<Shortcut> { new("object/obj_pink") };
        var otherNativeHome = new List<Shortcut> { new("object/obj_pink") };
        var nativeMoved = nativeSource[0];
        bool cleanupRanAfterSourceRemoval = false;
        Check(AssetCollectionShortcutMove.move(nativeSource, nativeDestination, nativeMoved,
            sameShortcut, () =>
            {
                cleanupRanAfterSourceRemoval = nativeSource.Count == 0;
                otherNativeHome.Clear();
                nativeDestination.Clear();
            }) &&
            cleanupRanAfterSourceRemoval && nativeSource.Count == 0 &&
            otherNativeHome.Count == 0 && nativeDestination.Count == 1 &&
            ReferenceEquals(nativeDestination[0], nativeMoved),
            "native category reassignment cleanup runs before inserting moved shortcut");

        var firstRow = new Shortcut("object/obj_first");
        var middleRow = new Shortcut("object/obj_middle");
        var lastRow = new Shortcut("object/obj_last");
        var nativeRows = new List<Shortcut> { firstRow, middleRow, lastRow };
        Check(AssetCollectionShortcutMove.reorder(nativeRows, new Shortcut("OBJECT/OBJ_FIRST"),
            lastRow, sameShortcut, true) &&
            ReferenceEquals(nativeRows[0], middleRow) && ReferenceEquals(nativeRows[2], firstRow),
            "reorder a projected native row using its metadata identity");
        Check(AssetCollectionShortcutMove.reorder(nativeRows, firstRow, middleRow, sameShortcut, false) &&
            ReferenceEquals(nativeRows[0], firstRow) && ReferenceEquals(nativeRows[1], middleRow),
            "reorder in the opposite direction without replacing entries");
        Check(!AssetCollectionShortcutMove.reorder(nativeRows, firstRow,
            new Shortcut("OBJECT/OBJ_FIRST"), sameShortcut, true) &&
            !AssetCollectionShortcutMove.reorder(nativeRows, firstRow,
                new Shortcut("object/missing"), sameShortcut, true) &&
            nativeRows.Count == 3 && ReferenceEquals(nativeRows[0], firstRow),
            "self or stale target drop never removes an entry");

        Check(AssetCollectionScriptShortcut.ReadableName("gml_Script_sample_blast") ==
            "sample_blast", "function shortcut strips the Script prefix");
        Check(AssetCollectionScriptShortcut.ReadableName("gml_GlobalScript_scr_pink") ==
            "scr_pink", "global script prefix is stripped");
        Check(AssetCollectionScriptShortcut.ReadableName("obj_heropink") ==
            "obj_heropink", "ordinary resource names are unchanged");
        Check(AssetCollectionScriptShortcut.Label(
            "gml_Script_sample_blast", "scr_pink") ==
            "scr_pink › sample_blast",
            "child function shortcut shows its actual parent Script name");
        Check(AssetCollectionScriptShortcut.Label(
            "gml_Script_sample_blast", "gml_GlobalScript_scr_pink") ==
            "scr_pink › sample_blast", "generated parent Script prefix is stripped");
        Check(AssetCollectionScriptShortcut.Label(
            "gml_Script_sample_blast", null) ==
            "sample_blast", "unresolved owner does not invent a Script");
        Check(AssetCollectionScriptShortcut.Label(
            "gml_Script_scr_pink", "scr_pink") ==
            "scr_pink", "root Script shortcut never repeats its name");

        Check(AssetCollectionScriptShortcut.ScriptEntryLabel(
            "scr_parent", "gml_Script_child", null, false) == "scr_parent",
            "root SCPT shortcut retains its real Script name");
        Check(AssetCollectionScriptShortcut.ScriptEntryLabel(
            "gml_Script_legacy_script_record", "gml_Script_sample_blast",
            "scr_pink", true) == "scr_pink › sample_blast",
            "child SCPT shortcut uses function CODE name and owning root Script");
        Check(AssetCollectionScriptShortcut.ScriptEntryLabel(
            "gml_GlobalScript_legacy", "gml_Script_sample_blast",
            "gml_GlobalScript_scr_pink", true) == "scr_pink › sample_blast",
            "generated prefixes are stripped from child SCPT and parent Script");
        Check(AssetCollectionScriptShortcut.ScriptEntryLabel(
            "gml_Script_sample_blast", null, "scr_pink", true) ==
            "scr_pink › sample_blast",
            "child SCPT falls back to its script name if the CODE name is absent");

        object scriptRecord = new object();
        object functionCode = new object();
        Check(ReferenceEquals(AssetCollectionScriptShortcut.SelectOpenTarget(
            scriptRecord, functionCode, true, false, true, false), functionCode),
            "hierarchical child SCPT shortcut routes to CODE navigation");
        Check(ReferenceEquals(AssetCollectionScriptShortcut.SelectOpenTarget(
            scriptRecord, functionCode, true, false, false, false), scriptRecord),
            "non-hierarchical Script still uses original Script resource");
        Check(ReferenceEquals(AssetCollectionScriptShortcut.SelectOpenTarget(
            scriptRecord, functionCode, true, false, true, true), scriptRecord),
            "YYC Scripts still use native opening");
        Check(ReferenceEquals(AssetCollectionScriptShortcut.SelectOpenTarget(
            scriptRecord, null, true, false, true, false), scriptRecord),
            "a Script without CODE has a safe native fallback");
        Check(ReferenceEquals(AssetCollectionScriptShortcut.SelectOpenTarget(
            scriptRecord, functionCode, false, true, false, true), functionCode),
            "FUNCTION-table shortcut with resolved CODE opens CODE");
        Check(ReferenceEquals(AssetCollectionScriptShortcut.SelectOpenTarget(
            scriptRecord, functionCode, false, false, true, false), scriptRecord),
            "ordinary resource shortcuts never redirect to unrelated CODE");

        string storageRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            string storagePath = System.IO.Path.Combine(storageRoot, "nested", "collections.json");
            var document = new AssetCollectionStore.Document
            {
                Favorites = new() { new() { Type = "Script", Name = " scr_pink " } },
                Collections = new() { new() { Name = "日本語", Entries = new() { new() { Type = "Sprite", Name = "spr_pink" } } } }
            };
            AssetCollectionStore.Save(storagePath, document);
            var loaded = AssetCollectionStore.Load(storagePath);
            Check(loaded.Favorites.Single().Name == "scr_pink" &&
                loaded.Collections.Single().Name == "日本語" &&
                loaded.Collections.Single().Entries.Single().Name == "spr_pink", "collection persistence round trip");
            string legacyTemp = storagePath + ".tmp";
            System.IO.File.WriteAllText(legacyTemp, "unrelated");
            document.Collections.Clear();
            AssetCollectionStore.Save(storagePath, document);
            Check(AssetCollectionStore.Load(storagePath).Collections.Count == 0 &&
                System.IO.File.ReadAllText(legacyTemp) == "unrelated", "replacement does not reuse fixed temporary path");
            string blockedPath = System.IO.Path.Combine(storageRoot, "blocked");
            System.IO.Directory.CreateDirectory(blockedPath);
            AssetCollectionStore.Save(blockedPath, document);
            Check(System.IO.Directory.Exists(blockedPath) &&
                !System.IO.Directory.EnumerateFiles(storageRoot).Any(), "failed replacement cleans up temporary file");
            System.IO.File.WriteAllText(storagePath, "invalid json");
            Check(AssetCollectionStore.Load(storagePath).Favorites.Count == 0, "invalid collection file falls back safely");
        }
        finally
        {
            if (System.IO.Directory.Exists(storageRoot))
                System.IO.Directory.Delete(storageRoot, true);
        }

        Console.WriteLine("PASS: collection nesting, shortcut moves, SCPT labels and navigation");
    }

    sealed class Shortcut
    {
        internal string Key { get; }
        internal Shortcut(string key) => Key = key;
    }
}
