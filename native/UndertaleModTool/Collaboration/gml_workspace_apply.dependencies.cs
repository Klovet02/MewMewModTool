using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModLib.Util;

namespace UndertaleModTool.Collaboration
{
    internal static partial class GmlWorkspaceApply
    {
        private static string[] NewObjectNames(UndertaleData data, IEnumerable<string> selectedPaths) =>
            selectedPaths
                .Select(path => CollaborationNewGmlImport.ObjectNameForPath(path) ??
                    CollaborationNewGmlImport.ObjectNameForMetadataPath(path))
                .Where(name => name != null && data.GameObjects.ByName(name) == null)
                .Distinct(StringComparer.Ordinal).ToArray();

        internal static string[] ExpandIncomingNewObjectEvents(UndertaleData data,
            string root, string upstreamRef, IReadOnlyList<string> selectedPaths,
            bool includeUnselectedScripts = true)
        {
            if (data == null || selectedPaths == null)
                throw new InvalidOperationException("Open a WIN and select incoming code first.");
            var paths = new HashSet<string>(selectedPaths, StringComparer.OrdinalIgnoreCase);
            string[] newObjects = NewObjectNames(data, selectedPaths);
            string commit = git_commit(root, upstreamRef);
            string commonBase = RunGitText(root, "merge-base", "HEAD", commit).Trim();
            if (string.IsNullOrWhiteSpace(commonBase))
                throw new InvalidOperationException("Incoming has no Git common base.");

            if (includeUnselectedScripts)
            {
                string additions = RunGitText(root, "diff", "--name-only",
                    "--diff-filter=A", "-z", commonBase, commit, "--", "scripts/");
                var mappedPaths = string.IsNullOrEmpty(additions) ? null :
                    new HashSet<string>(IncomingInventory.Enumerate(data)
                        .Select(entry => entry.RelativePath), StringComparer.OrdinalIgnoreCase);
                foreach (string path in additions.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!path.StartsWith("scripts/", StringComparison.Ordinal) ||
                        !path.EndsWith(".gml", StringComparison.OrdinalIgnoreCase) ||
                        !SafeCodePath(path))
                        continue;
                    string[] pieces = path.Split('/');
                    if (pieces.Length != 3)
                        continue;
                    string name = pieces[1];
                    if (!mappedPaths.Contains(path) &&
                        !IncomingInventory.HasScript(data, name, mappedPaths))
                        paths.Add(path);
                }
            }

            foreach (string name in newObjects)
            {
                string escaped = GmlExport.EscapeSegment(name);
                string prefix = "objects/" + escaped + "/";
                string listing = RunGitText(root, "ls-tree", "-r", "--name-only",
                    "-z", commit, "--", prefix);
                foreach (string path in listing.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (path.StartsWith(prefix, StringComparison.Ordinal) && SafeCodePath(path))
                        paths.Add(path);
                }
            }
            if (paths.Any(ProjectState.is_script_path))
            {
                var entries = IncomingInventory.ByPath(data);
                var scriptPaths = paths.Where(ProjectState.is_script_path)
                    .Select(path => Path.ChangeExtension(path, ".gml")).ToHashSet(StringComparer.Ordinal);
                var roots = scriptPaths.Where(entries.ContainsKey).Select(path => entries[path].Code).ToHashSet();
                foreach (var entry in entries.Values)
                    if (roots.Contains(entry.Code) && ProjectState.is_script_path(entry.RelativePath))
                        scriptPaths.Add(entry.RelativePath);
                var candidates = scriptPaths.SelectMany(path => new[] { path, Path.ChangeExtension(path, ".yy") })
                    .Distinct(StringComparer.Ordinal).ToArray();
                var before = CollaborationIncomingAcceptance.ReadTree(root, "HEAD", candidates);
                var after = CollaborationIncomingAcceptance.ReadTree(root, commit, candidates);
                foreach (string path in candidates)
                {
                    before.TryGetValue(path, out var previous);
                    after.TryGetValue(path, out var incoming);
                    if (previous?.Blob != incoming?.Blob)
                        paths.Add(path);
                }
            }

            string[] definitions = paths.Where(SafeCodePath)
                .Select(path =>
                {
                    string[] parts = path.Split('/');
                    return parts[0] + "/" + parts[1] + "/" + parts[1] + ".yy";
                }).Distinct(StringComparer.Ordinal).ToArray();
            var remoteDefinitions = CollaborationIncomingAcceptance.ReadTree(root, commit, definitions);
            var localDefinitions = CollaborationIncomingAcceptance.ReadTree(root, "HEAD", definitions);
            foreach (string path in definitions)
                if (remoteDefinitions.TryGetValue(path, out var remoteDefinition) &&
                    (!localDefinitions.TryGetValue(path, out var localDefinition) ||
                        !string.Equals(localDefinition.Blob, remoteDefinition.Blob, StringComparison.OrdinalIgnoreCase)))
                    paths.Add(path);
            return paths.OrderBy(p => p, StringComparer.Ordinal).ToArray();
        }

