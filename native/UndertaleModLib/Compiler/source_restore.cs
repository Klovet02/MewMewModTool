using System;
using System.Collections.Generic;
using System.Linq;

namespace UndertaleModLib.Compiler;

public static class SourceRestore
{
    public static (int Offset, int Length, string Text)? ChangedSpan(string before, string after)
    {
        if (string.Equals(before, after, StringComparison.Ordinal))
            return null;
        int start = 0;
        int common = Math.Min(before.Length, after.Length);
        while (start < common && before[start] == after[start])
            start++;
        int endBefore = before.Length;
        int endAfter = after.Length;
        while (endBefore > start && endAfter > start && before[endBefore - 1] == after[endAfter - 1])
        {
            endBefore--;
            endAfter--;
        }
        return (start, endBefore - start, after.Substring(start, endAfter - start));
    }

    private enum UnifiedDiffOperationKind
    {
        Equal,
        Added,
        Removed
    }

    private sealed class UnifiedDiffOperation
    {
        public UnifiedDiffOperationKind Kind;
        public string Text;
    }

    private static string[] split_lines(string source)
    {
        var lines = new List<string>();
        int start = 0;
        while (start < source.Length)
        {
            int end = start;
            while (end < source.Length && source[end] != '\r' && source[end] != '\n')
                end++;
            if (end < source.Length && source[end] == '\r')
                end++;
            if (end < source.Length && source[end] == '\n')
                end++;
            lines.Add(source.Substring(start, end - start));
            start = end;
        }
        return lines.ToArray();
    }

    private static List<UnifiedDiffOperation> BuildUnifiedDiffOperations(
        string[] oldLines, string[] newLines)
    {
        int n = oldLines.Length;
        int m = newLines.Length;
        int max = n + m;
        int offset = max + 2;
        int size = max * 2 + 5;
        var v = Enumerable.Repeat(-1, size).ToArray();
        v[offset + 1] = 0;
        var trace = new List<int[]>();
        int foundD = 0;
        bool found = false;

        for (int d = 0; d <= max && !found; d++)
        {
            if ((long)(trace.Count + 1) * size * sizeof(int) > 16L * 1024 * 1024)
                return null;
            trace.Add((int[])v.Clone());
            for (int k = -d; k <= d; k += 2)
            {
                int index = offset + k;
                int x;
                if (k == -d || (k != d && v[index - 1] < v[index + 1]))
                    x = v[index + 1];
                else
                    x = v[index - 1] + 1;
                if (x < 0)
                    x = 0;
                int y = x - k;
                while (x < n && y < m && string.Equals(oldLines[x], newLines[y], StringComparison.Ordinal))
                {
                    x++;
                    y++;
                }
                v[index] = x;
                if (x >= n && y >= m)
                {
                    foundD = d;
                    found = true;
                    break;
                }
            }
        }

        var reversed = new List<UnifiedDiffOperation>();
        int bx = n;
        int by = m;
        for (int d = foundD; d >= 0; d--)
        {
            int[] previous = trace[d];
            int k = bx - by;
            int prevK;
            if (k == -d || (k != d && previous[offset + k - 1] < previous[offset + k + 1]))
                prevK = k + 1;
            else
                prevK = k - 1;
            int prevX = d == 0 ? 0 : previous[offset + prevK];
            if (prevX < 0)
                prevX = 0;
            int prevY = prevX - prevK;
            if (d == 0)
            {
                prevX = 0;
                prevY = 0;
            }

            while (bx > prevX && by > prevY)
            {
                bx--;
                by--;
                reversed.Add(new UnifiedDiffOperation { Kind = UnifiedDiffOperationKind.Equal, Text = oldLines[bx] });
            }
            if (d == 0)
                break;
            if (bx == prevX)
            {
                by--;
                reversed.Add(new UnifiedDiffOperation { Kind = UnifiedDiffOperationKind.Added, Text = newLines[by] });
            }
            else
            {
                bx--;
                reversed.Add(new UnifiedDiffOperation { Kind = UnifiedDiffOperationKind.Removed, Text = oldLines[bx] });
            }
        }
        reversed.Reverse();

        return reversed;
    }

