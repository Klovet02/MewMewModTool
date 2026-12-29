using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationResourceHistory
    {
        internal sealed record Revision(string Sha, string Date, string Subject)
        {
            public string Display => Date + "  " + Subject + "  (" + Sha.Substring(0, 8) + ")";
        }

        internal static string ResourcePathspec(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException("Select a resource first.");
            if (key == "code-tooltips")
                return ".mmmt/code-tooltips/";
            if (key.StartsWith("file:", StringComparison.Ordinal))
            {
                string file = key.Substring(5);
                ValidateRelativePath(file);
                return file;
            }
            string[] parts = key.Split('/');
            if (parts.Length != 2 ||
                !new[] { "scripts", "objects", "sprites", "sounds", "shaders", "rooms" }
                    .Contains(parts[0], StringComparer.Ordinal) ||
                parts[1].Length == 0 || parts[1] == "." || parts[1] == ".." ||
                parts[1].IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0)
                throw new InvalidOperationException("Unsupported resource identity.");
            return key + "/";
        }

        internal static IReadOnlyList<Revision> Read(string root, string key)
        {
            string pathspec = ResourcePathspec(key);
            string output = RequireGit(root, "log", "-n", "120",
                "--format=%H%x09%aI%x09%s", "HEAD", "--", pathspec);
            var result = new List<Revision>();
            foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string row = line.TrimEnd('\r');
                int first = row.IndexOf('\t');
                int second = first < 0 ? -1 : row.IndexOf('\t', first + 1);
                if (first < 0 || second < 0)
                    continue;
                string sha = row.Substring(0, first);
                if (!ValidSha(sha))
                    continue;
                result.Add(new Revision(sha, row.Substring(first + 1, second - first - 1),
                    row.Substring(second + 1)));
            }
            return result;
        }

        internal static string Head(string root) =>
            RequireGit(root, "rev-parse", "--verify", "HEAD").Trim();

        internal static string Compare(string root, string key, string sha)
        {
            RequireValidSha(sha);
            string pathspec = ResourcePathspec(key);
            string result = RequireGit(root, "diff", "--no-ext-diff", "--no-color",
                "--unified=3", "--no-renames", sha, "--", pathspec);
            if (result.Length > 550000)
            {
                int cut = result.LastIndexOf('\n', 550000);
                result = result.Substring(0, cut < 0 ? 550000 : cut) +
                    "\n[Preview truncated]";
            }
            return string.IsNullOrWhiteSpace(result)
                ? "No differences from the current working files."
                : result;
        }

        internal static bool CanRestoreGml(string key) =>
            key?.StartsWith("scripts/", StringComparison.Ordinal) == true ||
            key?.StartsWith("objects/", StringComparison.Ordinal) == true;

        internal static int RestoreGml(string root, string key, string sha,
            string expectedHead)
        {
            if (!CanRestoreGml(key))
                throw new InvalidOperationException("Restoring this resource type is not supported.");
            RequireValidSha(sha);
            RequireValidSha(expectedHead);
            string scope = ResourcePathspec(key);
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            if (!string.Equals(Path.GetFullPath(RequireGit(fullRoot,
                    "rev-parse", "--show-toplevel").Trim()).TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The Git workspace has changed.");
            if (!string.Equals(Head(fullRoot), expectedHead, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The local branch changed. Refresh history before restoring.");
            if (RequireGit(fullRoot, "status", "--porcelain=v1", "-z",
                    "--untracked-files=all", "--", scope).Length != 0)
                throw new InvalidOperationException(
                    "This resource has local or staged changes. Commit or resolve them before restoring.");

            var current = ReadTreePaths(fullRoot, expectedHead, scope);
            var historical = ReadTreePaths(fullRoot, sha, scope);
            var gml = current.Where(p => p.EndsWith(".gml",
                StringComparison.OrdinalIgnoreCase)).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            if (gml.Length == 0 || !gml.SequenceEqual(historical.Where(p =>
                    p.EndsWith(".gml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.Ordinal), StringComparer.Ordinal))
                throw new InvalidOperationException(
                    "The revision changes which GML events exist. Restore is blocked to protect resource structure.");

            string[] changedPaths = RequireGit(fullRoot, "diff", "--name-only", "-z",
                "--no-renames", sha, expectedHead, "--", scope)
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (changedPaths.Any(p => !p.EndsWith(".gml", StringComparison.OrdinalIgnoreCase)) ||
                current.Except(historical, StringComparer.Ordinal).Any() ||
                historical.Except(current, StringComparer.Ordinal).Any())
                throw new InvalidOperationException(
                    "Resource metadata or accompanying files changed in this revision. Restore is blocked.");
            string[] changing = changedPaths.Distinct(StringComparer.Ordinal).ToArray();
            if (changing.Length == 0)
                return 0;

            var replacements = new List<(string Target, string Original, string Replacement)>();
            bool preserveBackups = false;
            try
            {
                foreach (string path in changing)
                {
                    ValidateRelativePath(path);
                    string target = Path.GetFullPath(Path.Combine(fullRoot,
                        path.Replace('/', Path.DirectorySeparatorChar)));
                    check_safe_path(fullRoot, target);
                    if (!File.Exists(target))
                        throw new InvalidOperationException("A resource file is missing: " + path);
                    string updated = RequireGit(fullRoot, "show", sha + ":" + path);
                    if (updated.Length > 2 * 1024 * 1024 || updated.IndexOf('\0') >= 0)
                        throw new InvalidOperationException("GML text is too large or is not plain text.");

                    string original = target + ".mmmt-history-" + Guid.NewGuid().ToString("N") + ".bak";
                    string replacement = target + ".mmmt-history-" + Guid.NewGuid().ToString("N") + ".tmp";
                    replacements.Add((target, original, replacement));
                    File.Copy(target, original, false);
                    File.WriteAllText(replacement, updated, new UTF8Encoding(false));
                }

                var temporaryPaths = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in replacements)
                {
                    temporaryPaths.Add(Path.GetRelativePath(fullRoot, item.Original)
                        .Replace('\\', '/'));
                    temporaryPaths.Add(Path.GetRelativePath(fullRoot, item.Replacement)
                        .Replace('\\', '/'));
                }
                string[] status = RequireGit(fullRoot, "status", "--porcelain=v1", "-z",
                    "--untracked-files=all", "--", scope)
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (!string.Equals(Head(fullRoot), expectedHead, StringComparison.OrdinalIgnoreCase) ||
                    status.Any(item => !item.StartsWith("?? ", StringComparison.Ordinal) ||
                        !temporaryPaths.Contains(item.Substring(3))))
                    throw new InvalidOperationException("The resource changed during restoration.");

                int applied = 0;
                try
                {
                    foreach (var item in replacements)
                    {
                        File.Move(item.Replacement, item.Target, true);
                        applied++;
                    }
                }
                catch (Exception writeError)
                {
                    Exception rollbackError = null;
                    for (int i = applied - 1; i >= 0; i--)
                    {
                        try
                        {
                            File.Copy(replacements[i].Original, replacements[i].Target, true);
                        }
                        catch (Exception ex)
                        {
                            rollbackError ??= ex;
                        }
                    }
                    if (rollbackError != null)
                    {
                        preserveBackups = true;
                        throw new IOException(
                            "Restore failed and automatic rollback was incomplete. Backup files were retained beside the affected GML.",
                            new AggregateException(writeError, rollbackError));
                    }
                    throw;
                }
                return applied;
            }
            finally
            {
                foreach (var item in replacements)
                {
                    try
                    {
                        File.Delete(item.Replacement);
                    }
                    catch (Exception error)
                    {
                        error_log.Report(nameof(CollaborationResourceHistory) + ": ", error);
                    }
                    if (!preserveBackups)
                    {
                        try
                        {
                            File.Delete(item.Original);
                        }
                        catch (Exception error)
                        {
                            error_log.Report(nameof(CollaborationResourceHistory) + ": ", error);
                        }
                    }
                }
            }
        }

        private static string[] ReadTreePaths(string root, string revision, string scope)
        {
            return RequireGit(root, "ls-tree", "-r", "--name-only", "-z", revision,
                "--", scope).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        private static void check_safe_path(string root, string target)
        {
            string relative = Path.GetRelativePath(root, target).Replace('\\', '/');
            ValidateRelativePath(relative);
            string current = root;
            foreach (string segment in relative.Split('/'))
            {
                current = Path.Combine(current, segment);
                if (File.Exists(current) || Directory.Exists(current))
                {
                    var attributes = File.GetAttributes(current);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Symbolic links are not supported for restore.");
                }
            }
        }

        private static void ValidateRelativePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) ||
                path.Contains('\\') || path.Contains(':') || path.IndexOf('\0') >= 0 ||
                path.Split('/').Any(p => p.Length == 0 || p == "." || p == ".."))
                throw new InvalidOperationException("Unsafe resource path.");
        }

        private static bool ValidSha(string value) =>
            value != null && Regex.IsMatch(value, @"\A[0-9a-fA-F]{40,64}\z");

        private static void RequireValidSha(string value)
        {
            if (!ValidSha(value))
                throw new InvalidOperationException("Invalid Git revision.");
        }

        private static string RequireGit(string root, params string[] args)
        {
            using var process = GitProcess.Create(root);
            process.StartInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=false");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);
            var result = GitProcess.Run(process, 30000, "Git is unavailable.", () => "Git history operation timed out.");
            if (result.Exit != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error)
                    ? "Git " + args[0] + " failed." : result.Error);
            return result.Output;
        }
    }
}
