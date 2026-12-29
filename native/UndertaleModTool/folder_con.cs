using System;
using System.IO;
using System.Text;

internal static class FolderSnapshot
{
    internal static NativeAssetFolderPortableLayout.Layout Read(
        string snapshotPath, NativeAssetFolderPortableIO.FileStamp accepted)
    {
        if (accepted?.Exists != true || string.IsNullOrWhiteSpace(accepted.Sha256) ||
            string.IsNullOrWhiteSpace(snapshotPath))
            return null;
        string path = Path.GetFullPath(snapshotPath);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            return null;
        var stamp = NativeAssetFolderPortableIO.Capture(path);
        if (!Same(stamp, accepted))
            return null;
        return NativeAssetFolderPortableLayout.Parse(File.ReadAllText(path, new UTF8Encoding(false, true)));
    }

    internal static void Capture(string snapshotPath, string sharedPath,
        NativeAssetFolderPortableIO.FileStamp accepted)
    {
        if (accepted == null)
            throw new ArgumentNullException(nameof(accepted));
        if (string.IsNullOrWhiteSpace(snapshotPath) || string.IsNullOrWhiteSpace(sharedPath))
            throw new ArgumentException("Accepted layout paths are required.");
        string path = Path.GetFullPath(snapshotPath);
        string source = Path.GetFullPath(sharedPath);
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The accepted-layout snapshot is a link.");
        if (!accepted.Exists)
            return;
        if (!Same(NativeAssetFolderPortableIO.Capture(source), accepted))
            throw new IOException("Shared layout changed before snapshot capture.");
        byte[] bytes = File.ReadAllBytes(source);
        NativeAssetFolderPortableLayout.Parse(new UTF8Encoding(false, true).GetString(bytes));
        if (!Same(NativeAssetFolderPortableIO.Capture(source), accepted))
            throw new IOException("Shared layout changed during snapshot capture.");
        if (File.Exists(path) &&
            Same(NativeAssetFolderPortableIO.Capture(path), accepted))
            return;
        string directory = Path.GetDirectoryName(path);
        Directory.CreateDirectory(directory);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (!Same(NativeAssetFolderPortableIO.Capture(temp), accepted))
                throw new IOException("Accepted-layout snapshot differs from its source revision.");
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static bool Same(NativeAssetFolderPortableIO.FileStamp left,
        NativeAssetFolderPortableIO.FileStamp right) =>
        left?.Exists == right?.Exists &&
        string.Equals(left?.Sha256, right?.Sha256, StringComparison.OrdinalIgnoreCase);
}
