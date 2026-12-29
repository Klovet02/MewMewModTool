using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace UndertaleModTool.Collaboration
{
    internal static class InitialSnapshot
    {
        internal sealed record Plan(string Root, string[] Paths, string[] Hashes);

        internal static Plan Inspect(string root)
        {
            root = Path.GetFullPath(root);
            string gitRoot = Run(root, "rev-parse", "--show-toplevel").Trim();
            if (!string.Equals(root.TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(gitRoot).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Select the Git repository root.");
            if (Success(root, "rev-parse", "--verify", "HEAD"))
                throw new InvalidOperationException(
                    "Initial snapshot is only for a Git repository with no commits. " +
                    "Use ordinary collaboration commits for an existing repository.");
            if (string.IsNullOrWhiteSpace(Run(root, "symbolic-ref", "--short", "HEAD")))
                throw new InvalidOperationException("An active Git branch is required.");
            var managed = ProjectState.ReadManagedState(root);
            if (managed.Count == 0)
                throw new InvalidOperationException(
                    "The Collaboration project has no managed files. Export the open WIN first.");

            string sharedLayout = Path.Combine(root,
                ProjectState.NativeFolderLayoutPath.Replace('/',
                    Path.DirectorySeparatorChar));
            bool hasSharedLayout = File.Exists(sharedLayout);
            if (hasSharedLayout)
                NativeAssetFolderPortableLayout.Parse(File.ReadAllText(sharedLayout));
            var paths = managed.Keys
                .Where(path => !CollaborationLocalProjectFiles.IsLocalProjectFile(path))
                .Concat(hasSharedLayout && !managed.ContainsKey(
                    ProjectState.NativeFolderLayoutPath)
                    ? new[] { ProjectState.NativeFolderLayoutPath }
                    : Array.Empty<string>())
                .OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var allowed = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);

            string staged = Run(root, "ls-files", "--stage", "-z");
            foreach (string record in staged.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                int tab = record.IndexOf('\t');
                if (tab <= 0)
                    throw new InvalidOperationException("Git index entry is malformed.");
                string[] metadata = record.Substring(0, tab).Split(' ',
                    StringSplitOptions.RemoveEmptyEntries);
                if (metadata.Length != 3 || metadata[2] != "0")
                    throw new InvalidOperationException(
                        "Resolve staged Git conflicts before creating the initial snapshot.");
                string stagedPath = record.Substring(tab + 1).Replace('\\', '/');
                if (!allowed.Contains(stagedPath))
                    throw new InvalidOperationException(
                        "Git already has an unrelated staged file: " + stagedPath);
            }

            var directories = new Stack<string>();
            directories.Push(root);
            while (directories.Count > 0)
            {
                string directory = directories.Pop();
                foreach (string child in Directory.EnumerateFileSystemEntries(directory))
                {
                    string relative = Path.GetRelativePath(root, child).Replace('\\', '/');
                    if (relative.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                        relative.StartsWith(".git/", StringComparison.OrdinalIgnoreCase) ||
                        relative.Equals(".mmmt-bridge", StringComparison.OrdinalIgnoreCase) ||
                        relative.StartsWith(".mmmt-bridge/", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var attributes = File.GetAttributes(child);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Symlinked workspace entry: " + relative);
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        directories.Push(child);
                        continue;
                    }
                    if (CollaborationLocalProjectFiles.IsLocalProjectFile(relative) &&
                        managed.ContainsKey(relative))
                        continue;
                    if (!allowed.Contains(relative))
                        throw new InvalidOperationException(
                            "Unexpected file in initial collaboration workspace: " + relative);
                }
            }

            var hashes = new string[paths.Length];
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                if (!ProjectState.IsManagedProjectPath(path))
                    throw new InvalidOperationException("Unsafe initial project path: " + path);

                string absolute = Path.GetFullPath(Path.Combine(root,
                    path.Replace('/', Path.DirectorySeparatorChar)));
                if (!absolute.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(absolute) ||
                    (File.GetAttributes(absolute) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Missing or unsafe initial project file: " + path);

                string actual = HashFile(absolute);
                if (managed.TryGetValue(path, out string expected))
                {
                    if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Project file changed since export: " + path);
                }
                else if (!ProjectState.IsNativeFolderLayoutPath(path))
                    throw new InvalidOperationException("Unexpected initial project file: " + path);
                hashes[i] = actual;
            }

            return new Plan(root, paths, hashes);
        }

        internal static string Commit(Plan approved)
        {
            var current = Inspect(approved.Root);
            if (!current.Paths.SequenceEqual(approved.Paths, StringComparer.Ordinal) ||
                !current.Hashes.SequenceEqual(approved.Hashes, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("Project file changed since export: " + approved.Root);

            string hashes = RunWithInput(approved.Root, writer =>
            {
                foreach (string path in approved.Paths)
                    writer.WriteLine(path);
            }, "hash-object", "-w", "--stdin-paths", "--no-filters");

            string[] objectIds = hashes.Split(new[] { '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries).Select(value => value.Trim()).ToArray();
            if (objectIds.Length != approved.Paths.Length)
                throw new InvalidOperationException(
                    "Git returned an unexpected number of objects while creating the initial snapshot.");
            if (objectIds.Any(value => !ValidObjectId(value)))
                throw new InvalidOperationException(
                    "Git returned an invalid object ID while creating the initial snapshot.");

            using (var process = CreateProcess(approved.Root, true, "--no-replace-objects", "cat-file", "--batch"))
            {
                if (!process.Start())
                    throw new InvalidOperationException("Git unavailable.");
                var stderr = process.StandardError.ReadToEndAsync();
                var verify = Task.Run(() =>
                {
                    var stream = process.StandardOutput.BaseStream;
                    byte[] buffer = new byte[1024 * 1024];
                    for (int i = 0; i < objectIds.Length; i++)
                    {
                        process.StandardInput.WriteLine(objectIds[i]);
                        process.StandardInput.Flush();
                        var header = new StringBuilder();
                        int ch;
                        while ((ch = stream.ReadByte()) != '\n' && ch != -1 && header.Length < 256)
                            header.Append((char)ch);
                        string[] fields = header.ToString().Split(' ');
                        if (ch != '\n' || fields.Length != 3 || fields[0] != objectIds[i] || fields[1] != "blob" ||
                            !long.TryParse(fields[2], out long remaining) || remaining < 0)
                            throw new InvalidOperationException("Git returned an invalid object ID while creating the initial snapshot.");
                        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        while (remaining > 0)
                        {
                            int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                            if (read == 0)
                                throw new EndOfStreamException();
                            sha.AppendData(buffer, 0, read);
                            remaining -= read;
                        }
                        if (stream.ReadByte() != '\n' || !string.Equals(Convert.ToHexString(sha.GetHashAndReset()),
                            approved.Hashes[i], StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Project file changed since export: " + approved.Paths[i]);
                    }
                    process.StandardInput.Close();
                    process.WaitForExit();
                    if (process.ExitCode != 0)
                        throw new InvalidOperationException(stderr.GetAwaiter().GetResult().Trim());
                });
                try
                {
                    verify.WaitAsync(TimeSpan.FromMinutes(15)).GetAwaiter().GetResult();
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        try
                        {
                            process.Kill(entireProcessTree: true);
                        }
                        catch (Exception cleanupError)
                        {
                            error_log.Report(nameof(InitialSnapshot) + ": ", cleanupError);
                        }
                    }
                }
            }

            current = Inspect(approved.Root);
            if (!current.Paths.SequenceEqual(approved.Paths, StringComparer.Ordinal) ||
                !current.Hashes.SequenceEqual(approved.Hashes, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("Project file changed since export: " + approved.Root);

            bool indexChanged = false;
            try
            {
                Run(approved.Root, "read-tree", "--empty");
                indexChanged = true;

                RunWithInput(approved.Root, writer =>
                {
                    for (int i = 0; i < approved.Paths.Length; i++)
                    {
                        string objectId = objectIds[i].Trim();
                        if (!ValidObjectId(objectId))
                            throw new InvalidOperationException(
                                "Git returned an invalid object ID while creating the initial snapshot.");

                        writer.Write("100644 ");
                        writer.Write(objectId);
                        writer.Write('\t');
                        writer.Write(approved.Paths[i]);
                        writer.Write('\0');
                    }
                }, "update-index", "--add", "-z", "--index-info");

                Run(approved.Root, "commit", "--allow-empty-message", "-m", "");
                return Run(approved.Root, "rev-parse", "HEAD").Trim();
            }
            catch
            {
                try
                {
                    if (indexChanged && !Success(approved.Root, "rev-parse", "--verify", "HEAD"))
                        Run(approved.Root, "read-tree", "--empty");
                }
                catch (Exception cleanupError)
                {
                    error_log.Report(nameof(InitialSnapshot) + ": ", cleanupError);
                }
                throw;
            }
        }

        private static bool ValidObjectId(string value)
        {
            if (value == null || (value.Length != 40 && value.Length != 64))
                return false;
            foreach (char ch in value)
                if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') ||
                      (ch >= 'A' && ch <= 'F')))
                    return false;
            return true;
        }

        private static string RunWithInput(string root, Action<StreamWriter> writeInput,
            params string[] args)
        {
            using var process = CreateProcess(root, true, args);
            if (!process.Start())
                throw new InvalidOperationException("Git unavailable.");

            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            try
            {
                writeInput(process.StandardInput);
                process.StandardInput.Close();
            }
            catch
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception cleanupError)
                {
                    error_log.Report(nameof(InitialSnapshot) + ": ", cleanupError);
                }
                throw;
            }

            string operation = args.Length > 0 ? args[0] : "operation";
            int timeout = operation switch
            {
                "hash-object" => 15 * 60 * 1000,
                "update-index" => 5 * 60 * 1000,
                _ => 30 * 1000
            };
            if (!process.WaitForExit(timeout))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception cleanupError)
                {
                    error_log.Report(nameof(InitialSnapshot) + ": ", cleanupError);
                }
                throw new TimeoutException("Git " + operation + " timed out after " +
                    Math.Max(1, timeout / 60000) + " minute(s).");
            }
            Task.WaitAll(stdout, stderr);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(stderr.Result.Trim());
            return stdout.Result;
        }

        private static string HashFile(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1024 * 1024, FileOptions.SequentialScan);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
        }

        private static bool Success(string root, params string[] args)
        {
            try
            {
                Run(root, args);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static Process CreateProcess(string root, bool redirectInput,
            params string[] args)
        {
            var process = GitProcess.Create(root);
            process.StartInfo.RedirectStandardInput = redirectInput;
            if (redirectInput)
                process.StartInfo.StandardInputEncoding = new UTF8Encoding(false, true);
            process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=false");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);
            return process;
        }

        private static string Run(string root, params string[] args)
        {
            using var process = CreateProcess(root, false, args);
            string operation = args.Length > 0 ? args[0] : "operation";
            int timeout = operation switch
            {
                "commit" => 10 * 60 * 1000,
                _ => 30 * 1000
            };
            var result = GitProcess.Run(process, timeout, "Git unavailable.", () =>
                "Git " + operation + " timed out after " +
                Math.Max(1, timeout / 60000) + " minute(s).");
            if (result.Exit != 0)
                throw new InvalidOperationException(result.Error);
            return result.Output;
        }
    }
}
