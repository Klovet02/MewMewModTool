using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace UndertaleModLib.Compiler;

public static class SourceOrderLocalScopeGuard
{
    public static string apply(string source, string codeName, out int fixCount)
    {
        fixCount = 0;
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(codeName) || !codeName.StartsWith("gml_Object_", StringComparison.Ordinal))
            return source ?? string.Empty;
        var insertions = get_insertions(source);
        if (insertions.Count == 0)
            return source;
        var builder = new StringBuilder(source);
        for (int i = insertions.Count - 1; i >= 0; i--)
            builder.Insert(insertions[i], "self.");
        fixCount = insertions.Count;
        return builder.ToString();
    }

    private static List<int> get_insertions(string source)
    {
        var result = new List<int>();
        if (string.IsNullOrEmpty(source))
            return result;

        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        var declarations = NativeIdentifierScope.collect_gml_declarations(source);
        var functionRanges = NativeIdentifierScope.get_function_ranges(clean)
            .OrderBy(x => x.Start)
            .ToList();

        var firstLocal = declarations
            .Where(x => x.Kind == "local" && !is_offset_in_ranges(functionRanges, x.Offset))
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.Min(y => y.Offset), StringComparer.Ordinal);
        if (firstLocal.Count == 0)
            return result;

        var withRanges = get_with_block_ranges(clean);
        if (withRanges.Count == 0)
            return result;

        int rangeIndex = 0;
        int withRangeIndex = 0;
        for (int i = 0; i < clean.Length;)
        {
            while (rangeIndex < functionRanges.Count && functionRanges[rangeIndex].End <= i)
                rangeIndex++;
            if (rangeIndex < functionRanges.Count && i >= functionRanges[rangeIndex].Start && i < functionRanges[rangeIndex].End)
            {
                i = functionRanges[rangeIndex].End;
                continue;
            }

            while (withRangeIndex < withRanges.Count && withRanges[withRangeIndex].End <= i)
                withRangeIndex++;
            bool insideWith = withRangeIndex < withRanges.Count &&
                              i >= withRanges[withRangeIndex].Start && i < withRanges[withRangeIndex].End;
            if (!insideWith)
            {
                i++;
                continue;
            }

            char c = clean[i];
            if (!(char.IsLetter(c) || c == '_'))
            {
                i++;
                continue;
            }
            int start = i++;
            while (i < clean.Length && (char.IsLetterOrDigit(clean[i]) || clean[i] == '_'))
                i++;
            string name = clean.Substring(start, i - start);
            if (!firstLocal.TryGetValue(name, out int declarationOffset) || start >= declarationOffset)
                continue;
            if (!should_qualify(clean, start, i))
                continue;
            result.Add(start);
        }
        return result;
    }

    private static List<(int Start, int End)> get_with_block_ranges(string clean)
    {
        var result = new List<(int Start, int End)>();
        if (string.IsNullOrEmpty(clean))
            return result;

        for (int i = 0; i < clean.Length;)
        {
            if (!(char.IsLetter(clean[i]) || clean[i] == '_'))
            {
                i++;
                continue;
            }
            int wordStart = i++;
            while (i < clean.Length && (char.IsLetterOrDigit(clean[i]) || clean[i] == '_'))
                i++;
            if (i - wordStart != 4 || !clean.AsSpan(wordStart, 4).SequenceEqual("with".AsSpan()))
                continue;

            int p = i;
            while (p < clean.Length && char.IsWhiteSpace(clean[p]))
                p++;
            if (p >= clean.Length || clean[p] != '(')
                continue;
            int closeParen = NativeIdentifierScope.find_matching_paren(clean, p);
            if (closeParen < 0)
                continue;
            p = closeParen + 1;
            while (p < clean.Length && char.IsWhiteSpace(clean[p]))
                p++;
            if (p >= clean.Length || clean[p] != '{')
                continue;
            int closeBrace = GmlLexicalText.FindMatchingDelimiter(clean, p, '{', '}');
            if (closeBrace <= p)
                continue;
            result.Add((p + 1, closeBrace));
        }

        return result
            .OrderBy(x => x.Start)
            .ThenByDescending(x => x.End)
            .ToList();
    }

    private static bool is_offset_in_ranges(List<(int Start, int End)> ranges, int offset)
    {
        if (ranges == null)
            return false;
        foreach (var range in ranges)
        {
            if (offset < range.Start)
                return false;
            if (offset >= range.Start && offset < range.End)
                return true;
        }
        return false;
    }

    private static bool should_qualify(string clean, int start, int end)
    {
        if (string.IsNullOrEmpty(clean) || start < 0 || end <= start || end > clean.Length)
            return false;

        int lineStart = clean.LastIndexOf('\n', Math.Max(0, start - 1));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        int p = lineStart;
        while (p < start && (clean[p] == ' ' || clean[p] == '\t'))
            p++;
        if (p < start && clean[p] == '#')
            return false;

        int prev = start - 1;
        while (prev >= 0 && char.IsWhiteSpace(clean[prev]))
            prev--;
        if (prev >= 0 && clean[prev] == '.')
            return false;

        int next = end;
        while (next < clean.Length && char.IsWhiteSpace(clean[next]))
            next++;
        if (next < clean.Length && (clean[next] == '(' || clean[next] == ':'))
            return false;

        int wordEnd = prev + 1;
        while (prev >= 0 && (char.IsLetterOrDigit(clean[prev]) || clean[prev] == '_'))
            prev--;
        if (wordEnd > prev + 1)
        {
            string previousWord = clean.Substring(prev + 1, wordEnd - prev - 1);
            if (previousWord is "var" or "globalvar" or "static" or "function" or "enum" or "macro")
                return false;
        }
        return true;
    }
}
