using System;
using System.Text;
using System.Collections.Generic;

namespace UndertaleModLib.Compiler;

public static class GmlWordOperatorNormalization
{
    private static bool IsGmlIdentifierStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsGmlIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static string PeekNextCodeWord(string source, int index)
    {
        if (string.IsNullOrEmpty(source))
            return null;
        int i = Math.Max(0, index);
        while (i < source.Length)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (c == '/' && next == '/')
            {
                i += 2;
                while (i < source.Length && source[i] != '\r' && source[i] != '\n')
                    i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                    i++;
                i = Math.Min(source.Length, i + 2);
                continue;
            }
            if (!IsGmlIdentifierStart(c))
                return null;
            int start = i++;
            while (i < source.Length && IsGmlIdentifierPart(source[i]))
                i++;
            return source.Substring(start, i - start);
        }
        return null;
    }

    private static bool CanEndComparisonOperand(string word)
    {
        return word is not ("and" or "or" or "xor" or "not" or "mod" or "div" or
            "isnot" or "var" or "globalvar" or "static" or "return" or "throw" or
            "new" or "function" or "if" or "else" or "for" or "while" or "with" or
            "repeat" or "until" or "do" or "switch" or "case" or "default" or
            "break" or "continue" or "exit" or "enum" or "in" or "as" or "then" or
            "try" or "catch" or "finally" or "delete");
    }

    private static bool can_start_operand(string source, int index)
    {
        int i = Math.Max(0, index);
        while (i < source.Length)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (c == '/' && next == '/')
            {
                i += 2;
                while (i < source.Length && source[i] != '\r' && source[i] != '\n')
                    i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                    i++;
                i = Math.Min(source.Length, i + 2);
                continue;
            }
            return IsGmlIdentifierStart(c) || char.IsDigit(c) ||
                c is '(' or '[' or '{' or '"' or '\'' or '@' or '$' or '#' or
                    '+' or '-' or '!' or '~' or '.';
        }
        return false;
    }

    public static string ToSymbolic(string source)
    {
        if (string.IsNullOrEmpty(source))
            return source ?? string.Empty;

        var builder = new StringBuilder(source.Length);
        bool suppressNextNotAfterIs = false;
        int suppressNotWhitespaceStart = -1;
        bool lineComment = false;
        bool blockComment = false;
        bool escaped = false;
        bool verbatim = false;
        char quote = '\0';
        bool can_end_operand = false; // for "is"

        for (int i = 0; i < source.Length;)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';

            if (lineComment)
            {
                builder.Append(c);
                i++;
                if (c == '\r' || c == '\n')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                builder.Append(c);
                i++;
                if (c == '*' && next == '/')
                {
                    builder.Append('/');
                    i++;
                    blockComment = false;
                }
                continue;
            }
            if (quote != '\0')
            {
                builder.Append(c);
                i++;
                if (verbatim)
                {
                    if (c == quote)
                    {
                        quote = '\0';
                        verbatim = false;
                        can_end_operand = true;
                    }
                }
                else if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                {
                    quote = '\0';
                    can_end_operand = true;
                }
                continue;
            }
            if (c == '/' && next == '/')
            {
                builder.Append("//");
                i += 2;
                lineComment = true;
                continue;
            }
            if (c == '/' && next == '*')
            {
                builder.Append("/*");
                i += 2;
                blockComment = true;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                verbatim = i > 0 && source[i - 1] == '@';
                builder.Append(c);
                i++;
                can_end_operand = false;
                continue;
            }
            if (!IsGmlIdentifierStart(c))
            {
                builder.Append(c);
                i++;
                if (!char.IsWhiteSpace(c))
                    can_end_operand = char.IsDigit(c) || c is ')' or ']' or '}';
                continue;
            }

            int start = i++;
            while (i < source.Length && IsGmlIdentifierPart(source[i]))
                i++;
            string word = source.Substring(start, i - start);
            string replacement = null;
            switch (word)
            {
                case "and":
                    if (!string.Equals(PeekNextCodeWord(source, i), "then", StringComparison.Ordinal))
                        replacement = "&&";
                    break;
                case "or":
                    replacement = "||";
                    break;
                case "xor":
                    replacement = "^^";
                    break;
                case "not":
                    if (suppressNextNotAfterIs)
                    {
                        if (suppressNotWhitespaceStart >= 0 && suppressNotWhitespaceStart <= builder.Length)
                        {
                            bool onlyWhitespace = true;
                            for (int j = suppressNotWhitespaceStart; j < builder.Length; j++)
                            {
                                if (!char.IsWhiteSpace(builder[j]))
                                {
                                    onlyWhitespace = false;
                                    break;
                                }
                            }
                            if (onlyWhitespace)
                                builder.Length = suppressNotWhitespaceStart;
                        }
                        replacement = string.Empty;
                        suppressNextNotAfterIs = false;
                        suppressNotWhitespaceStart = -1;
                    }
                    else
                    {
                        replacement = "!";
                        int operand = i;
                        while (operand < source.Length && (source[operand] is ' ' or '\t'))
                            operand++;
                        if (operand < source.Length && source[operand] is not ('\r' or '\n' or '=') &&
                            !(source[operand] == '/' && operand + 1 < source.Length && (source[operand + 1] is '/' or '*')))
                            i = operand;
                    }
                    break;
                case "mod":
                    replacement = "%";
                    break;
                case "is":
                    if (!can_end_operand || !can_start_operand(source, i))
                        break;
                    if (string.Equals(PeekNextCodeWord(source, i), "not", StringComparison.Ordinal))
                    {
                        replacement = "!=";
                        suppressNextNotAfterIs = true;
                    }
                    else
                    {
                        replacement = "==";
                    }
                    break;
                case "isnot":
                    if (can_end_operand && can_start_operand(source, i))
                        replacement = "!=";
                    break;
            }
            builder.Append(replacement ?? word);
            can_end_operand = replacement == null && CanEndComparisonOperand(word);
            if (word == "is" && suppressNextNotAfterIs)
                suppressNotWhitespaceStart = builder.Length;
        }
        return builder.ToString();
    }
}

