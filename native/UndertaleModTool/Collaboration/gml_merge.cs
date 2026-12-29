using System;
using System.IO;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace UndertaleModTool.Collaboration
{
    internal static class GmlMerge
    {
        internal sealed record Result(bool Clean, string MergedSource, string ConflictPreview);

        internal static Dictionary<int, List<(int Start, int Length)>> intraline(string[] lines,
            IReadOnlyDictionary<int, List<(int Start, int Length)>> comments = null)
        {
            var result = new Dictionary<int, List<(int Start, int Length)>>();
            var removed = new List<int>();
            var added = new List<int>();
            string[] comparison = lines;
            if (comments != null && comments.Count != 0)
            {
                comparison = (string[])lines.Clone();
                foreach (var entry in comments)
                {
                    if (entry.Key < 0 || entry.Key >= lines.Length || lines[entry.Key].Length == 0)
                        continue;
                    char[] chars = lines[entry.Key].ToCharArray();
                    foreach (var span in entry.Value)
                    {
                        int from = Math.Clamp(span.Start + 1, 1, chars.Length);
                        int to = Math.Clamp(span.Start + span.Length + 1, from, chars.Length);
                        Array.Fill(chars, ' ', from, to - from);
                    }
                    comparison[entry.Key] = new string(chars).TrimEnd();
                }
            }

            Match[] Tokens(int index) => Regex.Matches(comparison[index].Length > 0
                ? comparison[index].Substring(1) : string.Empty,
                @"\s+|[\p{L}\p{N}_]+|[^\s\p{L}\p{N}_]").Cast<Match>().ToArray();

            void Compare(int a, int b, Match[] oldTokens, Match[] newTokens)
            {
                string oldText = comparison[a].Substring(1), newText = comparison[b].Substring(1);
                if (oldText == newText)
                    return;
                var oldSpans = new List<(int Start, int Length)>();
                var newSpans = new List<(int Start, int Length)>();
                void Difference(int oldStart, int oldEnd, int newStart, int newEnd)
                {
                    while (oldStart < oldEnd && newStart < newEnd &&
                        oldText[oldStart] == newText[newStart])
                    {
                        oldStart++;
                        newStart++;
                    }
                    while (oldStart < oldEnd && newStart < newEnd &&
                        oldText[oldEnd - 1] == newText[newEnd - 1])
                    {
                        oldEnd--;
                        newEnd--;
                    }
                    if (oldEnd > oldStart)
                        oldSpans.Add((oldStart, oldEnd - oldStart));
                    if (newEnd > newStart)
                        newSpans.Add((newStart, newEnd - newStart));
                }
                if (oldTokens.Length > 256 || newTokens.Length > 256)
                    Difference(0, oldText.Length, 0, newText.Length);
                else
                {
                    var lengths = new ushort[oldTokens.Length + 1, newTokens.Length + 1];
                    for (int i = oldTokens.Length - 1; i >= 0; i--)
                        for (int j = newTokens.Length - 1; j >= 0; j--)
                            lengths[i, j] = oldTokens[i].Value == newTokens[j].Value
                                ? (ushort)(lengths[i + 1, j + 1] + 1)
                                : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
                    int x = 0, y = 0, oldStart = 0, newStart = 0;
                    while (x < oldTokens.Length && y < newTokens.Length)
                    {
                        if (oldTokens[x].Value == newTokens[y].Value)
                        {
                            Difference(oldStart, oldTokens[x].Index, newStart, newTokens[y].Index);
                            oldStart = oldTokens[x].Index + oldTokens[x].Length;
                            newStart = newTokens[y].Index + newTokens[y].Length;
                            x++;
                            y++;
                        }
                        else if (lengths[x + 1, y] >= lengths[x, y + 1])
                            x++;
                        else
                            y++;
                    }
                    Difference(oldStart, oldText.Length, newStart, newText.Length);
                }
                if (oldSpans.Count > 0)
                    result[a] = oldSpans;
                if (newSpans.Count > 0)
                    result[b] = newSpans;
            }

            void Flush()
            {
                if (removed.Count != 0 && added.Count != 0 &&
                    removed.Count <= 64 && added.Count <= 64)
                {
                    var before = removed.Select(Tokens).ToArray();
                    var after = added.Select(Tokens).ToArray();
                    var oldWords = before.Select(tokens => tokens.Where(t =>
                        t.Length > 0 && (char.IsLetterOrDigit(t.Value[0]) || t.Value[0] == '_'))
                        .Select(t => t.Value).ToHashSet(StringComparer.Ordinal)).ToArray();
                    var newWords = after.Select(tokens => tokens.Where(t =>
                        t.Length > 0 && (char.IsLetterOrDigit(t.Value[0]) || t.Value[0] == '_'))
                        .Select(t => t.Value).ToHashSet(StringComparer.Ordinal)).ToArray();
                    int Score(int i, int j)
                    {
                        if (removed.Count == 1 && added.Count == 1)
                            return 100;
                        int common = oldWords[i].Count(newWords[j].Contains);
                        return common == 0 ? 0 :
                            200 * common / Math.Max(1, oldWords[i].Count + newWords[j].Count);
                    }
                    var scores = new int[removed.Count + 1, added.Count + 1];
                    for (int i = removed.Count - 1; i >= 0; i--)
                        for (int j = added.Count - 1; j >= 0; j--)
                        {
                            int score = Score(i, j);
                            scores[i, j] = Math.Max(scores[i + 1, j], scores[i, j + 1]);
                            if (score >= 25)
                                scores[i, j] = Math.Max(scores[i, j], score + scores[i + 1, j + 1]);
                        }
                    int x = 0, y = 0;
                    while (x < removed.Count && y < added.Count)
                    {
                        int score = Score(x, y);
                        if (score >= 25 && scores[x, y] == score + scores[x + 1, y + 1])
                        {
                            Compare(removed[x], added[y], before[x], after[y]);
                            x++;
                            y++;
                        }
                        else if (scores[x + 1, y] >= scores[x, y + 1])
                            x++;
                        else
                            y++;
                    }
                }
                removed.Clear();
                added.Clear();
            }

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line == @"\ No newline at end of file")
                    continue;
                if (line.StartsWith("-", StringComparison.Ordinal) && !line.StartsWith("--- ", StringComparison.Ordinal))
                {
                    if (added.Count != 0)
                        Flush();
                    removed.Add(i);
                }
                else if (line.StartsWith("+", StringComparison.Ordinal) && !line.StartsWith("+++ ", StringComparison.Ordinal))
                    added.Add(i);
                else
                    Flush();
            }
            Flush();
            if (comments != null)
            {
                foreach (var entry in result.ToArray())
                {
                    if (!comments.TryGetValue(entry.Key, out var ignored))
                        continue;
                    var filtered = new List<(int Start, int Length)>();
                    foreach (var span in entry.Value)
                    {
                        int start = span.Start, end = span.Start + span.Length;
                        foreach (var comment in ignored.OrderBy(item => item.Start))
                        {
                            if (comment.Start + comment.Length <= start || comment.Start >= end)
                                continue;
                            int stop = Math.Min(comment.Start, end);
                            if (stop > start && !lines[entry.Key].AsSpan(start + 1, stop - start).Trim().IsEmpty)
                                filtered.Add((start, stop - start));
                            start = Math.Min(end, Math.Max(start, comment.Start + comment.Length));
                        }
                        if (start < end && !lines[entry.Key].AsSpan(start + 1, end - start).Trim().IsEmpty)
                            filtered.Add((start, end - start));
                    }
                    if (filtered.Count == 0)
                        result.Remove(entry.Key);
                    else
                        result[entry.Key] = filtered;
                }
            }
            return result;
        }

        internal static bool IsValidCandidate(string source) => source != null && source.IndexOf('\0') < 0 &&
            Encoding.UTF8.GetByteCount(source) <= 4 * 1024 * 1024 &&
            !source.Split('\n').Any(line => line.StartsWith("<<<<<<< Mine", StringComparison.Ordinal) ||
                line.StartsWith("||||||| Base", StringComparison.Ordinal) || line.TrimEnd('\r') == "=======" ||
                line.StartsWith(">>>>>>> Incoming", StringComparison.Ordinal));

        internal static bool IsCleanCandidate(string commonBase, string mine,
            string incoming, string candidate)
        {
            if (candidate == null)
                return false;
            Result result = Preview(commonBase, mine, incoming);
            return result.Clean &&
                string.Equals(result.MergedSource, candidate, StringComparison.Ordinal);
        }

        internal static Result Preview(string commonBase, string mine, string incoming)
        {
            if (commonBase == null)
                throw new ArgumentNullException(nameof(commonBase));
            if (mine == null)
                throw new ArgumentNullException(nameof(mine));
            if (incoming == null)
                throw new ArgumentNullException(nameof(incoming));

            var encoding = new UTF8Encoding(false, true);
            foreach (string value in new[] { commonBase, mine, incoming })
            {
                if (value.IndexOf('\0') >= 0 || encoding.GetByteCount(value) > 4 * 1024 * 1024)
                    throw new InvalidDataException();
            }

            if (string.Equals(mine, incoming, StringComparison.Ordinal))
                return new Result(true, mine, null);
            if (string.Equals(commonBase, mine, StringComparison.Ordinal))
                return new Result(true, incoming, null);
            if (string.Equals(commonBase, incoming, StringComparison.Ordinal))
                return new Result(true, mine, null);

            string temporaryDirectory = Path.Combine(Path.GetTempPath(),
                "MMMT_Gml_Merge_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporaryDirectory);
            try
            {
                string minePath = Path.Combine(temporaryDirectory, "mine.gml");
                string basePath = Path.Combine(temporaryDirectory, "base.gml");
                string incomingPath = Path.Combine(temporaryDirectory, "incoming.gml");
                File.WriteAllText(minePath, mine, encoding);
                File.WriteAllText(basePath, commonBase, encoding);
                File.WriteAllText(incomingPath, incoming, encoding);

                using var process = GitProcess.Create(temporaryDirectory);
                process.StartInfo.StandardOutputEncoding = encoding;
                process.StartInfo.StandardErrorEncoding = encoding;
                process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
                foreach (string arg in new[] {
                    "merge-file", "--stdout", "--diff3", "-L", "Mine", "-L", "Base",
                    "-L", "Incoming", minePath, basePath, incomingPath })
                    process.StartInfo.ArgumentList.Add(arg);

                if (!process.Start())
                    throw new InvalidOperationException();
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(20000))
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (Exception ex)
                    {
                        error_log.Report(nameof(GmlMerge) + ": ", ex);
                    }
                    throw new TimeoutException();
                }
                Task.WaitAll(output, error);
                if (process.ExitCode < 0 || process.ExitCode > 127)
                    throw new InvalidOperationException();
                return process.ExitCode == 0
                    ? new Result(true, output.Result, null)
                    : new Result(false, null, output.Result);
            }
            finally
            {
                try
                {
                    Directory.Delete(temporaryDirectory, true);
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(GmlMerge) + ": ", ex);
                }
            }
        }
    }
}
