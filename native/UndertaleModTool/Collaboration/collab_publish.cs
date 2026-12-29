using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationPublish
    {
        internal sealed record PublishPlan(string Root, string Branch, string Upstream,
            string Remote, string RemoteBranch, string LocalHead, string RemoteHead,
            string[] CommitSummaries)
        {
            internal string CleanHead { get; init; }
        }

        internal static PublishPlan Plan(string root)
        {
            string branch = Run(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim();
            if (string.IsNullOrWhiteSpace(branch))
                throw new InvalidOperationException("Detached HEAD cannot be pushed.");
            var headResult = Git(root, "rev-parse", "--verify", "HEAD");
            if (headResult.Exit != 0)
                throw new InvalidOperationException(
                    "No local commits exist yet. Commit the initial snapshot before pushing.");
            string local = headResult.Output.Trim();
            var upstreamResult = Git(root, "rev-parse", "--abbrev-ref",
                "--symbolic-full-name", "@{upstream}");

            if (upstreamResult.Exit != 0)
            {
                var remoteUrl = Git(root, "remote", "get-url", "origin");
                if (remoteUrl.Exit != 0)
                    throw new InvalidOperationException(
                        "Connect a repository before the first push.");
                string remoteRef = "refs/heads/" + branch;
                var lookup = Git(root, "ls-remote", "--exit-code", "--heads",
                    "origin", remoteRef);
                if (lookup.Exit == 0)
                    throw new InvalidOperationException(
                        "origin/" + branch + " already exists. Fetch it and " +
                        "configure an upstream instead of overwriting it.");
                if (lookup.Exit != 2)
                    throw new InvalidOperationException(
                        "Could not verify that the remote branch is unused: " + lookup.Error);
                var initialCommits = Run(root, "log", "--format=%h %s", "--reverse",
                    "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (initialCommits.Length == 0)
                    throw new InvalidOperationException("No local commits to publish.");
                return new PublishPlan(root, branch, "origin/" + branch +
                    " (new branch)", "origin", branch, local, "", initialCommits);
            }

            string upstream = upstreamResult.Output.Trim();
            string remote = Run(root, "config", "--get", "branch." + branch + ".remote").Trim();
            string mergeRef = Run(root, "config", "--get", "branch." + branch + ".merge").Trim();
            if (remote != "origin" || !mergeRef.StartsWith("refs/heads/", StringComparison.Ordinal))
                throw new InvalidOperationException("Pushing requires an origin tracking branch.");
            string remoteBranch = mergeRef.Substring("refs/heads/".Length);
            if (remoteBranch.Length == 0 || upstream != remote + "/" + remoteBranch)
                throw new InvalidOperationException("The tracking branch configuration is inconsistent.");
            string remoteHead = Run(root, "rev-parse", upstream).Trim();
            if (local == remoteHead)
                throw new InvalidOperationException("No new commits to push.");
            if (!Success(root, "merge-base", "--is-ancestor", remoteHead, local))
                throw new InvalidOperationException(
                    "Please check Incoming before pushing your changes.");
            string cleanHead = PrepareCleanHistory(root, remoteHead, local);
            var commits = Run(root, "log", "--format=%h %s", "--reverse", remoteHead +
                ".." + cleanHead).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (commits.Length == 0)
                throw new InvalidOperationException("No commits to push.");
            return new PublishPlan(root, branch, upstream, remote, remoteBranch,
                local, remoteHead, commits) { CleanHead = cleanHead };
        }

        internal static string Publish(PublishPlan plan, Action<string> progress = null)
        {
            ValidateLocalHead(plan);

            if (string.IsNullOrEmpty(plan.RemoteHead))
            {
                progress?.Invoke("Checking Repository…");
                string remoteRef = "refs/heads/" + plan.RemoteBranch;
                var lookup = Git(plan.Root, "ls-remote", "--exit-code", "--heads",
                    plan.Remote, remoteRef);
                if (lookup.Exit == 0)
                    throw new InvalidOperationException(
                        plan.Remote + "/" + plan.RemoteBranch +
                        " appeared after confirmation. Refresh before pushing.");
                if (lookup.Exit != 2)
                    throw new InvalidOperationException(
                        "Could not recheck the Repository before pushing: " + lookup.Error);
            }
            else
            {
                progress?.Invoke("Checking Repository…");
                Run(plan.Root, "fetch", "--no-tags", plan.Remote,
                    "refs/heads/" + plan.RemoteBranch + ":refs/remotes/" +
                    plan.Remote + "/" + plan.RemoteBranch);
                string remoteHead = Run(plan.Root, "rev-parse",
                    plan.Remote + "/" + plan.RemoteBranch).Trim();
                if (!string.Equals(remoteHead, plan.RemoteHead, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "The Repository changed after confirmation. Refresh and review incoming changes first.");
            }

            ValidateLocalHead(plan);
            string publishHead = plan.CleanHead ?? plan.LocalHead;
            if (publishHead != plan.LocalHead)
                InstallCleanHistory(plan, publishHead);
            progress?.Invoke("Preparing upload…");

            if (string.IsNullOrEmpty(plan.RemoteHead))
                RunWithProgress(plan.Root, progress, "push", "--progress", "--porcelain",
                    "--set-upstream", plan.Remote, "HEAD:refs/heads/" + plan.RemoteBranch);
            else
                RunWithProgress(plan.Root, progress, "push", "--progress", "--porcelain",
                    plan.Remote, publishHead + ":refs/heads/" + plan.RemoteBranch);
            return publishHead;
        }

        private static string Tree(string root, string revision) =>
            Run(root, "rev-parse", revision + "^{tree}").Trim();

        internal static string PrepareCleanHistory(string root, string remote, string local)
        {
            string[] revisions = Run(root, "rev-list", "--reverse", "--topo-order", remote + ".." + local)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
            var authored = new List<string>();
            bool hasReceipts = false;
            foreach (string revision in revisions)
            {
                string[] fields = Run(root, "show", "-s", "--format=%an%x09%ae%x09%cn%x09%ce%x09%s%x09%P", revision)
                    .TrimEnd('\r', '\n').Split('\t');
                if (fields.Length != 6)
                    throw new InvalidOperationException("Could not reconstruct commit history.");
                if (CollaborationIncomingCommitRejection.IsIncomingBookkeepingCommit(
                        fields[0], fields[1], fields[2], fields[3], fields[4], fields[5]))
                    hasReceipts = true;
                else
                    authored.Add(revision);
            }
            if (!hasReceipts)
                return local;
            string temp = Path.Combine(Path.GetTempPath(), "MMMT_Publish_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string current = remote;
                string index = Path.Combine(temp, "index");
                string commitFile = Path.Combine(temp, "commit");
                foreach (string revision in authored)
                {
                    string[] parents = Run(root, "show", "-s", "--format=%P", revision).Trim()
                        .Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parents.Length == 1 && parents[0] == current)
                    {
                        current = revision;
                        continue;
                    }
                    if (parents.Length != 1)
                        throw new InvalidOperationException("Could not reconstruct commit history.");
                    string tree;
                    if (Tree(root, parents[0]) == Tree(root, current))
                        tree = Tree(root, revision);
                    else
                    {
                        using var process = GitProcess.Create(root);
                        process.StartInfo.Environment["GIT_INDEX_FILE"] = index;
                        foreach (string arg in new[] { "read-tree", "-m", parents[0], current, revision })
                            process.StartInfo.ArgumentList.Add(arg);
                        var read = GitProcess.Run(process, 30000, "Git executable unavailable.", () => "Git read-tree timed out.");
                        if (read.Exit != 0)
                            throw new InvalidOperationException("Could not reconstruct commit history.");
                        using var writer = GitProcess.Create(root);
                        writer.StartInfo.Environment["GIT_INDEX_FILE"] = index;
                        writer.StartInfo.ArgumentList.Add("write-tree");
                        var written = GitProcess.Run(writer, 30000, "Git executable unavailable.", () => "Git write-tree timed out.");
                        if (written.Exit != 0)
                        {
                            using var conflicts = GitProcess.Create(root);
                            conflicts.StartInfo.Environment["GIT_INDEX_FILE"] = index;
                            foreach (string arg in new[] { "ls-files", "--unmerged", "-z" })
                                conflicts.StartInfo.ArgumentList.Add(arg);
                            var unmerged = GitProcess.Run(conflicts, 30000, "Git executable unavailable.", () => "Git operation timed out.");
                            if (unmerged.Exit != 0 || !Success(root, "merge-base", "--is-ancestor", remote, local))
                                throw new InvalidOperationException("Could not reconstruct commit history.");
                            string[] paths = unmerged.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                                .Select(entry =>
                                {
                                    int separator = entry.IndexOf('\t');
                                    return separator >= 0 ? entry.Substring(separator + 1) : "";
                                })
                                .Distinct(StringComparer.Ordinal).ToArray();
                            if (paths.Length == 0 || paths.Any(path => string.IsNullOrEmpty(path) || path.Contains('\uFFFD')))
                                throw new InvalidOperationException("Could not reconstruct commit history.");
                            string[] committedPaths = Run(root, "ls-tree", "-r", "-t", "-z", "--full-tree", local)
                                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(entry => entry.Substring(entry.IndexOf('\t') + 1)).ToArray();
                            var committed = committedPaths.ToHashSet(StringComparer.Ordinal);
                            foreach (string path in paths.Where(path => !committed.Contains(path)))
                            {
                                using var remove = GitProcess.Create(root);
                                remove.StartInfo.Environment["GIT_INDEX_FILE"] = index;
                                foreach (string arg in new[] { "update-index", "--force-remove", "--", path })
                                    remove.StartInfo.ArgumentList.Add(arg);
                                var removed = GitProcess.Run(remove, 30000, "Git executable unavailable.", () => "Git operation timed out.");
                                if (removed.Exit != 0)
                                    throw new InvalidOperationException("Could not reconstruct commit history.");
                            }
                            string[] retainedPaths = paths.Where(committed.Contains).ToArray();
                            if (retainedPaths.Length > 0)
                            {
                                string pathFile = Path.Combine(temp, "paths");
                                File.WriteAllText(pathFile, string.Join("\0", retainedPaths) + "\0", new UTF8Encoding(false));
                                using var restore = GitProcess.Create(root);
                                restore.StartInfo.Environment["GIT_INDEX_FILE"] = index;
                                foreach (string arg in new[] { "--literal-pathspecs", "restore", "--staged", "--source=" + local,
                                    "--pathspec-from-file=" + pathFile, "--pathspec-file-nul" })
                                    restore.StartInfo.ArgumentList.Add(arg);
                                var restored = GitProcess.Run(restore, 30000, "Git executable unavailable.", () => "Git operation timed out.");
                                if (restored.Exit != 0)
                                    throw new InvalidOperationException("Could not reconstruct commit history.");
                            }
                            using var retry = GitProcess.Create(root);
                            retry.StartInfo.Environment["GIT_INDEX_FILE"] = index;
                            retry.StartInfo.ArgumentList.Add("write-tree");
                            written = GitProcess.Run(retry, 30000, "Git executable unavailable.", () => "Git write-tree timed out.");
                            if (written.Exit != 0)
                                throw new InvalidOperationException("Could not reconstruct commit history.");
                        }
                        tree = written.Output.Trim();
                        File.Delete(index);
                    }
                    string raw = Run(root, "cat-file", "commit", revision);
                    int boundary = raw.IndexOf("\n\n", StringComparison.Ordinal);
                    if (boundary < 0)
                        throw new InvalidOperationException("Could not reconstruct commit history.");
                    string[] headers = raw.Substring(0, boundary).Split('\n');
                    if (headers.Any(h => h.StartsWith("gpgsig", StringComparison.Ordinal) ||
                        h.StartsWith("mergetag", StringComparison.Ordinal) || h.StartsWith("encoding ", StringComparison.Ordinal)))
                        throw new InvalidOperationException("Could not reconstruct commit history.");
                    File.WriteAllText(commitFile, raw, new UTF8Encoding(false));
                    if (Run(root, "hash-object", "-t", "commit", commitFile).Trim() != revision)
                        throw new InvalidOperationException("Could not reconstruct commit history.");
                    string rewritten = string.Join("\n", headers.Select(h => h.StartsWith("tree ", StringComparison.Ordinal)
                        ? "tree " + tree : h.StartsWith("parent ", StringComparison.Ordinal) ? "parent " + current : h)) + raw.Substring(boundary);
                    File.WriteAllText(commitFile, rewritten, new UTF8Encoding(false));
                    current = Run(root, "hash-object", "-t", "commit", "-w", commitFile).Trim();
                }
                string finalTree = Tree(root, local);
                if (Tree(root, current) != finalTree)
                    current = Run(root, "-c", "user.name=MewMewModTool", "-c", "user.email=collaboration@local.invalid",
                        "-c", "commit.gpgsign=false", "commit-tree", finalTree, "-p", current, "-m", "Resolve incoming changes").Trim();
                if (Tree(root, current) != finalTree || !Success(root, "merge-base", "--is-ancestor", remote, current))
                    throw new InvalidOperationException("Could not reconstruct commit history.");
                return current;
            }
            finally
            {
                Directory.Delete(temp, true);
            }
        }

        private static void InstallCleanHistory(PublishPlan plan, string target)
        {
            if (Tree(plan.Root, target) != Tree(plan.Root, plan.LocalHead) ||
                !Success(plan.Root, "merge-base", "--is-ancestor", plan.RemoteHead, target))
                throw new InvalidDataException();
            ValidateLocalHead(plan);
            string gitDir = Run(plan.Root, "rev-parse", "--absolute-git-dir").Trim();
            if (new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD" }.Any(name => File.Exists(Path.Combine(gitDir, name))) ||
                new[] { "rebase-merge", "rebase-apply", "sequencer" }.Any(name => Directory.Exists(Path.Combine(gitDir, name))))
                throw new InvalidOperationException("Finish the pending Git operation first.");
            Run(plan.Root, "update-ref", "refs/mmmt/backup/" + plan.LocalHead, plan.LocalHead);
            Run(plan.Root, "update-ref", "-m", "MMMT remove unpublished incoming bookkeeping", "refs/heads/" + plan.Branch, target, plan.LocalHead);
        }

        private static void ValidateLocalHead(PublishPlan plan)
        {
            string branch = Run(plan.Root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim();
            string head = Run(plan.Root, "rev-parse", "--verify", "HEAD").Trim();
            if (!string.Equals(branch, plan.Branch, StringComparison.Ordinal) ||
                !string.Equals(head, plan.LocalHead, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "The local branch changed after confirmation. Review and confirm again.");

            var remote = Git(plan.Root, "config", "--get", "branch." + plan.Branch + ".remote");
            var merge = Git(plan.Root, "config", "--get", "branch." + plan.Branch + ".merge");
            if (!string.IsNullOrEmpty(plan.RemoteHead) &&
                (remote.Exit != 0 || merge.Exit != 0 ||
                 !string.Equals(remote.Output.Trim(), plan.Remote, StringComparison.Ordinal) ||
                 !string.Equals(merge.Output.Trim(), "refs/heads/" + plan.RemoteBranch,
                     StringComparison.Ordinal)))
                throw new InvalidOperationException(
                    "The tracking branch changed after confirmation. Refresh and review again.");
        }

        private static bool Success(string root, params string[] args)
        {
            var result = Git(root, args);
            return result.Exit == 0;
        }

        private static string Run(string root, params string[] args)
        {
            var result = Git(root, null, args);
            if (result.Exit != 0)
                throw new InvalidOperationException(result.Error.Length == 0
                    ? "Git " + args[0] + " failed." : result.Error);
            return result.Output;
        }

        private static string RunWithProgress(string root, Action<string> progress,
            params string[] args)
        {
            var result = Git(root, progress, args);
            if (result.Exit != 0)
                throw new InvalidOperationException(result.Error.Length == 0
                    ? "Git " + args[0] + " failed." : result.Error);
            return result.Output;
        }

        private sealed record Result(int Exit, string Output, string Error);
        private static Result Git(string root, params string[] args) => Git(root, null, args);

        private static Result Git(string root, Action<string> progress, params string[] args)
        {
            using var proc = GitProcess.Create(root);
            proc.StartInfo.ArgumentList.Add("-c");
            proc.StartInfo.ArgumentList.Add("core.quotepath=false");
            proc.StartInfo.ArgumentList.Add("-c");
            proc.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (var arg in args)
                proc.StartInfo.ArgumentList.Add(arg);
            if (!proc.Start())
                throw new InvalidOperationException("Git executable unavailable.");

            Task<string> stdout = proc.StandardOutput.ReadToEndAsync();
            Task<string> stderr = progress == null
                ? proc.StandardError.ReadToEndAsync()
                : ReadProgressAsync(proc.StandardError, progress);

            int timeout = args[0] switch
            {
                "push" => 30 * 60 * 1000,
                "fetch" => 10 * 60 * 1000,
                "ls-remote" => 5 * 60 * 1000,
                _ => 15 * 1000
            };
            if (!proc.WaitForExit(timeout))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                throw new TimeoutException("Git " + args[0] + " timed out after " +
                    Math.Max(1, timeout / 60000) + " minute(s).");
            }
            Task.WaitAll(stdout, stderr);
            return new Result(proc.ExitCode, stdout.Result, stderr.Result.Trim());
        }

        private static async Task<string> ReadProgressAsync(StreamReader reader, Action<string> progress)
        {
            var captured = new StringBuilder();
            var current = new StringBuilder();
            char[] buffer = new char[512];
            string last = null;
            long lastTicks = 0;

            void Emit()
            {
                string line = current.ToString().Trim();
                current.Clear();
                if (line.Length == 0)
                    return;
                if (captured.Length < 512 * 1024)
                    captured.AppendLine(line);
                if (!UsefulProgress(line) || string.Equals(line, last, StringComparison.Ordinal))
                    return;

                long now = Stopwatch.GetTimestamp();
                bool final = line.Contains("100%", StringComparison.Ordinal) ||
                    line.EndsWith("done.", StringComparison.OrdinalIgnoreCase);
                if (!final && lastTicks != 0 &&
                    now - lastTicks < Stopwatch.Frequency / 8)
                    return;
                last = line;
                lastTicks = now;
                try
                {
                    progress(line);
                }
                catch
                {
                }
            }

            int read;
            while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    char c = buffer[i];
                    if (c == '\r' || c == '\n')
                        Emit();
                    else
                        current.Append(c);
                }
            }
            Emit();
            return captured.ToString();
        }

        private static bool UsefulProgress(string line) =>
            line.StartsWith("Enumerating objects:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Counting objects:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Compressing objects:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Writing objects:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("remote:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Total ", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("To ", StringComparison.OrdinalIgnoreCase);
    }
}