public static class GmlAndThenNormalization
{
    private readonly struct Replacement
    {
        internal readonly int End;
        internal readonly int CloseAt;
        internal Replacement(int end, int closeAt)
        {
            End = end;
            CloseAt = closeAt;
        }
    }

    public static string ApplySetting(string source, bool normalizeWordOperators,
        bool preserveAndThenOperator) =>
        normalizeWordOperators && !preserveAndThenOperator
            ? ToGroupedSymbolic(source)
            : source ?? string.Empty;

    internal static bool ContainsCompoundOperator(string source)
    {
        if (string.IsNullOrEmpty(source))
            return false;
        for (int i = 0; i < source.Length;)
        {
            if (SkipLiteralOrComment(source, ref i))
                continue;
            if (!IsStart(source[i]))
            {
                i++;
                continue;
            }
            int begin = i++;
            while (i < source.Length && IsPart(source[i]))
                i++;
            if (i - begin != 3 || string.CompareOrdinal(source, begin, "and", 0, 3) != 0)
                continue;
            int then = i;
            while (then < source.Length && char.IsWhiteSpace(source[then]))
                then++;
            if (then > i && then + 4 <= source.Length &&
                string.CompareOrdinal(source, then, "then", 0, 4) == 0 &&
                (then + 4 == source.Length || !IsPart(source[then + 4])))
                return true;
        }
        return false;
    }

