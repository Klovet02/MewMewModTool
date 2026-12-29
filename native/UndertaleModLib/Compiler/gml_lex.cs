using System;

namespace UndertaleModLib.Compiler;

public static class GmlLexicalText
{
    public static string MaskCommentsAndStrings(string text, bool preserveLineBreaks, bool preserveStringOperands = false)
    {
        var chars = text.ToCharArray();
        bool line = false, block = false, escaped = false, verbatim = false;
        char stringMask = preserveStringOperands ? '\uFFFC' : ' ';
        char quote = '\0';
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            char next = i + 1 < chars.Length ? chars[i + 1] : '\0';
            if (line)
            {
                if (c == '\r' || c == '\n')
                    line = false;
                else
                    chars[i] = ' ';
                continue;
            }
            if (block)
            {
                chars[i] = preserveLineBreaks && (c == '\r' || c == '\n') ? c : ' ';
                if (c == '*' && next == '/')
                {
                    chars[++i] = ' ';
                    block = false;
                }
                continue;
            }
            if (quote != '\0')
            {
                chars[i] = preserveLineBreaks && (c == '\r' || c == '\n') ? c : stringMask;
                if (verbatim)
                {
                    if (c == quote && next == quote)
                        chars[++i] = stringMask;
                    else if (c == quote)
                        quote = '\0';
                    continue;
                }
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
                chars[i] = chars[i + 1] = ' ';
                i++;
                line = true;
                continue;
            }
            if (c == '/' && next == '*')
            {
                chars[i] = chars[i + 1] = ' ';
                i++;
                block = true;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                chars[i] = stringMask;
                quote = c;
                verbatim = preserveStringOperands && i > 0 && text[i - 1] == '@';
            }
        }
        return new string(chars);
    }

    public static int FindMatchingDelimiter(string text, int open, char opening, char closing)
    {
        int depth = 0;
        for (int i = open; i < text.Length; i++)
        {
            if (text[i] == opening)
                depth++;
            else if (text[i] == closing && --depth == 0)
                return i;
        }
        return -1;
    }

    public static bool get_call(string source, string clean, int caret, out string functionName, out int openParen, out int closeParen, out int argumentIndex)
    {
        functionName = null;
        openParen = closeParen = -1;
        argumentIndex = 0;
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(clean) || caret < 0)
            return false;

        caret = Math.Min(caret, clean.Length);
        int depth = 0;
        for (int i = caret - 1; i >= 0; i--)
        {
            char c = clean[i];
            if (c == ')')
            {
                depth++;
                continue;
            }
            if (c != '(')
                continue;
            if (depth > 0)
            {
                depth--;
                continue;
            }

            int p = i - 1;
            while (p >= 0 && char.IsWhiteSpace(clean[p]))
                p--;
            int end = p + 1;
            while (p >= 0 && (char.IsLetterOrDigit(clean[p]) || clean[p] == '_'))
                p--;
            if (end <= p + 1)
                continue;
            string candidate = clean.Substring(p + 1, end - p - 1);
            if (candidate is "if" or "for" or "while" or "switch" or "with" or "repeat" or "catch" or "function")
                continue;

            int matching = FindMatchingDelimiter(clean, i, '(', ')');
            if (matching >= 0 && caret > matching)
                continue;

            functionName = candidate;
            openParen = i;
            closeParen = matching;
            argumentIndex = get_active_argument_index(clean, i + 1, caret);
            return true;
        }
        return false;
    }

    private static int get_active_argument_index(string clean, int start, int caret)
    {
        int paren = 0, bracket = 0, brace = 0, index = 0;
        int end = Math.Max(start, Math.Min(caret, clean?.Length ?? 0));
        for (int i = Math.Max(0, start); i < end; i++)
        {
            char c = clean[i];
            switch (c)
            {
                case '(':
                    paren++;
                    break;
                case ')':
                    if (paren > 0)
                        paren--;
                    break;
                case '[':
                    bracket++;
                    break;
                case ']':
                    if (bracket > 0)
                        bracket--;
                    break;
                case '{':
                    brace++;
                    break;
                case '}':
                    if (brace > 0)
                        brace--;
                    break;
                case ',':
                    if (paren == 0 && bracket == 0 && brace == 0)
                        index++;
                    break;
            }
        }
        return index;
    }
}
