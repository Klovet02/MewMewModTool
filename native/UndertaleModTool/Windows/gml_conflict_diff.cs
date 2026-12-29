using System;
using System.Collections.Generic;
using System.Linq;

namespace UndertaleModTool.Collaboration
{
    internal static class gml_conflict_diff
    {
        internal enum conflict_resolution
        {
            unresolved,
            mine,
            incoming,
            both,
            manual
        }

        internal sealed class conflict_block
        {
            internal int index { get; set; }
            internal string[] base_lines { get; init; } = Array.Empty<string>();
            internal string[] mine_lines { get; init; } = Array.Empty<string>();
            internal string[] incoming_lines { get; init; } = Array.Empty<string>();
            internal int start_offset { get; set; }
            internal int length { get; set; }
            internal int initial_mine_lines { get; init; }
            internal int initial_incoming_lines { get; init; }
            internal bool edited { get; set; }
            internal conflict_resolution state { get; set; } = conflict_resolution.unresolved;

            internal bool is_resolved => state != conflict_resolution.unresolved;
        }

        internal sealed class parsed_merge
        {
            internal string eol { get; init; } = "\n";
            internal bool ends_with_newline { get; init; }
            internal string text { get; init; } = string.Empty;
            internal List<conflict_block> blocks { get; init; } = new();
        }

        internal sealed class line_diff
        {
            internal HashSet<int> removed_lines { get; init; } = new();
            internal HashSet<int> added_lines { get; init; } = new();
            internal Dictionary<int, List<(int Start, int Length)>> left_intraline { get; init; } = new();
            internal Dictionary<int, List<(int Start, int Length)>> right_intraline { get; init; } = new();
            internal List<(int Left, int Right)> anchors { get; init; } = new();
        }

        internal static string detect_eol(string text) =>
            !string.IsNullOrEmpty(text) && text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        internal static string[] split_lines(string text, out bool ends_with_newline)
        {
            if (string.IsNullOrEmpty(text))
            {
                ends_with_newline = false;
                return Array.Empty<string>();
            }
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            ends_with_newline = normalized.EndsWith('\n');
            if (ends_with_newline)
                normalized = normalized.Substring(0, normalized.Length - 1);
            return normalized.Split('\n');
        }

        internal static parsed_merge parse_conflicts(string conflict_preview)
        {
            string source = conflict_preview ?? string.Empty;
            string eol = detect_eol(source);
            string[] lines = split_lines(source, out bool ends_with_newline);

            var out_lines = new List<string>(lines.Length);
            var blocks = new List<conflict_block>();
            int cursor = 0;

            void append_line(string line)
            {
                out_lines.Add(line);
                cursor += line.Length + eol.Length;
            }

            int i = 0;
            while (i < lines.Length)
            {
                string line = lines[i];
                if (is_mine_marker(line))
                {
                    int start_i = i;
                    var mine = new List<string>();
                    var common = new List<string>();
                    var incoming = new List<string>();
                    int section = 0;
                    bool closed = false;
                    i++;
                    while (i < lines.Length)
                    {
                        string cur = lines[i];
                        if (section == 0 && cur == "||||||| Base")
                        {
                            section = 1;
                            i++;
                            continue;
                        }
                        if ((section == 0 || section == 1) && cur == "=======")
                        {
                            section = 2;
                            i++;
                            continue;
                        }
                        if (section == 2 && is_incoming_marker(cur))
                        {
                            closed = true;
                            i++;
                            break;
                        }
                        if (section == 0) mine.Add(cur);
                        else if (section == 1) common.Add(cur);
                        else incoming.Add(cur);
                        i++;
                    }
                    if (!closed)
                    {
                        for (int j = start_i; j < lines.Length; j++)
                            append_line(lines[j]);
                        break;
                    }

                    int block_start = cursor;
                    foreach (string m in mine)
                        append_line(m);
                    foreach (string inc in incoming)
                        append_line(inc);
                    int block_length = cursor - block_start;

                    blocks.Add(new conflict_block
                    {
                        index = blocks.Count,
                        base_lines = common.ToArray(),
                        mine_lines = mine.ToArray(),
                        incoming_lines = incoming.ToArray(),
                        start_offset = block_start,
                        length = block_length,
                        initial_mine_lines = mine.Count,
                        initial_incoming_lines = incoming.Count
                    });
                    continue;
                }
                append_line(line);
                i++;
            }

            string text = out_lines.Count == 0
                ? string.Empty
                : string.Join(eol, out_lines) + (ends_with_newline ? eol : string.Empty);

            int max_len = text.Length;
            foreach (var block in blocks)
            {
                if (block.start_offset > max_len)
                    block.start_offset = max_len;
                if (block.start_offset + block.length > max_len)
                    block.length = Math.Max(0, max_len - block.start_offset);
            }

            return new parsed_merge
            {
                eol = eol,
                ends_with_newline = ends_with_newline,
                text = text,
                blocks = blocks
            };
        }

