using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace UndertaleModLib.Compiler;

public static class CodeFormatting
{
    public readonly record struct Options(bool KeepHorizontal, bool KeepIndent, bool KeepLines)
    {
        public bool KeepComments { get; init; } = true;
        public bool KeepNames { get; init; } = true;
        public bool NormalizeWordOperators { get; init; } = true;
        public bool PreserveAndThenOperator { get; init; }
        public bool OmitConditionParentheses { get; init; }
        public bool KeepMultilineArrays { get; init; }
        public int TabSize { get; init; } = 4;
    }

    public static string normalize_compiled(string authored, string fresh, Options options)
    {
        if (options.KeepHorizontal && options.KeepIndent && options.KeepLines)
            return authored;

        string candidate = NormalizeProtectedSource(authored, fresh,
            options.KeepHorizontal, options.KeepIndent, options.KeepLines);
        if (same_source_tokens(authored, candidate))
            return candidate;

        candidate = NormalizeUnchangedLines(authored, fresh, options.KeepHorizontal, options.KeepIndent);
        return same_source_tokens(authored, candidate) ? candidate : authored;
    }

    private static bool same_source_tokens(string before, string after)
    {
        if (string.Equals(before, after, StringComparison.Ordinal))
            return true;

        var left = Read(before).Where(line => !line.BlankFormatting).ToArray();
        var right = Read(after).Where(line => !line.BlankFormatting).ToArray();
        if (left.Length != right.Length)
            return false;

        for (int i = 0; i < left.Length; i++)
        {
            if (left[i].Protected != right[i].Protected)
                return false;
            if (left[i].Protected &&
                (!string.Equals(left[i].Code, right[i].Code, StringComparison.Ordinal) ||
                !string.Equals(left[i].Ending, right[i].Ending, StringComparison.Ordinal)))
                return false;
            if (!left[i].Lexemes.SequenceEqual(right[i].Lexemes, StringComparer.Ordinal) ||
                !string.Equals(left[i].Comment, right[i].Comment, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static readonly Regex Tokens = new(
        @"\G(?:[ \t]+|[A-Za-z_\p{L}][A-Za-z_0-9\p{L}]*|[0-9]+(?:\.[0-9]+)?|""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|<<=|>>=|\?\?=|\+\+|--|\+=|-=|\*=|/=|%=|&=|\|=|\^=|==|!=|<=|>=|<>|&&|\|\||\^\^|<<|>>|\?\?|:=|[^\s])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private sealed class Line
    {
        internal string Code;
        internal string Comment;
        internal string Ending;
        internal string[] Lexemes;
        internal string[] AlignmentLexemes;
        internal List<(int Start, int Count, string Name)> MacroExpansions;
        internal bool Protected;
        internal bool Complete;
        internal bool BlankFormatting;
    }

    private static List<Line> Read(string source, HashSet<int> protectedLines = null)
    {
        var lines = new List<Line>();
        bool block = false, inEnum = false, enumOpened = false;
        int enumDepth = 0;
        char quote = '\0';
        bool escaped = false;
        for (int start = 0; start < source.Length;)
        {
            int end = start;
            while (end < source.Length && source[end] != '\r' && source[end] != '\n')
                end++;
            int next = end;
            if (next < source.Length && source[next] == '\r')
                next++;
            if (next < source.Length && source[next] == '\n')
                next++;
            string text = source.Substring(start, end - start);
            var line = new Line { Code = text, Comment = "", Ending = source.Substring(end, next - end), Protected = block || quote != '\0' || inEnum };
            if (protectedLines?.Contains(lines.Count) == true)
            {
                line.Protected = true;
                line.Lexemes = Array.Empty<string>();
                lines.Add(line);
                start = next;
                continue;
            }
            line.BlankFormatting = !line.Protected && string.IsNullOrWhiteSpace(text);
            var lexemes = new List<string>();
            for (int i = 0; i < text.Length;)
            {
                char c = text[i], n = i + 1 < text.Length ? text[i + 1] : '\0';
                if (block)
                {
                    line.Protected = true;
                    if (c == '*' && n == '/')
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
                    line.Protected = true;
                    if (escaped)
                        escaped = false;
                    else if (c == '\\')
                        escaped = true;
                    else if (c == quote)
                        quote = '\0';
                    i++;
                    continue;
                }
                if (c == '/' && n == '*')
                {
                    block = true;
                    line.Protected = true;
                    i += 2;
                    continue;
                }
                if (c == '/' && n == '/')
                {
                    line.Code = text.Substring(0, i).TrimEnd(' ', '\t');
                    line.Comment = text.Substring(line.Code.Length);
                    break;
                }
                if (c == '#' || c == '@' || c == '$')
                    line.Protected = true;
                Match m = Tokens.Match(text, i);
                if (!m.Success || m.Index != i)
                {
                    line.Protected = true;
                    i++;
                    continue;
                }
                string token = m.Value;
                if ((c == '"' || c == '\'') && (token.Length < 2 || token[token.Length - 1] != c))
                {
                    quote = c;
                    line.Protected = true;
                    i++;
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(token))
                {
                    if (token == "enum" && !inEnum)
                    {
                        inEnum = true;
                        enumOpened = false;
                        enumDepth = 0;
                    }
                    if (inEnum)
                    {
                        line.Protected = true;
                        if (token == "{")
                        {
                            enumOpened = true;
                            enumDepth++;
                        }
                        if (token == "}" && enumOpened && --enumDepth == 0)
                            inEnum = false;
                    }
                    lexemes.Add(token);
                }
                i += m.Length;
            }
            line.Lexemes = lexemes.ToArray();
            if (line.Lexemes.Length == 0)
                line.Protected = true;
            lines.Add(line);
            start = next;
        }
        int parentheses = 0, brackets = 0;
        bool previousContinues = false;
        for (int index = 0; index < lines.Count; index++)
        {
            Line line = lines[index];
            string[] tokens = line.Lexemes;
            if (tokens.Length == 0)
                continue;
            bool startsInside = parentheses != 0 || brackets != 0 || previousContinues;
            foreach (string token in tokens)
            {
                if (token == "(")
                    parentheses++;
                else if (token == ")")
                    parentheses--;
                else if (token == "[")
                    brackets++;
                else if (token == "]")
                    brackets--;
            }
            string last = tokens[tokens.Length - 1];
            previousContinues = EndsInContinuation(last);
            string following = lines.Skip(index + 1).FirstOrDefault(item => item.Lexemes.Length != 0)?.Lexemes[0];
            line.Complete = !startsInside && parentheses == 0 && brackets == 0 &&
                !previousContinues && !StartsWithContinuation(following);
        }
        return lines;
    }

    private static bool EndsInContinuation(string token) =>
        token is "." or "," or ":" or "?" or "=" or "+" or "-" or "*" or "/" or "%" or
        "&" or "|" or "^" or "&&" or "||" or "^^" or "==" or "!=" or "<" or ">" or "<=" or ">=" or
        "+=" or "-=" or "*=" or "/=" or "%=" or "??" or "??=" or "<<" or ">>" or
        "and" or "or" or "xor" or "then" or "not" or "div" or "mod" or "\\";

    private static bool StartsWithContinuation(string token) =>
        token is "." or "," or ":" or "?" or "+" or "-" or "*" or "/" or "%" or
        "&" or "|" or "^" or "&&" or "||" or "^^" or "==" or "!=" or "<" or ">" or "<=" or ">=" or
        "??" or "<<" or ">>" or "and" or "or" or "xor" or "then" or "div" or "mod" or "[" or "(";

    private static string Key(IEnumerable<string> tokens) =>
        string.Concat(tokens.Select(token => token.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + token));

    private static bool TryUnwrapControl(string[] tokens, out string[] unwrapped)
    {
        unwrapped = null;
        int open = tokens.Length > 1 && tokens[0] == "else" && tokens[1] == "if" ? 2 : 1;
        if (tokens.Length < open + 3 ||
            !(tokens[open - 1] is "if" or "while" or "with" or "repeat" or "switch") ||
            tokens[open] != "(" || tokens[tokens.Length - 1] != ")")
            return false;
        int depth = 0;
        for (int i = open; i < tokens.Length; i++)
        {
            if (tokens[i] == "(")
                depth++;
            if (tokens[i] == ")" && --depth == 0 && i != tokens.Length - 1)
                return false;
            if (depth < 0 || tokens[i] is "{" or "}" or ";")
                return false;
        }
        if (depth != 0)
            return false;
        unwrapped = tokens.Where((token, i) => i != open && i != tokens.Length - 1).ToArray();
        return true;
    }

    private static bool IsHistoryControlHeader(Line line)
    {
        if (line.Protected || !line.Complete)
            return false;
        string[] tokens = line.Lexemes;
        if (tokens.Length == 1 && tokens[0] == "else")
            return true;
        return tokens.Length > 0 && tokens[0] != "switch" &&
            TryUnwrapControl(tokens, out _);
    }

    private static bool IsHistorySingleStatement(Line line)
    {
        if (line.Protected || !line.Complete)
            return false;
        string[] tokens = line.Lexemes;
        if (tokens.Length < 2 || tokens[tokens.Length - 1] != ";" ||
            tokens.Count(token => token == ";") != 1 ||
            tokens.Any(token => token is "{" or "}" or "if" or "else" or "for" or "while" or
                "repeat" or "with" or "do" or "until" or "switch" or "case" or "default" or
                "var" or "globalvar" or "static" or "enum" or "function" or "constructor" or
                "try" or "catch" or "finally"))
            return false;
        if (tokens[0] is "return" or "exit" or "break" or "continue" or "throw")
            return true;
        if (tokens.Length < 3 || !(char.IsLetter(tokens[0][0]) || tokens[0][0] == '_'))
            return false;
        return tokens[1] is "(" or "." or "[" or "=" or ":=" or "+=" or "-=" or "*=" or
            "/=" or "%=" or "&=" or "|=" or "^=" or "++" or "--" or "??=" or "<<=" or ">>=";
    }

    private static bool IsHistoryStandaloneBrace(Line line, string brace) =>
        !line.Protected && line.Comment.Length == 0 &&
        string.Equals(line.Code.Trim(), brace, StringComparison.Ordinal);

    public static string NormalizeHistoryComparison(string source)
    {
        source ??= string.Empty;
        if (source.Contains("@\"", StringComparison.Ordinal) ||
            source.Contains("@'", StringComparison.Ordinal) ||
            source.Contains("$\"", StringComparison.Ordinal) ||
            source.Contains("$'", StringComparison.Ordinal) ||
            Regex.IsMatch(source, @"\\[ \t]*\r?\n"))
            return source;

        List<Line> lines = Read(source).Where(line => !line.BlankFormatting).ToList();
        var result = new StringBuilder(source.Length);
        for (int i = 0; i < lines.Count; i++)
        {
            Line line = lines[i];
            if (i > 0 && i + 2 < lines.Count &&
                IsHistoryControlHeader(lines[i - 1]) &&
                IsHistoryStandaloneBrace(line, "{") &&
                IsHistorySingleStatement(lines[i + 1]) &&
                IsHistoryStandaloneBrace(lines[i + 2], "}"))
            {
                Line statement = lines[i + 1];
                result.Append(statement.Code).Append(statement.Comment).Append(statement.Ending);
                i += 2;
            }
            else
                result.Append(line.Code).Append(line.Comment).Append(line.Ending);
        }
        return result.ToString();
    }

    public static string NormalizeUnchangedLines(string authored, string fresh, bool keepHorizontal, bool keepIndent)
    {
        if (string.IsNullOrEmpty(authored) || string.IsNullOrEmpty(fresh))
            return authored ?? string.Empty;
        List<Line> original = Read(authored);
        List<Line> donor = Read(fresh);
        var matches = new Dictionary<string, List<Line>>(StringComparer.Ordinal);
        void Add(string key, Line line)
        {
            if (!matches.TryGetValue(key, out var values))
                matches[key] = values = new List<Line>();
            if (!values.Contains(line))
                values.Add(line);
        }

        foreach (var line in donor)
        {
            if (line.Protected || !line.Complete)
                continue;
            string[] tokens = line.Lexemes;
            Add(Key(tokens), line);
            if (tokens.Length > 1 && tokens[tokens.Length - 1] == ";" &&
                !tokens.Any(token => token is "{" or "}" or "for") &&
                tokens.Count(token => token == ";") == 1 &&
                tokens.Count(token => token == "(") == tokens.Count(token => token == ")") &&
                tokens.Count(token => token == "[") == tokens.Count(token => token == "]"))
                Add(Key(tokens.Take(tokens.Length - 1)), line);
            if (TryUnwrapControl(tokens, out string[] unwrapped))
                Add(Key(unwrapped), line);
        }

        var positionalMatches = new Dictionary<Line, Line>();
        if (!keepIndent)
        {
            Line[] authoredCode = original.Where(line => line.Lexemes.Length != 0).ToArray();
            Line[] nativeCode = donor.Where(line => line.Lexemes.Length != 0).ToArray();
            if (authoredCode.Length == nativeCode.Length)
            {
                for (int i = 0; i < authoredCode.Length; i++)
                {
                    Line authoredLine = authoredCode[i];
                    Line nativeLine = nativeCode[i];
                    string key = Key(authoredLine.Lexemes);
                    if (key != Key(nativeLine.Lexemes) &&
                        (!matches.TryGetValue(key, out var alignedCandidates) || !alignedCandidates.Contains(nativeLine)))
                    {
                        positionalMatches.Clear();
                        break;
                    }
                    positionalMatches[authoredLine] = nativeLine;
                }
            }
        }

        var result = new StringBuilder(authored.Length);
        foreach (var line in original)
        {
            string code = line.Code;
            if (!line.Protected && line.Complete && !keepHorizontal &&
                matches.TryGetValue(Key(line.Lexemes), out var candidates))
            {
                string indentation = code.Substring(0, code.Length - code.TrimStart(' ', '\t').Length);
                if (positionalMatches.TryGetValue(line, out Line aligned) && candidates.Contains(aligned))
                {
                    code = aligned.Code.TrimEnd(' ', '\t');
                }
                else
                {
                    string[] normalized = candidates.Select(candidate => candidate.Code.Trim()).Distinct(StringComparer.Ordinal).ToArray();
                    if (normalized.Length == 1)
                        code = indentation + normalized[0];
                }
            }
            result.Append(code).Append(line.Comment).Append(line.Ending);
        }
        return result.ToString();
    }

    private static string FormattingLineKey(Line line)
    {
        if (line.Protected || line.Lexemes.Length == 0 ||
            IsHistoryStandaloneBrace(line, "{") || IsHistoryStandaloneBrace(line, "}"))
            return null;
        string[] tokens = line.AlignmentLexemes ?? line.Lexemes;
        if (TryUnwrapControl(tokens, out string[] unwrapped))
            tokens = unwrapped;
        if (line.Complete && tokens.Length > 1 && tokens[^1] == ";" &&
            tokens.Count(token => token == ";") == 1 &&
            !tokens.Any(token => token is "{" or "}" or "for") &&
            tokens.Count(token => token == "(") == tokens.Count(token => token == ")") &&
            tokens.Count(token => token == "[") == tokens.Count(token => token == "]"))
            tokens = tokens[..^1];
        return Key(tokens);
    }

    private static SortedDictionary<int, int> AlignFormattingLines(List<Line> source, List<Line> donor)
    {
        var left = source.Select((line, index) => (Index: index, Key: FormattingLineKey(line)))
            .Where(item => item.Key != null).ToArray();
        var right = donor.Select((line, index) => (Index: index, Key: FormattingLineKey(line)))
            .Where(item => item.Key != null).ToArray();
        var matches = new SortedDictionary<int, int>();
        var pending = new Stack<(int L, int R, int LE, int RE)>();
        pending.Push((0, 0, left.Length, right.Length));
        while (pending.Count != 0)
        {
            var (l, r, le, re) = pending.Pop();
            while (l < le && r < re && left[l].Key == right[r].Key)
                matches.Add(left[l++].Index, right[r++].Index);
            while (l < le && r < re && left[le - 1].Key == right[re - 1].Key)
                matches.Add(left[--le].Index, right[--re].Index);
            if (l == le || r == re)
                continue;
            var leftCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var rightPositions = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = l; i < le; i++)
                leftCounts[left[i].Key] = leftCounts.ContainsKey(left[i].Key) ? -1 : i;
            for (int i = r; i < re; i++)
                rightPositions[right[i].Key] = rightPositions.ContainsKey(right[i].Key) ? -1 : i;
            var anchors = new List<(int L, int R)>();
            for (int i = l; i < le; i++)
                if (leftCounts[left[i].Key] == i && rightPositions.TryGetValue(left[i].Key, out int j) && j >= 0)
                    anchors.Add((i, j));
            if (anchors.Count == 0)
                continue;
            var tails = new int[anchors.Count];
            var previous = new int[anchors.Count];
            int length = 0;
            for (int i = 0; i < anchors.Count; i++)
            {
                int lo = 0, hi = length;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (anchors[tails[mid]].R < anchors[i].R)
                        lo = mid + 1;
                    else
                        hi = mid;
                }
                previous[i] = lo == 0 ? -1 : tails[lo - 1];
                tails[lo] = i;
                if (lo == length)
                    length++;
            }
            var ordered = new Stack<(int L, int R)>();
            for (int i = tails[length - 1]; i >= 0; i = previous[i])
                ordered.Push(anchors[i]);
            foreach (var anchor in ordered)
            {
                pending.Push((l, r, anchor.L, anchor.R));
                matches.Add(left[anchor.L].Index, right[anchor.R].Index);
                l = anchor.L + 1;
                r = anchor.R + 1;
            }
            pending.Push((l, r, le, re));
        }
        return matches;
    }

    private static int NextFormattingCode(List<Line> lines, int index)
    {
        while (++index < lines.Count)
            if (lines[index].Lexemes.Length != 0)
                return index;
        return -1;
    }

    private static int[] FormattingBraceDepths(List<Line> lines, HashSet<int> removed)
    {
        var depths = new int[lines.Count];
        int depth = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            depths[i] = depth;
            if (removed.Contains(i))
                continue;
            foreach (string token in lines[i].Lexemes)
                if (token == "{")
                    depth++;
                else if (token == "}")
                    depth--;
        }
        return depths;
    }

    internal static bool ContainsMacro(string source) =>
        !string.IsNullOrEmpty(source) && Regex.IsMatch(
            GmlLexicalText.MaskCommentsAndStrings(source, true, true), @"#macro\b");

    internal static string NormalizeMacroSource(string authored, string fresh, Options options,
        IReadOnlyDictionary<string, string> external = null)
    {
        string masked = GmlLexicalText.MaskCommentsAndStrings(authored, true, true);
        string[] lines = Regex.Split(authored, @"\r\n|\r|\n");
        string[] maskedLines = Regex.Split(masked, @"\r\n|\r|\n");
        var protectedLines = new HashSet<int>();
        var macros = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        bool continued = false;
        for (int i = 0; i < lines.Length; i++)
        {
            bool directive = Regex.IsMatch(maskedLines[i], @"^\s*#macro\b");
            if (!directive && !continued)
                continue;
            protectedLines.Add(i);
            bool nextContinued = lines[i].TrimEnd(' ', '\t').EndsWith("\\", StringComparison.Ordinal);
            if (directive && !continued)
            {
                Match declaration = Regex.Match(maskedLines[i], @"^\s*#macro\s+(?:(?<config>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*)?(?<name>[A-Za-z_][A-Za-z0-9_]*)\b");
                if (declaration.Success)
                {
                    string name = declaration.Groups["name"].Value;
                    bool unique = names.Add(name);
                    if (!unique || declaration.Groups["config"].Success || nextContinued)
                        ambiguous.Add(name);
                    else
                    {
                        Line definition = Read(lines[i]).FirstOrDefault();
                        if (definition != null && definition.Lexemes.Length >= 4 &&
                            definition.Lexemes[0] == "#" && definition.Lexemes[1] == "macro" &&
                            definition.Lexemes[2] == name)
                            macros[name] = definition.Lexemes[3..];
                        else
                            ambiguous.Add(name);
                    }
                }
            }
            continued = nextContinued;
        }
        if (external != null)
            foreach (var pair in external)
            {
                if (!names.Add(pair.Key))
                    continue;
                var definition = Read(pair.Value);
                if (definition.Count == 1 && !definition[0].Protected && definition[0].Lexemes.Length > 0)
                    macros[pair.Key] = definition[0].Lexemes;
                else
                    ambiguous.Add(pair.Key);
            }
        for (int i = 0, line = 0; i < authored.Length; i++)
        {
            if (authored[i] == '\n' || authored[i] == '\r' &&
                (i + 1 == authored.Length || authored[i + 1] != '\n'))
                line++;
            if (i + 1 >= authored.Length || masked[i] is not ('@' or '$') ||
                authored[i + 1] is not ('"' or '\'') || masked[i + 1] != '\uFFFC')
                continue;
            protectedLines.Add(line);
            int end = i + 1;
            while (end < masked.Length && (masked[end] is '\uFFFC' or '\r' or '\n'))
            {
                if (masked[end] == '\uFFFC')
                    protectedLines.Add(line);
                else if (masked[end] == '\n' || masked[end] == '\r' &&
                    (end + 1 == masked.Length || masked[end + 1] != '\n'))
                    line++;
                end++;
            }
            i = end - 1;
        }

        List<Line> original = Read(authored, protectedLines);
        var expanded = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        bool expand(string name, out string[] result)
        {
            if (expanded.TryGetValue(name, out result))
                return true;
            if (ambiguous.Contains(name) || !macros.TryGetValue(name, out string[] definition) ||
                visiting.Count >= 64 || !visiting.Add(name))
                return false;
            try
            {
                var tokens = new List<string>();
                foreach (string token in definition)
                {
                    if (names.Contains(token))
                    {
                        if (!expand(token, out string[] replacement))
                            return false;
                        tokens.AddRange(replacement);
                    }
                    else
                        tokens.Add(token);
                    if (tokens.Count > 4096)
                        return false;
                }
                result = tokens.ToArray();
                if (!IsAtomicMacroExpression(result))
                    return false;
                expanded.Add(name, result);
                return true;
            }
            finally
            {
                visiting.Remove(name);
            }
        }
        foreach (string name in names)
            if (!expand(name, out _))
                ambiguous.Add(name);

        foreach (Line line in original)
        {
            if (line.Protected || !line.Lexemes.Any(names.Contains))
                continue;
            if (line.Lexemes.Any(ambiguous.Contains))
            {
                line.Protected = true;
                continue;
            }
            var tokens = new List<string>();
            var spans = new List<(int Start, int Count, string Name)>();
            foreach (string token in line.Lexemes)
            {
                if (expanded.TryGetValue(token, out string[] replacement))
                {
                    spans.Add((tokens.Count, replacement.Length, token));
                    tokens.AddRange(replacement);
                }
                else
                    tokens.Add(token);
            }
            line.AlignmentLexemes = tokens.ToArray();
            line.MacroExpansions = spans;
        }

        string result = NormalizeProtectedSource(authored, fresh, options.KeepHorizontal,
            options.KeepIndent, options.KeepLines, original);
        result = GmlTernaryAnalysis.SimplifyRedundantParentheses(result, ambiguous);
        return options.OmitConditionParentheses ? GmlTernaryAnalysis.OmitConditionParentheses(result, ambiguous) : result;
    }

    private static bool IsAtomicMacroExpression(string[] tokens)
    {
        if (tokens.Length == 0 || tokens.Any(token => token is "{" or "}" or ";" or "#" or "\\" or
            "if" or "else" or "for" or "while" or "repeat" or "with" or "do" or "until" or "switch" or
            "case" or "default" or "var" or "globalvar" or "static" or "enum" or "function" or
            "constructor" or "try" or "catch" or "finally" or "return" or "exit" or "break" or
            "continue" or "throw" or "then" or "new" or "delete"))
            return false;
        bool identifier(string token) => Regex.IsMatch(token, @"^[A-Za-z_][A-Za-z0-9_]*$") &&
            token is not ("and" or "or" or "xor" or "not" or "div" or "mod" or "is" or "isnot");
        int index = 0;
        bool delimited()
        {
            var delimiters = new Stack<string>();
            do
            {
                string token = tokens[index++];
                if (token is "(" or "[")
                    delimiters.Push(token);
                else if (token is ")" or "]")
                {
                    if (delimiters.Count == 0 ||
                        delimiters.Pop() != (token == ")" ? "(" : "["))
                        return false;
                }
            }
            while (index < tokens.Length && delimiters.Count > 0);
            return delimiters.Count == 0;
        }

        if (tokens[0] == "(")
        {
            if (!delimited())
                return false;
        }
        else if (identifier(tokens[0]) || Regex.IsMatch(tokens[0], @"^(?:[0-9]+(?:\.[0-9]+)?|""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*')$"))
            index++;
        else
            return false;
        while (index < tokens.Length)
        {
            if (tokens[index] == ".")
            {
                if (++index >= tokens.Length || !identifier(tokens[index++]))
                    return false;
            }
            else if (tokens[index] is "(" or "[")
            {
                if (!delimited())
                    return false;
            }
            else
                return false;
        }
        return true;
    }

    private static string format_macro_line(Line line, Line donor)
    {
        if (line.MacroExpansions == null || line.AlignmentLexemes == null)
            return line.Code.TrimStart(' ', '\t');
        Match[] matches = Tokens.Matches(donor.Code).Cast<Match>()
            .Where(match => !string.IsNullOrWhiteSpace(match.Value)).ToArray();
        string[] right = matches.Select(match => match.Value).ToArray();
        string[] left = line.AlignmentLexemes;
        if (!right.SequenceEqual(donor.Lexemes, StringComparer.Ordinal))
            return line.Code.TrimStart(' ', '\t');
        int[] leftIndices = Enumerable.Range(0, left.Length).ToArray();
        int[] rightIndices = Enumerable.Range(0, right.Length).ToArray();
        if (!left.SequenceEqual(right, StringComparer.Ordinal))
        {
            if (TryUnwrapControl(left, out _))
            {
                int open = left[0] == "else" ? 2 : 1;
                leftIndices = leftIndices.Where(index => index != open && index != left.Length - 1).ToArray();
            }
            if (TryUnwrapControl(right, out _))
            {
                int open = right[0] == "else" ? 2 : 1;
                rightIndices = rightIndices.Where(index => index != open && index != right.Length - 1).ToArray();
            }
            if (leftIndices.Length > 0 && left[leftIndices[^1]] == ";")
                leftIndices = leftIndices[..^1];
            if (rightIndices.Length > 0 && right[rightIndices[^1]] == ";")
                rightIndices = rightIndices[..^1];
            if (!leftIndices.Select(index => left[index]).SequenceEqual(rightIndices.Select(index => right[index]), StringComparer.Ordinal))
                return line.Code.TrimStart(' ', '\t');
        }
        var edits = new List<(int Start, int End, string Name)>();
        foreach (var span in line.MacroExpansions)
        {
            int position = Array.IndexOf(leftIndices, span.Start);
            if (position < 0 || span.Count > leftIndices.Length - position ||
                !Enumerable.Range(0, span.Count).All(index =>
                    leftIndices[position + index] == span.Start + index &&
                    rightIndices[position + index] == rightIndices[position] + index))
                return line.Code.TrimStart(' ', '\t');
            Match first = matches[rightIndices[position]];
            Match last = matches[rightIndices[position + span.Count - 1]];
            edits.Add((first.Index, last.Index + last.Length, span.Name));
        }
        var result = new StringBuilder(donor.Code);
        foreach (var edit in edits.OrderByDescending(edit => edit.Start))
            result.Remove(edit.Start, edit.End - edit.Start).Insert(edit.Start, edit.Name);
        return result.ToString().Trim(' ', '\t');
    }

    public static string NormalizeProtectedSource(string authored, string fresh, bool keepHorizontal, bool keepIndent, bool keepLines) =>
        NormalizeProtectedSource(authored, fresh, keepHorizontal, keepIndent, keepLines, null);

    private static string NormalizeProtectedSource(string authored, string fresh, bool keepHorizontal, bool keepIndent, bool keepLines,
        List<Line> macroLines)
    {
        if (string.IsNullOrEmpty(authored) || string.IsNullOrEmpty(fresh))
            return authored ?? string.Empty;
        if (macroLines == null && (authored.Contains("@\"", StringComparison.Ordinal) || authored.Contains("@'", StringComparison.Ordinal) ||
            authored.Contains("$\"", StringComparison.Ordinal) || authored.Contains("$'", StringComparison.Ordinal) ||
            fresh.Contains("@\"", StringComparison.Ordinal) || fresh.Contains("@'", StringComparison.Ordinal) ||
            fresh.Contains("$\"", StringComparison.Ordinal) || fresh.Contains("$'", StringComparison.Ordinal) ||
            Regex.IsMatch(authored, @"\\[ \t]*\r?\n") || Regex.IsMatch(fresh, @"\\[ \t]*\r?\n")))
            return NormalizeUnchangedLines(authored, fresh, keepHorizontal, keepIndent);
        List<Line> original = macroLines ?? Read(authored);
        List<Line> donor = Read(fresh);
        var matches = AlignFormattingLines(original, donor);
        var removed = new HashSet<int>();
        var inserted = new Dictionary<int, (string Open, string Close)>();
        foreach (var pair in matches)
        {
            int header = pair.Key, nativeHeader = pair.Value;
            if (!IsHistoryControlHeader(donor[nativeHeader]) || !original[header].Complete)
                continue;
            int open = NextFormattingCode(original, header);
            if (open < 0)
                continue;
            if (macroLines != null && !IsHistoryStandaloneBrace(original[open], "{"))
            {
                int nativeOpen = NextFormattingCode(donor, nativeHeader);
                if (nativeOpen < 0 || !IsHistoryStandaloneBrace(donor[nativeOpen], "{"))
                    continue;
                int nativeStatement = NextFormattingCode(donor, nativeOpen);
                if (nativeStatement < 0 || !matches.TryGetValue(open, out int matchedStatement) ||
                    matchedStatement != nativeStatement || !IsHistorySingleStatement(donor[nativeStatement]) ||
                    original.Skip(header + 1).Take(open - header - 1).Any(line => line.Protected && !line.BlankFormatting))
                    continue;
                int nativeClose = NextFormattingCode(donor, nativeStatement);
                if (nativeClose < 0 || !IsHistoryStandaloneBrace(donor[nativeClose], "}"))
                    continue;
                string indentation = original[header].Code[..(original[header].Code.Length - original[header].Code.TrimStart(' ', '\t').Length)];
                inserted.TryAdd(open, (keepIndent ? indentation + "{" : donor[nativeOpen].Code.TrimEnd(' ', '\t'),
                    keepIndent ? indentation + "}" : donor[nativeClose].Code.TrimEnd(' ', '\t')));
                continue;
            }
            if (!IsHistoryStandaloneBrace(original[open], "{"))
                continue;
            int statement = NextFormattingCode(original, open);
            if (statement < 0 || !matches.TryGetValue(statement, out int nativeStatementIndex) ||
                nativeStatementIndex != NextFormattingCode(donor, nativeHeader) ||
                !IsHistorySingleStatement(donor[nativeStatementIndex]))
                continue;
            int close = NextFormattingCode(original, statement);
            if (close < 0 || !IsHistoryStandaloneBrace(original[close], "}"))
                continue;
            if (original.Skip(open + 1).Take(close - open - 1).Any(line => line.Protected && !line.BlankFormatting))
                continue;
            removed.Add(open);
            removed.Add(close);
        }

        var allMatches = new SortedDictionary<int, int>(matches);
        var boundaries = matches.Select(pair => (L: pair.Key, R: pair.Value))
            .Prepend((L: -1, R: -1)).Append((L: original.Count, R: donor.Count)).ToArray();
        for (int i = 1; i < boundaries.Length; i++)
        {
            var prev = boundaries[i - 1];
            var next = boundaries[i];
            int[] left = Enumerable.Range(prev.L + 1, next.L - prev.L - 1)
                .Where(index => original[index].Lexemes.Length != 0 && !removed.Contains(index)).ToArray();
            int[] right = Enumerable.Range(prev.R + 1, next.R - prev.R - 1)
                .Where(index => donor[index].Lexemes.Length != 0).ToArray();
            if (left.Length != right.Length)
                continue;
            if (left.Zip(right).Any(pair =>
                !(IsHistoryStandaloneBrace(original[pair.First], "{") || IsHistoryStandaloneBrace(original[pair.First], "}")) ||
                Key(original[pair.First].Lexemes) != Key(donor[pair.Second].Lexemes) || donor[pair.Second].Protected))
                continue;
            foreach (var pair in left.Zip(right))
                allMatches.Add(pair.First, pair.Second);
        }

        int[] depths = FormattingBraceDepths(original, removed);
        foreach (int index in inserted.Keys)
            depths[index]++;
        int[] nativeDepths = FormattingBraceDepths(donor, new HashSet<int>());
        var blankBefore = new Dictionary<int, string>();
        if (!keepLines)
        {
            var aligned = allMatches.Select(pair => (L: pair.Key, R: pair.Value)).ToArray();
            for (int i = 1; i < aligned.Length; i++)
            {
                var prev = aligned[i - 1];
                var next = aligned[i];
                int[] left = Enumerable.Range(prev.L + 1, next.L - prev.L - 1).Where(index => !removed.Contains(index)).ToArray();
                int[] right = Enumerable.Range(prev.R + 1, next.R - prev.R - 1).ToArray();
                if (left.Any(index => !original[index].BlankFormatting) || right.Any(index => !donor[index].BlankFormatting))
                    continue;
                foreach (int index in left)
                    removed.Add(index);
                blankBefore[next.L] = string.Concat(right.Select(index => donor[index].Code + donor[index].Ending));
            }
        }
        var result = new StringBuilder(authored.Length);
        for (int i = 0; i < original.Count; i++)
        {
            if (removed.Contains(i))
                continue;
            if (blankBefore.TryGetValue(i, out string blank))
                result.Append(blank);
            Line line = original[i];
            string code = line.Code;
            if (!line.Protected && allMatches.TryGetValue(i, out int j))
            {
                Line native = donor[j];
                string indentation = code.Substring(0, code.Length - code.TrimStart(' ', '\t').Length);
                if (!keepIndent && depths[i] == nativeDepths[j])
                    indentation = native.Code.Substring(0, native.Code.Length - native.Code.TrimStart(' ', '\t').Length);
                code = indentation + (!keepHorizontal && line.Complete && native.Complete
                    ? line.AlignmentLexemes == null ? native.Code.Trim(' ', '\t') : format_macro_line(line, native)
                    : code.TrimStart(' ', '\t'));
            }
            else if (!keepIndent && line.BlankFormatting)
                code = string.Empty;
            if (inserted.TryGetValue(i, out var braces))
            {
                string ending = line.Ending.Length != 0 ? line.Ending :
                    original.Select(entry => entry.Ending).FirstOrDefault(value => value.Length != 0) ?? "\n";
                result.Append(braces.Open).Append(ending);
                result.Append(code).Append(line.Comment).Append(ending);
                result.Append(braces.Close).Append(line.Ending);
            }
            else
                result.Append(code).Append(line.Comment).Append(line.Ending);
        }
        return macroLines != null ? result.ToString() : NormalizeUnchangedLines(result.ToString(), fresh, keepHorizontal, true);
    }

}