    public static string history_diff(string before, string after, string label)
    {
        string[] SplitUnifiedDiffLines(string text)
        {
            string normalized = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split('\n');
            if (lines.Length > 0 && lines[lines.Length - 1].Length == 0)
                return lines.Take(lines.Length - 1).ToArray();
            return lines;
        }

        string[] old_lines = SplitUnifiedDiffLines(before);
        string[] new_lines = SplitUnifiedDiffLines(after);
        var operations = BuildUnifiedDiffOperations(old_lines, new_lines);
        if (operations == null)
            operations = old_lines.Select(line => new UnifiedDiffOperation { Kind = UnifiedDiffOperationKind.Removed, Text = line })
                .Concat(new_lines.Select(line => new UnifiedDiffOperation { Kind = UnifiedDiffOperationKind.Added, Text = line })).ToList();
        var output = new List<string> { "--- Snapshot  " + label, "+++ Current GML" };
        var changes = Enumerable.Range(0, operations.Count).Where(i => operations[i].Kind != UnifiedDiffOperationKind.Equal).ToArray();
        if (changes.Length == 0)
        {
            output.Add("");
            output.Add("No differences.");
            return string.Join(Environment.NewLine, output);
        }

        var ranges = new List<(int Start, int End)>();
        foreach (int change in changes)
        {
            int start = Math.Max(0, change - 3);
            int end = Math.Min(operations.Count - 1, change + 3);
            if (ranges.Count != 0 && start <= ranges[^1].End + 1)
                ranges[^1] = (ranges[^1].Start, Math.Max(ranges[^1].End, end));
            else
                ranges.Add((start, end));
        }

        int old_line = 0, new_line = 0, position = 0;
        foreach (var range in ranges)
        {
            while (position < range.Start)
            {
                if (operations[position].Kind != UnifiedDiffOperationKind.Added)
                    old_line++;
                if (operations[position].Kind != UnifiedDiffOperationKind.Removed)
                    new_line++;
                position++;
            }
            int old_count = 0, new_count = 0;
            for (int i = range.Start; i <= range.End; i++)
            {
                if (operations[i].Kind != UnifiedDiffOperationKind.Added)
                    old_count++;
                if (operations[i].Kind != UnifiedDiffOperationKind.Removed)
                    new_count++;
            }
            output.Add($"@@ -{old_line + (old_count == 0 ? 0 : 1)},{old_count} +{new_line + (new_count == 0 ? 0 : 1)},{new_count} @@");
            for (; position <= range.End; position++)
            {
                var operation = operations[position];
                output.Add((operation.Kind == UnifiedDiffOperationKind.Added ? "+" :
                    operation.Kind == UnifiedDiffOperationKind.Removed ? "-" : " ") + operation.Text.TrimEnd('\n'));
            }
            old_line += old_count;
            new_line += new_count;
        }
        return string.Join(Environment.NewLine, output);
    }

    public static IReadOnlyList<(int Offset, int Length, string Text)> changed_spans(string before, string after)
    {
        var result = new List<(int Offset, int Length, string Text)>();
        if (string.Equals(before, after, StringComparison.Ordinal))
            return result;

        string[] left = split_lines(before);
        string[] right = split_lines(after);
        void add(int offset, string old_text, string new_text)
        {
            if (ChangedSpan(old_text, new_text) is { } span)
                result.Add((offset + span.Offset, span.Length, span.Text));
        }

        void add_run(int offset, List<string> old_lines, List<string> new_lines)
        {
            if (old_lines.Count == new_lines.Count)
            {
                for (int i = 0; i < old_lines.Count; i++)
                {
                    add(offset, old_lines[i], new_lines[i]);
                    offset += old_lines[i].Length;
                }
            }
            else
                add(offset, string.Concat(old_lines), string.Concat(new_lines));
        }

        List<UnifiedDiffOperation> operations = BuildUnifiedDiffOperations(left, right);
        if (operations == null)
        {
            add_run(0, left.ToList(), right.ToList());
            return result;
        }

        int position = 0;
        int run_start = 0;
        var removed = new List<string>();
        var added = new List<string>();
        void flush()
        {
            add_run(run_start, removed, added);
            removed.Clear();
            added.Clear();
        }

        foreach (var operation in operations)
        {
            switch (operation.Kind)
            {
                case UnifiedDiffOperationKind.Equal:
                    flush();
                    position += operation.Text.Length;
                    run_start = position;
                    break;
                case UnifiedDiffOperationKind.Removed:
                    removed.Add(operation.Text);
                    position += operation.Text.Length;
                    break;
                case UnifiedDiffOperationKind.Added:
                    added.Add(operation.Text);
                    break;
            }
        }
        flush();
        return result;
    }
}