    internal static string ToGroupedSymbolic(string source)
    {
        if (string.IsNullOrEmpty(source) || source.IndexOf("and", StringComparison.Ordinal) < 0)
            return source ?? string.Empty;
        var replacements = new Dictionary<int, Replacement>();
        var closings = new Dictionary<int, int>();
        for (int i = 0; i < source.Length;)
        {
            if (SkipLiteralOrComment(source, ref i))
                continue;
            if (!IsStart(source[i]))
            {
                i++;
                continue;
            }
            int begin = i++;
            while (i < source.Length && IsPart(source[i]))
                i++;
            if (i - begin != 3 || string.CompareOrdinal(source, begin, "and", 0, 3) != 0)
                continue;
            int then = i;
            while (then < source.Length && (source[then] == ' ' || source[then] == '\t' || source[then] == '\r' || source[then] == '\n'))
                then++;
            if (then == i || then + 4 > source.Length ||
                string.CompareOrdinal(source, then, "then", 0, 4) != 0 ||
                (then + 4 < source.Length && IsPart(source[then + 4])))
                continue;
            int afterThen = then + 4;
            if (!TryFindRhsBoundary(source, afterThen, IsBareControlCondition(source, begin),
                    out int closeAt))
                continue;
            replacements[begin] = new Replacement(afterThen, closeAt);
            closings[closeAt] = closings.TryGetValue(closeAt, out int count) ? count + 1 : 1;
            i = afterThen;
        }
        if (replacements.Count == 0)
            return source;
        var result = new StringBuilder(source.Length + replacements.Count * 4);
        for (int i = 0; i <= source.Length;)
        {
            if (closings.TryGetValue(i, out int count))
                result.Append(')', count);
            if (i == source.Length)
                break;
            if (replacements.TryGetValue(i, out Replacement rep))
            {
                result.Append("&& (");
                i = rep.End;
            }
            else
                result.Append(source[i++]);
        }
        return result.ToString();
    }

    private static bool IsBareControlCondition(string s, int operatorStart)
    {
        int p = operatorStart;
        while (p > 0 && s[p - 1] != '\r' && s[p - 1] != '\n')
            p--;
        while (p < operatorStart && (s[p] == ' ' || s[p] == '\t'))
            p++;
        if (ReadWord(s, ref p, "else"))
        {
            if (!ReadWord(s, ref p, "if"))
                return false;
        }
        else if (!ReadWord(s, ref p, "if") && !ReadWord(s, ref p, "while") &&
                 !ReadWord(s, ref p, "repeat") && !ReadWord(s, ref p, "with"))
            return false;

        int depth = 0;
        for (int i = p; i < operatorStart;)
        {
            if (SkipLiteralOrComment(s, ref i))
                continue;
            if (s[i] == '(')
                depth++;
            else if (s[i] == ')')
                depth--;
            if (depth < 0)
                return false;
            i++;
        }
        return depth == 0;
    }

    private static bool ReadWord(string s, ref int index, string word)
    {
        while (index < s.Length && (s[index] == ' ' || s[index] == '\t'))
            index++;
        if (index + word.Length > s.Length ||
            string.CompareOrdinal(s, index, word, 0, word.Length) != 0 ||
            (index + word.Length < s.Length && IsPart(s[index + word.Length])))
            return false;
        index += word.Length;
        return true;
    }

    private static bool EndsWithCompleteOperand(string s, int start, int end)
    {
        if (end <= start)
            return false;
        char last = s[end - 1];
        if (last == ')' || last == ']' || last == '}' || last == '\'' || last == '"')
            return true;
        if (!IsPart(last))
            return false;
        int p = end;
        while (p > start && IsPart(s[p - 1]))
            p--;
        string word = s.Substring(p, end - p);
        return word != "and" && word != "or" && word != "xor" &&
               word != "not" && word != "then" && word != "is" &&
               word != "in" && word != "div" && word != "mod" && word != "as";
    }

