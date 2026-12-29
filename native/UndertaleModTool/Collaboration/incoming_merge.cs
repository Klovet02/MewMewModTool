using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace UndertaleModTool.Collaboration
{
    internal static class incoming_merge
    {
        internal sealed class MergeTransaction : IDisposable
        {
            private readonly string root;
            private readonly string originalHead;
            private readonly Dictionary<string, BackupFile> backups;
            private readonly string backupRoot;
            private bool finished;

            internal string OriginalHead => originalHead;
            internal string MergeHead
            {
                get;
            }
            internal string RemoteHead
            {
                get;
            }

            internal MergeTransaction(string root, string originalHead,
                string mergeHead, string remoteHead,
                Dictionary<string, BackupFile> backups, string backupRoot)
            {
                this.root = root;
                this.originalHead = originalHead;
                MergeHead = mergeHead;
                RemoteHead = remoteHead;
                this.backups = backups;
                this.backupRoot = backupRoot;
            }

            internal void Commit()
            {
                if (finished)
                    return;
                finished = true;
                del_dir(backupRoot);
            }

            internal void Rollback()
            {
                if (finished)
                    return;
                try
                {
                    RunRequired(root, "reset", "--mixed", originalHead);
                    foreach (var pair in backups)
                    {
                        string absolute = SafeWorkspacePath(root, pair.Key);
                        BackupFile backup = pair.Value;
                        if (backup.Existed)
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
                            File.Copy(backup.BackupPath, absolute, true);
                        }
                        else if (File.Exists(absolute))
                        {
                            File.Delete(absolute);
                        }
                    }
                }
                catch
                {
                    finished = true;
                    throw;
                }
                finished = true;
                del_dir(backupRoot);
            }

            public void Dispose()
            {
                if (!finished)
                    Rollback();
            }
        }

        internal sealed record BackupFile(bool Existed, string BackupPath);

        internal static MergeTransaction merge_history(string root, string upstreamRef,
            IReadOnlyList<string> keptPaths = null) =>
            merge(root, upstreamRef, Array.Empty<string>(), false, keepUnselectedConflicts: true,
                keptPaths: keptPaths);

        internal static MergeTransaction merge(string root, string upstreamRef,
            IReadOnlyList<string> conflictPaths, bool acceptIncoming,
            bool keepUnselectedConflicts = false, IReadOnlyList<string> keptPaths = null)
        {
            if ((conflictPaths == null || conflictPaths.Count == 0) && !keepUnselectedConflicts)
                throw new InvalidOperationException("Select one or more incoming conflict files first.");
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            if (!Directory.Exists(Path.Combine(root, ".git")) && !File.Exists(Path.Combine(root, ".git")))
                throw new InvalidOperationException("The Collaboration workspace is not a Git worktree.");
            if (string.IsNullOrWhiteSpace(upstreamRef) || upstreamRef == "(not configured)")
                throw new InvalidOperationException("This Collaboration project has no incoming tracking branch.");

            string branch = RunRequired(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim();
            if (string.IsNullOrWhiteSpace(branch))
                throw new InvalidOperationException("Incoming conflicts cannot be resolved on a detached HEAD.");

            GitResult staged = Git(root, "diff", "--cached", "--quiet", "--exit-code");
            if (staged.Exit == 1)
                throw new InvalidOperationException(
                    "The Git index has staged changes. Commit or unstage them before resolving Incoming.");
            if (staged.Exit != 0)
                throw new InvalidOperationException("Could not verify the Git index: " + staged.Error);

            string localHead = RunRequired(root, "rev-parse", "HEAD").Trim();
            string remoteHead = RunRequired(root, "rev-parse", upstreamRef).Trim();
            if (Success(root, "merge-base", "--is-ancestor", remoteHead, localHead))
                throw new InvalidOperationException("Incoming history is already integrated. Refresh Collaboration.");

            string[] selected = conflictPaths
                .Select(clean_path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (string path in selected)
            {
                if (!ProjectState.IsReviewablePath(path))
                    throw new InvalidOperationException("Unsafe Collaboration path: " + path);
                string side = acceptIncoming ? remoteHead : localHead;
                if (!PathExistsAtCommit(root, side, path))
                    throw new InvalidOperationException(
                        (acceptIncoming ? "Incoming" : "Local") +
                        " side does not contain this resource. Added/deleted conflict resolution is not supported yet: " + path);
            }

            string[] kept = (keptPaths ?? Array.Empty<string>()).Select(clean_path)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (kept.Any(path => !ProjectState.IsReviewablePath(path)))
                throw new InvalidOperationException("Unsafe Collaboration path: " +
                    kept.First(path => !ProjectState.IsReviewablePath(path)));
            var dirtyBefore = ReadDirtyPaths(root);
            string[] acceptedPaths =
                CollaborationIncomingAcceptance.ActivePaths(root, upstreamRef);
            string temp = Path.Combine(Path.GetTempPath(),
                "MMMT_Collaboration_Resolve_" + Guid.NewGuid().ToString("N"));
            string mergeHead = null;
            string[] mergeChangedPaths = Array.Empty<string>();
            try
            {
                RunRequired(root, "worktree", "add", "--detach", "--no-checkout", temp, localHead);
                RunRequired(temp, "sparse-checkout", "init", "--cone");
                IEnumerable<string> materializedPaths = selected.Concat(acceptedPaths);
                if (keepUnselectedConflicts)
                {
                    string commonBase = RunRequired(root, "merge-base", localHead, remoteHead).Trim();
                    string[] localPaths = RunRequired(root, "diff", "--name-only", "-z",
                        commonBase, localHead, "--")
                        .Split('\0', StringSplitOptions.RemoveEmptyEntries);
                    string[] remotePaths = RunRequired(root, "diff", "--name-only", "-z",
                        commonBase, remoteHead, "--")
                        .Split('\0', StringSplitOptions.RemoveEmptyEntries);
                    materializedPaths = selected.Concat(localPaths).Concat(remotePaths)
                        .Concat(acceptedPaths).Concat(kept);
                }
                string[] sparseDirectories = materializedPaths
                    .Select(path => Path.GetDirectoryName(path.Replace('/', Path.DirectorySeparatorChar)))
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Select(path => path.Replace(Path.DirectorySeparatorChar, '/'))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (sparseDirectories.Length != 0)
                {
                    var sparseArgs = new List<string> { "sparse-checkout", "set" };
                    sparseArgs.AddRange(sparseDirectories);
                    RunRequired(temp, sparseArgs.ToArray());
                }
                RunRequired(temp, "checkout", "--detach", localHead);

                GitResult merge = Git(temp, "merge", "--no-commit", "--no-ff", remoteHead);
                bool mergeInProgress = File.Exists(Path.Combine(temp, ".git", "MERGE_HEAD"));
                if (!mergeInProgress)
                {
                    mergeInProgress = Git(temp, "rev-parse", "-q", "--verify", "MERGE_HEAD").Exit == 0;
                }
                if (merge.Exit != 0 && !mergeInProgress)
                    throw new InvalidOperationException("Git could not prepare the incoming merge: " + merge.Error);

                string chosenCommit = acceptIncoming ? remoteHead : localHead;
                foreach (string path in selected)
                {
                    RunRequired(temp, "restore", "--source=" + chosenCommit,
                        "--staged", "--worktree", "--", path);
                }
                foreach (string path in acceptedPaths)
                {
                    RunRequired(temp, "restore", "--source=" + remoteHead,
                        "--staged", "--worktree", "--", path);
                }

                foreach (string path in kept)
                {
                    if (PathExistsAtCommit(root, localHead, path))
                        RunRequired(temp, "restore", "--source=" + localHead,
                            "--staged", "--worktree", "--", path);
                    else if (PathExistsAtCommit(root, remoteHead, path))
                        RunRequired(temp, "rm", "-f", "--ignore-unmatch", "--", path);
                }

                string[] unresolved = RunRequired(temp, "diff", "--name-only",
                    "--diff-filter=U", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (keepUnselectedConflicts)
                {
                    foreach (string path in unresolved)
                    {
                        if (!ProjectState.IsReviewablePath(path))
                            throw new InvalidOperationException(
                                "Protected project-file conflict requires manual resolution: " + path);
                        if (PathExistsAtCommit(root, localHead, path))
                            RunRequired(temp, "restore", "--source=" + localHead,
                                "--staged", "--worktree", "--", path);
                        else
                            RunRequired(temp, "rm", "-f", "--", path);
                    }
                    unresolved = RunRequired(temp, "diff", "--name-only",
                        "--diff-filter=U", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries);
                }
                if (unresolved.Length != 0)
                    throw new InvalidOperationException(
                        "Other incoming conflicts still need a decision: " +
                        string.Join(", ", unresolved.Take(8)) +
                        (unresolved.Length > 8 ? " ..." : ""));

                RunRequired(temp, "-c", "user.name=MewMewModTool", "-c",
                    "user.email=collaboration@local.invalid", "commit", "-m",
                    "Merge incoming changes");
                mergeHead = RunRequired(temp, "rev-parse", "HEAD").Trim();
                mergeChangedPaths = RunRequired(temp, "diff", "--name-only", "-z",
                    localHead, mergeHead, "--")
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries)
                    .Select(clean_path).ToArray();
            }
            finally
            {
                if (Directory.Exists(temp))
                    Git(root, "worktree", "remove", "--force", temp);
            }

            if (string.IsNullOrWhiteSpace(mergeHead))
                throw new InvalidOperationException("Incoming merge did not produce a commit.");

            if (!string.Equals(RunRequired(root, "rev-parse", "HEAD").Trim(), localHead,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(RunRequired(root, "rev-parse", upstreamRef).Trim(), remoteHead,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Local or incoming history changed during conflict resolution. Refresh and retry.");

            string backupRoot = Path.Combine(Path.GetTempPath(),
                "MMMT_Collaboration_Resolve_Backup_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(backupRoot);
            var backups = new Dictionary<string, BackupFile>(StringComparer.OrdinalIgnoreCase);
            long backupBytes = 0;
            bool mutationStarted = false;
            try
            {
                for (int i = 0; i < mergeChangedPaths.Length; i++)
                {
                    string path = mergeChangedPaths[i];
                    string absolute = SafeWorkspacePath(root, path);
                    bool existed = File.Exists(absolute);
                    string backup = Path.Combine(backupRoot, i.ToString("D6") + ".bak");
                    if (existed)
                    {
                        long length = new FileInfo(absolute).Length;
                        backupBytes += length;
                        if (backupBytes > 512L * 1024 * 1024)
                            throw new InvalidOperationException(
                                "Incoming resolution would need to back up over 512 MiB of workspace data.");
                        File.Copy(absolute, backup, false);
                    }
                    backups[path] = new BackupFile(existed, backup);
                }

                mutationStarted = true;
                RunRequired(root, "reset", "--mixed", mergeHead);

                var selectedSet = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
                foreach (string path in mergeChangedPaths)
                {
                    bool forceIncoming = acceptIncoming && selectedSet.Contains(path);
                    if (!forceIncoming && dirtyBefore.Contains(path))
                        continue;

                    string absolute = SafeWorkspacePath(root, path);
                    if (PathExistsAtCommit(root, mergeHead, path))
                    {
                        RunRequired(root, "restore", "--source=" + mergeHead,
                            "--worktree", "--", path);
                    }
                    else if (File.Exists(absolute))
                    {
                        File.Delete(absolute);
                    }
                }

                return new MergeTransaction(root, localHead, mergeHead,
                    remoteHead, backups, backupRoot);
            }
            catch (Exception original)
            {
                if (!mutationStarted)
                {
                    del_dir(backupRoot);
                    throw;
                }
                var failures = new List<Exception>();
                try
                {
                    RunRequired(root, "reset", "--mixed", localHead);
                }
                catch (Exception failure)
                {
                    failures.Add(failure);
                }
                foreach (var pair in backups)
                {
                    try
                    {
                        string absolute = SafeWorkspacePath(root, pair.Key);
                        if (pair.Value.Existed)
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
                            File.Copy(pair.Value.BackupPath, absolute, true);
                        }
                        else if (File.Exists(absolute))
                            File.Delete(absolute);
                    }
                    catch (Exception failure)
                    {
                        failures.Add(failure);
                    }
                }
                if (failures.Count != 0)
                    throw new AggregateException(new[] { original }.Concat(failures));
                del_dir(backupRoot);
                throw;
            }
        }

        private static HashSet<string> ReadDirtyPaths(string root)
        {
            string output = RunRequired(root, "status", "--porcelain=v1", "-z", "--untracked-files=all");
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] chunks = output.Split('\0');
            for (int i = 0; i < chunks.Length; i++)
            {
                string item = chunks[i];
                if (item.Length < 4 || item[2] != ' ')
                    continue;
                string xy = item.Substring(0, 2);
                string path = clean_path(item.Substring(3));
                result.Add(path);
                if ((xy.Contains('R') || xy.Contains('C')) && i + 1 < chunks.Length)
                {
                    string oldPath = clean_path(chunks[++i]);
                    if (!string.IsNullOrWhiteSpace(oldPath))
                        result.Add(oldPath);
                }
            }
            return result;
        }

        private static bool PathExistsAtCommit(string root, string commit, string path) =>
            Git(root, "cat-file", "-e", commit + ":" + path).Exit == 0;

        private static string SafeWorkspacePath(string root, string path)
        {
            path = clean_path(path);
            if (!ProjectState.IsReviewablePath(path))
                throw new InvalidOperationException("Unsafe Collaboration path: " + path);
            return baseline_check.SafePath(root, path);
        }

        private static string clean_path(string path) =>
            (path ?? string.Empty).Replace('\\', '/').Trim();

        private static void del_dir(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                    Directory.Delete(path, true);
            }
            catch
            {
            }
        }

        private sealed record GitResult(int Exit, string Output, string Error);

        private static bool Success(string root, params string[] args) => Git(root, args).Exit == 0;

        private static string RunRequired(string root, params string[] args)
        {
            GitResult result = Git(root, args);
            if (result.Exit != 0)
                throw new InvalidOperationException("Git " + (args.Length > 0 ? args[0] : "operation") +
                    " failed: " + (string.IsNullOrWhiteSpace(result.Error) ? result.Output.Trim() : result.Error));
            return result.Output;
        }

        private static GitResult Git(string root, params string[] args)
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
            if (!process.Start())
                return new GitResult(-1, "", "Could not start Git.");

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(300000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                try
                {
                    Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 5000);
                }
                catch
                {
                }
                string partial = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : "";
                return new GitResult(-1, partial, "Git operation timed out.");
            }
            Task.WaitAll(stdoutTask, stderrTask);
            return new GitResult(process.ExitCode, stdoutTask.Result, stderrTask.Result.Trim());
        }
    }
}