        internal static bool has_raw_markers(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            return lines.Any(line =>
                line.StartsWith("<<<<<<< Mine", StringComparison.Ordinal) ||
                line.StartsWith("||||||| Base", StringComparison.Ordinal) ||
                line == "=======" ||
                line.StartsWith(">>>>>>> Incoming", StringComparison.Ordinal));
        }

        private static bool is_mine_marker(string line) =>
            line == "<<<<<<< Mine" || line.StartsWith("<<<<<<< Mine ", StringComparison.Ordinal);

        private static bool is_incoming_marker(string line) =>
            line == ">>>>>>> Incoming" || line.StartsWith(">>>>>>> Incoming ", StringComparison.Ordinal);

        internal static string format_lines(string[] lines, string eol, bool trailing_newline)
        {
            if (lines == null || lines.Length == 0)
                return string.Empty;
            string joined = string.Join(eol, lines);
            return trailing_newline ? joined + eol : joined;
        }

        internal static string[] lines_for_resolution(conflict_block block, conflict_resolution target) => target switch
        {
            conflict_resolution.mine => block.mine_lines,
            conflict_resolution.incoming => block.incoming_lines,
            conflict_resolution.both => block.mine_lines.Concat(block.incoming_lines).ToArray(),
            _ => block.mine_lines.Concat(block.incoming_lines).ToArray()
        };

        internal static void compute_replacement(string doc_text, conflict_block block, string[] new_lines, string eol,
            out int replace_start, out int replace_length, out string replacement)
        {
            replace_start = Math.Clamp(block.start_offset, 0, doc_text.Length);
            replace_length = Math.Clamp(block.length, 0, doc_text.Length - replace_start);
            bool at_eof = replace_start + replace_length >= doc_text.Length;
            bool had_trailing_eol = replace_length > 0 &&
                doc_text.AsSpan(replace_start, replace_length).EndsWith(eol.AsSpan(), StringComparison.Ordinal);

            if (new_lines == null || new_lines.Length == 0)
            {
                replacement = string.Empty;
                if (at_eof && !had_trailing_eol && replace_start >= eol.Length &&
                    doc_text.AsSpan(replace_start - eol.Length, eol.Length).SequenceEqual(eol.AsSpan()))
                {
                    replace_start -= eol.Length;
                    replace_length += eol.Length;
                }
                return;
            }

            bool trailing_eol = !at_eof || had_trailing_eol;
            replacement = format_lines(new_lines, eol, trailing_eol);
        }

        internal static void apply_document_change(List<conflict_block> blocks, int offset, int removal_length, int insertion_length)
        {
            if (blocks == null || blocks.Count == 0)
                return;
            int edit_end = offset + removal_length;
            int delta = insertion_length - removal_length;

            foreach (var block in blocks)
            {
                int b_start = block.start_offset;
                int b_end = b_start + block.length;

                if (edit_end <= b_start)
                {
                    block.start_offset = b_start + delta;
                    continue;
                }
                if (offset >= b_end)
                    continue;

                int new_start = offset < b_start ? offset + insertion_length : b_start;
                int new_end = edit_end >= b_end
                    ? Math.Max(new_start, offset + insertion_length)
                    : b_end + delta;
                block.start_offset = Math.Max(0, new_start);
                block.length = Math.Max(0, new_end - block.start_offset);

                if (!block.is_resolved)
                    block.edited = true;
                else if (block.state != conflict_resolution.manual)
                    block.state = conflict_resolution.manual;
            }
        }

