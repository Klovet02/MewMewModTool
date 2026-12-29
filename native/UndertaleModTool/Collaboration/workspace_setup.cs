using System;
using System.IO;
using System.Linq;

namespace UndertaleModTool.Collaboration
{
    internal static class WorkspaceSetup
    {
        internal sealed record Result(
            string Root, string Branch, string RemoteUrl, bool RemoteEmpty,
            bool RepositoryCreated, bool OriginCreated,
            bool JoinExisting = false, string JoinBranch = null);

        internal static bool IsExactGitRoot(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return false;

            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
            var result = Git(root, 10000, "rev-parse", "--show-toplevel");
            if (result.Exit != 0)
                return false;

            string actual = Path.GetFullPath(result.Output.Trim())
                .TrimEnd(Path.DirectorySeparatorChar);
            return string.Equals(root, actual, StringComparison.OrdinalIgnoreCase);
        }

        internal static string GetOriginUrl(string folder)
        {
            if (!IsExactGitRoot(folder))
                return null;

            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
            var result = Git(root, 10000, "remote", "get-url", "origin");
            return result.Exit == 0 && !string.IsNullOrWhiteSpace(result.Output)
                ? result.Output.Trim() : null;
        }

        internal static bool HasHead(string folder)
        {
            if (!IsExactGitRoot(folder))
                return false;
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
            return Git(root, 10000, "rev-parse", "--verify", "HEAD").Exit == 0;
        }

        internal static Result init_workspace(string folder, string remoteUrl)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                throw new InvalidOperationException(
                    "Choose an existing project folder.");

            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
            bool repositoryCreated = false;
            bool originCreated = false;

            try
            {
                var existingRoot = Git(root, 10000, "rev-parse", "--show-toplevel");
                if (existingRoot.Exit == 0)
                {
                    string actual = Path.GetFullPath(existingRoot.Output.Trim())
                        .TrimEnd(Path.DirectorySeparatorChar);
                    if (!string.Equals(root, actual, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(
                            "The selected folder is inside another Git repository. " +
                            "Choose that repository root or a folder outside it.");
                }
                else
                {
                    var init = Git(root, 15000, "init", "-b", "main");
                    if (init.Exit != 0)
                        throw new InvalidOperationException(
                            "Could not initialize Git: " + init.Error);
                    repositoryCreated = true;
                }

                string branch = Git(root, 10000, "branch", "--show-current")
                    .Output.Trim();
                if (string.IsNullOrWhiteSpace(branch))
                    throw new InvalidOperationException(
                        "The collaboration repository must have an active branch.");
                if (repositoryCreated &&
                    !branch.Equals("main", StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        "New collaboration repositories must start on main.");

                var existingOrigin = Git(root, 10000,
                    "remote", "get-url", "origin");
                string configuredRemote = existingOrigin.Exit == 0
                    ? existingOrigin.Output.Trim() : null;
                string requestedRemote = remoteUrl?.Trim();

                if (!string.IsNullOrWhiteSpace(configuredRemote))
                {
                    if (!string.IsNullOrWhiteSpace(requestedRemote) &&
                        !RemoteEquals(configuredRemote, requestedRemote))
                        throw new InvalidOperationException(
                            "This project is already connected to a different repository:\n" +
                            configuredRemote + "\n\nMMMT will not replace it automatically.");
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(requestedRemote))
                        throw new InvalidOperationException(
                            "Enter the repository URL.");

                    var add = Git(root, 10000,
                        "remote", "add", "origin", requestedRemote);
                    if (add.Exit != 0)
                        throw new InvalidOperationException(
                            "Could not configure origin: " + add.Error);
                    originCreated = true;
                    configuredRemote = requestedRemote;
                }

                var remoteCheck = Git(root, 60 * 60 * 1000,
                    "ls-remote", "--heads", "origin");
                if (remoteCheck.Exit != 0)
                    throw new InvalidOperationException(
                        "Could not verify the repository. Check the URL and access.\n\n" +
                        remoteCheck.Error);

                bool remoteEmpty = string.IsNullOrWhiteSpace(remoteCheck.Output);
                bool localHasCommit = Git(root, 10000,
                    "rev-parse", "--verify", "HEAD").Exit == 0;
                if (!localHasCommit && !remoteEmpty)
                {
                    check_empty(root);
                    string joinBranch = find_join_branch(root, branch, remoteCheck.Output);
                    return new Result(root, joinBranch, configuredRemote, false,
                        repositoryCreated, originCreated, true, joinBranch);
                }

                return new Result(root, branch, configuredRemote, remoteEmpty,
                    repositoryCreated, originCreated);
            }
            catch (Exception error)
            {
                var transaction = new ResourceTransaction();
                transaction.Record(() => RollbackCreatedState(root, repositoryCreated, originCreated));
                Exception failure = transaction.Rollback(error);
                if (!ReferenceEquals(failure, error))
                {
                    CollaborationExportLog.Write(failure.ToString());
                    throw failure;
                }
                throw;
            }
        }

        internal static Exception Rollback(Result result, Exception original)
        {
            if (result == null || string.IsNullOrWhiteSpace(result.Root) ||
                !Directory.Exists(result.Root))
                return original;
            var transaction = new ResourceTransaction();
            transaction.Record(() => RollbackCreatedState(result.Root, result.RepositoryCreated, result.OriginCreated));
            Exception failure = transaction.Rollback(original);
            if (!ReferenceEquals(failure, original))
                CollaborationExportLog.Write(failure.ToString());
            return failure;
        }

        private static void RollbackCreatedState(string root, bool repositoryCreated, bool originCreated)
        {
            if (repositoryCreated)
            {
                string dotGit = Path.Combine(root, ".git");
                if (Directory.Exists(dotGit))
                    Directory.Delete(dotGit, true);
                else if (File.Exists(dotGit))
                    File.Delete(dotGit);
            }
            else if (originCreated)
            {
                var remove = Git(root, 10000, "remote", "remove", "origin");
                if (remove.Exit != 0)
                    throw new InvalidOperationException(remove.Error);
            }
        }


        private static void check_empty(string root)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(root))
            {
                if (Path.GetFileName(entry).Equals(".git", StringComparison.OrdinalIgnoreCase))
                    continue;
                throw new InvalidOperationException(
                    "Joining an existing Repository requires an empty local folder. " +
                    "Choose an empty folder so MMMT can verify the open WIN before checking anything out.");
            }
        }


