using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

internal static class FolderSync
{
    internal const string RelativePath = ".mmmt/asset-folders.json";

    internal static string GetPath(string workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace))
            throw new ArgumentException("A Collaboration workspace is required.", nameof(workspace));
        string root = Path.GetFullPath(workspace);
        string dir = Path.Combine(root, ".mmmt");
        string path = Path.Combine(dir, "asset-folders.json");
        if (IsLink(dir) || IsLink(path))
            throw new IOException("The folder-layout workspace path is a link.");
        return path;
    }

    private static bool IsLink(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    internal static NativeAssetFolderPortableIO.FileStamp Capture(string workspace) =>
        NativeAssetFolderPortableIO.Capture(GetPath(workspace));

    internal static NativeAssetFolderPortableLayout.Layout Read(string workspace)
    {
        string path = GetPath(workspace);
        return File.Exists(path) ? NativeAssetFolderPortableLayout.Parse(File.ReadAllText(path)) : null;
    }

    internal static NativeAssetFolderPortableIO.FileStamp CaptureMatchingLayout(
        string workspace, NativeAssetFolderPortableLayout.Layout reviewed)
    {
        if (reviewed == null)
            throw new ArgumentNullException(nameof(reviewed));
        var stamp = Capture(workspace);
        var current = Read(workspace);
        if (current == null ||
            !string.Equals(NativeAssetFolderPortableLayout.Serialize(current),
                NativeAssetFolderPortableLayout.Serialize(reviewed), StringComparison.Ordinal) ||
            HasChanged(stamp, Capture(workspace)))
            throw new IOException("The shared layout changed while it was being reviewed.");
        return stamp;
    }

    internal static bool HasChanged(NativeAssetFolderPortableIO.FileStamp expected,
        NativeAssetFolderPortableIO.FileStamp actual) =>
        expected == null || actual == null || expected.Exists != actual.Exists ||
        !string.Equals(expected.Sha256, actual.Sha256, StringComparison.Ordinal);

    internal static bool RemapResourceNames(string workspace,
        NativeAssetFolderPortableIO.FileStamp expected,
        IReadOnlyDictionary<string, AssetCollectionStore.Entry> replacements,
        out NativeAssetFolderPortableIO.FileStamp published)
    {
        published = null;
        var current = Capture(workspace);
        if (HasChanged(expected, current))
            throw new IOException("Shared folder layout changed. Review the incoming layout before sharing new folder changes.");
        var candidate = NativeAssetFolderPortableLayout.RemapResourceNames(Read(workspace), replacements);
        if (candidate == null)
            return false;
        return Publish(workspace, candidate, expected, out published);
    }

    internal static bool Publish(string workspace, NativeAssetFolderPortableLayout.Layout layout,
        NativeAssetFolderPortableIO.FileStamp expected) =>
        Publish(workspace, layout, expected, out _);

    internal static bool Publish(string workspace, NativeAssetFolderPortableLayout.Layout layout,
        NativeAssetFolderPortableIO.FileStamp expected,
        out NativeAssetFolderPortableIO.FileStamp published)
    {
        published = null;
        string path = GetPath(workspace);
        var current = NativeAssetFolderPortableIO.Capture(path);
        if (HasChanged(expected, current))
            throw new IOException("Shared folder layout changed. Review the incoming layout before sharing new folder changes.");
        string json = NativeAssetFolderPortableLayout.Serialize(layout);
        NativeAssetFolderPortableLayout.Parse(json);
        if (current.Exists)
        {
            NativeAssetFolderPortableLayout.Parse(File.ReadAllText(path));
            if (string.Equals(File.ReadAllText(path).TrimEnd(), json.TrimEnd(), StringComparison.Ordinal))
            {
                if (HasChanged(current, NativeAssetFolderPortableIO.Capture(path)))
                    throw new IOException("Shared folder layout changed during publishing.");
                published = current;
                return false;
            }
        }
        if (HasChanged(current, NativeAssetFolderPortableIO.Capture(path)))
            throw new IOException("Shared folder layout changed during publishing.");
        NativeAssetFolderPortableIO.Export(path, layout);
        var written = new NativeAssetFolderPortableIO.FileStamp
        {
            Exists = true,
            Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))
        };
        if (HasChanged(written, NativeAssetFolderPortableIO.Capture(path)))
            throw new IOException("Shared folder layout changed during publishing.");
        published = written;
        return true;
    }
}
