using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class NativeAssetFolderPortableIO
{
    internal sealed class FileStamp
    {
        internal bool Exists { get; init; }
        internal string Sha256 { get; init; }
    }

    internal static FileStamp Capture(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("A local metadata path is required.", nameof(filePath));
        string path = Path.GetFullPath(filePath);
        if (!File.Exists(path))
            return new FileStamp { Exists = false };
        return new FileStamp
        {
            Exists = true,
            Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))
        };
    }

    internal static void Export(string destination, NativeAssetFolderPortableLayout.Layout layout)
    {
        string json = NativeAssetFolderPortableLayout.Serialize(layout);
        NativeAssetFolderPortableLayout.ParsePortable(json);
        WriteAtomic(destination, json);
    }

    internal static NativeAssetFolderPortableLayout.Layout ReadPortable(string path)
    {
        if (new FileInfo(path).Length > NativeAssetFolderPortableLayout.MaximumPortableBytes)
            throw new FormatException("Folder layout JSON is empty or too large.");
        return NativeAssetFolderPortableLayout.ParsePortable(File.ReadAllText(path, new UTF8Encoding(false, true)));
    }

    internal static void CommitImport(string metadataPath,
        NativeAssetFolderPortableLayout.Preview preview, FileStamp expected,
        bool acceptSkippedEntries, bool confirmReplace)
    {
        if (preview == null || expected == null)
            throw new ArgumentNullException("Import preview and source snapshot are required.");
        if (!preview.CanApply)
            throw new InvalidOperationException("Native folder assignments conflict. Resolve them first.");
        if (preview.Issues.Count > 0 && !acceptSkippedEntries)
            throw new InvalidOperationException("Unresolved import issues must be reviewed first.");
        if (preview.Mode == NativeAssetFolderPortableLayout.ImportMode.Replace && !confirmReplace)
            throw new InvalidOperationException("Replacing the local folder layout requires confirmation.");
        FileStamp current = Capture(metadataPath);
        if (current.Exists != expected.Exists ||
            !string.Equals(current.Sha256, expected.Sha256, StringComparison.Ordinal))
            throw new IOException("Asset collection metadata changed after the import preview.");
        AssetCollectionStore.clean(preview.Candidate);
        string json = JsonSerializer.Serialize(preview.Candidate, new JsonSerializerOptions { WriteIndented = true });
        WriteAtomic(metadataPath, json);
    }

    internal static void SaveLocalDocument(string destination, AssetCollectionStore.Document document)
    {
        if (document == null)
            throw new ArgumentNullException(nameof(document));
        AssetCollectionStore.clean(document);
        string json = JsonSerializer.Serialize(document,
            new JsonSerializerOptions { WriteIndented = true });
        WriteAtomic(destination, json);
    }

    private static void WriteAtomic(string destination, string json)
    {
        if (string.IsNullOrWhiteSpace(destination))
            throw new ArgumentException("A destination path is required.", nameof(destination));
        string path = Path.GetFullPath(destination);
        string directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("A destination directory is required.", nameof(destination));
        Directory.CreateDirectory(directory);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(temp, path, path + ".bak", true);
            else
                File.Move(temp, path);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