        private static string find_join_branch(string root, string localBranch, string heads)
        {
            string expected = "refs/heads/" + localBranch;
            foreach (string line in (heads ?? string.Empty).Split('\n',
                StringSplitOptions.RemoveEmptyEntries))
            {
                int tab = line.IndexOf('\t');
                if (tab >= 0 && string.Equals(line.Substring(tab + 1).Trim(), expected,
                        StringComparison.Ordinal))
                    return localBranch;
            }

            var symbolic = Git(root, 60 * 60 * 1000, "ls-remote", "--symref", "origin", "HEAD");
            if (symbolic.Exit == 0)
            {
                foreach (string line in symbolic.Output.Split('\n',
                    StringSplitOptions.RemoveEmptyEntries))
                {
                    const string prefix = "ref: refs/heads/";
                    if (!line.StartsWith(prefix, StringComparison.Ordinal))
                        continue;
                    int tab = line.IndexOf('\t');
                    if (tab <= prefix.Length)
                        continue;
                    string branch = line.Substring(prefix.Length, tab - prefix.Length).Trim();
                    if (!string.IsNullOrWhiteSpace(branch))
                        return branch;
                }
            }
            throw new InvalidOperationException(
                "Could not determine which Repository branch to join.");
        }


        private static bool RemoteEquals(string a, string b) =>
            clean_remote(a).Equals(clean_remote(b),
                StringComparison.OrdinalIgnoreCase);

        private static string clean_remote(string value)
        {
            string result = (value ?? string.Empty).Trim().TrimEnd('/');
            if (result.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                result = result.Substring(0, result.Length - 4);
            return result;
        }

        private sealed record GitResult(int Exit, string Output, string Error);

        private static GitResult Git(string root, int timeoutMilliseconds,
            params string[] args)
        {
            using var process = GitProcess.Create(root);
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=false");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);

            var result = GitProcess.Run(process, timeoutMilliseconds,
                "Git executable is unavailable.", () => "Git operation timed out.");
            return new GitResult(result.Exit, result.Output.Trim(), result.Error);
        }
    }
}
