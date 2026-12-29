using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

internal static class IncomingFolders
{
    internal sealed record Incoming(string RemoteCommit, NativeAssetFolderPortableLayout.Layout Layout,
        NativeAssetFolderPortableLayout.Layout Baseline = null, string LocalCommit = null, string Branch = null,
        string LastAcceptedCommit = null);
    private const string FilePath = FolderSync.RelativePath;
    private const long MaxBytes = 8 * 1024 * 1024;

    internal static Incoming Read(string workspace, string expectedUpstream,
        string lastAcceptedRemoteCommit = null, string expectedRemote = null,
        string expectedHead = null, string expectedBranch = null)
    {
        if (string.IsNullOrWhiteSpace(workspace))
            throw new ArgumentException("A Collaboration workspace is required.", nameof(workspace));
        string root = Path.GetFullPath(workspace).TrimEnd(Path.DirectorySeparatorChar);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException(root);
        string gitRoot = Git(root, "rev-parse", "--show-toplevel").Trim();
        if (!string.Equals(root, Path.GetFullPath(gitRoot).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Select the Collaboration Git repository root.");
        string upstream = Git(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}").Trim();
        if (string.IsNullOrWhiteSpace(expectedUpstream) || expectedUpstream == "(not configured)" ||
            !string.Equals(upstream, expectedUpstream, StringComparison.Ordinal))
            throw new IOException("The incoming tracking branch changed. Refresh Collaboration first.");
        string commit = Git(root, "rev-parse", "--verify", upstream + "^{commit}").Trim();
        if (commit.Length != 40 && commit.Length != 64)
            throw new InvalidOperationException("Git returned an invalid commit identifier.");
        foreach (char c in commit)
            if (!Uri.IsHexDigit(c))
                throw new InvalidOperationException("Git returned an invalid commit identifier.");
        string head = Git(root, "rev-parse", "HEAD").Trim();
        string branch = Git(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim();
        if ((expectedRemote != null && expectedRemote != commit) || (expectedHead != null && expectedHead != head) ||
            (expectedBranch != null && expectedBranch != branch))
            throw new IOException("The incoming branch changed during review. Refresh and try again.");
        var layout = ReadLayoutAtCommit(root, commit);
        if (layout == null)
            return null;
        string baselineCommit = null;
        if (!string.IsNullOrWhiteSpace(lastAcceptedRemoteCommit))
        {
            if (IsCommitId(lastAcceptedRemoteCommit) &&
                run_git(root, out _, "merge-base", "--is-ancestor", lastAcceptedRemoteCommit, commit) == 0)
                baselineCommit = lastAcceptedRemoteCommit;
        }
        else if (run_git(root, out string common, "merge-base", head, commit) == 0)
        {
            string candidate = common.Trim();
            if (IsCommitId(candidate))
                baselineCommit = candidate;
        }
        NativeAssetFolderPortableLayout.Layout baseline = baselineCommit == null
            ? null : ReadLayoutAtCommit(root, baselineCommit);
        if (Git(root, "rev-parse", "HEAD").Trim() != head ||
            Git(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim() != branch ||
            Git(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}").Trim() != upstream ||
            Git(root, "rev-parse", "--verify", upstream + "^{commit}").Trim() != commit)
            throw new IOException("The incoming branch changed during review. Refresh and try again.");
        return new Incoming(commit, layout, baseline, head, branch, lastAcceptedRemoteCommit);
    }

    internal static bool fast_forward_folder(string workspace, string expectedUpstream,
        string expectedRemoteCommit, string expectedHead = null, string expectedBranch = null)
    {
        if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(expectedRemoteCommit))
            return false;
        string root = Path.GetFullPath(workspace).TrimEnd(Path.DirectorySeparatorChar);
        if (!Directory.Exists(root))
            return false;
        string gitRoot = Git(root, "rev-parse", "--show-toplevel").Trim();
        if (!string.Equals(root, Path.GetFullPath(gitRoot).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
            return false;
        string upstream = Git(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}").Trim();
        if (upstream != expectedUpstream || upstream == "(not configured)")
            return false;
        string remote = Git(root, "rev-parse", "--verify", upstream + "^{commit}").Trim();
        if (remote != expectedRemoteCommit)
            return false;
        string head = Git(root, "rev-parse", "HEAD").Trim();
        if (head == remote || (expectedHead != null && head != expectedHead))
            return false;
        if (run_git(root, out _, "merge-base", "--is-ancestor", head, remote) != 0)
            return false;
        string branch = Git(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim();
        if (string.IsNullOrWhiteSpace(branch) || (expectedBranch != null && branch != expectedBranch))
            return false;

        string gitDir = Git(root, "rev-parse", "--absolute-git-dir").Trim();
        if (new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD" }
            .Any(name => File.Exists(Path.Combine(gitDir, name))) ||
            new[] { "rebase-merge", "rebase-apply" }
            .Any(name => Directory.Exists(Path.Combine(gitDir, name))))
            return false;
        if (run_git(root, out _, "diff", "--cached", "--quiet", "--exit-code") != 0 ||
            !string.IsNullOrEmpty(Git(root, "ls-files", "-u")))
            return false;
        if (!string.IsNullOrEmpty(Git(root, "status", "--porcelain=v1", "--untracked-files=all",
            "--", FilePath)))
            return false;
        try
        {
            if (ReadLayoutAtCommit(root, remote) == null || !MatchesHeadLayout(root, head))
                return false;
        }
        catch (Exception ex) when (ex is IOException or FormatException or InvalidOperationException)
        {
            return false;
        }

        string countText = Git(root, "rev-list", "--count", head + ".." + remote).Trim();
        if (!int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture,
                out int commitCount) || commitCount is < 1 or > 16)
            return false;
        string[] commits = Git(root, "rev-list", "--reverse", head + ".." + remote)
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (commits.Length != commitCount)
            return false;
        foreach (string commit in commits)
        {
            string[] parents = Git(root, "rev-list", "--parents", "-n", "1", commit)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parents.Length != 2)
                return false;
            string changed = Git(root, "diff-tree", "--no-commit-id", "-r", "--name-only",
                "--no-renames", "-z", commit);
            string[] paths = changed.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (paths.Length != 1 || !string.Equals(paths[0], FilePath, StringComparison.Ordinal))
                return false;
        }
        if (Git(root, "rev-parse", "HEAD").Trim() != head ||
            Git(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim() != branch ||
            Git(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}").Trim() != upstream ||
            Git(root, "rev-parse", "--verify", upstream + "^{commit}").Trim() != remote)
            return false;

        if (!string.IsNullOrEmpty(Git(root, "status", "--porcelain=v1", "--untracked-files=all",
            "--", FilePath)) || !MatchesHeadLayout(root, head))
            return false;
        if (run_git(root, out _, "merge", "--ff-only", "--no-edit", "--no-stat", remote) != 0)
            return false;
        return Git(root, "rev-parse", "HEAD").Trim() == remote;
    }

    private static string ReadRegularBlob(string root, string commit)
    {
        string entry = Git(root, "ls-tree", "-z", commit, "--", FilePath);
        if (entry.Length == 0)
            return null;
        if (entry.StartsWith("120000 blob ", StringComparison.Ordinal))
            throw new IOException("The folder-layout workspace path is a link.");
        const int prefixLength = 12;
        string suffix = "\t" + FilePath + "\0";
        if ((!entry.StartsWith("100644 blob ", StringComparison.Ordinal) &&
             !entry.StartsWith("100755 blob ", StringComparison.Ordinal)) ||
            !entry.EndsWith(suffix, StringComparison.Ordinal))
            throw new FormatException("Unsupported native folder layout version.");
        string blob = entry.Substring(prefixLength, entry.Length - prefixLength - suffix.Length);
        if (!IsCommitId(blob))
            throw new InvalidOperationException("Git returned an invalid commit identifier.");
        return blob;
    }

    private static NativeAssetFolderPortableLayout.Layout ReadLayoutAtCommit(string root, string commit)
    {
        string blob = ReadRegularBlob(root, commit);
        if (blob == null)
            return null;
        string sizeText = Git(root, "cat-file", "-s", blob).Trim();
        if (!long.TryParse(sizeText, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes) ||
            bytes <= 0 || bytes > MaxBytes)
            throw new InvalidOperationException("Incoming folder layout is empty or too large.");
        return NativeAssetFolderPortableLayout.Parse(Git(root, "cat-file", "blob", blob));
    }

    private static bool MatchesHeadLayout(string root, string head)
    {
        string path = FolderSync.GetPath(root);
        string blob = ReadRegularBlob(root, head);
        string indexEntry = Git(root, "ls-files", "-v", "-z", "--", FilePath);
        if (blob == null)
            return indexEntry.Length == 0 && !File.Exists(path) && !Directory.Exists(path);
        if (!string.Equals(indexEntry, "H " + FilePath + "\0", StringComparison.Ordinal) ||
            !File.Exists(path) || new FileInfo(path).Length > MaxBytes)
            return false;
        string actual = Git(root, "hash-object", "--no-filters", "--", FilePath).Trim();
        return string.Equals(blob, actual, StringComparison.Ordinal);
    }

    private static bool IsCommitId(string id) =>
        (id?.Length == 40 || id?.Length == 64) && id.All(Uri.IsHexDigit);

    private static string Git(string root, params string[] args)
    {
        int code = run_git(root, out var output, args);
        if (code != 0)
            throw new IOException("Could not read the incoming folder layout from Git (exit " + code + ").");
        return output;
    }

    private static int run_git(string root, out string output, params string[] args)
    {
        using var process = UndertaleModTool.Collaboration.GitProcess.Create(root);
        process.StartInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
        process.StartInfo.Environment["GIT_PAGER"] = "cat";
        process.StartInfo.ArgumentList.Add("-c");
        process.StartInfo.ArgumentList.Add("core.quotepath=false");
        foreach (string arg in args)
            process.StartInfo.ArgumentList.Add(arg);
        if (!process.Start())
            throw new IOException("Git could not start.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                error_log.Report(nameof(IncomingFolders) + ": ", ex);
            }
            throw new TimeoutException("Git timed out while reading the incoming folder layout.");
        }
        Task.WaitAll(stdout, stderr);
        output = stdout.Result;
        return process.ExitCode;
    }
}
