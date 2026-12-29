using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationMineRejection
    {
        internal sealed record Resource(string Key, IReadOnlyList<(string Path, string Status)> Files);

        private sealed class RejectedFile
        {
            public string Path
            {
                get; set;
            }
            public string HeadBlob
            {
                get; set;
            }
            public string Signature
            {
                get; set;
            }
        }

        private sealed class RejectedResource
        {
            public string Key
            {
                get; set;
            }
            public List<RejectedFile> Files { get; set; } = new();
        }

        private sealed class Store
        {
            public int Version { get; set; } = 1;
            public List<RejectedResource> Entries { get; set; } = new();
        }

        internal static int Reject(string root, IReadOnlyList<Resource> resources)
        {
            root = VerifyRoot(root);
            if (resources == null || resources.Count == 0 || resources.Count > 32)
                throw new InvalidOperationException("Select between 1 and 32 Mine resources to reject.");

            string head = Require(root, "rev-parse", "--verify", "HEAD").Trim();
            if (Require(root, "symbolic-ref", "--quiet", "HEAD").Trim().Length == 0)
                throw new InvalidOperationException("Cannot reject on a detached HEAD.");
            if (Require(root, "ls-files", "-u").Length != 0)
                throw new InvalidOperationException("Finish the current Git merge first.");
            var stored = Read(root);
            var newEntries = stored.Entries.ToDictionary(x => x.Key, StringComparer.OrdinalIgnoreCase);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var groups = new List<RejectedResource>();

            foreach (Resource resource in resources)
            {
                if (resource == null || string.IsNullOrWhiteSpace(resource.Key) ||
                    resource.Files == null || resource.Files.Count == 0 ||
                    resource.Files.Count > 2048)
                    throw new InvalidOperationException("Invalid Mine resource selection.");
                var group = new RejectedResource { Key = resource.Key };
                foreach (var item in resource.Files)
                {
                    string path = item.Path;
                    if (!paths.Add(path))
                        throw new InvalidOperationException("A selected path appears more than once.");
                    string full = SafePath(root, path);
                    if (item.Status is not ("Modified" or "Deleted" or "Untracked"))
                        throw new InvalidOperationException("Only uncommitted Mine changes can be rejected.");
                    var stage = Git(root, "diff", "--cached", "--quiet", "--exit-code", "--", path);
                    if (stage.Exit != 0)
                        throw new InvalidOperationException("Unstage selected changes before rejecting them: " + path);
                    var status = Git(root, "status", "--porcelain=v1", "-z",
                        "--untracked-files=all", "--", path);
                    if (status.Exit != 0 || status.Output.Length == 0)
                        throw new InvalidOperationException("Mine changed since the review: " + path);
                    string blob = Blob(root, path);
                    if ((blob == null) != (item.Status == "Untracked") ||
                        (item.Status == "Deleted") != !File.Exists(full))
                        throw new InvalidOperationException("Mine changed since the review: " + path);
                    group.Files.Add(new RejectedFile
                    {
                        Path = path,
                        HeadBlob = blob,
                        Signature = Signature(full)
                    });
                }
                newEntries[resource.Key] = group;
                groups.Add(group);
            }

            if (!string.Equals(Require(root, "rev-parse", "HEAD").Trim(), head,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Git changed during rejection. Refresh and retry.");
            Write(root, newEntries.Values);
            try
            {
                Revert(root, groups.SelectMany(x => x.Files).ToArray());
            }
            catch
            {
                Write(root, stored.Entries);
                throw;
            }
            return groups.Count;
        }

        internal static int sync_after_export(string root)
        {
            root = VerifyRoot(root);
            Store stored = Read(root);
            if (stored.Entries.Count == 0)
                return 0;
            var keep = new List<RejectedResource>();
            int reverted = 0;
            foreach (RejectedResource group in stored.Entries)
            {
                bool changed = false;
                var restore = new List<RejectedFile>();
                foreach (RejectedFile file in group.Files)
                {
                    string full = SafePath(root, file.Path);
                    if (!string.Equals(file.HeadBlob, Blob(root, file.Path),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        changed = true;
                        break;
                    }
                    string signature = Signature(full);
                    if (string.Equals(signature, file.Signature, StringComparison.Ordinal))
                    {
                        var staged = Git(root, "diff", "--cached", "--quiet",
                            "--exit-code", "--", file.Path);
                        if (staged.Exit != 0)
                        {
                            changed = true;
                            break;
                        }
                        if (file.HeadBlob != null || File.Exists(full))
                            restore.Add(file);
                    }
                    else if (file.HeadBlob == null ? File.Exists(full) :
                        Git(root, "diff", "--quiet", "--exit-code", "HEAD", "--", file.Path).Exit != 0)
                    {
                        changed = true;
                        break;
                    }
                }
                if (changed)
                    continue;
                if (restore.Count > 0)
                {
                    Revert(root, restore);
                    reverted += restore.Count;
                }
                keep.Add(group);
            }
            if (keep.Count != stored.Entries.Count)
                Write(root, keep);
            return reverted;
        }

        private static void Revert(string root, IReadOnlyList<RejectedFile> files)
        {
            if (files.Count == 0)
                return;
            string temp = Path.Combine(Path.GetTempPath(),
                "MMMT_MineReject_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var originals = new List<(string Full, string Backup, bool Existed)>();
            try
            {
                foreach (RejectedFile file in files)
                {
                    string full = SafePath(root, file.Path);
                    bool existed = File.Exists(full);
                    string backup = Path.Combine(temp, originals.Count.ToString());
                    if (existed)
                        File.Copy(full, backup);
                    originals.Add((full, backup, existed));
                }
                try
                {
                    foreach (RejectedFile file in files)
                    {
                        string full = SafePath(root, file.Path);
                        if (file.HeadBlob == null)
                        {
                            if (File.Exists(full))
                                File.Delete(full);
                        }
                        else
                            Require(root, "restore", "--source=HEAD", "--worktree", "--", file.Path);
                    }
                }
                catch
                {
                    foreach (var original in originals)
                    {
                        if (original.Existed)
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(original.Full));
                            File.Copy(original.Backup, original.Full, true);
                        }
                        else if (File.Exists(original.Full))
                            File.Delete(original.Full);
                    }
                    throw;
                }
            }
            finally
            {
                Directory.Delete(temp, true);
            }
        }

        private static Store Read(string root)
        {
            string path = StorePath(root);
            if (!File.Exists(path))
                return new Store();
            if (new FileInfo(path).Length > 4 * 1024 * 1024 ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Invalid rejected Mine state.");
            Store store = JsonSerializer.Deserialize<Store>(File.ReadAllText(path, Encoding.UTF8));
            if (store?.Version != 1 || store.Entries == null ||
                store.Entries.Count > 1024 ||
                store.Entries.Any(entry => entry == null || string.IsNullOrWhiteSpace(entry.Key) ||
                    entry.Files == null || entry.Files.Count == 0 || entry.Files.Count > 2048 ||
                    entry.Files.Any(file => file == null || string.IsNullOrWhiteSpace(file.Signature) ||
                        !IsSafePath(file.Path))) ||
                store.Entries.Select(x => x.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != store.Entries.Count)
                throw new InvalidDataException("Invalid rejected Mine state.");
            return store;
        }

        private static void Write(string root, IEnumerable<RejectedResource> resources)
        {
            string path = StorePath(root);
            AtomicFileWrite.WriteText(path, JsonSerializer.Serialize(new Store
            {
                Entries = resources.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToList()
            }), new UTF8Encoding(false));
        }

        private static string StorePath(string root)
        {
            string gitDir = Require(root, "rev-parse", "--absolute-git-dir").Trim();
            return Path.Combine(gitDir, "mmmt-rejected-mine.json");
        }

        private static string VerifyRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
                throw new InvalidOperationException("Choose a Git workspace.");
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            string actual = Require(root, "rev-parse", "--show-toplevel").Trim();
            if (!string.Equals(root, Path.GetFullPath(actual).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose the root of the Git workspace.");
            return root;
        }

        private static bool IsSafePath(string path) => ProjectState.IsReviewablePath(path);

        private static string SafePath(string root, string path)
        {
            if (!IsSafePath(path))
                throw new InvalidOperationException("Unsafe Mine path: " + path);
            return baseline_check.SafePath(root, path);
        }

        private static string Signature(string full)
        {
            if (!File.Exists(full))
                return "absent";
            using var stream = File.OpenRead(full);
            return Convert.ToHexString(SHA256.HashData(stream));
        }

        private static string Blob(string root, string path)
        {
            var result = Git(root, "rev-parse", "--verify", "HEAD:" + path);
            return result.Exit == 0 ? result.Output.Trim() : null;
        }

        private static string Require(string root, params string[] args)
        {
            var result = Git(root, args);
            if (result.Exit != 0)
                throw new InvalidOperationException(result.Error.Length > 0
                    ? result.Error : "Git " + args[0] + " failed.");
            return result.Output;
        }

        private static GitProcess.Result Git(string root, params string[] args)
        {
            using var proc = GitProcess.Create(root);
            proc.StartInfo.ArgumentList.Add("--literal-pathspecs");
            foreach (string arg in args)
                proc.StartInfo.ArgumentList.Add(arg);
            return GitProcess.Run(proc, 30000, "Git executable unavailable.", () => "Git operation timed out.");
        }
    }
}
