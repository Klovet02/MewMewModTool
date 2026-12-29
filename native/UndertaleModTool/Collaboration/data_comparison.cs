using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace UndertaleModTool.Collaboration
{
    internal static class DataComparison
    {
        internal sealed record FileDifference(string Path, string DataFileHash, string WorkspaceHash);

        internal sealed record Bundle(string Key, string Name, string Kind,
            IReadOnlyList<FileDifference> Differences,
            IReadOnlyDictionary<string, string> DataFileFiles,
            IReadOnlyDictionary<string, string> WorkspaceFiles, bool CanApply)
        {
            internal string[] ApplyPaths => Differences
                .Where(file => file.WorkspaceHash != null)
                .Select(file => file.Path).ToArray();

            public override string ToString() =>
                Name + ": " + Kind + ": " + Differences.Count +
                (Differences.Count == 1 ? " file" : " files");
        }

        private static readonly string[] Categories =
            { "scripts", "objects", "sprites", "sounds", "shaders", "rooms" };

        internal static string Hash(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        private static void VerifyNotLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(path);
        }

        internal static string find(string root, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || relative.Contains('\\') ||
                relative.Contains(':') || relative.Split('/').Any(p => p.Length == 0 || p == "." || p == ".."))
                throw new InvalidOperationException(relative);
            string full = Path.GetFullPath(root);
            VerifyNotLink(full);
            foreach (string part in relative.Split('/'))
            {
                full = Path.Combine(full, part);
                if (File.Exists(full) || Directory.Exists(full))
                    VerifyNotLink(full);
            }
            return full;
        }

        private static IEnumerable<string> Walk(string root, string relative, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = find(root, relative);
            if (!Directory.Exists(directory))
                yield break;
            foreach (string path in Directory.EnumerateFiles(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                VerifyNotLink(path);
                yield return relative + "/" + Path.GetFileName(path);
            }
            foreach (string path in Directory.EnumerateDirectories(directory))
            {
                VerifyNotLink(path);
                foreach (string child in Walk(root, relative + "/" + Path.GetFileName(path), cancellationToken))
                    yield return child;
            }
        }

        private static HashSet<string> GeneratedBundles(params string[] roots)
        {
            var generated = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                CollaborationExporterMetadata.GeneratedEnumHelperBundle
            };
            foreach (string root in roots)
            {
                string file = find(root, ".mmmt-bridge/manifest.json");
                if (!File.Exists(file))
                    continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var property in doc.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.Array)
                        continue;
                    foreach (var item in property.Value.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.Object &&
                            item.TryGetProperty("SheetSpriteName", out var sheet) &&
                            sheet.ValueKind == JsonValueKind.String)
                            generated.Add("sprites/" + sheet.GetString());
                }
            }
            return generated;
        }

        private static Dictionary<string, Dictionary<string, string>> Inventory(string root,
            HashSet<string> generated, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string category in Categories)
                foreach (string path in Walk(root, category, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string key = CollaborationResourceBundles.KeyForPath(path);
                    if (key.StartsWith("file:", StringComparison.Ordinal) || generated.Contains(key))
                        continue;
                    if (!result.TryGetValue(key, out var files))
                        result.Add(key, files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
                    files.Add(path, Hash(find(root, path)));
                }
            return result;
        }

        internal static IReadOnlyDictionary<string, string> read_binary_hashes(string root,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var doc = JsonDocument.Parse(File.ReadAllText(find(root, ".mmmt-bridge/manifest.json")));
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Add(string path, string hash, string key)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(hash) ||
                    hash.Length != 64 || !hash.All(Uri.IsHexDigit) ||
                    !CollaborationResourceBundles.KeyForPath(path).Equals(key, StringComparison.Ordinal))
                    throw new InvalidDataException(path);
                find(root, path);
                result.Add(path, hash.ToLowerInvariant());
            }
            foreach (var sprite in doc.RootElement.GetProperty("Sprites").EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = sprite.GetProperty("Name").GetString();
                string key = "sprites/" + name;
                string layer = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(name + ":layer")).AsSpan(0, 16)).ToString();
                var frames = sprite.GetProperty("FrameFiles").EnumerateArray().ToArray();
                var hashes = sprite.GetProperty("FrameSha256").EnumerateArray().ToArray();
                if (frames.Length != hashes.Length || frames.Length == 0)
                    throw new InvalidDataException(key);
                for (int i = 0; i < frames.Length; i++)
                {
                    string path = frames[i].GetString();
                    string hash = hashes[i].GetString();
                    if (!path.StartsWith(key + "/", StringComparison.Ordinal) ||
                        !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                        path.Split('/').Length != 3)
                        throw new InvalidDataException(path);
                    Add(path, hash, key);
                    Add(key + "/layers/" + Path.GetFileNameWithoutExtension(path) + "/" + layer + ".png", hash, key);
                }
            }
            foreach (var sound in doc.RootElement.GetProperty("Sounds").EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = sound.GetProperty("Name").GetString();
                string path = sound.GetProperty("AudioFile").GetString();
                string key = "sounds/" + name;
                if (!path.StartsWith(key + "/", StringComparison.Ordinal) ||
                    path.Split('/').Length != 3 ||
                    Path.GetExtension(path).Equals(".yy", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(path);
                Add(path, sound.GetProperty("AudioSha256").GetString(), key);
            }
            return result;
        }

        internal static string seed_plan(string root, string scratch, string sourcePath,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string seed = null;
            try
            {
                string manifestPath = find(root, ".mmmt-bridge/manifest.json");
                string baseline = find(root, ".mmmt-bridge/baseline");
                if (!File.Exists(manifestPath) || !Directory.Exists(baseline) ||
                    File.Exists(find(root, ".mmmt-bridge/EXPORT_INCOMPLETE.txt")))
                    return null;
                string manifestText = File.ReadAllText(manifestPath);
                using var doc = JsonDocument.Parse(manifestText);
                var manifest = doc.RootElement;
                if (manifest.GetProperty("Version").GetInt32() is not (13 or 14) ||
                    manifest.GetProperty("ResourceFingerprintVersion").GetInt32() != 2 ||
                    !manifest.GetProperty("ResourceFingerprints").EnumerateObject().Any() ||
                    !string.Equals(Path.GetFullPath(manifest.GetProperty("SourcePath").GetString()),
                        Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase))
                    return null;
                string name = manifest.GetProperty("ProjectName").GetString();
                if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
                    name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    name.Contains('/') || name.Contains('\\') || name.Contains(':'))
                    return null;
                void Require(string path)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!File.Exists(find(baseline, path)))
                        throw new InvalidDataException(path);
                }
                foreach (var (property, folder) in new[] { ("Scripts", "scripts"), ("Objects", "objects"),
                    ("Sprites", "sprites"), ("Sounds", "sounds"), ("Shaders", "shaders") })
                {
                    foreach (var entry in manifest.GetProperty(property).EnumerateArray())
                    {
                        string asset = entry.GetProperty("Name").GetString();
                        string prefix = folder + "/" + asset + "/" + asset;
                        Require(prefix + ".yy");
                        if (folder == "scripts")
                            Require(prefix + ".gml");
                        if (folder == "shaders")
                        {
                            Require(prefix + ".vsh");
                            Require(prefix + ".fsh");
                        }
                        if (folder == "objects")
                            foreach (var ev in entry.GetProperty("Events").EnumerateArray())
                                if (ev.GetProperty("EventType").GetInt32() != 14)
                                    Require(folder + "/" + asset + "/" + ev.GetProperty("FileName").GetString());
                    }
                }
                read_binary_hashes(root, cancellationToken);
                seed = find(scratch, name);
                if (Directory.Exists(seed) || File.Exists(seed))
                    return null;
                Directory.CreateDirectory(seed);
                string seedBaseline = Path.Combine(seed, ".mmmt-bridge", "baseline");
                Directory.CreateDirectory(seedBaseline);
                void Copy(string directory)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    VerifyNotLink(directory);
                    foreach (string file in Directory.EnumerateFiles(directory))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        VerifyNotLink(file);
                        string relative = Path.GetRelativePath(baseline, file).Replace('\\', '/');
                        string extension = Path.GetExtension(relative).ToLowerInvariant();
                        if (extension is ".yyp" or ".resource_order")
                            continue;
                        if (relative.StartsWith(".mmmt-bridge/", StringComparison.OrdinalIgnoreCase) ||
                            extension is not (".yy" or ".gml" or ".vsh" or ".fsh"))
                            throw new InvalidDataException(relative);
                        string live = find(seed, relative), copy = find(seedBaseline, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(live));
                        Directory.CreateDirectory(Path.GetDirectoryName(copy));
                        File.Copy(file, live);
                        File.Copy(file, copy);
                    }
                    foreach (string child in Directory.EnumerateDirectories(directory))
                        Copy(child);
                }
                Copy(baseline);
                cancellationToken.ThrowIfCancellationRequested();
                if (manifestText != File.ReadAllText(manifestPath) ||
                    File.Exists(find(root, ".mmmt-bridge/EXPORT_INCOMPLETE.txt")))
                    throw new InvalidDataException(manifestPath);
                File.WriteAllText(Path.Combine(seed, ".mmmt-bridge", "manifest.json"), manifestText);
                return seed;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                if (seed != null && Directory.Exists(seed))
                    Directory.Delete(seed, true);
                return null;
            }
        }

        internal static bool MatchesProjectedHash(string root, string path, string expected,
            IReadOnlyDictionary<string, string> binaryHashes)
        {
            string file = find(root, path);
            return File.Exists(file) ? Hash(file) == expected :
                binaryHashes != null && binaryHashes.TryGetValue(path, out string hash) && hash == expected;
        }

        private static bool SameContent(string leftRoot, string rightRoot, string path,
            string leftHash, string rightHash)
        {
            if (leftHash == rightHash)
                return true;
            if (leftHash == null || rightHash == null)
                return false;
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".gml" or ".vsh" or ".fsh" or ".yy"))
                return false;
            string left = find(leftRoot, path), right = find(rightRoot, path);
            if (new FileInfo(left).Length > 4 * 1024 * 1024 ||
                new FileInfo(right).Length > 4 * 1024 * 1024)
                return false;
            if (extension == ".yy")
            {
                try
                {
                    var options = new JsonDocumentOptions { AllowTrailingCommas = true };
                    using var a = JsonDocument.Parse(File.ReadAllText(left), options);
                    using var b = JsonDocument.Parse(File.ReadAllText(right), options);
                    return JsonElement.DeepEquals(a.RootElement, b.RootElement);
                }
                catch (JsonException)
                {
                    return false;
                }
            }
            return File.ReadAllText(left).Replace("\r\n", "\n") ==
                File.ReadAllText(right).Replace("\r\n", "\n");
        }

        internal static IReadOnlyList<Bundle> Compare(string dataFileRoot, string workspaceRoot,
            IReadOnlyDictionary<string, string> projectedBinaryHashes = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var generated = GeneratedBundles(dataFileRoot, workspaceRoot);
            var data = Inventory(dataFileRoot, generated, cancellationToken);
            if (projectedBinaryHashes != null)
                foreach (var pair in projectedBinaryHashes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string key = CollaborationResourceBundles.KeyForPath(pair.Key);
                    if (generated.Contains(key))
                        continue;
                    if (!data.TryGetValue(key, out var files) ||
                        !files.ContainsKey(key + "/" + CollaborationResourceBundles.NameForKey(key) + ".yy"))
                        throw new InvalidDataException(pair.Key);
                    if (files.TryGetValue(pair.Key, out string physicalHash) && physicalHash != pair.Value)
                        throw new InvalidDataException(pair.Key);
                    files[pair.Key] = pair.Value;
                }
            var workspace = Inventory(workspaceRoot, generated, cancellationToken);
            var results = new List<Bundle>();
            foreach (string key in data.Keys.Union(workspace.Keys, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!data.TryGetValue(key, out var left))
                    left = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!workspace.TryGetValue(key, out var right))
                    right = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                var differences = new List<FileDifference>();
                foreach (string path in left.Keys.Union(right.Keys, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    left.TryGetValue(path, out var a);
                    right.TryGetValue(path, out var b);
                    if (!SameContent(dataFileRoot, workspaceRoot, path, a, b))
                        differences.Add(new FileDifference(path, a, b));
                }
                if (differences.Count == 0)
                    continue;
                string kind = CollaborationResourceBundles.KindForKey(key);
                string name = CollaborationResourceBundles.NameForKey(key);
                bool code = kind is "Script" or "Object";
                string definition = key + "/" + name + ".yy";
                bool canApply = right.ContainsKey(definition) &&
                    differences.Any(file => file.WorkspaceHash != null) &&
                    (!code || differences.All(file => file.WorkspaceHash != null));
                if (!code && right.ContainsKey(definition) &&
                    differences.All(file => file.WorkspaceHash == null))
                    canApply = true;
                if (kind == "Script" && !right.ContainsKey(key + "/" + name + ".gml"))
                    canApply = false;
                if (kind == "Room")
                    canApply = right.ContainsKey(definition) && HasNativeRoomState(workspaceRoot, definition) &&
                        (!left.ContainsKey(definition) || HasNativeRoomState(dataFileRoot, definition));
                results.Add(new Bundle(key, name, kind, differences, left, right, canApply));
            }
            cancellationToken.ThrowIfCancellationRequested();
            return results.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static bool HasNativeRoomState(string root, string path)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(find(root, path)),
                new JsonDocumentOptions { AllowTrailingCommas = true });
            return doc.RootElement.TryGetProperty("mmmtInstanceState", out var state) &&
                state.ValueKind == JsonValueKind.Object && state.TryGetProperty("version", out var version) &&
                version.TryGetInt32(out int value) && value == 1;
        }

        private static bool SameFiles(IReadOnlyDictionary<string, string> a,
            IReadOnlyDictionary<string, string> b) => a.Count == b.Count &&
            a.All(pair => b.TryGetValue(pair.Key, out string hash) && hash == pair.Value);

        internal static bool Matches(Bundle reviewed, Bundle current) =>
            current != null && reviewed.Key == current.Key && current.CanApply &&
            SameFiles(reviewed.DataFileFiles, current.DataFileFiles) &&
            SameFiles(reviewed.WorkspaceFiles, current.WorkspaceFiles);

        internal static void VerifyWorkspace(string root, IReadOnlyList<Bundle> selected)
        {
            var generated = GeneratedBundles(root);
            foreach (var item in selected)
            {
                if (generated.Contains(item.Key))
                    throw new InvalidOperationException(item.Key);
                var files = Walk(root, item.Key)
                    .Where(path => CollaborationResourceBundles.KeyForPath(path)
                        .Equals(item.Key, StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(path => path, path => Hash(find(root, path)), StringComparer.OrdinalIgnoreCase);
                if (!SameFiles(item.WorkspaceFiles, files))
                    throw new InvalidOperationException(
                        "Workspace GML changed during validation. Review it again before applying: " + item.Key);
            }
        }
    }
}
