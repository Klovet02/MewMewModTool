using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace UndertaleModLibTests.AssetBrowser;

public class CollectionClipboardAndGmlDropTest
{
    [Fact]
    public void SingleGmlDoesNotSelectNeighborsOrMetadata()
    {
        string folder = Directory.CreateTempSubdirectory("mew-single-gml-").FullName;
        try
        {
            string target = Path.Combine(folder, "chosen.GML");
            string neighbor = Path.Combine(folder, "other.gml");
            File.WriteAllText(target, "return 1;");
            File.WriteAllText(neighbor, "return 2;");
            File.WriteAllText(Path.Combine(folder, "metadata.json"), "{}");
            Assert.Equal(target, DroppedGmlFile.find(new[] { target }));
            Assert.Throws<InvalidDataException>(() => DroppedGmlFile.find(new[] { target, neighbor }));
            Assert.Throws<InvalidDataException>(() => DroppedGmlFile.find(new[] { folder }));
            Assert.Throws<FileNotFoundException>(() => DroppedGmlFile.find(new[] { Path.Combine(folder, "absent.gml") }));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void MultipleGmlSelectsOnlyDroppedFiles()
    {
        string folder = Directory.CreateTempSubdirectory("mew-multiple-gml-").FullName;
        try
        {
            string first = Path.Combine(folder, "first.gml");
            string second = Path.Combine(folder, "second.GML");
            File.WriteAllText(first, "return 1;");
            File.WriteAllText(second, "return 2;");
            File.WriteAllText(Path.Combine(folder, "ignored.gml"), "return 3;");
            Assert.Equal(new[] { first, second }, DroppedGmlFile.find(new[] { first, second, first }, true));
            Assert.Throws<InvalidDataException>(() => DroppedGmlFile.find(new[] { first, folder }, true));
            Assert.Throws<FileNotFoundException>(() => DroppedGmlFile.find(new[] { first, Path.Combine(folder, "absent.gml") }, true));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void CopyDoesNotStealNativeHome()
    {
        var item = new AssetCollectionStore.Entry { Type = "Object", Name = "obj_test" };
        var native = new AssetCollectionStore.Definition { Name = "Objects/First", Entries = new() { item } };
        var shortcut = new AssetCollectionStore.Definition { Name = "Collection", Entries = new() { item } };
        var folders = new List<AssetCollectionStore.Definition> { native, shortcut };
        string Category(string path) => path.StartsWith("Objects/", StringComparison.OrdinalIgnoreCase) ? "Objects" : null;
        Assert.False(NativeAssetFolderAssignment.CanCopyToFolder(folders, item, "Objects/Second", Category));
        Assert.True(NativeAssetFolderAssignment.CanCopyToFolder(folders, item, "Other collection", Category));
        Assert.Single(native.Entries);
        Assert.Single(shortcut.Entries);
        native.Entries.Clear();
        Assert.True(NativeAssetFolderAssignment.CanCopyToFolder(folders, item, "Objects/Second", Category));
    }
}
