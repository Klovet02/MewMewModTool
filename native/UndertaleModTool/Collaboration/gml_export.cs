using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class GmlExport
    {
        internal sealed record SourceEntry(string Key, string RelativePath, string CodeName,
                                           string Source, string Provenance);
        internal sealed record ManifestEntry(string Key, string RelativePath, string CodeName,
                                             string Provenance, string Sha256);
        internal sealed record ExportResult(int Created, int Updated, int Unchanged,
                                            IReadOnlyList<string> Conflicts,
                                            IReadOnlyList<string> ChangedPaths = null);

        private const string RequiredGitAttributes = "*.gml -text\n.mmmt/project.json -text\n";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        internal static string ScriptPath(string name) =>
            "scripts/" + EscapeSegment(name) + "/" + EscapeSegment(name) + ".gml";
        internal static string EventPath(string objectName, string eventType, int subtype) =>
            "objects/" + EscapeSegment(objectName) + "/" + EscapeSegment(eventType) +
            "_" + subtype.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".gml";

        internal static string CollisionEventPath(string objectName, string collisionObject,
                                                  uint subtype) =>
            "objects/" + EscapeSegment(objectName) + "/Collision_" +
            EscapeSegment(collisionObject ??
                subtype.ToString(System.Globalization.CultureInfo.InvariantCulture)) + ".gml";

        internal static string EscapeSegment(string name)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("Empty resource name");
            var result = new StringBuilder();
            foreach (char c in name)
            {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') || c == '_' || c == '-')
                    result.Append(c);
                else
                    result.Append('~').Append(((int)c).ToString("X4"));
            }
            string escaped = result.ToString();
            string stem = escaped.Split('.')[0];
            if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "LPT1",
                        "COM2", "LPT2", "COM3", "LPT3", "COM4", "LPT4",
                        "COM5", "LPT5", "COM6", "LPT6", "COM7", "LPT7",
                        "COM8", "LPT8", "COM9", "LPT9" }
                .Contains(stem, StringComparer.OrdinalIgnoreCase))
                escaped = "~005F" + escaped;
            return escaped;
        }

        internal static string Hash(string source)
        {
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        }

        internal static ExportResult Export(string root, string baselineIdentity,
                                            IEnumerable<SourceEntry> sources)
        {
            if (string.IsNullOrWhiteSpace(baselineIdentity))
                throw new ArgumentException("Baseline identity is required");
            string fullRoot = Path.GetFullPath(root);
            if (Directory.Exists(fullRoot) &&
                (File.GetAttributes(fullRoot) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Symlinked workspace root is unsafe.");
            string gitAttributesPath = Path.Combine(fullRoot, ".gitattributes");
            if (File.Exists(gitAttributesPath) &&
                (File.GetAttributes(gitAttributesPath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Symlinked Git attributes file is unsafe.");
            if (File.Exists(gitAttributesPath) &&
                File.ReadAllText(gitAttributesPath, Encoding.UTF8).Replace("\r\n", "\n")
                    != RequiredGitAttributes)
                throw new InvalidOperationException(
                    "Custom .gitattributes detected. Review this file before exporting.");
            var entries = sources.OrderBy(e => e.Key, StringComparer.Ordinal).ToList();
            if (entries.GroupBy(e => e.Key, StringComparer.Ordinal).Any(g => g.Count() > 1))
                throw new InvalidOperationException("Duplicate resource key");
            if (entries.GroupBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
                       .Any(g => g.Count() > 1))
                throw new InvalidOperationException("Case-insensitive path collision");

            string manifestPath = Path.Combine(fullRoot, ".mmmt", "project.json");
            Dictionary<string, ManifestEntry> previous = new(StringComparer.Ordinal);
            string manifestBefore = File.Exists(manifestPath) ?
                File.ReadAllText(manifestPath, Encoding.UTF8) : null;
            if (manifestBefore != null)
            {
                using var doc = JsonDocument.Parse(manifestBefore);
                var document = doc.RootElement;
                if (document.GetProperty("schemaVersion").GetInt32() != 1 ||
                    document.GetProperty("baselineIdentity").GetString() != baselineIdentity)
                    throw new InvalidOperationException("Incompatible workspace baseline");
                var manifestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in document.GetProperty("resources").EnumerateArray())
                {
                    var record = item.Deserialize<ManifestEntry>();
                    if (record == null || string.IsNullOrWhiteSpace(record.Key) ||
                        string.IsNullOrWhiteSpace(record.CodeName) ||
                        string.IsNullOrWhiteSpace(record.RelativePath) ||
                        string.IsNullOrWhiteSpace(record.Sha256) ||
                        record.RelativePath.StartsWith("/") ||
                        record.RelativePath.Contains('\\') ||
                        record.RelativePath.Split('/').Any(p => p.Length == 0 || p == "." || p == "..") ||
                        !manifestPaths.Add(record.RelativePath) ||
                        !previous.TryAdd(record.Key, record))
                        throw new InvalidOperationException("Invalid or duplicate source manifest resource");
                }
            }
            else if (Directory.Exists(fullRoot))
            {
                var existingEntries = Directory.EnumerateFileSystemEntries(fullRoot)
                    .Select(Path.GetFileName).ToArray();
                if (existingEntries.Any(name =>
                    name != ".git" && name != ".gitignore" && name != ".gitattributes"))
                    throw new InvalidOperationException(
                        "Workspace has existing files but no compatible .mmmt/project.json. " +
                        "Use a new empty Git checkout.");
            }

            var incomingKeys = new HashSet<string>(entries.Select(e => e.Key),
                StringComparer.Ordinal);
            var missingKeys = previous.Keys.Where(key => !incomingKeys.Contains(key)).ToArray();
            if (missingKeys.Length != 0)
                throw new InvalidOperationException(
                    "Existing workspace resources are missing from the loaded WIN. " +
                    "Resource deletion is not supported: " +
                    string.Join(", ", missingKeys.Take(8)));

            string metadataDirectory = Path.GetDirectoryName(manifestPath)!;
            if (Directory.Exists(metadataDirectory) &&
                (File.GetAttributes(metadataDirectory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Symlinked metadata directory is unsafe");
            if (File.Exists(manifestPath) &&
                (File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Symlinked manifest is unsafe");

            var planned = new List<(string path, string content)>();
            var manifestEntries = new List<ManifestEntry>();
            var conflicts = new List<string>();
            int created = 0, updated = 0, unchanged = 0;
            foreach (var entry in entries)
            {
                if (entry.Source == null || entry.Provenance == null)
                    throw new ArgumentException("Null source or provenance");
                string relative = entry.RelativePath.Replace('\\', '/');
                if (relative.StartsWith('/') || relative.Contains("..") ||
                    relative.Split('/').Any(p => p.Length == 0 || p == "." || p == ".." ||
                        p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                    throw new InvalidOperationException("Unsafe resource path: " + relative);
                string target = Path.GetFullPath(Path.Combine(fullRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(fullRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                                       StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Resource escapes workspace");
                for (var directory = Path.GetDirectoryName(target); directory != null &&
                     directory.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
                     directory = Path.GetDirectoryName(directory))
                    if (Directory.Exists(directory) &&
                        (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Symlink directory in workspace");
                if (File.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Symlink resource in workspace");

                if (previous.TryGetValue(entry.Key, out var mapped) &&
                    (mapped.RelativePath != relative || mapped.CodeName != entry.CodeName))
                    throw new InvalidOperationException(
                        "Source identity mapping changed for " + entry.Key + ": existing " +
                        mapped.RelativePath + ", requested " + relative +
                        ". The Collaboration folder-layout upgrade cannot migrate an " +
                        "existing collaboration repository automatically. Keep the original " +
                        "workspace intact and initialize a fresh workspace for this WIN.");
                string hash = Hash(entry.Source);
                manifestEntries.Add(new(entry.Key, relative, entry.CodeName, entry.Provenance, hash));
                if (File.Exists(target))
                {
                    string existing = File.ReadAllText(target, Encoding.UTF8);
                    if (Hash(existing) == hash)
                    {
                        if (File.Exists(manifestPath) &&
                            (!previous.TryGetValue(entry.Key, out var unchangedRecord) ||
                             unchangedRecord.RelativePath != relative ||
                             unchangedRecord.CodeName != entry.CodeName))
                        {
                            conflicts.Add(relative);
                            continue;
                        }
                        unchanged++;
                        continue;
                    }
                    if (!previous.TryGetValue(entry.Key, out var old) ||
                        old.RelativePath != relative || Hash(existing) != old.Sha256)
                    {
                        conflicts.Add(relative);
                        continue;
                    }
                    updated++;
                }
                else
                {
                    if (previous.ContainsKey(entry.Key))
                    {
                        conflicts.Add(relative);
                        continue;
                    }
                    created++;
                }
                planned.Add((target, entry.Source));
            }
            if (conflicts.Count > 0)
                return new ExportResult(0, 0, unchanged, conflicts, Array.Empty<string>());

            string transaction = Path.Combine(fullRoot, ".mmmt-transaction-" +
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fullRoot);
            Directory.CreateDirectory(transaction);
            var replacements = new List<(string target, string staged, string backup, bool existed)>();
            var installed = new List<(string target, string backup, bool existed)>();
            bool cleanupSafe = false;
            try
            {
                string json = JsonSerializer.Serialize(new
                {
                    schemaVersion = 1,
                    baselineIdentity,
                    resources = manifestEntries
                }, JsonOptions) + "\n";
                var writes = new List<(string path, string content)>(planned);
                if (!File.Exists(manifestPath) || File.ReadAllText(manifestPath) != json)
                    writes.Add((manifestPath, json));
                if (!File.Exists(gitAttributesPath))
                    writes.Add((gitAttributesPath, RequiredGitAttributes));

                for (int i = 0; i < writes.Count; i++)
                {
                    string staged = Path.Combine(transaction, i + ".new");
                    string backup = Path.Combine(transaction, i + ".old");
                    File.WriteAllText(staged, writes[i].content, new UTF8Encoding(false));
                    replacements.Add((writes[i].path, staged, backup, File.Exists(writes[i].path)));
                }
                foreach (var item in replacements)
                {
                    string directory = Path.GetDirectoryName(item.target)!;
                    Directory.CreateDirectory(directory);
                    if (!item.existed && File.Exists(item.target))
                        throw new IOException("File appeared during export: " + item.target);
                    if (string.Equals(item.target, manifestPath, StringComparison.OrdinalIgnoreCase) &&
                        item.existed && File.ReadAllText(item.target, Encoding.UTF8) != manifestBefore)
                        throw new IOException("Source manifest changed during export.");
                    if (item.existed)
                    {
                        string expected = previous.Values.FirstOrDefault(x =>
                            string.Equals(Path.Combine(fullRoot, x.RelativePath.Replace('/',
                                Path.DirectorySeparatorChar)), item.target,
                                StringComparison.OrdinalIgnoreCase))?.Sha256;
                        if (expected != null && Hash(File.ReadAllText(item.target, Encoding.UTF8)) != expected)
                            throw new IOException("Source changed during export: " + item.target);
                        File.Copy(item.target, item.backup, false);
                    }
                    installed.Add((item.target, item.backup, item.existed));
                    File.Move(item.staged, item.target, true);
                }
                cleanupSafe = true;
            }
            catch
            {
                var restoreFailures = new List<Exception>();
                for (int i = installed.Count - 1; i >= 0; i--)
                {
                    var item = installed[i];
                    try
                    {
                        if (item.existed)
                            File.Copy(item.backup, item.target, true);
                        else if (File.Exists(item.target))
                            File.Delete(item.target);
                    }
                    catch (Exception ex)
                    {
                        restoreFailures.Add(ex);
                    }
                }
                if (restoreFailures.Count == 0)
                    cleanupSafe = true;
                if (restoreFailures.Count != 0)
                    throw new AggregateException("Export failed and some files could not be restored. " +
                        "Recovery files remain in: " + transaction, restoreFailures);
                throw;
            }
            finally
            {
                if (cleanupSafe && Directory.Exists(transaction))
                    Directory.Delete(transaction, true);
            }
            return new ExportResult(created, updated, unchanged, Array.Empty<string>(),
                planned.Select(item => Path.GetRelativePath(fullRoot, item.path)
                    .Replace('\\', '/')).ToArray());
        }
    }
}
