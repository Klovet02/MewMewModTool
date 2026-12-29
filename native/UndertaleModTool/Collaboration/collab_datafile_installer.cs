using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationDatafileInstaller
    {
        internal sealed record Target(string Source, string Destination, bool ReplacesFile);
        private sealed record Installation(string Destination, string Previous, bool Existed, byte[] InstalledHash);

        internal static bool IsDatafile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) ||
                !ProjectState.IsReviewablePath(path))
                return false;
            string[] pieces = path.Split('/');
            return pieces.Length >= 3 &&
                pieces[0].Equals("datafiles", StringComparison.OrdinalIgnoreCase) &&
                pieces.Skip(1).All(piece => piece.Length > 0 && piece != "." && piece != "..");
        }

        internal static string InferChapterDirectory(string openDataFile)
        {
            if (string.IsNullOrWhiteSpace(openDataFile) ||
                !openDataFile.EndsWith(".win", StringComparison.OrdinalIgnoreCase))
                return null;
            string parent = Path.GetDirectoryName(Path.GetFullPath(openDataFile));
            if (parent == null || !IsChapterDirectory(parent))
                return null;
            return Directory.Exists(parent) ? parent : null;
        }

        private static bool IsChapterDirectory(string folder) =>
            !string.IsNullOrWhiteSpace(folder) &&
            Regex.IsMatch(Path.GetFileName(Path.GetFullPath(folder)),
                @"^chapter[1-9][0-9]*_windows$", RegexOptions.IgnoreCase |
                    RegexOptions.CultureInvariant);

        internal static string ReadOverride(string workspace)
        {
            string path = OverridePath(workspace);
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8).Trim() : null;
        }

        internal static void SetOverride(string workspace, string chapterDirectory)
        {
            string path = OverridePath(workspace);
            if (chapterDirectory == null)
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            ValidateChapterDirectory(chapterDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFileWrite.WriteText(path, Path.GetFullPath(chapterDirectory), Encoding.UTF8);
        }

        internal static string find_chapter_dir(string workspace, string openDataFile)
        {
            string chosen = ReadOverride(workspace);
            if (string.IsNullOrWhiteSpace(chosen))
                chosen = InferChapterDirectory(openDataFile);
            if (string.IsNullOrWhiteSpace(chosen))
                throw new InvalidOperationException(
                    "The open data file is not in a DELTARUNE chapter folder. " +
                    "Choose the destination chapter folder first.");
            return ValidateChapterDirectory(chosen);
        }

        internal static string ValidateChapterDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("Choose an existing DELTARUNE chapter folder.");
            string chapter = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            if (!IsChapterDirectory(chapter) || !Directory.Exists(chapter) ||
                string.IsNullOrWhiteSpace(Path.GetDirectoryName(chapter)))
                throw new InvalidOperationException(
                    "Choose the chapterN_windows folder containing the game's data.win.");
            check_no_symlink(chapter, chapter);
            return chapter;
        }

        internal static Target[] Preview(string chapterDirectory, IReadOnlyList<string> paths)
        {
            if (paths == null || paths.Count == 0)
                throw new InvalidOperationException("Select datafiles in Incoming.");
            string chapter = ValidateChapterDirectory(chapterDirectory);
            return paths.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path =>
                {
                    string destination = DestinationFor(chapter, path);
                    return new Target(path, destination, File.Exists(destination));
                }).ToArray();
        }

        internal static string DestinationFor(string chapterDirectory, string path)
        {
            if (!IsDatafile(path))
                throw new InvalidOperationException("Unsupported datafile path: " + path);
            string chapter = ValidateChapterDirectory(chapterDirectory);
            string[] parts = path.Split('/');
            string parent = Path.GetDirectoryName(chapter)!;
            bool music = parts[1].Equals("mus", StringComparison.OrdinalIgnoreCase);
            string targetRoot = music ? parent : chapter;
            string relative = Path.Combine(parts.Skip(1).ToArray());
            string full = Path.GetFullPath(Path.Combine(targetRoot, relative));
            string prefix = targetRoot.TrimEnd(Path.DirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Datafile path escapes the installation: " + path);
            check_no_symlink(targetRoot, full);
            if (Directory.Exists(full))
                throw new InvalidOperationException("Datafile destination is a folder: " + full);
            return full;
        }

        private static void check_no_symlink(string root, string destination)
        {
            string check = destination;
            while (!string.IsNullOrWhiteSpace(check))
            {
                try
                {
                    if ((File.GetAttributes(check) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Datafile destination contains a symlink: " + check);
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                if (string.Equals(check, root, StringComparison.OrdinalIgnoreCase))
                    break;
                string next = Path.GetDirectoryName(check);
                if (string.Equals(check, next, StringComparison.Ordinal))
                    break;
                check = next;
            }
        }

        internal sealed class Transaction : IDisposable
        {
            private readonly List<Installation> installed = new();
            private bool complete;
            private bool disposed;

            internal void Copy(string destination, byte[] bytes, int index)
            {
                if (disposed)
                    throw new ObjectDisposedException(nameof(Transaction));
                byte[] installedHash = SHA256.HashData(bytes);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                bool existed = File.Exists(destination);
                if (existed)
                {
                    using var existing = File.OpenRead(destination);
                    if (SHA256.HashData(existing).SequenceEqual(installedHash))
                        return;
                }

                string prefix = Path.Combine(Path.GetDirectoryName(destination)!,
                    "." + Path.GetFileName(destination) + ".mmmt-" + Guid.NewGuid().ToString("N"));
                string pending = prefix + ".tmp";
                string previous = prefix + ".old";
                try
                {
                    File.WriteAllBytes(pending, bytes);
                    if (existed)
                        File.Move(destination, previous);
                    try
                    {
                        File.Move(pending, destination);
                    }
                    catch
                    {
                        if (existed && File.Exists(previous))
                        {
                            try
                            {
                                File.Move(previous, destination);
                            }
                            catch (Exception restoreError)
                            {
                                throw new IOException("Could not restore original datafile.\nBackup: " + previous, restoreError);
                            }
                        }
                        throw;
                    }
                    installed.Add(new Installation(destination, previous, existed, installedHash));
                }
                finally
                {
                    if (File.Exists(pending))
                        File.Delete(pending);
                }
            }

            internal void Complete()
            {
                complete = true;
                Dispose();
            }

            private static void rollback_installation(Installation change)
            {
                string retained = change.Previous + ".rollback";
                string backup = change.Existed ? " Original backup: " + change.Previous : " No original file existed.";
                if (change.Existed && !File.Exists(change.Previous))
                    throw new IOException("Original datafile backup is missing: " + change.Previous);
                if (!File.Exists(change.Destination))
                {
                    if (change.Existed || Directory.Exists(change.Destination))
                        throw new IOException("Destination was removed or replaced externally." + backup);
                    return;
                }
                if ((File.GetAttributes(change.Destination) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Destination was replaced with a symlink." + backup);
                File.Move(change.Destination, retained);
                try
                {
                    if ((File.GetAttributes(retained) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Destination was replaced with a symlink." + backup);
                    using (var stream = File.OpenRead(retained))
                    {
                        if (!SHA256.HashData(stream).SequenceEqual(change.InstalledHash))
                            throw new IOException("Destination changed externally." + backup);
                    }
                    if (change.Existed)
                        File.Move(change.Previous, change.Destination);
                }
                catch (Exception error)
                {
                    try
                    {
                        File.Move(retained, change.Destination);
                    }
                    catch (Exception restoreError)
                    {
                        throw new IOException("Could not restore destination. Retained datafile: " + retained +
                            "." + backup, new AggregateException(error, restoreError));
                    }
                    throw;
                }
                File.Delete(retained);
            }

            public void Dispose()
            {
                if (disposed)
                    return;
                disposed = true;
                var errors = new List<string>();
                for (int i = installed.Count - 1; i >= 0; i--)
                {
                    var change = installed[i];
                    try
                    {
                        if (complete)
                        {
                            if (change.Existed && File.Exists(change.Previous))
                                File.Delete(change.Previous);
                        }
                        else
                            rollback_installation(change);
                    }
                    catch (Exception ex)
                    {
                        errors.Add(change.Destination + ": " + ex.Message);
                    }
                }
                if (errors.Count > 0 && !complete)
                    throw new IOException("Datafile rollback failed: " + string.Join("; ", errors));
            }
        }

        internal static Transaction Install(string workspace, string revision,
            string chapterDirectory, IReadOnlyList<string> paths)
        {
            Target[] targets = Preview(chapterDirectory, paths);
            var incoming = new List<byte[]>(targets.Length);
            long total = 0;
            foreach (Target target in targets)
            {
                byte[] bytes = ReadGitBlob(workspace, revision + ":" + target.Source);
                total += bytes.Length;
                if (total > 128L * 1024 * 1024)
                    throw new InvalidOperationException("Datafiles exceed the 128 MiB acceptance limit.");
                if (target.Source.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        ReadOnlyMemory<byte> json = bytes;
                        if (bytes.Length >= 3 && bytes[0] == 0xEF &&
                            bytes[1] == 0xBB && bytes[2] == 0xBF)
                            json = bytes.AsMemory(3);
                        using var parsed = JsonDocument.Parse(json);
                    }
                    catch (JsonException ex)
                    {
                        throw new InvalidOperationException(
                            "Incoming datafile is invalid: " + target.Source, ex);
                    }
                }
                incoming.Add(bytes);
            }
            var transaction = new Transaction();
            try
            {
                for (int i = 0; i < targets.Length; i++)
                {
                    string resolved = DestinationFor(chapterDirectory, targets[i].Source);
                    if (!string.Equals(resolved, targets[i].Destination,
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(
                            "Datafile destination changed during acceptance.");
                    transaction.Copy(resolved, incoming[i], i);
                }
                return transaction;
            }
            catch
            {
                transaction.Dispose();
                throw;
            }
        }

        private static byte[] ReadGitBlob(string root, string spec)
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            process.StartInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
            process.StartInfo.ArgumentList.Add("show");
            process.StartInfo.ArgumentList.Add(spec);
            if (!process.Start())
                throw new InvalidOperationException("Git is unavailable.");
            Task<string> error = process.StandardError.ReadToEndAsync();
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[8192];
            while (true)
            {
                int count = process.StandardOutput.BaseStream.Read(chunk, 0, chunk.Length);
                if (count == 0)
                    break;
                if (buffer.Length + count > 64L * 1024 * 1024)
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch
                    {
                    }
                    throw new InvalidOperationException("A datafile exceeds the 64 MiB file limit.");
                }
                buffer.Write(chunk, 0, count);
            }
            if (!process.WaitForExit(120000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                throw new TimeoutException("Reading incoming datafile timed out.");
            }
            Task.WaitAll(error);
            if (process.ExitCode != 0)
                throw new InvalidOperationException("Could not read incoming datafile: " + error.Result);
            return buffer.ToArray();
        }

        private static string OverridePath(string workspace) =>
            Path.Combine(GitDirectory(workspace), "mmmt-collaboration", "datafile-chapter-folder.txt");

        private static string GitDirectory(string root)
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            process.StartInfo.ArgumentList.Add("rev-parse");
            process.StartInfo.ArgumentList.Add("--absolute-git-dir");
            process.Start();
            string result = process.StandardOutput.ReadToEnd().Trim();
            if (!process.WaitForExit(30000) || process.ExitCode != 0)
                throw new InvalidOperationException("Cannot locate Collaboration Git metadata.");
            return Path.GetFullPath(result);
        }
    }
}
