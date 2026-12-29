using System;
using System.Collections.Generic;
using System.Linq;

namespace UndertaleModTool.Collaboration
{
    internal static partial class CollaborationCommit
    {
        private static bool ValidPath(string path) =>
            ProjectState.IsReviewablePath(path);

        internal static bool IsTrackedDeletion(string root, string path) =>
            ValidPath(path) && RequireGit(root, "ls-files", "--deleted", "-z", "--", path)
                .Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Contains(path, StringComparer.Ordinal);

        internal static HashSet<string> FindCleanTrackedResources(string root,
            IEnumerable<string> candidatePaths)
        {
            var candidates = (candidatePaths ?? Enumerable.Empty<string>())
                .Where(ValidPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (candidates.Count == 0)
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var tracked = RequireGit(root, "ls-files", "-z", "--")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var changed = RequireGit(root, "diff", "--no-renames", "--name-only",
                    "-z", "HEAD", "--")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            candidates.IntersectWith(tracked);
            candidates.ExceptWith(changed);
            return candidates;
        }

        private static Dictionary<string, string> read_status(string root)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string entry in RequireGit(root, "status", "--porcelain=v1", "-z",
                "--no-renames", "--untracked-files=all").Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (entry.Length < 4 || entry[2] != ' ' || !result.TryAdd(entry.Substring(3), entry.Substring(0, 2)))
                    throw new InvalidOperationException("Invalid Git status record.");
            }
            return result;
        }

        private static string RequireGit(string root, params string[] args) =>
            RequireGitWithTimeout(root, 30000, args);

        private static string RequireGitWithTimeout(string root, int timeoutMilliseconds,
            params string[] args)
        {
            using var process = GitProcess.Create(root);
            process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            process.StartInfo.ArgumentList.Add("--literal-pathspecs");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=false");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);
            var result = GitProcess.Run(process, timeoutMilliseconds,
                "Git executable unavailable.", () => "Git " + args[0] + " timed out.");
            if (result.Exit != 0)
                throw new InvalidOperationException(result.Error);
            return result.Output;
        }
    }
}
