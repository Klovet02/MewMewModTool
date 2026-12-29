using System;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using System.Text.RegularExpressions;

namespace UndertaleModTool;

internal sealed class loc_comments
{
    private static readonly Regex Call = new(
        @"\G(?<function>[A-Za-z_][A-Za-z0-9_]*)\s*\(\s*""(?<key>(?:\\.|[^""\\])*)""\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TwoArgCall = new(
        @"\G(?<function>[A-Za-z_][A-Za-z0-9_]*)\s*\(\s*""(?<table>(?:\\.|[^""\\])*)""\s*,\s*""(?<key>(?:\\.|[^""\\])*)""\s*(?:,[^()]+)?\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly Dictionary<string, HashSet<string>> known = new(StringComparer.Ordinal);
    private const string Missing = "<localization fetch error>";

    private static bool Identifier(char c) => char.IsLetterOrDigit(c) || c == '_';

    internal string Strip(string source, Func<string, string, string> lookup, IReadOnlySet<string> aliases = null) =>
        Transform(source, lookup, false, aliases);

    internal string Render(string source, Func<string, string, string> lookup, IReadOnlySet<string> aliases = null) =>
        Transform(source, lookup, true, aliases);

    private static string family(string function, IReadOnlySet<string> aliases)
    {
        if (function.StartsWith("scr_84_get_lang_string", StringComparison.Ordinal))
            return "scr_84_get_lang_string";
        if (function == "scr_gettext")
            return function;
        if (function is "lang_get_value" or "lang_get_value_newline" or "strloc" or "loc_string" or "scr_text" or "scr_lines_from_text" or "T" || aliases?.Contains(function) == true)
            return "lang_get_value";
        return null;
    }

    private string Transform(string source, Func<string, string, string> lookup, bool render, IReadOnlySet<string> aliases)
    {
        if (string.IsNullOrEmpty(source) || lookup == null ||
            (!source.Contains("scr_84_get_lang_string", StringComparison.Ordinal) &&
             !source.Contains("scr_gettext", StringComparison.Ordinal) &&
             !source.Contains("lang_get_value", StringComparison.Ordinal) &&
             !source.Contains("strloc", StringComparison.Ordinal) &&
             !source.Contains("loc_string", StringComparison.Ordinal) &&
             !source.Contains("scr_text", StringComparison.Ordinal) &&
             !source.Contains("scr_lines_from_text", StringComparison.Ordinal) &&
             !source.Contains("T(\"", StringComparison.Ordinal) &&
             aliases?.Any(alias => source.Contains(alias, StringComparison.Ordinal)) != true))
            return source;

        var output = new StringBuilder(source.Length);
        bool block = false;
        char quote = '\0';
        bool escaped = false;
        bool verbatim = false;
        for (int start = 0; start < source.Length;)
        {
            int end = start;
            while (end < source.Length && source[end] != '\r' && source[end] != '\n')
                end++;
            int nextLine = end;
            if (nextLine < source.Length && source[nextLine] == '\r')
                nextLine++;
            if (nextLine < source.Length && source[nextLine] == '\n')
                nextLine++;
            string line = source.Substring(start, end - start);
            string ending = source.Substring(end, nextLine - end);
            int comment = -1;
            bool unavailable = false;
            var keys = new StringBuilder();
            var values = new List<string>();
            for (int i = 0; i < line.Length;)
            {
                char c = line[i];
                char next = i + 1 < line.Length ? line[i + 1] : '\0';
                if (block)
                {
                    if (c == '*' && next == '/')
                    {
                        block = false;
                        i += 2;
                    }
                    else
                        i++;
                    continue;
                }
                if (quote != '\0')
                {
                    if (verbatim)
                    {
                        if (c == quote && next == quote)
                        {
                            i += 2;
                            continue;
                        }
                        if (c == quote)
                            quote = '\0';
                        i++;
                        continue;
                    }
                    if (escaped)
                        escaped = false;
                    else if (c == '\\')
                        escaped = true;
                    else if (c == quote)
                        quote = '\0';
                    i++;
                    continue;
                }
                if (c == '/' && next == '*')
                {
                    block = true;
                    i += 2;
                    continue;
                }
                if (c == '/' && next == '/')
                {
                    comment = i;
                    break;
                }
                if (c == '"' || c == '\'')
                {
                    quote = c;
                    verbatim = i > 0 && line[i - 1] == '@';
                    i++;
                    continue;
                }
                if ((char.IsLetter(c) || c == '_') && (i == 0 || !Identifier(line[i - 1])))
                {
                    int name_end = i + 1;
                    while (name_end < line.Length && Identifier(line[name_end]))
                        name_end++;
                    int previous = i - 1;
                    while (previous >= 0 && char.IsWhiteSpace(line[previous]))
                        previous--;
                    string name = line.Substring(i, name_end - i);
                    string call_family = previous >= 0 && line[previous] == '.' ? null : family(name, aliases);
                    if (call_family != null)
                    {
                        bool two_arg = name == "loc_string";
                        Match match = two_arg ? TwoArgCall.Match(line, i) : Call.Match(line, i);
                        if (match.Success)
                        {
                            string key = two_arg
                                ? match.Groups["table"].Value + ":" + match.Groups["key"].Value
                                : match.Groups["key"].Value;
                            string value = lookup(call_family, key);
                            if (value == null || value.Contains('\r') || value.Contains('\n'))
                                unavailable = true;
                            else
                            {
                                keys.Append(call_family.Length).Append(':').Append(call_family)
                                    .Append(key.Length).Append(':').Append(key);
                                values.Add(value);
                            }
                            i += match.Length;
                            continue;
                        }
                    }
                    i = name_end;
                    continue;
                }
                i++;
            }

            if (values.Count == 0 || unavailable || block || quote != '\0')
            {
                output.Append(line).Append(ending);
                start = nextLine;
                continue;
            }

            string signature = keys.ToString();
            string generated = "// " + string.Join("; ", values);
            if (!known.TryGetValue(signature, out HashSet<string> history))
                known[signature] = history = new HashSet<string>(StringComparer.Ordinal);
            if (history.Count < 16)
                history.Add(generated);
            string old = comment < 0 ? null : line.Substring(comment);
            bool recognized = old != null && (old == generated || history.Contains(old) ||
                old == "// " + string.Join("; ", System.Linq.Enumerable.Repeat(Missing, values.Count)));

            if (!render)
                output.Append(recognized ? line.Substring(0, comment).TrimEnd(' ', '\t') : line);
            else if (comment < 0 || recognized)
                output.Append(comment < 0 ? line.TrimEnd(' ', '\t') : line.Substring(0, comment).TrimEnd(' ', '\t'))
                    .Append(' ').Append(generated);
            else
            {
                int indent = 0;
                while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t'))
                    indent++;
                output.Append(line, 0, indent).Append(old).Append(ending.Length == 0 ? "\n" : ending);
                output.Append(line.Substring(0, comment).TrimEnd(' ', '\t')).Append(' ').Append(generated);
            }
            output.Append(ending);
            start = nextLine;
        }
        return output.ToString();
    }
}
