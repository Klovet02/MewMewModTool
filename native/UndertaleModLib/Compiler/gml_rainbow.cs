using System;
using System.Collections.Generic;

namespace UndertaleModLib.Compiler;

public static class GmlRainbow
{
    public readonly record struct Symbol(int Offset, int Depth, bool CurlyOnly);

    public static List<Symbol> color_map(string source, bool brackets, bool curly_only, bool ternaries) =>
        color_map(source, brackets, curly_only, ternaries, null);

    public static List<Symbol> color_map(string source, bool brackets, bool curly_only, bool ternaries, Dictionary<int, int> partners)
    {
        var result = new List<Symbol>();
        partners?.Clear();
        if (brackets)
            foreach (var value in build_brackets(source, curly_only, curly_only ? null : partners))
                result.Add(new Symbol(value.Key, value.Value, curly_only));
        if (partners != null && (!brackets || curly_only))
            build_brackets(source, false, partners);
        if (ternaries || partners != null)
            foreach (var pair in GmlTernaryAnalysis.Analyze(source).Pairs)
            {
                if (ternaries)
                {
                    result.Add(new Symbol(pair.Question, pair.Depth, false));
                    result.Add(new Symbol(pair.Colon, pair.Depth, false));
                }
                if (partners != null)
                {
                    partners[pair.Question] = pair.Colon;
                    partners[pair.Colon] = pair.Question;
                }
            }
        result.Sort((left, right) => left.Offset.CompareTo(right.Offset));
        return result;
    }

    private static List<KeyValuePair<int, int>> build_brackets(string text, bool curly_only, Dictionary<int, int> partners)
    {
        var result = new List<KeyValuePair<int, int>>();
        text ??= string.Empty;
        var stack = new Stack<(char Bracket, int Color, int Offset)>();
        bool lineComment = false;
        bool blockComment = false;
        char quote = '\0';
        bool escaped = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';

            if (lineComment)
            {
                if (c == '\r' || c == '\n')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                if (escaped)
                {
                    escaped = false;
                    continue;
                }
                if (c == '\\')
                {
                    escaped = true;
                    continue;
                }
                if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }

            if (curly_only)
            {
                if (c == '{' || c == '}')
                    result.Add(new KeyValuePair<int, int>(i, 0));
                continue;
            }

            if (c == '(' || c == '[' || c == '{')
            {
                int color = stack.Count % 4;
                result.Add(new KeyValuePair<int, int>(i, color));
                stack.Push((c, color, i));
                continue;
            }
            if (c == ')' || c == ']' || c == '}')
            {
                char expected = c == ')' ? '(' : c == ']' ? '[' : '{';
                if (stack.Count > 0 && stack.Peek().Bracket == expected)
                {
                    var match = stack.Pop();
                    result.Add(new KeyValuePair<int, int>(i, match.Color));
                    if (partners != null)
                    {
                        partners[match.Offset] = i;
                        partners[i] = match.Offset;
                    }
                }
            }
        }
        return result;
    }
}
