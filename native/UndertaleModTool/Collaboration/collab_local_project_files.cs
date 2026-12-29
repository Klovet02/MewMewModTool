using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationLocalProjectFiles
    {
        private static readonly string[] ExcludePatterns =
        {
            "/*.[yY][yY][pP]",
            "/*.resource_order"
        };

        internal static bool IsLocalProjectFile(string path) =>
            !string.IsNullOrWhiteSpace(path) &&
            (path.EndsWith(".yyp", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith(".resource_order", StringComparison.OrdinalIgnoreCase));

        internal static HashSet<string> EnumerateComparableFiles(
            string root, Func<string, bool> isManaged, string bridgeDirectory)
        {
            var files = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    string relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                    if (relative.Equals(bridgeDirectory, StringComparison.OrdinalIgnoreCase) ||
                        relative.StartsWith(bridgeDirectory + "/", StringComparison.OrdinalIgnoreCase))
                        continue;
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException(
                            "Projected Repository candidate contains a symlink/reparse entry: " + relative);
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(entry);
                        continue;
                    }
                    if (IsLocalProjectFile(relative))
                        continue;
                    if (!isManaged(relative) || !files.Add(relative))
                        throw new InvalidOperationException(
                            "Projected Repository candidate contains an unsafe project path: " + relative);
                }
            }
            return files;
        }

        internal static void InstallAfterCheckout(string candidateRoot, string workspaceRoot,
            string gitDirectory, IReadOnlyList<string> trackedProjectPaths = null)
        {
            if (!Directory.Exists(candidateRoot) ||
                (File.GetAttributes(candidateRoot) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(candidateRoot);
            foreach (string tracked in trackedProjectPaths ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(tracked) ||
                    Path.GetFileName(tracked) != tracked || !IsLocalProjectFile(tracked))
                    throw new InvalidOperationException("Unsafe tracked Collaboration project path: " + tracked);
                string path = Path.Combine(workspaceRoot, tracked);
                if (!File.Exists(path) ||
                    (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException(
                        "Legacy tracked Collaboration project is missing or unsafe: " + tracked);
            }
            init_local_ignore(gitDirectory);
        }

        internal static void init_local_ignore(string gitDirectory)
        {
            string info = Path.Combine(gitDirectory, "info");
            Directory.CreateDirectory(info);
            string excludePath = Path.Combine(info, "exclude");
            string existing = File.Exists(excludePath)
                ? File.ReadAllText(excludePath, Encoding.UTF8) : string.Empty;
            foreach (string pattern in ExcludePatterns)
            {
                if (existing.Split('\n').Any(line =>
                    line.Trim().Equals(pattern, StringComparison.Ordinal)))
                    continue;
                string prefix = existing.Length == 0 ||
                    existing.EndsWith("\n", StringComparison.Ordinal) ? string.Empty : "\n";
                string addition = prefix + pattern + "\n";
                File.AppendAllText(excludePath, addition, new UTF8Encoding(false));
                existing += addition;
            }
        }
    }
}
