using System;
using System.Collections.Generic;

namespace UndertaleModLib.Compiler;

public static class GmlFolding
{
    public sealed record FoldRange(int StartOffset, int EndOffset)
    {
        public string Name { get; init; }
        public bool DefaultClosed { get; init; }
    }

    public static List<FoldRange> CreateGmlFoldings(string text)
    {
        var result = new List<FoldRange>();
        if (string.IsNullOrEmpty(text))
            return result;

        var braces = new Stack<int>();
        var regions = new Stack<(int StartOffset, string Name)>();
        var activeCases = new Dictionary<int, (int StartOffset, string Name)>();
        bool inLineComment = false;
        bool inBlockComment = false;
        int blockCommentStart = -1;
        bool inString = false;
        char stringQuote = '\0';
        int lineStart = 0;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';

            if (c == '\n')
            {
                inLineComment = false;
                lineStart = i + 1;
                continue;
            }

            if (inLineComment)
                continue;

            if (inBlockComment)
            {
                if (c == '*' && next == '/')
                {
                    if (blockCommentStart >= 0 && HasLineBreak(text, blockCommentStart, i + 2))
                    {
                        int start = blockCommentStart + 2;
                        int end = i;
                        if (start < end)
                        {
                            result.Add(new FoldRange(start, end)
                            {
                                Name = "...",
                                DefaultClosed = true
                            });
                        }
                    }
                    inBlockComment = false;
                    blockCommentStart = -1;
                    i++;
                }
                continue;
            }

            if (inString)
            {
                if (c == '\\' && i + 1 < text.Length)
                {
                    i++;
                    continue;
                }
                if (c == stringQuote)
                {
                    inString = false;
                    stringQuote = '\0';
                }
                continue;
            }

            if (c == '/' && next == '/')
            {
                inLineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                inBlockComment = true;
                blockCommentStart = i;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                inString = true;
                stringQuote = c;
                continue;
            }

            if (IsOnlyWhitespace(text, lineStart, i))
            {
                int lineEnd = text.IndexOf('\n', i);
                if (lineEnd < 0)
                    lineEnd = text.Length;
                int contentEnd = lineEnd;
                if (contentEnd > i && text[contentEnd - 1] == '\r')
                    contentEnd--;
                string lineText = text.Substring(i, contentEnd - i).Trim();

                if (c == '#')
                {
                    if (lineText.StartsWith("#region", StringComparison.OrdinalIgnoreCase) &&
                        (lineText.Length == 7 || char.IsWhiteSpace(lineText[7])))
                    {
                        string name = lineText.Length > 7 ? lineText.Substring(7).Trim() : string.Empty;
                        regions.Push((contentEnd, string.IsNullOrEmpty(name) ? "..." : name));
                    }
                    else if (lineText.StartsWith("#endregion", StringComparison.OrdinalIgnoreCase) &&
                             (lineText.Length == 10 || char.IsWhiteSpace(lineText[10])) && regions.Count > 0)
                    {
                        var region = regions.Pop();
                        if (region.StartOffset < contentEnd && HasLineBreak(text, region.StartOffset, contentEnd))
                        {
                            result.Add(new FoldRange(region.StartOffset, contentEnd)
                            {
                                Name = region.Name
                            });
                        }
                    }
                    if (lineEnd < text.Length)
                        i = lineEnd - 1;
                    continue;
                }

                if (IsGmlCaseLabel(lineText))
                {
                    int depth = braces.Count;
                    if (activeCases.TryGetValue(depth, out var previousCase))
                        AddGmlCaseFolding(result, text, previousCase.StartOffset, lineStart, previousCase.Name);
                    string name = lineText.Length > 34 ? lineText.Substring(0, 31) + "..." : lineText;
                    activeCases[depth] = (contentEnd, name);
                }
            }

            if (c == '{')
            {
                braces.Push(i);
            }
            else if (c == '}' && braces.Count > 0)
            {
                int depth = braces.Count;
                if (activeCases.TryGetValue(depth, out var activeCase))
                {
                    int caseEnd = IsOnlyWhitespace(text, lineStart, i) ? lineStart : i;
                    AddGmlCaseFolding(result, text, activeCase.StartOffset, caseEnd, activeCase.Name);
                    activeCases.Remove(depth);
                }

                int open = braces.Pop();
                int start = open + 1;
                int end = i;
                if (start < end && HasLineBreak(text, start, end))
                {
                    result.Add(new FoldRange(start, end)
                    {
                        Name = "..."
                    });
                }
            }
        }

        foreach (var activeCase in activeCases.Values)
            AddGmlCaseFolding(result, text, activeCase.StartOffset, text.Length, activeCase.Name);

        result.Sort((a, b) =>
        {
            int compare = a.StartOffset.CompareTo(b.StartOffset);
            return compare != 0 ? compare : b.EndOffset.CompareTo(a.EndOffset);
        });

        var normalized = new List<FoldRange>();
        var endStack = new Stack<int>();
        int previousStart = -1;
        int previousEnd = -1;
        foreach (var folding in result)
        {
            if (folding.StartOffset == previousStart && folding.EndOffset == previousEnd)
                continue;
            while (endStack.Count > 0 && folding.StartOffset >= endStack.Peek())
                endStack.Pop();
            if (endStack.Count > 0 && folding.EndOffset > endStack.Peek())
                continue;
            normalized.Add(folding);
            endStack.Push(folding.EndOffset);
            previousStart = folding.StartOffset;
            previousEnd = folding.EndOffset;
        }
        return normalized;
    }

    private static bool IsGmlCaseLabel(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return false;
        if (line.StartsWith("default", StringComparison.OrdinalIgnoreCase))
        {
            string rest = line.Substring(7).TrimStart();
            return rest.StartsWith(":", StringComparison.Ordinal);
        }
        if (!line.StartsWith("case", StringComparison.OrdinalIgnoreCase))
            return false;
        if (line.Length <= 4 || !char.IsWhiteSpace(line[4]))
            return false;
        return line.IndexOf(':', 5) >= 0;
    }

    private static void AddGmlCaseFolding(List<FoldRange> result, string text, int start, int end, string name)
    {
        if (result == null || start < 0 || end <= start || !HasLineBreak(text, start, end))
            return;
        result.Add(new FoldRange(start, end)
        {
            Name = string.IsNullOrWhiteSpace(name) ? "..." : name
        });
    }

    private static bool IsOnlyWhitespace(string text, int start, int end)
    {
        for (int i = Math.Max(0, start); i < end && i < text.Length; i++)
            if (!char.IsWhiteSpace(text[i]))
                return false;
        return true;
    }

    private static bool HasLineBreak(string text, int start, int end)
    {
        if (string.IsNullOrEmpty(text) || start < 0 || end <= start)
            return false;
        int length = Math.Min(text.Length, end) - start;
        return length > 0 && text.IndexOf('\n', start, length) >= 0;
    }
}
