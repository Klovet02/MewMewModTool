using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationMineAudit
    {
        internal sealed record ContentStamp(long Size, string Sha256);
        internal sealed record Identity(string Head, string Upstream, string Branch, string Fingerprint);
        internal sealed record FileComparison(string Path, string Status, string BaseRevision,
            string BeforeBlob, string BeforeMode, long? BeforeSize, string AfterBlob, string AfterMode,
            long? AfterSize, string WorkingSha256, string DiffKind, string UnifiedDiff);
        private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
        private static readonly UTF8Encoding Utf8 = new(false, true);

        internal static string RequireGit(string root, params string[] args)
        {
            using var process = GitProcess.Create(root);
            process.StartInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            process.StartInfo.Environment["GIT_PAGER"] = "cat";
            process.StartInfo.ArgumentList.Add("--literal-pathspecs");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=false");
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);
            var result = GitProcess.Run(process, 120000, "Could not start Git.", () => "Git operation timed out.");
            if (result.Exit != 0)
                throw new IOException(result.Error);
            return result.Output;
        }

        internal static string SafePath(string root, string relative)
        {
            try
            {
                return baseline_check.SafePath(root, relative);
            }
            catch (InvalidDataException ex)
            {
                throw new IOException("Unsafe audit path: " + relative, ex);
            }
        }

        private static void RejectLink(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Unsafe audit path: " + path);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        internal static ContentStamp Stamp(string path)
        {
            RejectLink(path);
            if (!File.Exists(path))
                return null;
            using var stream = File.OpenRead(path);
            return new ContentStamp(stream.Length, Convert.ToHexString(SHA256.HashData(stream)));
        }

        internal static Identity Capture(string root, string upstream, IEnumerable<string> resourcePaths)
        {
            string head = RequireGit(root, "rev-parse", "--verify", "HEAD").Trim();
            string remote = string.IsNullOrWhiteSpace(upstream) || upstream == "(not configured)" ? "" :
                RequireGit(root, "rev-parse", "--verify", "@{upstream}").Trim();
            string branch = RequireGit(root, "branch", "--show-current").Trim();
            string status = RequireGit(root, "status", "--porcelain=v1", "-z", "--untracked-files=all");
            string index = RequireGit(root, "ls-files", "--stage", "-z");
            string indexFlags = RequireGit(root, "ls-files", "-v", "-z");
            var paths = new HashSet<string>(resourcePaths, Paths);
            string[] chunks = status.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < chunks.Length; i++)
            {
                string entry = chunks[i];
                if (entry.Length < 4 || entry[2] != ' ')
                    throw new IOException("Invalid Git status record.");
                paths.Add(entry.Substring(3));
                if (entry.Substring(0, 2).IndexOfAny(new[] { 'R', 'C' }) >= 0)
                {
                    if (++i >= chunks.Length)
                        throw new IOException("Incomplete Git rename record.");
                    paths.Add(chunks[i]);
                }
            }
            paths.Add(".mmmt-bridge/manifest.json");
            paths.Add(".mmmt-bridge/function-renames-pending.json");
            paths.Add(".mmmt/asset-renames.json");
            paths.Add(".mmmt/function-renames.json");
            string gitDir = RequireGit(root, "rev-parse", "--absolute-git-dir").Trim();
            var workspace = paths.OrderBy(path => path, StringComparer.Ordinal).Select(path =>
                new { Path = path, Content = Stamp(SafePath(root, path)) }).ToArray();
            var metadata = new[] { "mmmt-hidden-mine.json", "mmmt-rejected-mine.json", "mmmt-accepted-incoming.json",
                "mmmt-rejected-incoming-commits.json", "mmmt-collaboration/drafts.json" }.Select(path =>
                new { Path = path, Content = Stamp(SafePath(gitDir, path)) }).ToArray();
            string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { head, remote, branch, upstream, status, index, indexFlags, workspace, metadata })));
            return new Identity(head, remote, branch, fingerprint);
        }

        internal static string CompanionMetadata(string path)
        {
            string[] parts = path.Split('/');
            return parts.Length >= 3 && (parts[0].Equals("sprites", StringComparison.OrdinalIgnoreCase) ||
                parts[0].Equals("sounds", StringComparison.OrdinalIgnoreCase))
                ? parts[0] + "/" + parts[1] + "/" + parts[1] + ".yy" : null;
        }

        internal static bool IsKnownBinary(string path) => Path.GetExtension(path).ToLowerInvariant() is
            ".png" or ".jpg" or ".jpeg" or ".ogg" or ".wav" or ".mp3" or ".flac" or ".webp" or ".gif" or ".bin";

        internal static string AddedDiff(string path, string text)
        {
            string normalized = text.Replace("\r\n", "\n");
            if (normalized.Length == 0)
                return "diff --git a/" + path + " b/" + path + "\nnew file mode 100644\n";
            string[] lines = normalized.Split('\n');
            bool newline = normalized.EndsWith('\n');
            int count = lines.Length - (newline ? 1 : 0);
            var output = new StringBuilder();
            output.Append("diff --git a/").Append(path).Append(" b/").Append(path).Append('\n')
                .Append("new file mode 100644\n--- /dev/null\n+++ b/").Append(path)
                .Append("\n@@ -0,0 +1,").Append(count).Append(" @@\n");
            for (int i = 0; i < count; i++)
                output.Append('+').Append(lines[i]).Append('\n');
            if (!newline)
                output.Append("\\ No newline at end of file\n");
            return output.ToString();
        }

        internal static FileComparison Compare(string root, string path, string status, string baseline, string current,
            CollaborationIncomingAcceptance.TreeEntry before, CollaborationIncomingAcceptance.TreeEntry after)
        {
            bool committed = current != null;
            string absolute = SafePath(root, path);
            ContentStamp working = committed ? null : Stamp(absolute);
            string diff = null;
            string kind = "Text";
            if (IsKnownBinary(path) || before?.Type is not (null or "blob") || after?.Type is not (null or "blob") ||
                before?.Mode == "120000" || after?.Mode == "120000")
                kind = "BinaryOrNonRegular";
            else if (status == "Untracked" && before == null && working != null)
            {
                byte[] bytes = File.ReadAllBytes(absolute);
                try
                {
                    if (bytes.Contains((byte)0))
                        kind = "BinaryOrNonRegular";
                    else
                        diff = AddedDiff(path, Utf8.GetString(bytes));
                }
                catch (DecoderFallbackException) { kind = "BinaryOrNonRegular"; }
            }
            else
            {
                var args = new List<string> { "diff", "--no-ext-diff", "--no-textconv", "--no-color", "--no-renames",
                    "--ignore-space-at-eol", "--unified=3", baseline };
                if (committed)
                    args.Add(current);
                args.Add("--");
                args.Add(path);
                diff = RequireGit(root, args.ToArray());
                if (diff.Split('\n').Any(line => line.StartsWith("Binary files ", StringComparison.Ordinal) &&
                    line.EndsWith(" differ", StringComparison.Ordinal)))
                {
                    kind = "BinaryOrNonRegular";
                    diff = null;
                }
                else if (diff.Length == 0)
                    kind = "NoTextualChange";
            }
            return new FileComparison(path, status, baseline, before?.Blob, before?.Mode, Size(before),
                after?.Blob, after?.Mode, committed ? Size(after) : working?.Size, working?.Sha256, kind, diff);
        }

        private static long? Size(CollaborationIncomingAcceptance.TreeEntry entry) =>
            long.TryParse(entry?.Size, out long size) ? size : null;

        internal static void WriteOutsideWorkspace(string destination, string root, object document)
        {
            string path = Path.GetFullPath(destination);
            string gitDir = RequireGit(root, "rev-parse", "--absolute-git-dir").Trim();
            bool Inside(string folder) => path.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) +
                Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Inside(root) || Inside(gitDir))
                throw new IOException("Choose a JSON file outside the Collaboration workspace.");
            for (string folder = Path.GetDirectoryName(path); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
                RejectLink(folder);
            RejectLink(path);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    JsonSerializer.Serialize(stream, document, new JsonSerializerOptions { WriteIndented = true });
                File.Move(temp, path, true);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }
    }
}
