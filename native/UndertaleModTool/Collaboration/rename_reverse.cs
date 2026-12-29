using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal sealed class RenameReversal
    {
        private readonly string root;
        private readonly string recoveryRoot;
        private readonly string manifestPath;
        private readonly AssetRename.Target[] targets;
        private readonly List<(string Original, string Recovery)> moved = new();
        private bool manifestMoved;
        private bool complete;

        private RenameReversal(string root,
            AssetRename.Target[] targets)
        {
            this.root = root;
            this.targets = targets;
            recoveryRoot = Path.Combine(root, ".mmmt-bridge",
                "asset-rename-recovery-" + Guid.NewGuid().ToString("N"));
            manifestPath = Path.Combine(root, ".mmmt", "asset-renames.json");
        }

        internal static AssetRename.Slot[] MissingTracked(
            IEnumerable<AssetRename.Slot> inventory,
            Func<string[], string> git, IEnumerable<string> groupedPaths)
        {
            if (inventory == null || git == null || groupedPaths == null)
                return Array.Empty<AssetRename.Slot>();

            string[] deleted = Split(git(new[] { "diff", "--name-only", "--no-renames",
                "--diff-filter=D", "-z", "HEAD", "--", "sprites/", "sounds/", "shaders/", "objects/" }));
            var grouped = new HashSet<string>(groupedPaths, StringComparer.OrdinalIgnoreCase);
            return inventory.Where(slot =>
            {
                if (slot.Kind is not (AssetRename.Kind.Sprite or
                    AssetRename.Kind.Sound or
                    AssetRename.Kind.Shader or AssetRename.Kind.Object))
                    return false;
                string kind = AssetRenameTracking.Folder(slot.Kind);
                string prefix = kind + "/" + slot.Name + "/";
                string metadata = prefix + slot.Name + ".yy";
                return deleted.Any(path => path.StartsWith(prefix,
                        StringComparison.OrdinalIgnoreCase)) &&
                    !grouped.Any(path => path.StartsWith(prefix,
                        StringComparison.OrdinalIgnoreCase)) &&
                    !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--", metadata }));
            }).ToArray();
        }

        internal static AssetRename.Target[] Pending(
            IEnumerable<AssetRename.Slot> inventory,
            string root, Func<string[], string> git)
        {
            if (inventory == null || git == null || string.IsNullOrWhiteSpace(root))
                return Array.Empty<AssetRename.Target>();
            root = Path.GetFullPath(root);
            string manifest = Path.Combine(root, ".mmmt", "asset-renames.json");
            if (!File.Exists(manifest) ||
                (File.GetAttributes(manifest) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(manifest).Length is <= 0 or > 65536 ||
                !string.IsNullOrWhiteSpace(git(new[]
                    { "ls-files", "--", RenameManifest.Path })) ||
                !git(new[] { "status", "--porcelain=v1", "--untracked-files=all",
                    "--", RenameManifest.Path })
                    .TrimStart().StartsWith("?? ", StringComparison.Ordinal))
                return Array.Empty<AssetRename.Target>();

            AssetRename.Target[] targets;
            try
            {
                targets = RenameManifest.ReadForPublication(
                    File.ReadAllText(manifest, Encoding.UTF8));
            }
            catch (InvalidDataException)
            {
                return Array.Empty<AssetRename.Target>();
            }
            if (RenameManifest.HasOverlappingNames(targets))
                return Array.Empty<AssetRename.Target>();

            var slots = inventory.ToArray();
            var byIndex = slots.ToDictionary(slot => (slot.Kind, slot.Index));
            foreach (var target in targets)
            {
                if (!byIndex.TryGetValue((target.Kind, target.Index), out var current) ||
                    !string.Equals(current.Name, target.From, StringComparison.Ordinal) ||
                    slots.Any(slot => !(slot.Kind == target.Kind && slot.Index == target.Index) &&
                        string.Equals(slot.Name, target.To, StringComparison.Ordinal)))
                    return Array.Empty<AssetRename.Target>();

                string folder = AssetRenameTracking.Folder(target.Kind);
                if (string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--",
                    folder + "/" + target.From + "/" + target.From + ".yy" })) ||
                    !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--",
                        folder + "/" + target.To + "/" })))
                    return Array.Empty<AssetRename.Target>();
            }
            return targets;
        }

        internal static RenameReversal Capture(string root,
            IReadOnlyList<AssetRename.Target> targets,
            Func<string[], string> git, IEnumerable<string> groupedPaths)
        {
            if (targets == null || targets.Count == 0 || git == null || groupedPaths == null)
                return null;
            var transaction = new RenameReversal(Path.GetFullPath(root),
                targets.ToArray());
            if (!transaction.ValidateBefore(git, groupedPaths))
                return null;
            Directory.CreateDirectory(Path.Combine(transaction.recoveryRoot, "pre-export"));
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    var target = targets[i];
                    string from = Path.Combine(transaction.root,
                        AssetRenameTracking.Folder(target.Kind), target.To);
                    string to = Path.Combine(transaction.recoveryRoot, "pre-export", i.ToString());
                    CopyTree(from, to);
                    if (!EqualTree(from, to))
                        throw new IOException();
                }
                File.Copy(transaction.manifestPath,
                    Path.Combine(transaction.recoveryRoot, "asset-renames-before.json"), false);
                if (!EqualFile(transaction.manifestPath,
                    Path.Combine(transaction.recoveryRoot, "asset-renames-before.json")))
                    throw new IOException();
                return transaction;
            }
            catch
            {
                if (Directory.Exists(transaction.recoveryRoot))
                {
                    try
                    {
                        Directory.Delete(transaction.recoveryRoot, true);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
                transaction.complete = true;
                throw;
            }
        }

        private bool ValidateBefore(Func<string[], string> git,
            IEnumerable<string> groupedPaths)
        {
            if (!File.Exists(manifestPath) ||
                (File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0 ||
                !string.IsNullOrWhiteSpace(git(new[]
                    { "ls-files", "--", RenameManifest.Path })))
                return false;
            AssetRename.Target[] current;
            try
            {
                current = RenameManifest.ReadForPublication(
                    File.ReadAllText(manifestPath, Encoding.UTF8));
            }
            catch (InvalidDataException)
            {
                return false;
            }
            if (!current.SequenceEqual(targets))
                return false;
            var grouped = new HashSet<string>(groupedPaths, StringComparer.OrdinalIgnoreCase);
            if (grouped.Contains(RenameManifest.Path))
                return false;
            string parent = Path.GetDirectoryName(recoveryRoot);
            if (Directory.Exists(parent) &&
                (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
                return false;
            foreach (var target in targets)
            {
                string kind = AssetRenameTracking.Folder(target.Kind);
                string priorPrefix = kind + "/" + target.From + "/";
                string newPrefix = kind + "/" + target.To + "/";
                string source = Path.Combine(root, kind, target.To);
                if (grouped.Any(path => path.StartsWith(priorPrefix,
                        StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(newPrefix, StringComparison.OrdinalIgnoreCase)) ||
                    !Directory.Exists(source) || !SafeTree(source) ||
                    !MetadataName(Path.Combine(source, target.To + ".yy"), target.To) ||
                    string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--",
                        priorPrefix + target.From + ".yy" })) ||
                    !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--", newPrefix })))
                    return false;
            }
            return true;
        }

        internal bool sync(Func<string[], string> git,
            IEnumerable<string> groupedPaths)
        {
            if (complete || git == null || groupedPaths == null)
                return false;
            var grouped = new HashSet<string>(groupedPaths, StringComparer.OrdinalIgnoreCase);
            if (grouped.Contains(RenameManifest.Path) ||
                !EqualFile(manifestPath,
                    Path.Combine(recoveryRoot, "asset-renames-before.json")))
                return false;
            for (int i = 0; i < targets.Length; i++)
            {
                var target = targets[i];
                string kind = AssetRenameTracking.Folder(target.Kind);
                string originalPrefix = kind + "/" + target.From + "/";
                string newPrefix = kind + "/" + target.To + "/";
                string original = Path.Combine(root, kind, target.From);
                string renamed = Path.Combine(root, kind, target.To);
                if (grouped.Any(path => path.StartsWith(originalPrefix,
                        StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(newPrefix, StringComparison.OrdinalIgnoreCase)) ||
                    !Directory.Exists(original) || !SafeTree(original) ||
                    !MetadataName(Path.Combine(original, target.From + ".yy"), target.From))
                    return false;
                if (Directory.Exists(renamed) &&
                    (!SafeTree(renamed) ||
                     !MetadataName(Path.Combine(renamed, target.To + ".yy"), target.To)))
                    return false;
                string[] tracked = Split(git(new[] { "ls-files", "-z", "--", originalPrefix }));
                if (tracked.Length == 0 || tracked.Any(path => !File.Exists(Path.Combine(root,
                    path.Replace('/', Path.DirectorySeparatorChar)))))
                    return false;
            }
            try
            {
                for (int i = 0; i < targets.Length; i++)
                {
                    var target = targets[i];
                    string from = Path.Combine(root,
                        AssetRenameTracking.Folder(target.Kind), target.To);
                    string to = Path.Combine(recoveryRoot, "post-export", i.ToString());
                    if (!Directory.Exists(from))
                    {
                        if (File.Exists(from))
                            throw new IOException();
                        CopyTree(Path.Combine(recoveryRoot, "pre-export", i.ToString()), from);
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    Directory.Move(from, to);
                    moved.Add((from, to));
                }
                File.Move(manifestPath, Path.Combine(recoveryRoot, "asset-renames.json"));
                manifestMoved = true;
                return true;
            }
            catch (Exception ex)
            {
                try
                {
                    Rollback();
                }
                catch (Exception rollback)
                {
                    throw new AggregateException(ex, rollback);
                }
                throw;
            }
        }

        internal void Complete()
        {
            complete = true;
        }

        internal void Rollback()
        {
            if (complete)
                return;
            if (manifestMoved)
            {
                if (File.Exists(manifestPath))
                    throw new IOException();
                File.Move(Path.Combine(recoveryRoot, "asset-renames.json"), manifestPath);
            }
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                var item = moved[i];
                if (Directory.Exists(item.Original) || !Directory.Exists(item.Recovery))
                    throw new IOException();
                Directory.Move(item.Recovery, item.Original);
            }
            for (int i = 0; i < targets.Length; i++)
            {
                var target = targets[i];
                string from = Path.Combine(root,
                    AssetRenameTracking.Folder(target.Kind), target.To);
                if (Directory.Exists(from))
                    continue;
                if (File.Exists(from))
                    throw new IOException();
                CopyTree(Path.Combine(recoveryRoot, "pre-export", i.ToString()), from);
            }
            complete = true;
        }

        private static string[] Split(string paths) =>
            (paths ?? string.Empty).Split('\0', StringSplitOptions.RemoveEmptyEntries);

        private static bool MetadataName(string path, string expected)
        {
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return false;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                return json.RootElement.TryGetProperty("name", out var name) &&
                    name.ValueKind == JsonValueKind.String &&
                    string.Equals(name.GetString(), expected, StringComparison.Ordinal);
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool SafeTree(string directory)
        {
            var pending = new Stack<string>();
            pending.Push(directory);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return false;
                foreach (string item in Directory.EnumerateFileSystemEntries(current))
                {
                    if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                        return false;
                    if (Directory.Exists(item))
                        pending.Push(item);
                }
            }
            return true;
        }

        private static void CopyTree(string from, string to)
        {
            if (!SafeTree(from))
                throw new IOException();
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), false);
            foreach (string child in Directory.GetDirectories(from))
                CopyTree(child, Path.Combine(to, Path.GetFileName(child)));
        }

        private static bool EqualFile(string a, string b)
        {
            if (!File.Exists(a) || !File.Exists(b) ||
                new FileInfo(a).Length != new FileInfo(b).Length)
                return false;
            using var first = File.OpenRead(a);
            using var second = File.OpenRead(b);
            return SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second));
        }

        private static bool EqualTree(string a, string b)
        {
            if (!Directory.Exists(a) || !Directory.Exists(b) ||
                !SafeTree(a) || !SafeTree(b))
                return false;
            string[] filesA = Directory.GetFiles(a, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(a, path)).OrderBy(path => path,
                    StringComparer.Ordinal).ToArray();
            string[] filesB = Directory.GetFiles(b, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(b, path)).OrderBy(path => path,
                    StringComparer.Ordinal).ToArray();
            return filesA.SequenceEqual(filesB) && filesA.All(file =>
                EqualFile(Path.Combine(a, file), Path.Combine(b, file)));
        }
    }
}
