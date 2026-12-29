using System;
using System.IO;
using System.Linq;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationRejectIncoming
    {
        internal sealed record Result(string PreviousHead, string IncomingHead,
            string MergeCommit, int IncomingCommits);

        internal static Result RejectAll(string root, string upstreamRef)
        {
            if (string.IsNullOrWhiteSpace(root) ||
                string.IsNullOrWhiteSpace(upstreamRef) ||
                upstreamRef == "(not configured)")
                throw new InvalidOperationException("Choose a connected Collaboration workspace.");
            root = Path.GetFullPath(root);
            if (!Directory.Exists(root) ||
                (!Directory.Exists(Path.Combine(root, ".git")) &&
                 !File.Exists(Path.Combine(root, ".git"))))
                throw new InvalidOperationException("This folder is not a Git worktree.");

            string branchRef = Run(root, "symbolic-ref", "--quiet", "HEAD").Trim();
            if (!branchRef.StartsWith("refs/heads/", StringComparison.Ordinal))
                throw new InvalidOperationException("Cannot reject incoming on a detached HEAD.");

            CheckIndexClean(root);

            string local = Run(root, "rev-parse", "--verify", "HEAD").Trim();
            string incoming = Run(root, "rev-parse", "--verify", upstreamRef).Trim();
            if (IsAncestor(root, incoming, local))
                throw new InvalidOperationException("There are no pending incoming commits.");
            if (!Success(root, "merge-base", local, incoming))
                throw new InvalidOperationException(
                    "These Git histories have no common base. Automatic rejection refused.");

            string countText = Run(root, "rev-list", "--count", local + ".." + incoming).Trim();
            if (!int.TryParse(countText, out int incomingCount) || incomingCount < 1)
                throw new InvalidOperationException("Could not count incoming commits.");

            string tree = Run(root, "rev-parse", "--verify", local + "^{tree}").Trim();
            string merged = Run(root,
                "-c", "user.name=MewMewModTool",
                "-c", "user.email=collaboration@local.invalid",
                "commit-tree", tree, "-p", local, "-p", incoming,
                "-m", "MewMew Collaboration: reject incoming changes (keep local resources)").Trim();

            if (!string.Equals(Run(root, "symbolic-ref", "--quiet", "HEAD").Trim(),
                    branchRef, StringComparison.Ordinal) ||
                !string.Equals(Run(root, "rev-parse", "--verify", upstreamRef).Trim(),
                    incoming, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Incoming or the current branch changed during rejection. Refresh and retry.");
            CheckIndexClean(root);
            Run(root, "update-ref", "-m", "MMMT reject incoming; keep local tree",
                branchRef, merged, local);

            return new Result(local, incoming, merged, incomingCount);
        }

        private static void CheckIndexClean(string root)
        {
            var staged = Git(root, "diff", "--cached", "--quiet", "--exit-code");
            if (staged.Exit == 1)
                throw new InvalidOperationException(
                    "The Git index has staged changes. Commit or unstage them before rejecting Incoming.");
            if (staged.Exit != 0)
                throw new InvalidOperationException("Could not verify the Git index: " + staged.Error);
        }

        private static bool IsAncestor(string root, string before, string after) =>
            Success(root, "merge-base", "--is-ancestor", before, after);

        private static bool Success(string root, params string[] args) =>
            Git(root, args).Exit == 0;

        private static string Run(string root, params string[] args)
        {
            var result = Git(root, args);
            if (result.Exit != 0)
                throw new InvalidOperationException(
                    result.Error.Length > 0 ? result.Error : "Git " + args[0] + " failed.");
            return result.Output;
        }

        private static GitProcess.Result Git(string root, params string[] args)
        {
            using var proc = GitProcess.Create(root);
            proc.StartInfo.ArgumentList.Add("-c");
            proc.StartInfo.ArgumentList.Add("core.quotepath=false");
            foreach (string arg in args)
                proc.StartInfo.ArgumentList.Add(arg);
            return GitProcess.Run(proc, 30000, "Git executable unavailable.", () => "Git " + args[0] + " timed out.");
        }
    }
}