        internal static string[] MissingIncomingObjectDefinitions(UndertaleData data,
            string root, string upstreamRef, IReadOnlyList<string> selectedPaths)
        {
            string[] names = NewObjectNames(data, selectedPaths);
            if (names.Length == 0)
                return Array.Empty<string>();
            string commit = git_commit(root, upstreamRef);
            string[] metadata = names.Select(name =>
            {
                string segment = GmlExport.EscapeSegment(name);
                return "objects/" + segment + "/" + segment + ".yy";
            }).ToArray();
            var found = CollaborationIncomingAcceptance.ReadTree(root, commit, metadata).Keys
                .ToHashSet(StringComparer.Ordinal);
            return names.Where((name, index) => !found.Contains(metadata[index]))
                .OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        private static void reject_fn_dep(UndertaleData data,
            string root, string commit, IReadOnlyList<string> selectedPaths)
        {
            try
            {
                reject_fn_dep_core(data, root, commit, selectedPaths);
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or DecoderFallbackException)
            {
                throw new InvalidOperationException(
                    "The incoming function renames do not match this data file. No changes were applied.", ex);
            }
        }

        private static void reject_fn_dep_core(UndertaleData data,
            string root, string commit, IReadOnlyList<string> selectedPaths)
        {
            string path = RenameJournal.Path;
            string diff = RunGitText(root, "diff", "--name-only", "--no-renames",
                "-z", "HEAD..." + commit, "--", path);
            if (!diff.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Contains(path, StringComparer.Ordinal))
                return;
            var remoteJournal = CollaborationIncomingAcceptance.ReadTree(root, commit, new[] { path });
            if (!remoteJournal.TryGetValue(path, out var journalEntry) || journalEntry.Type != "blob" || journalEntry.Mode != "100644")
                throw new InvalidDataException();
            string spec = commit + ":" + path;
            if (RunGitText(root, "cat-file", "-t", spec).Trim() != "blob")
                throw new InvalidOperationException(
                    "The incoming function renames do not match this data file. No changes were applied.");
            string length = RunGitText(root, "cat-file", "-s", spec).Trim();
            if (!int.TryParse(length, out int size) || size < 1 ||
                size > RenameJournal.MaxBytes)
                throw new InvalidOperationException(
                    "The incoming function renames do not match this data file. No changes were applied.");
            string json = new UTF8Encoding(false, true).GetString(RunGitBlob(root, spec, size));
            string? previousJson = null;
            if (RunGitText(root, "ls-tree", "-r", "--name-only", "-z", "HEAD",
                "--", path).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Contains(path, StringComparer.Ordinal))
            {
                var localJournal = CollaborationIncomingAcceptance.ReadTree(root, "HEAD", new[] { path });
                if (!localJournal.TryGetValue(path, out var previousEntry) || previousEntry.Type != "blob" || previousEntry.Mode != "100644")
                    throw new InvalidDataException();
                string previousSpec = "HEAD:" + path;
                string previousLength = RunGitText(root, "cat-file", "-s", previousSpec).Trim();
                if (!int.TryParse(previousLength, out int previousSize) || previousSize < 1 ||
                    previousSize > RenameJournal.MaxBytes)
                    throw new InvalidOperationException(
                        "The incoming function renames do not match this data file. No changes were applied.");
                previousJson = new UTF8Encoding(false, true).GetString(
                    RunGitBlob(root, previousSpec, previousSize));
            }
            string[] affected = RunGitText(root, "diff", "--name-only", "--no-renames",
                "-z", "HEAD..." + commit, "--", "scripts/", "objects/", path)
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var deleted = new HashSet<string>(RunGitText(root, "diff", "--name-only",
                "--no-renames", "--diff-filter=D", "-z", "HEAD..." + commit,
                "--", "scripts/", "objects/")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries),
                StringComparer.OrdinalIgnoreCase);
            try
            {
                var available = affected.Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(changed => new RenameSelection.Change(
                        changed, deleted.Contains(changed))).ToArray();
                var resolution = RenameSelection.Expand(json,
                    previousJson, available, selectedPaths,
                    FunctionRename.make_map(data));
                if (resolution.ContainsTransaction)
                    throw new InvalidDataException();
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidOperationException(
                    "The incoming function renames do not match this data file. No changes were applied.", ex);
            }
        }

        private static string ReadObjectMetadata(string root, string eventPath,
            Func<string, string> readResource)
        {
            string owner = CollaborationNewGmlImport.ObjectNameForPath(eventPath);
            if (string.IsNullOrEmpty(owner))
                throw new InvalidOperationException("Not a GameMaker object event: " + eventPath);
            string name = GmlExport.EscapeSegment(owner);
            return readResource("objects/" + name + "/" + name + ".yy");
        }

