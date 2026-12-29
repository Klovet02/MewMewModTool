using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class ProjectState
    {
        internal sealed record ManagedFile(string Path, string Sha256);
        private sealed record ManagedState(int Version, ManagedFile[] Files);

        internal const string BridgeDirectoryName = ".mmmt-bridge";
        internal const string NativeFolderLayoutPath = ".mmmt/asset-folders.json";

        internal static bool IsNativeFolderLayoutPath(string path) =>
            string.Equals(path?.Replace('\\', '/'), NativeFolderLayoutPath,
                StringComparison.OrdinalIgnoreCase);

        internal static bool IsNewSoundResourcePath(string path)
        {
            if (!SafeRelativePath(path))
                return false;
            string[] parts = path.Split('/');
            if (parts.Length != 3 || !parts[0].Equals("sounds", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(parts[1]) || string.IsNullOrWhiteSpace(parts[2]))
                return false;
            string extension = Path.GetExtension(parts[2]);
            return extension.Equals(".yy", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".wav", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".ogg", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".wma", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".flac", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".aiff", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsNewSoundMetadataPath(string path)
        {
            if (!IsNewSoundResourcePath(path))
                return false;
            string[] parts = path.Split('/');
            return parts[2].Equals(parts[1] + ".yy", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsNewSpriteResourcePath(string path)
        {
            if (!SafeRelativePath(path))
                return false;
            string[] parts = path.Split('/');
            if (parts.Length < 3 || !parts[0].Equals("sprites", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(parts[1]))
                return false;
            if (parts.Length == 3 &&
                parts[2].Equals(parts[1] + ".yy", StringComparison.OrdinalIgnoreCase))
                return true;
            return parts[^1].EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsNewSpriteMetadataPath(string path)
        {
            if (!IsNewSpriteResourcePath(path))
                return false;
            string[] parts = path.Split('/');
            return parts.Length == 3 &&
                parts[2].Equals(parts[1] + ".yy", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsRoomResourcePath(string path)
        {
            if (!SafeRelativePath(path)) return false;
            string[] parts = path.Split('/');
            if (parts.Length != 3 || !parts[0].Equals("rooms", StringComparison.OrdinalIgnoreCase)) return false;
            return parts[2].Equals(parts[1] + ".yy", StringComparison.OrdinalIgnoreCase) || IsRoomCodePath(path);
        }

        internal static bool IsRoomCodePath(string path)
        {
            if (!SafeRelativePath(path)) return false;
            string[] parts = path.Split('/');
            if (parts.Length != 3 || !parts[0].Equals("rooms", StringComparison.OrdinalIgnoreCase)) return false;
            return parts[2].Equals("RoomCreationCode.gml", StringComparison.OrdinalIgnoreCase) ||
                System.Text.RegularExpressions.Regex.IsMatch(parts[2],
                    @"^Instance(?:PreCreate|Creation)Code_inst_[0-9A-Fa-f]{8}(?:_occ[1-9][0-9]{0,9})?\.gml$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }

        internal static bool is_script_path(string path) =>
            path != null && path.StartsWith("scripts/", StringComparison.Ordinal) &&
            IsNewGmlResourcePath(path);

        internal static bool IsNewGmlResourcePath(string path) =>
            NewGmlResourceLabel(path) != null;

        internal static string NewGmlResourceLabel(string path)
        {
            if (!SafeRelativePath(path))
                return null;
            string[] parts = path.Split('/');
            if (parts.Length != 3 || string.IsNullOrWhiteSpace(parts[1]))
                return null;
            bool script = parts[0].Equals("scripts", StringComparison.OrdinalIgnoreCase);
            bool gameObject = parts[0].Equals("objects", StringComparison.OrdinalIgnoreCase);
            if (!script && !gameObject)
                return null;
            bool metadata = parts[2].Equals(parts[1] + ".yy", StringComparison.OrdinalIgnoreCase);
            bool gml = parts[2].EndsWith(".gml", StringComparison.OrdinalIgnoreCase);
            if (script && gml)
                gml = parts[2].Equals(parts[1] + ".gml", StringComparison.OrdinalIgnoreCase);
            if (!metadata && !gml)
                return null;
            return (script ? "Script " : "Object ") + parts[1];
        }

        private const string StateDirectoryName = "mmmt-collaboration";
        private const string StateFileName = "bridge-managed-files.json";

        internal static bool IsManagedProjectPath(string path)
        {
            if (!SafeRelativePath(path))
                return false;
            string normalized = path.Replace('\\', '/');
            return !normalized.Equals(".git", StringComparison.OrdinalIgnoreCase) &&
                   !normalized.StartsWith(".git/", StringComparison.OrdinalIgnoreCase) &&
                   !normalized.Equals(BridgeDirectoryName, StringComparison.OrdinalIgnoreCase) &&
                   !normalized.StartsWith(BridgeDirectoryName + "/", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsReviewablePath(string path)
        {
            if (!IsManagedProjectPath(path))
                return false;
            string normalized = path.Replace('\\', '/');
            return !normalized.Equals(".gitignore", StringComparison.OrdinalIgnoreCase) &&
                   !normalized.Equals(".gitattributes", StringComparison.OrdinalIgnoreCase) &&
                   !normalized.EndsWith(".yyp", StringComparison.OrdinalIgnoreCase) &&
                   !normalized.EndsWith(".resource_order", StringComparison.OrdinalIgnoreCase) &&
                   !Path.GetFileName(normalized).Equals("resource_order", StringComparison.OrdinalIgnoreCase);
        }

        internal static IReadOnlyDictionary<string, string> ReadManagedState(string root)
        {
            string path = StatePath(root);
            if (!File.Exists(path))
                throw new InvalidOperationException(
                    "The collaboration project has no verified first-export file list. " +
                    "Run the Collaboration export from MMMT again.");

            var state = JsonSerializer.Deserialize<ManagedState>(
                File.ReadAllText(path, Encoding.UTF8));
            if (state == null || state.Version != 1 || state.Files == null ||
                state.Files.Length == 0)
                throw new InvalidOperationException(
                    "Invalid collaboration managed-file state.");

            var output = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var file in state.Files)
            {
                if (file == null || !IsManagedProjectPath(file.Path) ||
                    string.IsNullOrWhiteSpace(file.Sha256) ||
                    !output.TryAdd(file.Path, file.Sha256))
                    throw new InvalidOperationException(
                        "Invalid or duplicate path in collaboration managed-file state.");
            }
            return output;
        }

        internal static void WriteManagedState(string root)
        {
            root = Path.GetFullPath(root);
            var files = managed_files(root)
                .Select(path => new ManagedFile(path, HashFile(Path.Combine(root,
                    path.Replace('/', Path.DirectorySeparatorChar)))))
                .ToArray();
            if (files.Length == 0)
                throw new InvalidOperationException(
                    "Completed Collaboration export contains no collaborative files.");

            string path = StatePath(root);
            AtomicFileWrite.WriteText(path, JsonSerializer.Serialize(
                new ManagedState(1, files),
                new JsonSerializerOptions { WriteIndented = true }) + "\n",
                new UTF8Encoding(false));
        }

        private static string[] managed_files(string root)
        {
            var output = new List<string>();
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    string relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                    if (relative.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                        relative.StartsWith(".git/", StringComparison.OrdinalIgnoreCase) ||
                        relative.Equals(BridgeDirectoryName, StringComparison.OrdinalIgnoreCase) ||
                        relative.StartsWith(BridgeDirectoryName + "/", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException(
                            "Symlinked collaboration project entry: " + relative);
                    if ((attributes & FileAttributes.Directory) != 0)
                        pending.Push(entry);
                    else if (IsManagedProjectPath(relative))
                        output.Add(relative);
                }
            }
            output.Sort(StringComparer.Ordinal);
            return output.ToArray();
        }

        private static string StatePath(string root)
        {
            root = Path.GetFullPath(root);
            string dotGit = Path.Combine(root, ".git");
            string gitDirectory;
            if (Directory.Exists(dotGit))
            {
                gitDirectory = dotGit;
            }
            else if (File.Exists(dotGit))
            {
                string marker = File.ReadAllText(dotGit, Encoding.UTF8).Trim();
                if (!marker.StartsWith("gitdir: ", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "Unsupported Git workspace metadata.");
                string value = marker.Substring(8).Trim();
                gitDirectory = Path.GetFullPath(Path.IsPathRooted(value)
                    ? value : Path.Combine(root, value));
                if (!Directory.Exists(gitDirectory))
                    throw new InvalidOperationException(
                        "Git metadata directory is missing.");
            }
            else
            {
                throw new InvalidOperationException(
                    "Git workspace metadata was not found.");
            }
            return Path.Combine(gitDirectory, StateDirectoryName, StateFileName);
        }

        internal static bool SafeRelativePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) ||
                path.Contains('\\') || path.Contains(':'))
                return false;
            return path.Split('/').All(segment =>
                segment.Length > 0 && segment != "." && segment != "..");
        }

        internal static string HashFile(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
    }
}
