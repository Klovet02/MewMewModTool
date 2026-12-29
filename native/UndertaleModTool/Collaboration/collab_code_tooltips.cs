using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationCodeTooltips
    {
        private const string RootRelativePath = ".mmmt/code-tooltips/";
        private const int MaximumEntryBytes = 131072;
        private sealed record Entry(int Version, string Kind, string Profile, string Name, string Description);
        internal sealed record ExistingTooltip(string Kind, string Profile, string Name, string Description);
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        internal static bool IsResourcePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Contains('\\') ||
                !path.StartsWith(RootRelativePath, StringComparison.Ordinal))
                return false;
            string[] parts = path.Substring(RootRelativePath.Length).Split('/');
            if (parts.Length != 2 || !IsKind(parts[0]))
                return false;
            string name = parts[1];
            return name.Length == 69 && name.EndsWith(".json", StringComparison.Ordinal) &&
                name.Substring(0, 64).All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
        }

        private static bool HasInitialCommit(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
                return false;
            using var process = GitProcess.Create(root);
            process.StartInfo.ArgumentList.Add("rev-parse");
            process.StartInfo.ArgumentList.Add("-q");
            process.StartInfo.ArgumentList.Add("--verify");
            process.StartInfo.ArgumentList.Add("HEAD");
            var result = GitProcess.Run(process, 4000,
                "Git executable is unavailable.", () => "Git operation timed out.");
            if (result.Exit == 0)
                return true;
            if (result.Exit == 1 && string.IsNullOrEmpty(result.Error))
                return false;
            throw new IOException(result.Error);
        }

        private static HashSet<string> GetTrackedTooltipPaths(string root)
        {
            using var process = GitProcess.Create(root);
            process.StartInfo.ArgumentList.Add("ls-files");
            process.StartInfo.ArgumentList.Add("--cached");
            process.StartInfo.ArgumentList.Add("-z");
            process.StartInfo.ArgumentList.Add("--");
            process.StartInfo.ArgumentList.Add(".mmmt/code-tooltips");
            var result = GitProcess.Run(process, 10000,
                "Git executable is unavailable.", () => "Git operation timed out.");
            if (result.Exit != 0)
                throw new IOException(result.Error);
            return new HashSet<string>(
                result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                    .Select(path => path.Replace('\\', '/')),
                StringComparer.OrdinalIgnoreCase);
        }

        internal static int BackfillMissing(string winPath, IReadOnlyList<ExistingTooltip> tooltips,
            string expectedWorkspace = null)
        {
            if (tooltips == null || tooltips.Count == 0)
                return 0;
            string root = WinTracking.GetWorkspace(winPath);
            if (expectedWorkspace != null && !string.Equals(root, expectedWorkspace, StringComparison.OrdinalIgnoreCase))
                return 0;
            if (!HasInitialCommit(root))
                return 0;
            var tracked = GetTrackedTooltipPaths(root);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int created = 0;
            foreach (var tooltip in tooltips)
            {
                if (tooltip == null || string.IsNullOrWhiteSpace(tooltip.Description))
                    continue;
                string profile = clean_profile(tooltip.Kind, tooltip.Profile);
                string path = find_ws_path(root, tooltip.Kind, profile, tooltip.Name);
                if (path == null || !seen.Add(path))
                    continue;
                if (File.Exists(path))
                    continue;
                string relativePath = Path.GetRelativePath(root, path)
                    .Replace('\\', '/');
                if (tracked.Contains(relativePath))
                    continue;
                if (expectedWorkspace != null && !string.Equals(WinTracking.GetWorkspace(winPath),
                    expectedWorkspace, StringComparison.OrdinalIgnoreCase))
                    break;
                string json = JsonSerializer.Serialize(
                    new Entry(2, tooltip.Kind, profile, tooltip.Name,
                        tooltip.Description), JsonOptions) + "\n";
                if (Encoding.UTF8.GetByteCount(json) > MaximumEntryBytes)
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporary, json, new UTF8Encoding(false));
                    try
                    {
                        File.Move(temporary, path);
                        created++;
                    }
                    catch (IOException) when (File.Exists(path))
                    {
                        Read(path, tooltip.Kind, profile, tooltip.Name);
                    }
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
            }
            return created;
        }

        private static bool IsKind(string kind) =>
            kind == "function" || kind == "object" || kind == "flag" ||
            kind == "tempflag" || kind == "global";

        private static bool IsSameName(string kind, string left, string right) =>
            string.Equals(left, right, kind == "global" ?
                StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

        private static bool UsesProfile(string kind) =>
            kind == "function" || kind == "flag" || kind == "tempflag" || kind == "global";

        private static string clean_profile(string kind, string profile) =>
            UsesProfile(kind) ? FeatherGameProfiles.clean_name(profile) : string.Empty;

        private static string EntryHash(string kind, string profile, string name)
        {
            string normalized = kind == "global" ? name : name.ToUpperInvariant();
            if (UsesProfile(kind) && !(kind == "global" && profile.Length == 0))
                normalized = profile.ToUpperInvariant() + "\n" + normalized;
            return Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
        }

        private static string find_path(string winPath, string kind, string profile, string name) =>
            find_ws_path(WinTracking.GetWorkspace(winPath), kind, profile, name);

        private static string find_ws_path(string root, string kind, string profile, string name)
        {
            if (!IsKind(kind) || string.IsNullOrWhiteSpace(name) || name.Length > 512)
                return null;
            profile = clean_profile(kind, profile);
            if (UsesProfile(kind) && (profile.Length == 0 || profile.Length > 512))
                return null;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                return null;
            root = Path.GetFullPath(root);
            string[] directories =
            {
                Path.Combine(root, ".mmmt"),
                Path.Combine(root, ".mmmt", "code-tooltips"),
                Path.Combine(root, ".mmmt", "code-tooltips", kind)
            };
            foreach (string directory in directories)
                if (File.Exists(directory) ||
                    (Directory.Exists(directory) &&
                     (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                    throw new IOException();
            string path = Path.Combine(directories[2], EntryHash(kind, profile, name) + ".json");
            if (File.Exists(path) &&
                ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                 new FileInfo(path).Length > MaximumEntryBytes))
                throw new IOException();
            return path;
        }

        internal static void ValidateResource(string root, string relativePath)
        {
            if (!IsResourcePath(relativePath))
                throw new InvalidDataException();
            string path = Path.GetFullPath(Path.Combine(root,
                relativePath.Replace('/', Path.DirectorySeparatorChar)));
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (!path.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            if (!File.Exists(path) ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(path).Length > MaximumEntryBytes)
                throw new InvalidDataException();
            string[] directories =
            {
                Path.Combine(root, ".mmmt"),
                Path.Combine(root, ".mmmt", "code-tooltips"),
                Path.Combine(root, ".mmmt", "code-tooltips",
                    relativePath.Substring(RootRelativePath.Length).Split('/')[0])
            };
            foreach (string directory in directories)
                if (!Directory.Exists(directory) ||
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException();
            string[] parts = relativePath.Substring(RootRelativePath.Length).Split('/');
            string kind = parts[0];
            Entry entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path, Encoding.UTF8));
            if (entry == null || entry.Version != 2 || entry.Kind != kind ||
                string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.Description) ||
                entry.Name.Length > 512 || entry.Profile == null)
                throw new InvalidDataException();
            string profile = clean_profile(kind, entry.Profile);
            bool legacyGlobal = kind == "global" && entry.Profile.Length == 0;
            if (!legacyGlobal && (UsesProfile(kind) ? profile.Length == 0 || entry.Profile.Length > 512 :
                !string.IsNullOrEmpty(entry.Profile)))
                throw new InvalidDataException();
            if (!string.Equals(parts[1], EntryHash(kind, profile, entry.Name) + ".json",
                StringComparison.Ordinal))
                throw new InvalidDataException();
        }

        private static Entry Read(string path, string kind, string profile, string name)
        {
            if (path == null || !File.Exists(path))
                return null;
            Entry entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path, Encoding.UTF8));
            if (entry == null || entry.Version != 2 || entry.Kind != kind ||
                !IsSameName(kind, entry.Name, name) || entry.Profile == null ||
                entry.Profile.Length > 512 ||
                !string.Equals(clean_profile(kind, entry.Profile), profile, StringComparison.OrdinalIgnoreCase) ||
                (UsesProfile(kind) ? string.IsNullOrWhiteSpace(entry.Profile) :
                    entry.Profile.Length != 0) ||
                string.IsNullOrWhiteSpace(entry.Description))
                throw new InvalidDataException();
            return entry;
        }

        internal static (Dictionary<int, string> Flags, Dictionary<int, string> Tempflags)
            ReadFlagDescriptions(string winPath, string profile)
        {
            var flags = new Dictionary<int, string>();
            var tempflags = new Dictionary<int, string>();
            profile = clean_profile("flag", profile);
            if (profile.Length == 0 || profile.Length > 512)
                return (flags, tempflags);

            try
            {
                string root = WinTracking.GetWorkspace(winPath);
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                    return (flags, tempflags);

                ReadFlagDirectory(root, "flag", profile, flags);
                ReadFlagDirectory(root, "tempflag", profile, tempflags);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                CollaborationExportLog.Write(nameof(ReadFlagDescriptions) + ": " + error);
            }
            return (flags, tempflags);
        }

        private static void ReadFlagDirectory(string root, string kind, string profile,
            Dictionary<int, string> descriptions)
        {
            string[] directories =
            {
                Path.Combine(root, ".mmmt"),
                Path.Combine(root, ".mmmt", "code-tooltips"),
                Path.Combine(root, ".mmmt", "code-tooltips", kind)
            };
            foreach (string directory in directories)
                if (!Directory.Exists(directory) ||
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    return;

            foreach (string path in Directory.EnumerateFiles(directories[2], "*.json"))
            {
                try
                {
                    if (!IsResourcePath(RootRelativePath + kind + "/" + Path.GetFileName(path)) ||
                        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                        new FileInfo(path).Length > MaximumEntryBytes)
                        continue;

                    Entry entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path, Encoding.UTF8));
                    if (entry == null || entry.Version != 2 || entry.Kind != kind ||
                        string.IsNullOrWhiteSpace(entry.Description) || entry.Profile == null ||
                        entry.Profile.Length > 512 ||
                        !string.Equals(clean_profile(kind, entry.Profile), profile, StringComparison.OrdinalIgnoreCase) ||
                        !int.TryParse(entry.Name, System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture, out int id) ||
                        entry.Name != id.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
                        !string.Equals(Path.GetFileName(path), EntryHash(kind, profile, entry.Name) + ".json",
                            StringComparison.Ordinal))
                        continue;

                    descriptions[id] = entry.Description;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    CollaborationExportLog.Write(nameof(ReadFlagDirectory) + ": " + error);
                }
            }
        }

        internal static bool get(string winPath, string kind, string profile, string name, out string description)
        {
            description = null;
            try
            {
                profile = clean_profile(kind, profile);
                string path = find_path(winPath, kind, profile, name);
                Entry entry = Read(path, kind, profile, name);
                if (entry == null)
                    return false;
                description = entry.Description;
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                CollaborationExportLog.Write(nameof(get) + ": " + error);
                return false;
            }
        }

        internal static void Save(string winPath, string kind, string profile, string name, string description)
        {
            if (!HasInitialCommit(WinTracking.GetWorkspace(winPath)))
                return;
            profile = clean_profile(kind, profile);
            string path = find_path(winPath, kind, profile, name);
            if (path == null)
                return;
            Entry prior = Read(path, kind, profile, name);
            if (string.IsNullOrWhiteSpace(description))
            {
                if (prior != null)
                    File.Delete(path);
                return;
            }
            string json = JsonSerializer.Serialize(
                new Entry(2, kind, profile, name, description.Trim()), JsonOptions) + "\n";
            if (Encoding.UTF8.GetByteCount(json) > MaximumEntryBytes)
                throw new InvalidDataException();
            if (prior != null && string.Equals(File.ReadAllText(path, Encoding.UTF8), json,
                StringComparison.Ordinal))
                return;
            AtomicFileWrite.WriteText(path, json, new UTF8Encoding(false));
        }

        internal static void Rename(string winPath, string kind, string oldName, string newName)
        {
            if (!HasInitialCommit(WinTracking.GetWorkspace(winPath)) ||
                string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName) ||
                IsSameName(kind, oldName, newName))
                return;
            string root = WinTracking.GetWorkspace(winPath);
            if (string.IsNullOrWhiteSpace(root))
                return;
            string[] directories =
            {
                Path.Combine(root, ".mmmt"),
                Path.Combine(root, ".mmmt", "code-tooltips"),
                Path.Combine(root, ".mmmt", "code-tooltips", kind)
            };
            foreach (string path in directories)
                if (!Directory.Exists(path) ||
                    (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return;

            foreach (string path in Directory.EnumerateFiles(directories[2], "*.json").ToArray())
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                    new FileInfo(path).Length > MaximumEntryBytes)
                    continue;
                Entry entry;
                try
                {
                    entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path, Encoding.UTF8));
                    if (entry == null || entry.Version != 2 || entry.Kind != kind ||
                        !IsSameName(kind, entry.Name, oldName) ||
                        (UsesProfile(kind) ? string.IsNullOrWhiteSpace(entry.Profile) :
                            !string.IsNullOrEmpty(entry.Profile)))
                        continue;
                    string profile = clean_profile(kind, entry.Profile);
                    string expectedOld = find_path(winPath, kind, profile, oldName);
                    if (!string.Equals(path, expectedOld, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string target = find_path(winPath, kind, profile, newName);
                    if (target == null || File.Exists(target))
                        continue;
                    Save(winPath, kind, profile, newName, entry.Description);
                    File.Delete(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                {
                    CollaborationExportLog.Write(nameof(Rename) + ": " + error);
                }
            }
        }
    }
}
