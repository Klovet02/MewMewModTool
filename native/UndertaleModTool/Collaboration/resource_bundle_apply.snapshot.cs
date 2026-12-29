using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool.Collaboration
{
    internal static partial class BridgeResourceBundleApply
    {
        private const long MaxFileBytes = 128L * 1024 * 1024;
        private const long MaxApplyBytes = 512L * 1024 * 1024;

        private static string Prepare(MainWindow main, string root,
            IReadOnlyList<string> selectedPaths, out UndertaleData data)
        {
            if (main == null)
                throw new ArgumentNullException(nameof(main));
            if (selectedPaths == null || selectedPaths.Count == 0)
                throw new InvalidOperationException("Select one or more Sprite, Sound, or Shader files first.");
            data = main.Data;
            if (data == null || !main.Dispatcher.CheckAccess() || !PrivateConfiguration.PrivateMode ||
                !main.CanSave || !main.CanSafelySave || data.ToolInfo.rollback_failed ||
                data.UnsupportedBytecodeVersion || main.Project != null || WinEditorSafety.has_pending_changes(main))
                throw new InvalidOperationException("Open a WIN file before applying Collaboration resources.");
            root = WinTracking.ValidateWorkspace(root);
            check_owner(main, root, data);
            return root;
        }

        private static ResourceId[] GetSelectedResources(IEnumerable<string> selectedPaths)
        {
            var byKey = new Dictionary<string, ResourceId>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in selectedPaths)
            {
                if (!get_bundle_res(path, out var resource))
                    throw new InvalidOperationException(
                        "Resource Apply supports Sprite, Sound, and Shader project files only: " + path);
                string key = resource.Kind + ":" + resource.Name;
                byKey[key] = resource;
            }
            return byKey.Values.OrderBy(x => x.Kind).ThenBy(x => x.Name, StringComparer.Ordinal).ToArray();
        }

        private static List<Snapshot> SnapshotWorkspaceResources(string root,
            IReadOnlyList<ResourceId> resources, string scratch)
        {
            var output = new List<Snapshot>();
            long total = 0;
            foreach (ResourceId resource in resources)
            {
                string sourceDir = baseline_check.SafePath(root, resource.Prefix.TrimEnd('/'));
                if (!Directory.Exists(sourceDir))
                    throw new InvalidOperationException(resource.Label + " was deleted from the workspace. Resource deletion is not supported.");
                var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string destinationRoot = scratch == null ? null : Path.Combine(scratch, output.Count.ToString("D3"));
                var directories = new Stack<string>();
                directories.Push(sourceDir);
                while (directories.Count != 0)
                {
                    foreach (string entry in Directory.EnumerateFileSystemEntries(directories.Pop()))
                    {
                        if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidOperationException("Symlink/reparse file in " + resource.Label + ".");
                        if (Directory.Exists(entry))
                        {
                            directories.Push(entry);
                            continue;
                        }
                        string relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                        string source = baseline_check.SafePath(root, relative);
                        if (!ProjectState.IsReviewablePath(relative) || hashes.ContainsKey(relative))
                            throw new InvalidDataException(relative);
                        var info = new FileInfo(source);
                        if (info.Length > MaxFileBytes)
                            throw new InvalidOperationException(resource.Label + " contains a file over 128 MiB.");
                        total += info.Length;
                        if (total > MaxApplyBytes)
                            throw new InvalidOperationException("Selected resources exceed the 512 MiB apply limit.");
                        string hash = HashFile(source);
                        if (destinationRoot != null)
                        {
                            string dest = baseline_check.SafePath(destinationRoot, relative);
                            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                            File.Copy(source, dest, false);
                            if (HashFile(dest) != hash || HashFile(source) != hash)
                                throw new InvalidOperationException(resource.Label + " changed during validation. Review it again before applying.");
                        }
                        hashes.Add(relative, hash);
                    }
                }
                if (destinationRoot != null)
                    check_bundle(resource, destinationRoot);
                output.Add(new Snapshot(resource, destinationRoot, hashes));
            }
            return output;
        }

        private static void RevalidateWorkspace(string root, IReadOnlyList<Snapshot> snapshots)
        {
            var latest = SnapshotWorkspaceResources(root, snapshots.Select(item => item.Resource).ToArray(), null);
            foreach (var pair in snapshots.Zip(latest))
                if (pair.First.SourceHashes.Count != pair.Second.SourceHashes.Count ||
                    pair.First.SourceHashes.Any(item => !pair.Second.SourceHashes.TryGetValue(item.Key, out string hash) || hash != item.Value))
                    throw new InvalidOperationException(pair.First.Resource.Label + " changed during validation. Review it again before applying.");
        }

        private static List<Snapshot> SnapshotGitResources(string gitRoot, string commit,
            IReadOnlyList<ResourceId> resources, string scratch)
        {
            var output = new List<Snapshot>();
            long total = 0;
            var pending = new List<(string Path, string Destination, string Blob, int Size, Dictionary<string, string> Hashes)>();
            var tree = CollaborationIncomingAcceptance.ReadTree(gitRoot, commit,
                resources.Select(resource => resource.Prefix), includeSize: true, recursive: true);
            foreach (ResourceId resource in resources)
            {
                string[] paths = tree.Keys.Where(p => p.StartsWith(resource.Prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (paths.Length == 0 && resource.Kind != ResourceKind.Room)
                    throw new InvalidOperationException(resource.Label + " was deleted in Incoming. Resource deletion is not supported.");
                string destinationRoot = Path.Combine(scratch, output.Count.ToString("D3"));
                Directory.CreateDirectory(destinationRoot);
                var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in paths)
                {
                    if (!ProjectState.IsReviewablePath(path) || hashes.ContainsKey(path))
                        throw new InvalidOperationException("Unsafe incoming resource path: " + path);
                    string objectName = commit + ":" + path;
                    var entry = tree[path];
                    if (entry.Type != "blob" || entry.Mode != "100644")
                        throw new InvalidOperationException("Incoming resource entry is not a file: " + objectName);
                    if (!long.TryParse(entry.Size, out long size) || size < 0 || size > int.MaxValue)
                        throw new InvalidOperationException("Incoming resource file has an invalid size: " + objectName);
                    if (size > MaxFileBytes)
                        throw new InvalidOperationException(resource.Label + " contains a file over 128 MiB.");
                    total += size;
                    if (total > MaxApplyBytes)
                        throw new InvalidOperationException("Selected resources exceed the 512 MiB apply limit.");
                    string dest = baseline_check.SafePath(destinationRoot, path);
                    hashes.Add(path, null);
                    pending.Add((path, dest, entry.Blob, checked((int)size), hashes));
                }
                output.Add(new Snapshot(resource, destinationRoot, hashes));
            }

            GitProcess.read_blobs(gitRoot, pending.Select(item => (item.Blob, item.Size)).ToArray(), (i, bytes) =>
            {
                var item = pending[i];
                Directory.CreateDirectory(Path.GetDirectoryName(item.Destination)!);
                File.WriteAllBytes(item.Destination, bytes);
                item.Hashes[item.Path] = HashBytes(bytes);
            });
            foreach (var snapshot in output.Where(item => item.SourceHashes.Count != 0))
                check_bundle(snapshot.Resource, snapshot.Root);
            return output;
        }

        private static void check_bundle(ResourceId resource, string snapshotRoot)
        {
            string dir = BundleDirectory(snapshotRoot, resource);
            string yy = baseline_check.SafePath(dir, resource.Name + ".yy");
            if (!File.Exists(yy))
                throw new InvalidOperationException(resource.Label + " has no " + resource.Name + ".yy metadata file.");
            using JsonDocument doc = ParseJson(yy);
            string actualName = GetString(doc.RootElement, "name", GetString(doc.RootElement, "%Name", ""));
            string expectedType = resource.Kind switch
            {
                ResourceKind.Sprite => "GMSprite",
                ResourceKind.Sound => "GMSound",
                ResourceKind.Shader => "GMShader",
                ResourceKind.Room => "GMRoom",
                _ => ""
            };
            string actualType = GetString(doc.RootElement, "resourceType", "");
            if (!string.Equals(actualName, resource.Name, StringComparison.Ordinal) ||
                !string.Equals(actualType, expectedType, StringComparison.Ordinal))
                throw new InvalidOperationException(resource.Label + " metadata identity does not match its project folder.");
        }

        private static string CreateScratchRoot()
        {
            string root = Path.Combine(Path.GetTempPath(), "MMMT_Collaboration_Resource_Source_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }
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

        private static void check_owner(MainWindow main, string root, UndertaleData data) =>
            win_owner.check_owner(main, root, data);

        private static string git_commit(string root, string reference)
        {
            string commit = RunGitText(root, "rev-parse", "--verify", "--end-of-options", reference + "^{commit}").Trim();
            if (commit.Length < 40 || commit.Any(c => !Uri.IsHexDigit(c)))
                throw new InvalidOperationException("Could not resolve the incoming Repository revision.");
            return commit;
        }

        private static byte[] ReadGitBlob(string root, string objectName, int expectedSize)
        {
            using var process = CreateGitProcess(root, new[] { "cat-file", "blob", objectName });
            if (!process.Start())
                throw new InvalidOperationException("Git executable unavailable.");
            using var output = new MemoryStream(expectedSize);
            Task copy = process.StandardOutput.BaseStream.CopyToAsync(output);
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                throw new TimeoutException("Git timed out while reading an Incoming resource.");
            }
            Task.WaitAll(copy, stderr);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr.Result)
                                ? "Git cat-file failed while reading an Incoming resource." : stderr.Result.Trim());
            if (output.Length != expectedSize)
                throw new InvalidOperationException("Incoming resource changed while being read.");
            return output.ToArray();
        }

        private static string RunGitText(string root, params string[] args)
        {
            using var process = CreateGitProcess(root, args);
            var result = GitProcess.Run(process, 60000, "Git executable unavailable.",
                () => "Git operation timed out while reading a Collaboration resource.");
            if (result.Exit != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error)
                    ? "Git " + args[0] + " failed while reading a Collaboration resource."
                    : result.Error);
            return result.Output;
        }

        private static Process CreateGitProcess(string root, IEnumerable<string> args)
        {
            var process = GitProcess.Create(root);
            process.StartInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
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
