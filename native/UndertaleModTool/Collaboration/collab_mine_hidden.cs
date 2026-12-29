using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationMineHidden
    {
        internal sealed record Resource(string Key, IReadOnlyList<(string Path, string Status)> Files);
        internal sealed record Hidden(string Key, string Signature);
        internal sealed class Store
        {
            public Store()
            {
            }
            public List<Hidden> Entries { get; set; } = new();
        }

        internal static IReadOnlyDictionary<string, Hidden> sync(string root,
            IReadOnlyList<Resource> current, bool persist = true)
        {
            string file = StorePath(root);
            Store store;
            try
            {
                store = Read(file);
            }
            catch (IOException)
            {
                return new Dictionary<string, Hidden>(StringComparer.OrdinalIgnoreCase);
            }
            catch (JsonException)
            {
                return new Dictionary<string, Hidden>(StringComparer.OrdinalIgnoreCase);
            }
            catch (InvalidDataException)
            {
                return new Dictionary<string, Hidden>(StringComparer.OrdinalIgnoreCase);
            }
            catch (NotSupportedException)
            {
                return new Dictionary<string, Hidden>(StringComparer.OrdinalIgnoreCase);
            }
            catch (UnauthorizedAccessException)
            {
                return new Dictionary<string, Hidden>(StringComparer.OrdinalIgnoreCase);
            }
            if (store.Entries.Count == 0)
                return new Dictionary<string, Hidden>(StringComparer.OrdinalIgnoreCase);

            var groups = current.ToDictionary(x => x.Key, StringComparer.OrdinalIgnoreCase);
            var valid = new Dictionary<string, Hidden>(StringComparer.OrdinalIgnoreCase);
            foreach (Hidden entry in store.Entries)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Key) ||
                    valid.ContainsKey(entry.Key) || !groups.TryGetValue(entry.Key, out Resource group))
                    continue;
                try
                {
                    string currentSignature = get_sig(root, group);
                    if (currentSignature != null &&
                        string.Equals(entry.Signature, currentSignature, StringComparison.Ordinal))
                        valid.Add(entry.Key, entry);
                }
                catch (IOException error)
                {
                    error_log.Report(nameof(CollaborationMineHidden) + ": ", error);
                }
                catch (UnauthorizedAccessException error)
                {
                    error_log.Report(nameof(CollaborationMineHidden) + ": ", error);
                }
                catch (InvalidOperationException error)
                {
                    error_log.Report(nameof(CollaborationMineHidden) + ": ", error);
                }
                catch (TimeoutException error)
                {
                    error_log.Report(nameof(CollaborationMineHidden) + ": ", error);
                }
            }

            if (persist && valid.Count != store.Entries.Count)
            {
                try
                {
                    Write(file, valid.Values);
                }
                catch (IOException error)
                {
                    error_log.Report(nameof(CollaborationMineHidden) + ": ", error);
                }
                catch (UnauthorizedAccessException error)
                {
                    error_log.Report(nameof(CollaborationMineHidden) + ": ", error);
                }
            }
            return valid;
        }

        internal static void Hide(string root, IReadOnlyList<Resource> selected)
        {
            string file = StorePath(root);
            var store = Read(file);
            var entries = store.Entries
                .Where(x => x != null && !string.IsNullOrWhiteSpace(x.Key))
                .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
            foreach (Resource resource in selected)
            {
                string signature = get_sig(root, resource);
                if (signature == null)
                    throw new InvalidOperationException("Hide from Mine");
                entries[resource.Key] = new Hidden(resource.Key, signature);
            }
            Write(file, entries.Values);
        }

        internal static void Restore(string root, IEnumerable<string> keys)
        {
            string file = StorePath(root);
            var store = Read(file);
            var excluded = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
            Write(file, store.Entries.Where(x => x != null && !excluded.Contains(x.Key)));
        }

        private static string get_sig(string root, Resource resource)
        {
            if (resource?.Files == null || resource.Files.Count is < 1 or > 2048 ||
                string.IsNullOrWhiteSpace(resource.Key) ||
                resource.Files.Any(x => x.Status is not ("Modified" or "Deleted" or "Untracked")))
                return null;

            var builder = new StringBuilder();
            foreach (var file in resource.Files.OrderBy(x => x.Path, StringComparer.Ordinal))
            {
                string path = SafePath(root, file.Path);
                if (path == null)
                    return null;
                builder.Append(file.Path).Append('\0').Append(file.Status).Append('\0');
                if (file.Status == "Deleted")
                {
                    if (File.Exists(path) || Directory.Exists(path))
                        return null;
                    builder.Append("deleted:");
                    builder.Append(RequireGit(root, "rev-parse", "--verify", "HEAD").Trim());
                }
                else
                {
                    if (!File.Exists(path))
                        return null;
                    try
                    {
                        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete);
                        builder.Append(Convert.ToHexString(SHA256.HashData(stream)));
                    }
                    catch (IOException)
                    {
                        return null;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return null;
                    }
                }
                builder.Append('\0');
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                builder.ToString())));
        }

        private static string SafePath(string root, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
                relative.IndexOf('\\') >= 0 || relative.Split('/').Any(part =>
                    part.Length == 0 || part is "." or ".." || part.IndexOf(':') >= 0))
                return null;
            string basePath = Path.GetFullPath(root).TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string path = Path.GetFullPath(Path.Combine(basePath,
                relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(basePath + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                return null;
            string scan = basePath;
            foreach (string part in relative.Split('/'))
            {
                scan = Path.Combine(scan, part);
                if (File.Exists(scan) || Directory.Exists(scan))
                    if ((File.GetAttributes(scan) & FileAttributes.ReparsePoint) != 0)
                        return null;
            }
            return path;
        }

        private static string StorePath(string root)
        {
            string gitDirectory = RequireGit(root, "rev-parse", "--absolute-git-dir").Trim();
            if (string.IsNullOrWhiteSpace(gitDirectory) || !Directory.Exists(gitDirectory))
                throw new InvalidOperationException("Git workspace unavailable.");
            return Path.Combine(gitDirectory, "mmmt-hidden-mine.json");
        }

        private static Store Read(string path)
        {
            if (!File.Exists(path))
                return new Store();
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(path).Length > 1024 * 1024)
                throw new InvalidDataException("Hide from Mine");
            Store parsed = JsonSerializer.Deserialize<Store>(File.ReadAllText(path));
            return parsed?.Entries == null ? new Store() : parsed;
        }

        private static void Write(string path, IEnumerable<Hidden> entries)
        {
            var store = new Store
            {
                Entries = entries.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            };
            AtomicFileWrite.WriteText(path, JsonSerializer.Serialize(store),
                new UTF8Encoding(false));
        }

        private static string RequireGit(string root, params string[] arguments)
        {
            using var process = GitProcess.Create(root);
            process.StartInfo.StandardOutputEncoding = null;
            process.StartInfo.StandardErrorEncoding = null;
            foreach (string argument in arguments)
                process.StartInfo.ArgumentList.Add(argument);
            var result = GitProcess.Run(process, 15000, "Git unavailable.", () => "Git unavailable.");
            if (result.Exit != 0)
                throw new InvalidOperationException("Git workspace unavailable.");
            return result.Output;
        }
    }
}
