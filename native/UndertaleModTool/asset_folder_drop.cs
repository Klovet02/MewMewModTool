using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

internal static class DroppedAssetFolder
{
    internal enum Kind { Object, Code, SpritePackage, Media, RoomPackage }
    internal sealed record Plan(Kind Type, string Folder, string[] Files);
    private const int MaxEntries = 50000;
    private const long MaxBytes = 4L * 1024 * 1024 * 1024;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static void Extract(string archivePath, string destination)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > MaxEntries)
            throw new InvalidDataException("The ZIP contains too many entries.");
        long total = 0;
        var names = new HashSet<string>(Names);
        string root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            bool directory = name.EndsWith("/", StringComparison.Ordinal);
            string relative = name.TrimEnd('/');
            string[] parts = relative.Split('/');
            if (relative.Length == 0 || parts.Any(part => part.Length == 0 || part == "." || part == ".." ||
                IsReservedName(part) || part.Contains(':') || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) ||
                part.Any(c => char.IsControl(c) || "<>\"|?*".Contains(c))) ||
                ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                !names.Add(relative))
                throw new InvalidDataException("The ZIP contains an unsafe or duplicate entry: " + name);
            string target = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The ZIP contains a path outside its destination.");
            if (entry.Length < 0 || entry.Length > MaxBytes - total)
                throw new InvalidDataException("The ZIP exceeds the 4 GiB extraction limit.");
            total += entry.Length;
            if (directory)
            {
                if (entry.Length != 0)
                    throw new InvalidDataException("A ZIP directory contains file data.");
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            using var input = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            byte[] buffer = new byte[81920];
            long written = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (read > entry.Length - written)
                    throw new InvalidDataException("A ZIP entry exceeds its declared size.");
                output.Write(buffer, 0, read);
                written += read;
            }
            if (written != entry.Length)
                throw new InvalidDataException("A ZIP entry has an invalid uncompressed size.");
        }
    }

    private static bool IsReservedName(string part)
    {
        string stem = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                "123456789¹²³".Contains(stem[3]);
    }

    private static string[] ReadFiles(string root)
    {
        var pending = new Stack<string>();
        var files = new List<string>();
        pending.Push(root);
        int count = 0;
        while (pending.Count > 0)
        {
            string folder = pending.Pop();
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked folders are not supported in dropped assets.");
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                if (++count > MaxEntries)
                    throw new InvalidDataException("The dropped folder contains too many entries.");
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Linked files are not supported in dropped assets.");
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(path);
                else
                    files.Add(path);
            }
        }
        return files.OrderBy(path => path, Names).ToArray();
    }

    private static bool Under(string file, string folder)
        => file.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static string PackageType(string path)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024)
            throw new InvalidDataException("A package metadata file is too large.");
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String ||
            format.GetString() != "MewMewModTool.AssetPackage")
            return null;
        if (!root.TryGetProperty("assetType", out var type) || type.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(name.GetString()))
            throw new InvalidDataException("Incomplete Mew Mew package metadata.");
        string kind = type.GetString();
        if (!Names.Equals(kind, "object") && !Names.Equals(kind, "sprite") && !Names.Equals(kind, "room"))
            throw new InvalidDataException("Unsupported Mew Mew package type: " + kind);
        return kind;
    }

    internal static Plan Detect(string root)
    {
        root = Path.GetFullPath(root);
        string[] files = ReadFiles(root);
        var packages = files.Where(path => Names.Equals(Path.GetFileName(path), "metadata.json"))
            .Select(path => (Folder: Path.GetDirectoryName(path), Type: PackageType(path)))
            .Where(package => package.Type != null).ToArray();
        string[] code = files.Where(path => Names.Equals(Path.GetExtension(path), ".gml")).ToArray();
        string[] media = files.Where(path => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".gif" or ".wav" or ".ogg").ToArray();
        if (packages.Length > 0)
        {
            if (code.Concat(media).Any(file => !packages.Any(package => Under(file, package.Folder))))
                throw new InvalidDataException("The drop contains both asset packages and unrelated importable files.");
            if (packages.Length == 1 && Names.Equals(packages[0].Type, "room"))
                return new Plan(Kind.RoomPackage, packages[0].Folder, Array.Empty<string>());
            if (packages.Length == 1 && Names.Equals(packages[0].Type, "object"))
            {
                string folder = packages[0].Folder;
                string codeFolder = Path.Combine(folder, "Code");
                if (!code.Any(path => Names.Equals(Path.GetDirectoryName(path), codeFolder) ||
                    Names.Equals(Path.GetDirectoryName(path), folder)))
                    throw new InvalidDataException("The object package contains no importable GML.");
                return new Plan(Kind.Object, folder, Array.Empty<string>());
            }
            if (packages.All(package => Names.Equals(package.Type, "sprite")) && code.Length == 0 &&
                media.All(path => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".gif"))
                return new Plan(Kind.SpritePackage, packages.Length == 1 ? packages[0].Folder : root, Array.Empty<string>());
            throw new InvalidDataException("The drop contains incompatible or multiple object packages.");
        }

        if (code.Length > 0)
        {
            if (media.Length > 0 || code.Select(Path.GetDirectoryName).Distinct(Names).Count() != 1)
                throw new InvalidDataException("The drop contains mixed asset types or GML in multiple folders.");
            return new Plan(Kind.Code, Path.GetDirectoryName(code[0]), Array.Empty<string>());
        }
        if (media.Length > 0)
        {
            if (media.Select(path => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".gif").Distinct().Count() != 1)
                throw new InvalidDataException("The dropped folder contains both sprite and sound files.");
            return new Plan(Kind.Media, root, media);
        }
        throw new InvalidDataException("No supported importable assets were found in the dropped folder.");
    }
}
