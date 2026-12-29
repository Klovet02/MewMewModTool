using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System;

namespace UndertaleModTool.Collaboration
{
    internal static partial class IncomingRename
    {
        internal sealed record Change(string Path, bool Deleted);
        internal sealed record Plan(string Root, string UpstreamRef, string Head,
            string Remote, string Manifest, string? PreviousManifest,
            Change[] Changes, string[] DeletedScripts);

        internal static (string Manifest, string? Previous) ReadJournals(
            string root, string upstreamRef, string expectedUpstreamRevision)
        {
            if (string.IsNullOrWhiteSpace(root) ||
                string.IsNullOrWhiteSpace(upstreamRef) ||
                string.IsNullOrWhiteSpace(expectedUpstreamRevision))
                throw new InvalidDataException();
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            string remote = Git(root, "rev-parse", "--verify",
                upstreamRef + "^{commit}").Trim();
            if (remote != expectedUpstreamRevision)
                throw new InvalidDataException();
            string manifest = ReadBlob(root, remote,
                RenameJournal.Path) ?? throw new InvalidDataException();
            string? previous = ReadBlob(root, Git(root, "rev-parse", "HEAD").Trim(),
                RenameJournal.Path);
            return (manifest, previous);
        }

        internal static IReadOnlyDictionary<string, string> ReadGml(Plan plan,
            IReadOnlyDictionary<int, string[]> rootPaths)
        {
            ArgumentNullException.ThrowIfNull(plan);
            ArgumentNullException.ThrowIfNull(rootPaths);
            ValidateRevision(plan);
            var history = RenameJournal.Parse(plan.Manifest);
            int previousCount = plan.PreviousManifest == null ? 0 :
                RenameJournal.Parse(plan.PreviousManifest).Length;
            var selected = plan.Changes.Where(change => !change.Deleted)
                .Select(change => change.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (int codeIndex in history.Skip(previousCount)
                .SelectMany(transaction => transaction.Roots)
                .Select(root => root.CodeIndex).Distinct())
            {
                if (!rootPaths.TryGetValue(codeIndex, out string[]? paths) || paths == null)
                    throw new InvalidDataException();
                foreach (string path in paths)
                {
                    if (!selected.Contains(path) || !path.EndsWith(".gml",
                            StringComparison.OrdinalIgnoreCase) ||
                        !SafePath(path) || result.ContainsKey(path))
                        throw new InvalidDataException();
                    string source = ReadBlob(plan.Root, plan.Remote, path)
                        ?? throw new InvalidDataException();
                    if (Encoding.UTF8.GetByteCount(source) > 4 * 1024 * 1024)
                        throw new InvalidDataException();
                    result.Add(path, source);
                }
            }
            if (result.Count == 0)
                throw new InvalidDataException();
            ValidateRevision(plan);
            return result;
        }

        internal static Plan Prepare(string root, string upstreamRef,
            string expectedUpstreamRevision, IReadOnlyCollection<string> selectedPaths,
            IReadOnlyDictionary<int, string[]> validatedRootPaths)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(upstreamRef) ||
                string.IsNullOrWhiteSpace(expectedUpstreamRevision) ||
                selectedPaths == null || selectedPaths.Count == 0 ||
                selectedPaths.Count > 200 || validatedRootPaths == null)
                throw new InvalidDataException();

            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            if (!string.Equals(root, Path.GetFullPath(Git(root, "rev-parse", "--show-toplevel").Trim())
                    .TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
                !Git(root, "symbolic-ref", "--quiet", "HEAD").Trim()
                    .StartsWith("refs/heads/", StringComparison.Ordinal))
                throw new InvalidDataException();

            string head = Git(root, "rev-parse", "HEAD").Trim();
            string remote = Git(root, "rev-parse", "--verify", upstreamRef + "^{commit}").Trim();
            if (!string.Equals(remote, expectedUpstreamRevision, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            string baseRevision = Git(root, "merge-base", head, remote).Trim();
            if (baseRevision.Length != 40 ||
                GitCode(root, "diff", "--cached", "--quiet", "--exit-code") != 0 ||
                !string.IsNullOrEmpty(Git(root, "ls-files", "-u")))
                throw new InvalidDataException();
            string gitDir = Git(root, "rev-parse", "--absolute-git-dir").Trim();
            if (new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD" }
                    .Any(part => File.Exists(Path.Combine(gitDir, part))) ||
                new[] { "rebase-merge", "rebase-apply" }
                    .Any(part => Directory.Exists(Path.Combine(gitDir, part))))
                throw new InvalidDataException();

            string manifest = ReadBlob(root, remote,
                RenameJournal.Path) ?? throw new InvalidDataException();
            string? previous = ReadBlob(root, head, RenameJournal.Path);
            var transactions = RenameJournal.Parse(manifest);
            var old = previous == null
                ? Array.Empty<RenameJournal.Transaction>()
                : RenameJournal.Parse(previous);
            if (transactions.Length <= old.Length ||
                old.Where((transaction, i) => transaction.Id != transactions[i].Id).Any())
                throw new InvalidDataException();

            var all = ReadDiff(root, head, remote);
            var available = all.Select(change =>
                new RenameSelection.Change(change.Path, change.Deleted)).ToArray();
            string[] chosen = selectedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (chosen.Length != selectedPaths.Count ||
                !chosen.Contains(RenameJournal.Path,
                    StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException();
            var resolved = RenameSelection.Expand(manifest, previous,
                available, chosen, validatedRootPaths);
            if (!resolved.ContainsTransaction)
                throw new InvalidDataException();
            if (chosen.Length == 1 &&
                string.Equals(chosen[0], RenameJournal.Path,
                    StringComparison.OrdinalIgnoreCase))
                chosen = resolved.Dependencies;
            if (!new HashSet<string>(chosen, StringComparer.OrdinalIgnoreCase)
                    .SetEquals(resolved.Dependencies))
                throw new InvalidDataException();

            var chosenSet = new HashSet<string>(chosen, StringComparer.OrdinalIgnoreCase);
            Change[] changes = all.Where(change => chosenSet.Contains(change.Path)).ToArray();
            if (changes.Length != chosen.Length)
                throw new InvalidDataException();

            var oldScripts = transactions.Skip(old.Length).SelectMany(t => t.Renames)
                .Select(s => s.From).ToHashSet(StringComparer.Ordinal);
            var currentScripts = transactions.Skip(old.Length).SelectMany(t => t.Renames)
                .Select(s => s.To).ToHashSet(StringComparer.Ordinal);
            string[] deleted = changes.Where(change => change.Deleted)
                .Select(change => change.Path).ToArray();
            foreach (string path in deleted)
            {
                string? name = DeletedScriptName(path);
                if (name == null || !oldScripts.Contains(name) || currentScripts.Contains(name))
                    throw new InvalidDataException();
            }
            foreach (var change in changes)
            {
                if (!SafePath(change.Path))
                    throw new InvalidDataException();
                string absolute = baseline_check.SafePath(root, change.Path);
                if (Directory.Exists(absolute) ||
                    (File.Exists(absolute) && (File.GetAttributes(absolute) & FileAttributes.ReparsePoint) != 0) ||
                    !string.IsNullOrEmpty(Git(root, "status", "--porcelain=v1",
                        "--untracked-files=all", "--", Literal(change.Path))))
                    throw new InvalidDataException();
                if (change.Deleted)
                {
                    if (!File.Exists(absolute) || ReadBlob(root, head, change.Path) == null ||
                        ReadBlob(root, remote, change.Path) != null)
                        throw new InvalidDataException();
                }
                else if (ReadBlob(root, remote, change.Path) == null)
                    throw new InvalidDataException();
                if (change.Deleted && ReadBlob(root, baseRevision, change.Path) == null)
                    throw new InvalidDataException();
                if (!string.Equals(ReadBlob(root, baseRevision, change.Path),
                        ReadBlob(root, head, change.Path), StringComparison.Ordinal) &&
                    !string.Equals(ReadBlob(root, head, change.Path),
                        ReadBlob(root, remote, change.Path), StringComparison.Ordinal))
                    throw new InvalidDataException();
            }
            foreach (var change in changes.Where(change => !change.Deleted))
            {
                string mode = Git(root, "ls-tree", remote, "--", Literal(change.Path));
                if (!mode.StartsWith("100644 blob ", StringComparison.Ordinal))
                    throw new InvalidDataException();
            }
            return new Plan(root, upstreamRef, head, remote, manifest, previous,
                changes, deleted);
        }

        internal static StagedAcceptance Stage(Plan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            ValidateRevision(plan);
            var staged = new StagedAcceptance(plan);
            try
            {
                staged.Apply();
                return staged;
            }
            catch
            {
                staged.Dispose();
                throw;
            }
        }

        internal sealed class StagedAcceptance : IDisposable
        {
            private readonly Plan plan;
            private bool committed;
            private bool disposed;
            private bool mutationsStarted;
            internal StagedAcceptance(Plan plan) => this.plan = plan;

            internal void Apply()
            {
                ValidateRevision(plan);
                if (GitCode(plan.Root, "diff", "--cached", "--quiet", "--exit-code") != 0 ||
                    !string.IsNullOrEmpty(Git(plan.Root, "ls-files", "-u")))
                    throw new InvalidDataException();
                foreach (Change change in plan.Changes)
                {
                    baseline_check.SafePath(plan.Root, change.Path);
                    if (!string.IsNullOrEmpty(Git(plan.Root, "status", "--porcelain=v1",
                        "--untracked-files=all", "--", Literal(change.Path))))
                        throw new InvalidDataException();
                }
                mutationsStarted = true;
                string[] present = plan.Changes.Where(change => !change.Deleted)
                    .Select(change => Literal(change.Path)).ToArray();
                if (present.Length > 0)
                    Git(plan.Root, new[] { "restore", "--source=" + plan.Remote,
                        "--worktree", "--" }.Concat(present).ToArray());
                foreach (Change change in plan.Changes.Where(change => change.Deleted))
                {
                    string path = baseline_check.SafePath(plan.Root, change.Path);
                    if (!File.Exists(path) ||
                        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException();
                    File.Delete(path);
                }
                Git(plan.Root, new[] { "add", "-A", "--" }.Concat(
                    plan.Changes.Select(change => Literal(change.Path))).ToArray());
                string[] stagedPaths = Git(plan.Root, "diff", "--cached", "--name-only",
                    "-z", "--no-renames").Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (!new HashSet<string>(stagedPaths, StringComparer.Ordinal)
                    .SetEquals(plan.Changes.Select(change => change.Path)))
                    throw new InvalidDataException();
                ValidateRevision(plan);
            }

            internal void Commit()
            {
                if (committed || disposed || !mutationsStarted)
                    throw new InvalidDataException();
                ValidateRevision(plan);
                string[] paths = plan.Changes.Select(change => Literal(change.Path)).ToArray();
                string[] stagedPaths = Git(plan.Root, "diff", "--cached", "--name-only",
                    "-z", "--no-renames").Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (!new HashSet<string>(stagedPaths, StringComparer.Ordinal)
                    .SetEquals(plan.Changes.Select(change => change.Path)) ||
                    GitCode(plan.Root, new[] { "diff", "--cached", "--quiet", plan.Remote, "--" }
                        .Concat(paths).ToArray()) != 0)
                    throw new InvalidDataException();
                try
                {
                    Git(plan.Root, "-c", "user.name=MewMewModTool",
                        "-c", "user.email=collaboration@local.invalid", "commit",
                        "-m", "Apply incoming resources (" + plan.Changes.Length + ")");
                    committed = true;
                }
                catch (Exception failure)
                {
                    string currentHead = Git(plan.Root, "rev-parse", "HEAD").Trim();
                    if (currentHead != plan.Head)
                    {
                        committed = true;
                        throw new AggregateException(failure);
                    }
                    throw;
                }
            }

            public void Dispose()
            {
                if (disposed)
                    return;
                disposed = true;
                if (committed || !mutationsStarted)
                    return;
                var errors = new List<Exception>();
                void Run(params string[] args)
                {
                    try
                    {
                        Git(plan.Root, args);
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
                string[] paths = plan.Changes.Select(change => Literal(change.Path)).ToArray();
                Run(new[] { "reset", "--quiet", plan.Head, "--" }.Concat(paths).ToArray());
                string[] tracked = plan.Changes.Where(change =>
                    ReadBlob(plan.Root, plan.Head, change.Path) != null)
                    .Select(change => Literal(change.Path)).ToArray();
                if (tracked.Length > 0)
                    Run(new[] { "restore", "--source=" + plan.Head,
                        "--worktree", "--" }.Concat(tracked).ToArray());
                foreach (Change change in plan.Changes.Except(plan.Changes.Where(c =>
                    ReadBlob(plan.Root, plan.Head, c.Path) != null)))
                {
                    try
                    {
                        string path = baseline_check.SafePath(plan.Root, change.Path);
                        if (File.Exists(path))
                            File.Delete(path);
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
                if (errors.Count > 0)
                    throw new AggregateException(errors);
            }
        }

        private static void ValidateRevision(Plan plan)
        {
            if (Git(plan.Root, "rev-parse", "HEAD").Trim() != plan.Head ||
                Git(plan.Root, "rev-parse", "--verify",
                    plan.UpstreamRef + "^{commit}").Trim() != plan.Remote)
                throw new InvalidDataException();
        }

        private static Change[] ReadDiff(string root, string head, string remote)
        {
            string[] fields = Git(root, "diff", "--name-status", "-z",
                "--no-renames", head, remote, "--")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0 || fields.Length % 2 != 0 || fields.Length > 400)
                throw new InvalidDataException();
            var changes = new List<Change>();
            for (int i = 0; i < fields.Length; i += 2)
            {
                string status = fields[i];
                if (status is not ("M" or "A" or "D") || !SafePath(fields[i + 1]))
                    throw new InvalidDataException();
                changes.Add(new Change(fields[i + 1], status == "D"));
            }
            return changes.ToArray();
        }

        private static string? DeletedScriptName(string path)
        {
            string[] parts = path.Split('/');
            if (parts.Length != 3 || parts[0] != "scripts" ||
                !(parts[2] == parts[1] + ".yy" ||
                  parts[2] == parts[1] + ".gml"))
                return null;
            return parts[1];
        }

        private static bool SafePath(string path) =>
            !string.IsNullOrWhiteSpace(path) &&
            ProjectState.IsReviewablePath(path) &&
            !Path.IsPathRooted(path) && !path.Contains('\\') &&
            !path.Contains(':') &&
            path.Split('/').All(part => part.Length > 0 && part != "." && part != "..");

        private static string Literal(string path) => ":(literal)" + path;

        private static string? ReadBlob(string root, string revision, string path)
        {
            string status = Git(root, new[] { "rev-parse", "--verify", revision + ":" + path },
                allowFailure: true);
            if (string.IsNullOrWhiteSpace(status))
                return null;
            return Git(root, "show", revision + ":" + path);
        }

        private static int GitCode(string root, params string[] args) =>
            RunGit(root, args).Exit;

        private static string Git(string root, params string[] args) => Git(root, args, false);
        private static string Git(string root, string[] args, bool allowFailure)
        {
            var result = RunGit(root, args);
            if (result.Exit != 0)
            {
                if (allowFailure)
                    return string.Empty;
                throw new IOException("Git " + args[0] + " failed: " + result.Error);
            }
            return result.Output;
        }

        private static GitProcess.Result RunGit(string root, string[] args)
        {
            using var process = Process(root, args);
            if (!process.Start())
                throw new IOException();
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                throw new TimeoutException();
            }
            Task.WaitAll(output, error);
            return new GitProcess.Result(process.ExitCode, output.Result, error.Result.Trim());
        }

        private static Process Process(string root, IEnumerable<string> args)
        {
            var process = GitProcess.Create(root);
            process.StartInfo.StandardOutputEncoding = new UTF8Encoding(false, true);
            process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=false");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);
            return process;
        }
    }
}
