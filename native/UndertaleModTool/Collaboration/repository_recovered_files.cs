using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class RepositoryRecoveredFiles
    {
        private sealed class Record
        {
            public int Version { get; set; } = 1;
            public List<string> Paths { get; set; } = new();
        }

        private static string StoragePath(string root)
        {
            string git = Git(root, "rev-parse", "--absolute-git-dir").Trim();
            return Path.Combine(git, "mmmt-collaboration", "recovered-files.json");
        }

        private static bool SafePath(string path) =>
            !string.IsNullOrWhiteSpace(path) &&
            ProjectState.IsManagedProjectPath(path) &&
            !Path.IsPathRooted(path) && !path.Contains('\\') &&
            !path.Split('/').Any(part => part is "." or ".." or "");

        private static string[] Read(string root)
        {
            string file = StoragePath(root);
            if (!File.Exists(file) || new FileInfo(file).Length > 1024 * 1024)
                return Array.Empty<string>();
            try
            {
                var value = JsonSerializer.Deserialize<Record>(File.ReadAllText(file));
                if (value?.Version != 1 || value.Paths == null)
                    return Array.Empty<string>();
                return value.Paths.Where(SafePath)
                    .Distinct(StringComparer.Ordinal).Take(10000).ToArray();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        internal static void RecordJoin(string root, IEnumerable<string> restored)
        {
            string[] paths = Read(root).Concat(restored ?? Array.Empty<string>())
                .Where(SafePath).Distinct(StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal).ToArray();
            if (paths.Length == 0)
                return;
            string file = StoragePath(root);
            AtomicFileWrite.WriteText(file, JsonSerializer.Serialize(new Record
            {
                Paths = paths.ToList()
            }, new JsonSerializerOptions { WriteIndented = true }));
        }

        internal static Guard ProtectDuringExport(string root) => new Guard(root, Read(root));

        internal sealed class Guard : IDisposable
        {
            private readonly string root;
            private readonly string[] existing;
            private readonly string scratch;
            private readonly bool dirty;
            private readonly HashSet<string> previouslyProjectedRoomFiles;
            private bool restored;

            internal Guard(string projectRoot, string[] recovered)
            {
                root = projectRoot;
                existing = recovered.Where(path =>
                {
                    string file = baseline_check.SafePath(root, path);
                    if (!File.Exists(file))
                        return false;
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Recovered project file is now a symlink: " + path);
                    return true;
                }).ToArray();

                previouslyProjectedRoomFiles = existing.Where(path =>
                    path.StartsWith("rooms/", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(baseline_check.SafePath(root, ProjectState.BridgeDirectoryName + "/baseline/" + path)))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (existing.Length == 0)
                    return;
                var args = new List<string> { "status", "--porcelain=v1", "-z", "--untracked-files=all", "--" };
                args.AddRange(existing);
                dirty = Git(root, args.ToArray()).Length != 0;
                if (!dirty)
                    return;
                scratch = Path.Combine(Path.GetTempPath(), "MMMT_RecoveredFiles_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(scratch);
                try
                {
                    foreach (string path in existing)
                    {
                        string from = baseline_check.SafePath(root, path);
                        string to = Path.Combine(scratch, path.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                        File.Copy(from, to, false);
                    }
                }
                catch
                {
                    try
                    {
                        Directory.Delete(scratch, true);
                    }
                    catch
                    {
                    }
                    throw;
                }
            }

            internal void RestoreMissing()
            {
                if (restored)
                    return;
                string[] missing = existing.Where(path =>
                    !File.Exists(baseline_check.SafePath(root, path)) &&
                    !removed_from_plan(path)).ToArray();
                if (missing.Length == 0)
                {
                    restored = true;
                    return;
                }
                if (dirty)
                {
                    foreach (string path in missing)
                    {
                        string destination = baseline_check.SafePath(root, path);
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        File.Copy(Path.Combine(scratch!, path.Replace('/', Path.DirectorySeparatorChar)),
                            destination, false);
                    }
                }
                else
                {
                    var args = new List<string> { "restore", "--source=HEAD", "--worktree", "--" };
                    args.AddRange(missing);
                    Git(root, args.ToArray());
                }
                foreach (string path in missing)
                {
                    if (!File.Exists(baseline_check.SafePath(root, path)))
                        throw new IOException("Repository export removed a recovered file which could not be restored: " + path);
                }
                restored = true;
                CollaborationExportLog.Write("Protected " + missing.Length +
                    " repository-recovered file(s) from an exporter deletion");
            }

            private bool removed_from_plan(string path)
            {
                if (!previouslyProjectedRoomFiles.Contains(path))
                    return false;
                string bridge = baseline_check.SafePath(root, ProjectState.BridgeDirectoryName);
                if (File.Exists(baseline_check.SafePath(bridge, "EXPORT_INCOMPLETE.txt")) ||
                    !File.Exists(baseline_check.SafePath(bridge, "manifest.json")) ||
                    File.Exists(baseline_check.SafePath(bridge, "baseline/" + path)))
                    return false;
                try
                {
                    using var manifest = JsonDocument.Parse(File.ReadAllText(baseline_check.SafePath(bridge, "manifest.json")));
                    return manifest.RootElement.GetProperty("Version").GetInt32() == 14;
                }
                catch
                {
                    return false;
                }
            }

            public void Dispose()
            {
                RestoreMissing();
                if (!string.IsNullOrEmpty(scratch))
                    try
                    {
                        Directory.Delete(scratch, true);
                    }
                    catch
                    {
                    }
            }
        }

        private static string Git(string root, params string[] args)
        {
            using var process = GitProcess.Create(root);
            process.StartInfo.ArgumentList.Add("--literal-pathspecs");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=false");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);
            var result = GitProcess.Run(process, 60000, "Git executable unavailable.", () => "Git recovered-file check timed out.");
            if (result.Exit != 0)
                throw new InvalidOperationException("Git " + args[0] +
                    " failed while protecting recovered files: " + result.Error);
            return result.Output;
        }
    }
}