        internal static line_diff diff_lines(string left_text, string right_text)
        {
            string[] left = split_lines(left_text ?? string.Empty, out _);
            string[] right = split_lines(right_text ?? string.Empty, out _);
            var diff = new line_diff();
            diff.anchors.Add((0, 0));

            int prefix = 0;
            int min_len = Math.Min(left.Length, right.Length);
            while (prefix < min_len && string.Equals(left[prefix], right[prefix], StringComparison.Ordinal))
            {
                diff.anchors.Add((prefix + 1, prefix + 1));
                prefix++;
            }

            int left_end = left.Length;
            int right_end = right.Length;
            while (left_end > prefix && right_end > prefix &&
                   string.Equals(left[left_end - 1], right[right_end - 1], StringComparison.Ordinal))
            {
                left_end--;
                right_end--;
            }

            int m = left_end - prefix;
            int n = right_end - prefix;

            var equal_middle = new List<(int L, int R)>();
            if (m > 0 && n > 0 && (long)m * n <= 2_000_000L)
            {
                var dp = new int[m + 1, n + 1];
                for (int i = m - 1; i >= 0; i--)
                {
                    for (int j = n - 1; j >= 0; j--)
                    {
                        if (string.Equals(left[prefix + i], right[prefix + j], StringComparison.Ordinal))
                            dp[i, j] = dp[i + 1, j + 1] + 1;
                        else
                            dp[i, j] = Math.Max(dp[i + 1, j], dp[i, j + 1]);
                    }
                }
                int x = 0, y = 0;
                while (x < m && y < n)
                {
                    if (string.Equals(left[prefix + x], right[prefix + y], StringComparison.Ordinal))
                    {
                        equal_middle.Add((prefix + x + 1, prefix + y + 1));
                        x++;
                        y++;
                    }
                    else if (dp[x + 1, y] >= dp[x, y + 1])
                        x++;
                    else
                        y++;
                }
            }

            int prev_l = prefix;
            int prev_r = prefix;
            foreach (var eq in equal_middle)
            {
                record_hunk(diff, left, right, prev_l, eq.L - 1, prev_r, eq.R - 1);
                diff.anchors.Add(eq);
                prev_l = eq.L;
                prev_r = eq.R;
            }
            record_hunk(diff, left, right, prev_l, left_end, prev_r, right_end);

            int tail_count = left.Length - left_end;
            for (int t = 0; t < tail_count; t++)
                diff.anchors.Add((left_end + t + 1, right_end + t + 1));

            diff.anchors.Add((left.Length + 1, right.Length + 1));
            return diff;
        }

        private static void record_hunk(line_diff diff, string[] left, string[] right,
            int l_start, int l_end, int r_start, int r_end)
        {
            int l_count = l_end - l_start;
            int r_count = r_end - r_start;
            if (l_count <= 0 && r_count <= 0)
                return;

            for (int i = l_start; i < l_end; i++)
                diff.removed_lines.Add(i + 1);
            for (int j = r_start; j < r_end; j++)
                diff.added_lines.Add(j + 1);

            if (l_count > 0 && r_count > 0 && l_count <= 64 && r_count <= 64)
            {
                var hunk = new string[l_count + r_count];
                for (int i = 0; i < l_count; i++)
                    hunk[i] = "-" + left[l_start + i];
                for (int j = 0; j < r_count; j++)
                    hunk[l_count + j] = "+" + right[r_start + j];
                var spans = GmlMerge.intraline(hunk);
                foreach (var pair in spans)
                {
                    if (pair.Key < l_count)
                        diff.left_intraline[l_start + pair.Key + 1] = pair.Value;
                    else
                        diff.right_intraline[r_start + (pair.Key - l_count) + 1] = pair.Value;
                }
            }
        }

        internal static double map_line(IReadOnlyList<(int Left, int Right)> anchors, double source_line, bool left_to_right)
        {
            if (anchors == null || anchors.Count == 0)
                return source_line;

            double src(int idx) => left_to_right ? anchors[idx].Left : anchors[idx].Right;
            double dst(int idx) => left_to_right ? anchors[idx].Right : anchors[idx].Left;

            if (source_line <= src(0))
                return dst(0);
            int last = anchors.Count - 1;
            if (source_line >= src(last))
                return dst(last);

            int low = 0, high = last;
            while (low + 1 < high)
            {
                int mid = (low + high) / 2;
                if (src(mid) <= source_line)
                    low = mid;
                else
                    high = mid;
            }
            double s0 = src(low), s1 = src(high);
            double d0 = dst(low), d1 = dst(high);
            if (s1 <= s0)
                return d0;
            double t = (source_line - s0) / (s1 - s0);
            return d0 + t * (d1 - d0);
        }
    }
}
