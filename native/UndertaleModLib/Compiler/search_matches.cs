using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace UndertaleModLib.Compiler;

public static class NativeSearchMatches
{
    public readonly record struct Hit(int LineNumber, string LineText);

    public static bool is_code_span(string source, int start, int length)
    {
        if (source == null || start < 0 || length <= 0 || start > source.Length - length)
            return false;
        int[] map = GmlTernaryAnalysis.SearchExclusionMap(source, true, true);
        return map[start] == map[start + length];
    }

    public static List<Hit> find(string? source, string? query, Regex? expression,
        bool case_sensitive, bool exclude_comments, bool exclude_strings, CancellationToken stop = default, Func<int, bool>? include_offset = null)
    {
        var hits = new List<Hit>();
        if (source == null || (expression == null && string.IsNullOrEmpty(query)))
            return hits;
        int[]? map = exclude_comments || exclude_strings
            ? GmlTernaryAnalysis.SearchExclusionMap(source, exclude_comments, exclude_strings) : null;
        int line_number = 1;
        int line_start = 0;
        int scanned = 0;
        void add(int index, int length)
        {
            stop.ThrowIfCancellationRequested();
            if (include_offset != null && !include_offset(index))
                return;
            int end = index + length;
            if (length == 0 && index < source.Length)
                end++;
            if (map != null && map[index] != map[end])
                return;
            for (; scanned < index; scanned++)
                if (source[scanned] == '\n')
                {
                    line_number++;
                    line_start = scanned + 1;
                }
            int line_end = source.IndexOf('\n', index);
            if (line_end < 0)
                line_end = source.Length;
            if (line_end > line_start && source[line_end - 1] == '\r')
                line_end--;
            string text = line_end - line_start > 128
                ? source.Substring(line_start, 128) + "..." : source[line_start..line_end];
            hits.Add(new Hit(line_number, text));
        }
        if (expression != null)
        {
            foreach (Match match in expression.Matches(source))
                add(match.Index, match.Length);
        }
        else
        {
            var comparison = case_sensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            int index = 0;
            while ((index = source.IndexOf(query!, index, comparison)) >= 0)
            {
                add(index, query!.Length);
                index += query!.Length;
            }
        }
        return hits;
    }
}
