using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib.Compiler;

namespace UndertaleModTool;

internal static class FeatherSyntaxDiagnostics
{
    internal static void analyze(string source, Action<string, string, int> add)
    {
        string clean = GmlLexicalText.MaskCommentsAndStrings(source, true, preserveStringOperands: true);
        var stack = new Stack<(char Ch, int Offset)>();
        for (int i = 0; i < clean.Length; i++)
        {
            char c = clean[i];
            if (c == '(' || c == '[' || c == '{')
            {
                stack.Push((c, i));
                continue;
            }
            if (c != ')' && c != ']' && c != '}')
                continue;
            char expected = c == ')' ? '(' : c == ']' ? '[' : '{';
            if (stack.Count == 0 || stack.Peek().Ch != expected)
            {
                add("MMF1001", "Unexpected closing '" + c + "'.", i);
                continue;
            }
            stack.Pop();
        }
        foreach (var open in stack.OrderBy(x => x.Offset))
        {
            char close = open.Ch == '(' ? ')' : open.Ch == '[' ? ']' : '}';
            add("MMF1002", "Missing closing '" + close + "'.", open.Offset);
        }

        foreach (Match match in Regex.Matches(clean, @"(?m)(==|!=|<=|>=|&&|\|\||\+|-|\*|/|%|\?|:|=)[ \t]*\r?$"))
        {
            string line = get_source_line(clean, match.Index).TrimStart();
            if (line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith("case ", StringComparison.Ordinal) || line.StartsWith("case\t", StringComparison.Ordinal) || line.StartsWith("default:", StringComparison.Ordinal))
                continue;
            int probe = match.Index + match.Length;
            while (probe < clean.Length && char.IsWhiteSpace(clean[probe]))
                probe++;
            if (probe < clean.Length && clean[probe] != ';' && clean[probe] != '}')
                continue;
            add("MMF1003", "Expected an expression after '" + match.Groups[1].Value + "'.", match.Groups[1].Index);
        }
    }

    private static string get_source_line(string text, int offset)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        offset = Math.Max(0, Math.Min(offset, text.Length - 1));
        int start = text.LastIndexOf('\n', offset);
        start = start < 0 ? 0 : start + 1;
        int end = text.IndexOf('\n', offset);
        if (end < 0)
            end = text.Length;
        return text.Substring(start, end - start);
    }

}