        private static string ReadGitResource(string root, string relativePath,
            IReadOnlyDictionary<string, CollaborationIncomingAcceptance.TreeEntry> tree)
        {
            if (!ProjectState.IsReviewablePath(relativePath) ||
                !relativePath.EndsWith(".yy", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unsafe incoming object metadata: " + relativePath);
            if (!tree.TryGetValue(relativePath, out var entry))
                return null;
            if (entry.Type != "blob" || entry.Mode != "100644")
                throw new InvalidOperationException("Incoming object metadata is not a file: " + relativePath);
            if (!int.TryParse(entry.Size, out int size) || size < 0 || size > 1024 * 1024)
                throw new InvalidOperationException("Incoming object metadata exceeds 1 MiB: " + relativePath);
            return new UTF8Encoding(false, true).GetString(RunGitBlob(root, entry.Blob, size));
        }

        internal static string ReadWorkspaceSource(string root, string relativePath)
        {
            string path = baseline_check.SafePath(root, relativePath);
            if (!File.Exists(path))
                throw new InvalidOperationException("Workspace source is missing or unsafe: " + relativePath);
            var info = new FileInfo(path);
            if (info.Length > 4 * 1024 * 1024)
                throw new InvalidOperationException("GML file exceeds the 4 MiB resource limit: " + relativePath);
            return File.ReadAllText(path, new UTF8Encoding(false, true));
        }

        private static string git_commit(string root, string reference)
        {
            var result = RunGitText(root, "rev-parse", "--verify", "--end-of-options", reference + "^{commit}");
            string commit = result.Trim();
            if (commit.Length < 40 || commit.Any(c => !Uri.IsHexDigit(c)))
                throw new InvalidOperationException("Could not resolve the incoming Repository revision.");
            return commit;
        }

        internal static string ReadGitSource(string root, string commit, string relativePath,
            IReadOnlyDictionary<string, CollaborationIncomingAcceptance.TreeEntry> tree = null)
        {
            if (!SafeCodePath(relativePath))
                throw new InvalidOperationException("Unsafe incoming GML path: " + relativePath);
            tree ??= CollaborationIncomingAcceptance.ReadTree(root, commit,
                new[] { relativePath }, includeSize: true);
            if (!tree.TryGetValue(relativePath, out var entry) || entry.Type != "blob" || entry.Mode != "100644")
                throw new InvalidOperationException("Incoming GML is not a file: " + relativePath);
            if (!int.TryParse(entry.Size, out int size) || size < 0 || size > 4 * 1024 * 1024)
                throw new InvalidOperationException("Incoming GML exceeds the 4 MiB resource limit: " + relativePath);

            byte[] bytes = RunGitBlob(root, entry.Blob, size);
            return new UTF8Encoding(false, true).GetString(bytes);
        }

        private static string RunGitText(string root, params string[] args)
        {
            using var process = CreateGitProcess(root, args);
            var result = GitProcess.Run(process, 30000, "Git executable unavailable.",
                () => "Git operation timed out while reading Incoming.");
            if (result.Exit != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error)
                    ? "Git " + args[0] + " failed while reading Incoming."
                    : result.Error);
            return result.Output;
        }

        private static byte[] RunGitBlob(string root, string objectName, int expectedSize)
        {
            using var process = CreateGitProcess(root, new[] { "cat-file", "blob", objectName });
            if (!process.Start())
                throw new InvalidOperationException("Git executable unavailable.");
            using var output = new MemoryStream(expectedSize);
            Task copy = process.StandardOutput.BaseStream.CopyToAsync(output);
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                throw new TimeoutException("Git operation timed out while reading incoming GML.");
            }
            Task.WaitAll(copy, stderr);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr.Result)
                    ? "Git cat-file failed while reading incoming GML."
                    : stderr.Result.Trim());
            if (output.Length != expectedSize)
                throw new InvalidOperationException("Incoming GML changed while it was being read.");
            return output.ToArray();
        }

        private static Process CreateGitProcess(string root, IEnumerable<string> args)
        {
            var process = GitProcess.Create(root);
            process.StartInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            process.StartInfo.ArgumentList.Add("--literal-pathspecs");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=false");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);
            return process;
        }

        private static bool SafeCodePath(string path) =>
            !string.IsNullOrWhiteSpace(path) &&
            ProjectState.IsReviewablePath(path) &&
            path.EndsWith(".gml", StringComparison.OrdinalIgnoreCase) &&
            (path.StartsWith("scripts/", StringComparison.Ordinal) ||
             path.StartsWith("objects/", StringComparison.Ordinal));
    }
}
