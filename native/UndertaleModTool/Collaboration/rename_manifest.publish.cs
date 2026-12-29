using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static partial class RenameManifest
    {
        internal static AssetRename.Target[] MergePending(
            IEnumerable<AssetRename.Target> projected, IEnumerable<AssetRename.Target> plan)
        {
            var prior = projected?.ToArray() ?? Array.Empty<AssetRename.Target>();
            var changes = plan?.ToArray() ?? Array.Empty<AssetRename.Target>();
            if (prior.Length > 0)
                ReadForPublication(Serialize(prior));
            if (changes.Length > 0)
                ReadForPublication(Serialize(changes));
            var combined = prior.ToDictionary(target => (target.Kind, target.Index));
            foreach (var target in changes)
            {
                var key = (target.Kind, target.Index);
                if (combined.TryGetValue(key, out var previous) &&
                    (!string.Equals(previous.From, target.From, StringComparison.Ordinal) ||
                     string.Equals(previous.To, target.To, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException();
                combined[key] = target;
            }
            var result = combined.Values.OrderBy(target => target.Kind).ThenBy(target => target.Index).ToArray();
            if (result.Length == 0)
                return result;
            if (HasOverlappingNames(result) || prior.Any(previous =>
                result.Any(target => (target.Kind != previous.Kind || target.Index != previous.Index) &&
                    (string.Equals(target.From, previous.To, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(target.To, previous.To, StringComparison.OrdinalIgnoreCase)))))
                throw new InvalidDataException();
            return ReadForPublication(Serialize(result));
        }

        internal static string plan_source_name(AssetRename.Target target,
            IEnumerable<AssetRename.Target> projected)
        {
            var previous = (projected ?? Array.Empty<AssetRename.Target>()).FirstOrDefault(item =>
                item.Kind == target.Kind && item.Index == target.Index && item.From == target.From);
            return previous == default ? target.From : previous.To;
        }

        internal static void ValidateIntermediateSource(string root, string folder, string name,
            Func<string[], string> git)
        {
            string prefix = folder + "/" + name + "/";
            string directory = System.IO.Path.Combine(root, folder, name);
            if (!Directory.Exists(directory) || !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--", prefix })))
                throw new InvalidDataException(prefix);
            var expected = git(new[] { "ls-files", "--others", "--exclude-standard", "-z", "--", prefix })
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            var actual = new HashSet<string>(StringComparer.Ordinal);
            void Visit(string current)
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(current);
                foreach (string file in Directory.EnumerateFiles(current))
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException(file);
                    actual.Add(System.IO.Path.GetRelativePath(root, file).Replace('\\', '/'));
                }
                foreach (string child in Directory.EnumerateDirectories(current))
                    Visit(child);
            }
            Visit(directory);
            if (expected.Count == 0 || !expected.SetEquals(actual))
                throw new InvalidDataException(prefix);
        }

        internal static bool HasOverlappingNames(
            IEnumerable<AssetRename.Target> targets)
        {
            var planned = targets?.ToArray() ??
                Array.Empty<AssetRename.Target>();
            var originalNames = new HashSet<string>(planned.Select(p => p.From),
                StringComparer.OrdinalIgnoreCase);
            return planned.Any(target => originalNames.Contains(target.To));
        }

        internal static bool IncludesPath(IEnumerable<AssetRename.Target> targets, string path)
        {
            if (string.Equals(path, Path, StringComparison.OrdinalIgnoreCase))
                return true;
            return targets.Any(target =>
            {
                string folder = ResourceFolder(target.Kind);
                return path.StartsWith(folder + "/" + target.From + "/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(folder + "/" + target.To + "/", StringComparison.OrdinalIgnoreCase);
            });
        }

        private static string ResourceFolder(AssetRename.Kind kind) => kind switch
        {
            AssetRename.Kind.Sprite => "sprites",
            AssetRename.Kind.Sound => "sounds",
            AssetRename.Kind.Shader => "shaders",
            AssetRename.Kind.Script => "scripts",
            AssetRename.Kind.Object => "objects",
            _ => throw new InvalidDataException()
        };

        internal static InvalidOperationException DestinationConflict(string from, string to) =>
            new("Cannot rename " + from + " to " + to + " because the destination already exists.");

        internal static AssetRename.Target[] ReadLocal(string root)
        {
            string file = System.IO.Path.Combine(root, ".mmmt", "asset-renames.json");
            if (!File.Exists(file) || new FileInfo(file).Length is <= 0 or > 65536 ||
                (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(System.IO.Path.GetDirectoryName(file)) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Invalid or unsafe rename manifest: " + Path);
            try
            {
                return ReadForPublication(File.ReadAllText(file));
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidOperationException("Invalid rename manifest: " + Path, ex);
            }
        }

        internal static AssetRename.Target[] ReadPending(string root, Func<string[], string> git)
        {
            string status = git(new[] { "status", "--porcelain=v1", "--untracked-files=all", "--", Path });
            return string.IsNullOrWhiteSpace(status) || !File.Exists(System.IO.Path.Combine(root, Path))
                ? Array.Empty<AssetRename.Target>() : ReadLocal(root);
        }

        internal static void check_plan(string root, IReadOnlyList<AssetRename.Target> targets,
            Func<string[], string> git)
        {
            if (targets.Count == 0)
                return;
            root = System.IO.Path.GetFullPath(root);
            string[] Split(string text) => text.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            string[] tracked = Split(git(new[] { "ls-tree", "-r", "--name-only", "-z",
                "HEAD", "--", "sprites/", "sounds/", "shaders/", "scripts/", "objects/" }));
            string[] deleted = Split(git(new[] { "diff", "--name-only", "--no-renames",
                "--diff-filter=D", "-z", "HEAD", "--", "sprites/", "sounds/", "shaders/", "scripts/", "objects/" }));
            string[] untracked = Split(git(new[] { "ls-files", "--others", "--exclude-standard", "-z",
                "--", "sprites/", "sounds/", "shaders/", "scripts/", "objects/" }));
            var selected = deleted.Concat(untracked).Where(path => IncludesPath(targets, path))
                .Append(Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string SafeFile(string relative)
            {
                string full = System.IO.Path.Combine(root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
                if (!File.Exists(full) || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Invalid or unsafe rename file: " + relative);
                for (string parent = System.IO.Path.GetDirectoryName(full); parent != null &&
                    !string.Equals(parent, root, StringComparison.OrdinalIgnoreCase); parent = System.IO.Path.GetDirectoryName(parent))
                    if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Unsafe linked directory: " + relative);
                return full;
            }
            foreach (var target in targets)
            {
                string folder = ResourceFolder(target.Kind);
                string from = System.IO.Path.Combine(root, folder, target.From);
                if (Directory.Exists(from) || File.Exists(from))
                    throw new InvalidOperationException("Original rename files have not been deleted: " + folder + "/" + target.From);
            }
            foreach (string path in untracked.Where(path => IncludesPath(targets, path)))
                SafeFile(path);
            ValidatePublication(Serialize(targets), selected, tracked, deleted, untracked,
                path => File.ReadAllText(SafeFile(path)));
        }

        internal static void ValidatePublication(
            string json, IEnumerable<string> selectedPaths,
            IEnumerable<string> trackedPaths, IEnumerable<string> deletedPaths,
            IEnumerable<string> untrackedPaths, Func<string, string> readMetadata)
        {
            if (readMetadata == null)
                throw new ArgumentNullException(nameof(readMetadata));
            var targets = RenameManifest.ReadForPublication(json);
            if (HasOverlappingNames(targets))
                throw new InvalidOperationException("Resource rename names overlap. " +
                    string.Join(", ", targets.Select(t => t.From + " -> " + t.To)));
            var selected = Set(selectedPaths);
            var tracked = Set(trackedPaths);
            var deleted = Set(deletedPaths);
            var untracked = Set(untrackedPaths);
            if (!selected.Contains(RenameManifest.Path))
                throw new InvalidOperationException("Required rename files are missing from the selection: " + RenameManifest.Path);

            var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                RenameManifest.Path
            };

            foreach (var target in targets)
            {
                string kind = ResourceFolder(target.Kind);

                string oldPrefix = kind + "/" + target.From + "/";
                string newPrefix = kind + "/" + target.To + "/";
                string oldMetadata = oldPrefix + target.From + ".yy";
                string newMetadata = newPrefix + target.To + ".yy";

                bool hasOld = tracked.Contains(oldMetadata) ||
                    (target.Kind == AssetRename.Kind.Script &&
                     tracked.Contains(oldPrefix + target.From + ".gml"));
                if (!hasOld)
                    throw new InvalidOperationException("Original resource not found: " + oldPrefix +
                        ". Expected: " + oldMetadata + (target.Kind == AssetRename.Kind.Script
                            ? " or " + oldPrefix + target.From + ".gml" : "") + ". Actual: no required source or metadata file is tracked.");
                string[] existingDestination = tracked.Where(path => path.StartsWith(newPrefix,
                    StringComparison.OrdinalIgnoreCase)).ToArray();
                if (existingDestination.Length != 0)
                    throw new InvalidOperationException("Rename destination already exists: " +
                        string.Join(", ", existingDestination));
                if (!untracked.Contains(newMetadata))
                    throw new InvalidOperationException("Required resource metadata is missing from untracked files: " + newMetadata);

                string[] oldFiles = tracked.Where(path =>
                    path.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase)).ToArray();
                string[] newFiles = untracked.Where(path =>
                    path.StartsWith(newPrefix, StringComparison.OrdinalIgnoreCase)).ToArray();

                if (oldFiles.Length == 0 || newFiles.Length == 0)
                    throw new InvalidOperationException("Required rename files are missing. Expected: files in " +
                        oldPrefix + " and " + newPrefix + ". Actual: " +
                        oldFiles.Length + " original files, " + newFiles.Length + " new files.");
                if (target.Kind == AssetRename.Kind.Script &&
                    (!oldFiles.Contains(oldPrefix + target.From + ".gml") ||
                     !newFiles.Contains(newPrefix + target.To + ".gml")))
                    throw new InvalidOperationException("Required script source is missing: " +
                        string.Join(", ", new[] { oldPrefix + target.From + ".gml", newPrefix + target.To + ".gml" }
                            .Where(path => !oldFiles.Contains(path) && !newFiles.Contains(path))));
                string[] notDeleted = oldFiles.Where(path => !deleted.Contains(path)).ToArray();
                if (notDeleted.Length != 0)
                    throw new InvalidOperationException("Original rename files have not been deleted: " +
                        string.Join(", ", notDeleted));
                string[] missingSelection = oldFiles.Concat(newFiles).Where(path => !selected.Contains(path)).ToArray();
                if (missingSelection.Length != 0)
                    throw new InvalidOperationException("Required rename files are missing from the selection: " +
                        string.Join(", ", missingSelection));
                string[] unrelatedNewFiles = newFiles.Where(path => !AllowedNewFile(kind, path)).ToArray();
                if (unrelatedNewFiles.Length != 0)
                    throw new InvalidOperationException("Change group contains unrelated rename files: " +
                        string.Join(", ", unrelatedNewFiles));

                string metadata = readMetadata(newMetadata);
                try
                {
                    using JsonDocument document = JsonDocument.Parse(metadata,
                        new JsonDocumentOptions
                    {
                        AllowTrailingCommas = true,
                        CommentHandling = JsonCommentHandling.Disallow,
                        MaxDepth = 256
                    });
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                        throw new InvalidOperationException("Resource metadata must be a JSON object: " + newMetadata +
                            ". Expected: Object. Actual: " + document.RootElement.ValueKind + ".");
                    if (!document.RootElement.TryGetProperty("name", out var name))
                        throw new InvalidOperationException("Resource metadata is missing the \"name\" property: " + newMetadata);
                    if (name.ValueKind != JsonValueKind.String)
                        throw new InvalidOperationException("Resource metadata property \"name\" must be a string: " + newMetadata +
                            ". Expected: String. Actual: " + name.ValueKind + ".");
                    if (!string.Equals(name.GetString(), target.To, StringComparison.Ordinal))
                        throw new InvalidOperationException("Resource metadata name mismatch: " + newMetadata +
                            ". Expected: \"" + target.To + "\". Actual: \"" + name.GetString() + "\".");
                }
                catch (JsonException ex)
                {
                    throw new InvalidOperationException("Invalid JSON in resource metadata: " + newMetadata +
                        " (Line " + (ex.LineNumber + 1) + ", Byte position " + (ex.BytePositionInLine + 1) + ", 1-based).", ex);
                }

                required.UnionWith(oldFiles);
                required.UnionWith(newFiles);
            }

            if (!selected.SetEquals(required))
                throw new InvalidOperationException("Change group contains unrelated rename files. " +
                    "Expected: " + required.Count + " rename files. Actual: " + selected.Count + " selected files" +
                    ". Unrelated files: " + string.Join(", ", selected.Except(required, StringComparer.OrdinalIgnoreCase)));
        }

        private static bool AllowedNewFile(string kind, string path) =>
            kind switch
            {
                "sprites" => ProjectState.IsNewSpriteResourcePath(path),
                "sounds" => ProjectState.IsNewSoundResourcePath(path),
                "shaders" => path.EndsWith(".yy", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".vsh", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".fsh", StringComparison.OrdinalIgnoreCase),
                "scripts" or "objects" => ProjectState.IsNewGmlResourcePath(path),
                _ => false
            };

        private static HashSet<string> Set(IEnumerable<string> paths)
        {
            if (paths == null)
                throw new ArgumentNullException(nameof(paths));
            return new HashSet<string>(paths.Select(p => p?.Replace('\\', '/')),
                StringComparer.OrdinalIgnoreCase);
        }
    }
}
