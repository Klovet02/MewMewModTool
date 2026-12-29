using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Text;
using System.Threading.Tasks;

namespace UndertaleModTool.Collaboration
{
    public static class GitProcess
    {
        internal sealed record Result(int Exit, string Output, string Error);

        internal static Result Run(Process process, int timeout, string unavailable, Func<string> timedOut)
        {
            if (!process.Start())
                throw new InvalidOperationException(unavailable);

            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeout))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(GitProcess) + ": ", ex);
                }
                throw new TimeoutException(timedOut());
            }
            Task.WaitAll(output, error);
            return new Result(process.ExitCode, output.Result, error.Result.Trim());
        }

        internal static void read_blobs(string root, IReadOnlyList<(string ObjectName, int Size)> blobs,
            Action<int, byte[]> accept)
        {
            if (blobs.Count == 0)
                return;
            using var process = Create(root);
            process.StartInfo.RedirectStandardInput = true;
            process.StartInfo.StandardInputEncoding = new UTF8Encoding(false);
            process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            process.StartInfo.ArgumentList.Add("cat-file");
            process.StartInfo.ArgumentList.Add("--batch");
            if (!process.Start())
                throw new InvalidOperationException("Git executable unavailable.");
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            try
            {
                using var output = new BufferedStream(process.StandardOutput.BaseStream, 65536);
                var input = process.StandardInput;
                input.NewLine = "\n";
                byte[] header = new byte[128];
                for (int i = 0; i < blobs.Count; i++)
                {
                    var blob = blobs[i];
                    if ((blob.ObjectName.Length != 40 && blob.ObjectName.Length != 64) ||
                        blob.ObjectName.Any(c => !Uri.IsHexDigit(c)) || blob.Size < 0)
                        throw new InvalidDataException("Incoming resource changed while being read.");
                    using var timeout = new CancellationTokenSource(60000);
                    input.WriteLineAsync(blob.ObjectName.AsMemory(), timeout.Token).GetAwaiter().GetResult();
                    input.FlushAsync(timeout.Token).GetAwaiter().GetResult();
                    int count = 0;
                    while (count < header.Length)
                    {
                        output.ReadExactlyAsync(header.AsMemory(count, 1), timeout.Token).AsTask().GetAwaiter().GetResult();
                        if (header[count++] == (byte)'\n')
                            break;
                    }
                    string actual = Encoding.ASCII.GetString(header, 0, count);
                    string expected = blob.ObjectName + " blob " + blob.Size.ToString(CultureInfo.InvariantCulture) + "\n";
                    if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Incoming resource changed while being read.");
                    byte[] data = new byte[blob.Size];
                    output.ReadExactlyAsync(data.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult();
                    output.ReadExactlyAsync(header.AsMemory(0, 1), timeout.Token).AsTask().GetAwaiter().GetResult();
                    if (header[0] != (byte)'\n')
                        throw new InvalidDataException("Incoming resource changed while being read.");
                    accept(i, data);
                }
                input.Close();
                if (!process.WaitForExit(60000))
                    throw new TimeoutException("Git timed out while reading an Incoming resource.");
                string error = stderr.GetAwaiter().GetResult();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(error)
                        ? "Git cat-file failed while reading an Incoming resource." : error.Trim());
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException("Git timed out while reading an Incoming resource.");
            }
            finally
            {
                if (!process.HasExited)
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(1000);
                    }
                    catch (Exception ex)
                    {
                        error_log.Report(nameof(GitProcess) + ": ", ex);
                    }
                }
            }
        }

        public static Dictionary<string, string> read_sources(string root, IEnumerable<string> prefixes, bool recoverDirty)
        {
            var output = new Dictionary<string, string>(StringComparer.Ordinal);
            var folders = new HashSet<string>(prefixes, StringComparer.Ordinal);
            if ((!recoverDirty && folders.Count == 0) ||
                (!Directory.Exists(Path.Combine(root, ".git")) && !File.Exists(Path.Combine(root, ".git"))))
                return output;

            if (recoverDirty)
            {
                using var diff = Create(root);
                foreach (string arg in new[] { "diff", "--name-only", "-z", "--no-renames", "HEAD", "--", "*.gml" })
                    diff.StartInfo.ArgumentList.Add(arg);
                var changed = Run(diff, 60000, "Git executable unavailable.", () => "Git timed out.");
                if (changed.Exit != 0)
                    return output;
                foreach (string path in changed.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] parts = path.Split('/');
                    if (parts.Length >= 3 && (parts[0] == "objects" || parts[0] == "scripts" ||
                        parts[0] == "rooms" || parts[0] == "extensions"))
                        folders.Add(parts[0] + "/" + parts[1] + "/");
                }
            }
            if (folders.Count == 0)
                return output;
            using var tree = Create(root);
            foreach (string arg in new[] { "ls-tree", "-r", "-l", "-z", "HEAD" })
                tree.StartInfo.ArgumentList.Add(arg);
            var entries = Run(tree, 60000, "Git executable unavailable.", () => "Git timed out.");
            if (entries.Exit != 0)
                return output;
            var names = new List<string>();
            var blobs = new List<(string ObjectName, int Size)>();
            foreach (string entry in entries.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                int tab = entry.IndexOf('\t');
                if (tab < 0)
                    continue;
                string path = entry.Substring(tab + 1);
                if (!path.EndsWith(".gml", StringComparison.OrdinalIgnoreCase))
                    continue;
                string[] parts = path.Split('/');
                if (parts.Length < 3 || !folders.Contains(parts[0] + "/" + parts[1] + "/"))
                    continue;
                string[] fields = entry.Substring(0, tab).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length != 4 || fields[1] != "blob" ||
                    (fields[0] != "100644" && fields[0] != "100755") ||
                    !int.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out int size))
                    continue;
                names.Add(path);
                blobs.Add((fields[2], size));
            }
            read_blobs(root, blobs, (index, bytes) =>
            {
                try { output[names[index]] = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
                catch (DecoderFallbackException) { }
            });
            return output;
        }

        internal static Process Create(string root)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            return new Process { StartInfo = info };
        }
    }
}