    private static bool continues_expression(string s, int index)
    {
        int i = index;
        while (i < s.Length)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i]))
                i++;
            if (i + 1 < s.Length && s[i] == '/' && s[i + 1] == '/')
            {
                i += 2;
                while (i < s.Length && s[i] != '\r' && s[i] != '\n')
                    i++;
                continue;
            }
            if (i + 1 < s.Length && s[i] == '/' && s[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < s.Length && !(s[i] == '*' && s[i + 1] == '/'))
                    i++;
                i = Math.Min(s.Length, i + 2);
                continue;
            }
            break;
        }
        if (i >= s.Length)
            return true;
        char c = s[i];
        if ("([{.,?:;+-*/%&|^=!<>~#}]".IndexOf(c) >= 0)
            return true;
        if (IsStart(c))
        {
            int p = i + 1;
            while (p < s.Length && IsPart(s[p]))
                p++;
            string word = s.Substring(i, p - i);
            if (word is "and" or "or" or "xor" or "not" or "then" or "is" or
                "in" or "div" or "mod" or "as" or "else" or "case" or "default")
                return true;
        }
        return false;
    }

    private static bool TryFindRhsBoundary(string s, int index, bool bareControl,
        out int boundary)
    {
        int paren = 0, bracket = 0, braces = 0;
        int lastSignificantEnd = index;
        for (int i = index; i < s.Length;)
        {
            if (paren == 0 && bracket == 0 && braces == 0 &&
                s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                int afterComment = i + 2;
                while (afterComment < s.Length && s[afterComment] != '\r' &&
                    s[afterComment] != '\n')
                    afterComment++;
                while (afterComment < s.Length && char.IsWhiteSpace(s[afterComment]))
                    afterComment++;
                if (afterComment < s.Length && s[afterComment] == '{')
                {
                    boundary = i;
                    while (boundary > index && char.IsWhiteSpace(s[boundary - 1]))
                        boundary--;
                    return true;
                }
            }
            int beforeToken = i;
            if (SkipLiteralOrComment(s, ref i))
            {
                if (s[beforeToken] == '"' || s[beforeToken] == '\'')
                    lastSignificantEnd = i;
                continue;
            }
            char c = s[i];
            if (bareControl && (c == '\r' || c == '\n') &&
                paren == 0 && bracket == 0 && braces == 0 &&
                EndsWithCompleteOperand(s, index, lastSignificantEnd) &&
                !continues_expression(s, i + 1))
            {
                boundary = lastSignificantEnd;
                return true;
            }
            switch (c)
            {
                case '(':
                    paren++;
                    break;
                case '[':
                    bracket++;
                    break;
                case '{':
                    if (paren == 0 && bracket == 0 && braces == 0)
                    {
                        boundary = i;
                        while (boundary > index && char.IsWhiteSpace(s[boundary - 1]))
                            boundary--;
                        return true;
                    }
                    braces++;
                    break;
                case ')':
                    if (paren == 0 && bracket == 0 && braces == 0)
                    {
                        boundary = i;
                        return true;
                    }
                    if (paren == 0)
                    {
                        boundary = 0;
                        return false;
                    }
                    paren--;
                    break;
                case ']':
                    if (paren == 0 && bracket == 0 && braces == 0)
                    {
                        boundary = i;
                        return true;
                    }
                    if (bracket == 0)
                    {
                        boundary = 0;
                        return false;
                    }
                    bracket--;
                    break;
                case '}':
                    if (paren == 0 && bracket == 0 && braces == 0)
                    {
                        boundary = i;
                        return true;
                    }
                    if (braces == 0)
                    {
                        boundary = 0;
                        return false;
                    }
                    braces--;
                    break;
                case ',':
                case ';':
                    if (paren == 0 && bracket == 0 && braces == 0)
                    {
                        if (bareControl)
                        {
                            boundary = 0;
                            return false;
                        }
                        boundary = i;
                        return true;
                    }
                    break;
            }
            if (!char.IsWhiteSpace(c))
                lastSignificantEnd = i + 1;
            i++;
        }
        boundary = 0;
        return false;
    }

    private static bool SkipLiteralOrComment(string s, ref int index)
    {
        if (index >= s.Length)
            return false;
        char c = s[index], next = index + 1 < s.Length ? s[index + 1] : '\0';
        if (c == '/' && next == '/')
        {
            index += 2;
            while (index < s.Length && s[index] != '\r' && s[index] != '\n')
                index++;
            return true;
        }
        if (c == '/' && next == '*')
        {
            index += 2;
            while (index + 1 < s.Length && !(s[index] == '*' && s[index + 1] == '/'))
                index++;
            index = Math.Min(s.Length, index + 2);
            return true;
        }
        if (c != '"' && c != '\'')
            return false;
        char quote = c;
        bool verbatim = index > 0 && s[index - 1] == '@';
        index++;
        bool escaped = false;
        while (index < s.Length)
        {
            char ch = s[index++];
            if (!verbatim && escaped)
                escaped = false;
            else if (!verbatim && ch == '\\')
                escaped = true;
            else if (ch == quote)
                break;
        }
        return true;
    }
    private static bool IsStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsPart(char c) => char.IsLetterOrDigit(c) || c == '_';
}
