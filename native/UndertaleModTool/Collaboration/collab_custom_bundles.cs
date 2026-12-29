using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationCustomBundles
    {
        internal const string DirectoryPath = ".mmmt/bundles";
        internal const int MaxBytes = 256 * 1024;
        internal sealed record Definition(int Version, string Id, string Name, string[] Members)
        {
            internal string Key => "custom:" + Id;
            internal string Path => DirectoryPath + "/" + Id + ".json";
        }

        internal static bool IsDefinitionPath(string path)
        {
            if (path == null || !path.StartsWith(DirectoryPath + "/", StringComparison.Ordinal) ||
                !path.EndsWith(".json", StringComparison.Ordinal)) return false;
            string id = path.Substring(DirectoryPath.Length + 1, path.Length - DirectoryPath.Length - 6);
            return Guid.TryParseExact(id, "N", out var value) && id == value.ToString("N");
        }

        internal static bool IsMemberKey(string key)
        {
            if (key == "code-tooltips") return true;
            if (string.IsNullOrWhiteSpace(key) || key.Length > 512 || key.Contains('\\') || key.Contains(':') ||
                key.Any(char.IsControl)) return false;
            string[] parts = key.Split('/');
            return parts.Length == 2 && parts[0] is "rooms" or "objects" or "scripts" or "sprites" or "sounds" or "shaders" &&
                parts[1].Length > 0 && parts[1] != "." && parts[1] != ".." &&
                CollaborationResourceBundles.KeyForPath(key + "/" + parts[1] + ".yy") == key;
        }

        internal static Definition Parse(string path, string text)
        {
            if (!IsDefinitionPath(path) || text == null || Encoding.UTF8.GetByteCount(text) > MaxBytes)
                throw new InvalidDataException(path);
            var value = JsonSerializer.Deserialize<Definition>(text);
            if (value == null || value.Version != 1 || value.Path != path ||
                string.IsNullOrWhiteSpace(value.Name) || value.Name.Trim() != value.Name || value.Name.Length > 120 ||
                value.Name.Any(char.IsControl) || value.Members == null || value.Members.Length > 512 ||
                value.Members.Any(key => !IsMemberKey(key)) ||
                value.Members.Distinct(StringComparer.OrdinalIgnoreCase).Count() != value.Members.Length)
                throw new InvalidDataException(path);
            return value;
        }

        private static Definition[] Validate(IEnumerable<Definition> values)
        {
            var definitions = values.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
            var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (definitions.Length > 256 || definitions.Any(d => d.Members.Any(m => !owned.Add(m))))
                throw new InvalidOperationException("A selected resource appears more than once.");
            return definitions;
        }

        private static string FullDirectory(string root) => baseline_check.SafePath(root, DirectoryPath);

        internal static Definition[] ReadLocal(string root)
        {
            string dir = FullDirectory(root);
            if (!Directory.Exists(dir)) return Array.Empty<Definition>();
            return Validate(Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly).Take(257).Select(file =>
            {
                string path = DirectoryPath + "/" + Path.GetFileName(file);
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || new FileInfo(file).Length > MaxBytes)
                    throw new InvalidDataException(path);
                return Parse(path, File.ReadAllText(file, Encoding.UTF8));
            }));
        }

        internal static Definition[] ReadRevision(string root, string revision)
        {
            if (string.IsNullOrWhiteSpace(revision)) return Array.Empty<Definition>();
            var tree = CollaborationIncomingAcceptance.ReadTree(root, revision, new[] { DirectoryPath + "/" }, includeSize: true, recursive: true);
            if (tree.Count > 256) throw new InvalidDataException(DirectoryPath);
            return Validate(tree.Select(pair =>
            {
                if (!IsDefinitionPath(pair.Key) || pair.Value.Mode != "100644" || pair.Value.Type != "blob" ||
                    !int.TryParse(pair.Value.Size, NumberStyles.None, CultureInfo.InvariantCulture, out int size) || size > MaxBytes)
                    throw new InvalidDataException(pair.Key);
                return Parse(pair.Key, RunGit(root, "cat-file", "blob", pair.Value.Blob));
            }));
        }

        internal static Definition Create(string root, string name, IEnumerable<string> keys)
        {
            var existing = ReadLocal(root);
            var members = keys.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            if (members.Length < 2) throw new InvalidOperationException("Select one or more changes in Mine first.");
            var value = new Definition(1, Guid.NewGuid().ToString("N"), (name ?? "").Trim(), members);
            Write(root, existing, value);
            return value;
        }

        internal static void Add(string root, string id, IEnumerable<string> keys)
        {
            var definitions = ReadLocal(root);
            var current = definitions.Single(x => x.Id == id);
            Write(root, definitions, current with { Members = current.Members.Concat(keys).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal).ToArray() });
        }

        internal static void Remove(string root, string id, IEnumerable<string> keys)
        {
            var definitions = ReadLocal(root);
            var current = definitions.Single(x => x.Id == id);
            Write(root, definitions, current with { Members = current.Members.Except(keys, StringComparer.OrdinalIgnoreCase).ToArray() });
        }

        private static void Write(string root, Definition[] existing, Definition value)
        {
            string json = JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true });
            Parse(value.Path, json);
            Validate(existing.Where(x => x.Id != value.Id).Append(value));
            string dir = FullDirectory(root);
            Directory.CreateDirectory(dir);
            string file = baseline_check.SafePath(root, value.Path);
            if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(value.Path);
            AtomicFileWrite.WriteText(file, json + Environment.NewLine);
        }

        internal static Dictionary<string, Definition> Index(IEnumerable<Definition> definitions)
        {
            var result = new Dictionary<string, Definition>(StringComparer.OrdinalIgnoreCase);
            foreach (var definition in definitions ?? Array.Empty<Definition>())
            {
                result.Add(CollaborationResourceBundles.KeyForPath(definition.Path), definition);
                foreach (string member in definition.Members) result.Add(member, definition);
            }
            return result;
        }

        internal const string RenameBundleKey = "rename:asset-renames";

        internal static string GroupKey(string path, IReadOnlyDictionary<string, Definition> index,
            IReadOnlyList<AssetRename.Target> renames)
        {
            if (renames?.Count > 0 && RenameManifest.IncludesPath(renames, path))
                return RenameBundleKey;
            string key = CollaborationResourceBundles.KeyForPath(path);
            return index.TryGetValue(key, out var definition) ? definition.Key : key;
        }

        internal static IReadOnlyList<CollaborationResourceBundles.Bundle> Group(IEnumerable<string> paths,
            IEnumerable<Definition> definitions, IReadOnlyList<AssetRename.Target> renames = null)
        {
            var index = Index(definitions);
            var available = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (!available.Contains(RenameManifest.Path, StringComparer.OrdinalIgnoreCase))
                renames = null;
            return available.GroupBy(p => GroupKey(p, index, renames), StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    string[] members = g.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
                    if (g.Key == RenameBundleKey)
                    {
                        string name = renames.Count == 1 ? renames[0].From + " → " + renames[0].To :
                            "Resource renames (" + renames.Count + ")";
                        return new CollaborationResourceBundles.Bundle(g.Key, name, "Bundle", members);
                    }
                    bool custom = index.TryGetValue(CollaborationResourceBundles.KeyForPath(g.First()), out var d);
                    return new CollaborationResourceBundles.Bundle(g.Key, custom ? d.Name : CollaborationResourceBundles.NameForKey(g.Key),
                        custom ? "Bundle" : CollaborationResourceBundles.KindForKey(g.Key), members);
                }).OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Key, StringComparer.Ordinal).ToArray();
        }

        internal static void RequireComplete(IEnumerable<Definition> definitions, IEnumerable<string> pending, IEnumerable<string> selected)
        {
            var chosen = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var bundle in Group(pending, definitions).Where(b => b.Key.StartsWith("custom:", StringComparison.Ordinal)))
                if (bundle.Paths.Any(chosen.Contains) && !bundle.Paths.All(chosen.Contains))
                    throw new InvalidOperationException("Select applicable resource bundles.");
        }

        internal static void RequireIncoming(string root, string head, string commonBase, string remote,
            IEnumerable<string> resolved, IEnumerable<string> selected)
        {
            var definitions = ReadRevision(root, remote);
            if (definitions.Length == 0) return;
            var different = RunGit(root, "diff", "--name-only", "--no-renames", "-z", head, remote, "--")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            var pending = RunGit(root, "diff", "--name-only", "--no-renames", "-z", commonBase, remote, "--")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(different.Contains).Except(resolved, StringComparer.OrdinalIgnoreCase);
            RequireComplete(definitions, pending, selected);
        }

        internal static void RequirePublication(string root, IEnumerable<string> selected, IEnumerable<string> pending = null)
        {
            var definitions = ReadLocal(root);
            if (definitions.Length == 0) return;
            pending ??= RunGit(root, "status", "--porcelain=v1", "--no-renames", "-z", "--untracked-files=all")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(line => line.Length >= 4).Select(line => line.Substring(3));
            RequireComplete(definitions, pending, selected);
        }

        private static string RunGit(string root, params string[] args)
        {
            using var process = GitProcess.Create(root);
            foreach (string arg in args) process.StartInfo.ArgumentList.Add(arg);
            var result = GitProcess.Run(process, 20000, "Git executable unavailable.", () => "Git operation timed out while reading a Collaboration resource.");
            if (result.Exit != 0) throw new InvalidOperationException(result.Error);
            return result.Output;
        }
    }
}
