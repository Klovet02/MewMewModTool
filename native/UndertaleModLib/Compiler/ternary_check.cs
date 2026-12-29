#nullable enable

using System;
using System.Collections.Generic;
using System.Text;

namespace UndertaleModLib.Compiler;

public sealed class GmlTernaryAnalysis
{
    internal readonly record struct Pair(int Question, int Colon, int Start, int End, int Depth, bool NeedsGrouping);
    private readonly record struct Token(string Text, int Start, int End, bool Operand);
    private readonly record struct Expression(int Start, int End, int PairIndex);
    private readonly List<Pair> pairs = new();
    private readonly Dictionary<int, int> partners = new();
    internal IReadOnlyList<Pair> Pairs => pairs;

    internal static GmlTernaryAnalysis Analyze(string source)
    {
        var analysis = new GmlTernaryAnalysis();
        if (string.IsNullOrEmpty(source) || source.IndexOf('?') < 0)
            return analysis;
        var fields = new List<(int Start, int End)> { (0, source.Length) };
        for (int field = 0; field < fields.Count; field++)
        {
            var (start, end) = fields[field];
            new Parser(Tokenize(source, start, end, fields), analysis.pairs).Scan();
        }
        analysis.pairs.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
        var enclosing = new Stack<Pair>();
        for (int i = 0; i < analysis.pairs.Count; i++)
        {
            Pair pair = analysis.pairs[i];
            while (enclosing.Count > 0 && (pair.Start >= enclosing.Peek().End || pair.End > enclosing.Peek().End))
                enclosing.Pop();
            pair = pair with { Depth = enclosing.Count };
            analysis.pairs[i] = pair;
            enclosing.Push(pair);
            analysis.partners[pair.Question] = pair.Colon;
            analysis.partners[pair.Colon] = pair.Question;
        }
        return analysis;
    }

    internal int FindPartner(int offset) => partners.TryGetValue(offset, out int partner) ? partner : -1;

    public static string Normalize(string source)
    {
        var analysis = Analyze(source);
        var insertions = new SortedDictionary<int, (int Open, int Close)>();
        foreach (Pair pair in analysis.pairs)
        {
            if (!pair.NeedsGrouping)
                continue;
            insertions.TryGetValue(pair.Start, out var opening);
            insertions[pair.Start] = (opening.Open + 1, opening.Close);
            insertions.TryGetValue(pair.End, out var closing);
            insertions[pair.End] = (closing.Open, closing.Close + 1);
        }
        if (insertions.Count == 0)
            return source;
        var result = new StringBuilder(source.Length + insertions.Count);
        int previous = 0;
        foreach (var insertion in insertions)
        {
            result.Append(source, previous, insertion.Key - previous);
            result.Append(')', insertion.Value.Close);
            result.Append('(', insertion.Value.Open);
            previous = insertion.Key;
        }
        result.Append(source, previous, source.Length - previous);
        return result.ToString();
    }

    public static string SimplifyRedundantParentheses(string source) => SimplifyRedundantParentheses(source, null);

    internal static string SimplifyRedundantParentheses(string source, ISet<string>? excludedIdentifiers)
    {
        if (string.IsNullOrEmpty(source) ||
            (!source.Contains("||", StringComparison.Ordinal) && !source.Contains("&&", StringComparison.Ordinal)))
            return source;
        var tokens = Tokenize(source, 0, source.Length, new List<(int Start, int End)>());
        var removals = new SortedSet<int>();
        new Parser(tokens, new List<Pair>()).SimplifyLogicalConditions(removals, excludedIdentifiers);
        if (removals.Count == 0)
            return source;
        var result = new StringBuilder(source.Length - removals.Count);
        int previous = 0;
        foreach (int offset in removals)
        {
            result.Append(source, previous, offset - previous);
            previous = offset + 1;
        }
        result.Append(source, previous, source.Length - previous);
        return result.ToString();
    }

    public static string OmitConditionParentheses(string source) => OmitConditionParentheses(source, null);

    internal static string OmitConditionParentheses(string source, ISet<string>? excludedIdentifiers)
    {
        if (string.IsNullOrEmpty(source) || source.IndexOf('(') < 0)
            return source;
        var tokens = Tokenize(source, 0, source.Length, new List<(int Start, int End)>());
        var replacements = new SortedDictionary<int, string>();
        new Parser(tokens, new List<Pair>()).OmitConditionWrappers(source, replacements, excludedIdentifiers);
        if (replacements.Count == 0)
            return source;
        var result = new StringBuilder(source.Length);
        int previous = 0;
        foreach (var replacement in replacements)
        {
            result.Append(source, previous, replacement.Key - previous);
            result.Append(replacement.Value);
            previous = replacement.Key + 1;
        }
        result.Append(source, previous, source.Length - previous);
        return result.ToString();
    }

    private static readonly HashSet<string> Binary = new(StringComparer.Ordinal)
    {
        "+", "-", "*", "/", "%", "mod", "div", "<<", ">>", "&", "|", "^",
        "<", ">", "<=", ">=", "=", ":=", "==", "!=", "<>", "is", "isnot", "&&", "||", "^^",
        "and", "or", "xor", "??"
    };
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "if", "else", "while", "do", "until", "for", "repeat", "with", "switch", "case", "default",
        "return", "exit", "break", "continue", "var", "globalvar", "static", "enum", "function",
        "try", "catch", "finally", "throw", "delete", "then", "and", "or", "xor", "not", "mod", "div", "is", "isnot", "new"
    };
    private static readonly string[] MultiOperators =
    {
        "??=", ":=", "<<=", ">>=", "??", "?.", "++", "--", "==", "!=", "<=", ">=", "<>", "&&", "||", "^^",
        "<<", ">>", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^="
    };

    private static List<Token> Tokenize(string source, int offset, int end, List<(int Start, int End)> fields)
    {
        var tokens = new List<Token>();
        for (int i = offset; i < end;)
        {
            int start = i;
            char c = source[i++];
            char next = i < end ? source[i] : '\0';
            if (char.IsWhiteSpace(c))
                continue;
            if (c == '/' && next == '/')
            {
                while (i < end && source[i] != '\n' && source[i] != '\r') i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                i++;
                while (i + 1 < end && !(source[i] == '*' && source[i + 1] == '/')) i++;
                i = Math.Min(end, i + 2);
                continue;
            }
            if (c == '#' && !(tokens.Count > 0 && tokens[^1].Text == "[" && tokens[^1].End == start))
            {
                int tagEnd = i;
                while (tagEnd < end && (char.IsLetterOrDigit(source[tagEnd]) || source[tagEnd] == '_')) tagEnd++;
                string tag = source.Substring(i, tagEnd - i);
                if (tag.Length is 6 or 8 && IsHex(tag))
                {
                    i = tagEnd;
                    tokens.Add(new Token("number", start, i, true));
                    continue;
                }
                if (tag is "macro" or "region" or "endregion")
                {
                    i = tagEnd;
                    while (i < end)
                    {
                        if (source[i] == '\r' || source[i] == '\n')
                        {
                            int last = i - 1;
                            while (last > start && source[last] is ' ' or '\t') last--;
                            bool continued = tag == "macro" && source[last] == '\\';
                            if (source[i++] == '\r' && i < end && source[i] == '\n') i++;
                            if (!continued) break;
                        }
                        else i++;
                    }
                    tokens.Add(new Token(";", start, i, false));
                    continue;
                }
            }
            bool raw = c == '@' && (next == '"' || next == '\'');
            bool template = c == '$' && next == '"';
            if (c == '"' || c == '\'' || raw || template)
            {
                var templateFields = template ? new List<(int Start, int End)>() : null;
                bool closed = SkipString(source, ref i, end, c, raw, template, 0, templateFields);
                if (closed && templateFields != null)
                    fields.AddRange(templateFields);
                tokens.Add(new Token("literal", start, i, closed));
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                while (i < end && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) i++;
                string word = source.Substring(start, i - start);
                if (word is "begin" or "end")
                    tokens.Add(new Token(word == "begin" ? "{" : "}", start, i, false));
                else
                    tokens.Add(new Token(word, start, i, !Reserved.Contains(word)));
                continue;
            }
            if (char.IsDigit(c) || c == '$' && Uri.IsHexDigit(next) || c == '.' && char.IsDigit(next))
            {
                while (i < end && (char.IsLetterOrDigit(source[i]) || source[i] == '_' || source[i] == '.')) i++;
                tokens.Add(new Token("number", start, i, true));
                continue;
            }
            foreach (string op in MultiOperators)
                if (start + op.Length <= end && string.CompareOrdinal(source, start, op, 0, op.Length) == 0)
                {
                    i = start + op.Length;
                    break;
                }
            tokens.Add(new Token(source.Substring(start, i - start), start, i, false));
        }
        return tokens;
    }

    internal static int[] SearchExclusionMap(string source, bool excludeComments, bool excludeStrings)
    {
        var excluded = new bool[source.Length];
        void Scan(int start, int end, int depth)
        {
            if (depth >= 128)
                return;
            for (int i = start; i < end;)
            {
                int first = i;
                char c = source[i++];
                char next = i < end ? source[i] : '\0';
                if (c == '/' && next == '/')
                {
                    i++;
                    while (i < end && source[i] != '\r' && source[i] != '\n') i++;
                    if (excludeComments) Array.Fill(excluded, true, first, i - first);
                    continue;
                }
                if (c == '/' && next == '*')
                {
                    i++;
                    while (i + 1 < end && !(source[i] == '*' && source[i + 1] == '/')) i++;
                    i = Math.Min(end, i + 2);
                    if (excludeComments) Array.Fill(excluded, true, first, i - first);
                    continue;
                }
                bool raw = c == '@' && (next == '"' || next == '\'');
                bool template = c == '$' && next == '"';
                if (c != '"' && c != '\'' && !raw && !template)
                    continue;
                var fields = template ? new List<(int Start, int End)>() : null;
                SkipString(source, ref i, end, c, raw, template, depth, fields);
                if (excludeStrings) Array.Fill(excluded, true, first, i - first);
                if (fields != null)
                    foreach (var field in fields)
                    {
                        Array.Fill(excluded, false, field.Start, field.End - field.Start);
                        Scan(field.Start, field.End, depth + 1);
                    }
            }
        }
        Scan(0, source.Length, 0);
        var map = new int[source.Length + 1];
        for (int i = 0; i < excluded.Length; i++)
            map[i + 1] = map[i] + (excluded[i] ? 1 : 0);
        return map;
    }

    private static bool IsHex(string text)
    {
        foreach (char c in text)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    private static bool SkipString(string source, ref int i, int end, char initial, bool raw, bool template, int depth,
        List<(int Start, int End)>? fields)
    {
        if (depth >= 128) { i = end; return false; }
        char quote = raw || template ? source[i++] : initial;
        int braces = 0, fieldStart = -1;
        while (i < end)
        {
            char ch = source[i++];
            char next = i < end ? source[i] : '\0';
            if (braces == 0)
            {
                if (!raw && ch == '\\' && i < end) i++;
                else if (ch == quote) return true;
                else if (template && ch == '{') { braces++; fieldStart = i; }
                continue;
            }
            if (ch == '/' && next == '/')
            {
                while (i < end && source[i] != '\n' && source[i] != '\r') i++;
            }
            else if (ch == '/' && next == '*')
            {
                i++;
                while (i + 1 < end && !(source[i] == '*' && source[i + 1] == '/')) i++;
                i = Math.Min(end, i + 2);
            }
            else if (ch == '\'' || ch == '"' || (ch == '@' || ch == '$') && next == '"' || ch == '@' && next == '\'')
            {
                if (!SkipString(source, ref i, end, ch, ch == '@', ch == '$', depth + 1, null)) return false;
            }
            else if (ch == '{') braces++;
            else if (ch == '}' && --braces == 0) fields?.Add((fieldStart, i - 1));
        }
        return false;
    }

    private sealed class Parser
    {
        private readonly List<Token> tokens;
        private readonly List<Pair> pairs;
        private readonly int[] closers;
        private const int MaximumDepth = 256;

        internal Parser(List<Token> tokens, List<Pair> pairs)
        {
            this.tokens = tokens;
            this.pairs = pairs;
            closers = new int[tokens.Count];
            Array.Fill(closers, -1);
            var stack = new Stack<int>();
            for (int i = 0; i < tokens.Count; i++)
            {
                string text = tokens[i].Text;
                if (text is "(" or "[" or "{") stack.Push(i);
                else if (text is ")" or "]" or "}")
                {
                    if (stack.Count > 0 && Matches(tokens[stack.Peek()].Text, text)) closers[stack.Pop()] = i;
                    else stack.Clear();
                }
            }
        }

        private static bool Matches(string open, string close) =>
            (open, close) is ("(", ")") or ("[", "]") or ("{", "}");

        internal void SimplifyLogicalConditions(SortedSet<int> removals, ISet<string>? excludedIdentifiers)
        {
            for (int i = 0; i + 1 < tokens.Count; i++)
            {
                if (tokens[i].Text is not ("if" or "while" or "until") || tokens[i + 1].Text != "(")
                    continue;
                int close = closers[i + 1];
                if (close < 0 || (close + 1 < tokens.Count &&
                    (Binary.Contains(tokens[close + 1].Text) || tokens[close + 1].Text is "?" or "." or "?." or "[")))
                    continue;
                if (excludedIdentifiers != null)
                {
                    bool excluded = false;
                    for (int j = i + 2; j < close && !excluded; j++)
                        excluded = excludedIdentifiers.Contains(tokens[j].Text);
                    if (excluded)
                        continue;
                }
                var candidates = new List<int>();
                if (TryLogicalChain(i + 2, close, 0, out _, candidates))
                    removals.UnionWith(candidates);
            }
        }

        internal void OmitConditionWrappers(string source, SortedDictionary<int, string> replacements, ISet<string>? excludedIdentifiers)
        {
            for (int i = 0; i + 1 < tokens.Count; i++)
            {
                string keyword = tokens[i].Text;
                int open = i + 1;
                if (keyword is not ("if" or "while" or "until") || tokens[open].Text != "(")
                    continue;
                int close = closers[open];
                if (close <= open + 1)
                    continue;
                int next = close + 1;
                if (next == tokens.Count)
                {
                    if (keyword != "until")
                        continue;
                }
                else
                {
                    Token following = tokens[next];
                    if (Binary.Contains(following.Text) || following.Text is "(" or "[" or "." or "?." or "?" or "++" or "--")
                        continue;
                    if (keyword != "until" && !following.Operand && following.Text is not
                        ("{" or "if" or "while" or "for" or "repeat" or "with" or "switch" or "do" or "return" or "exit" or "break" or "continue" or "var" or "globalvar" or "static" or "try" or "throw" or "delete" or "then" or ";"))
                        continue;
                    if (keyword == "until" && following.Text is not (";" or "}") && !following.Operand)
                        continue;
                }
                if (excludedIdentifiers != null)
                {
                    bool excluded = false;
                    for (int j = open + 1; j < Math.Min(tokens.Count, close + 2) && !excluded; j++)
                        excluded = excludedIdentifiers.Contains(tokens[j].Text);
                    if (excluded)
                        continue;
                }
                int expression = open + 1;
                int count = pairs.Count;
                bool complete = TryExpression(ref expression, close, 0, out _) && expression == close;
                pairs.RemoveRange(count, pairs.Count - count);
                if (!complete)
                    continue;
                int startOffset = tokens[open].Start;
                int endOffset = tokens[close].Start;
                replacements[startOffset] = !char.IsWhiteSpace(source[startOffset - 1]) && !char.IsWhiteSpace(source[startOffset + 1]) ? " " : "";
                replacements[endOffset] = endOffset + 1 < source.Length && !char.IsWhiteSpace(source[endOffset - 1]) &&
                    !char.IsWhiteSpace(source[endOffset + 1]) && source[endOffset + 1] is not (';' or '}') ? " " : "";
                while (open + 1 < close && tokens[open + 1].Text == "(" && closers[open + 1] == close - 1)
                {
                    open++;
                    close--;
                    replacements[tokens[open].Start] = "";
                    replacements[tokens[close].Start] = "";
                }
            }
        }

        private bool TryLogicalChain(int start, int end, int depth, out string? op, List<int> removals)
        {
            op = null;
            if (depth >= MaximumDepth || start >= end)
                return false;
            var groups = new List<(int Open, int Close, string? Operator, List<int> Removals)>();
            int i = start;
            while (i < end)
            {
                int first = i;
                if (!TryOperand(ref i, end))
                    return false;
                if (tokens[first].Text == "(" && closers[first] == i - 1)
                {
                    var nested = new List<int>();
                    if (!TryLogicalChain(first + 1, i - 1, depth + 1, out string? nestedOp, nested))
                        return false;
                    groups.Add((first, i - 1, nestedOp, nested));
                }
                if (i == end)
                    break;
                string next = tokens[i++].Text;
                if (next is not ("||" or "&&") || (op != null && next != op) || i == end)
                    return false;
                op = next;
            }
            foreach (var group in groups)
            {
                if (group.Operator != null && op != null && group.Operator != op)
                    return false;
                if (op != null && group.Operator == op)
                {
                    removals.Add(tokens[group.Open].Start);
                    removals.Add(tokens[group.Close].Start);
                    removals.AddRange(group.Removals);
                }
            }
            return true;
        }

        internal void Scan() => ScanScope(0, tokens.Count, 0);

        private void ScanScope(int start, int end, int depth)
        {
            if (depth >= MaximumDepth) return;
            int i = start;
            if (start > 0 && tokens[start - 1].Text == "[" && i < end && tokens[i].Text is "?" or "@" or "|" or "#" or "$" ) i++;
            while (i < end)
            {
                int first = i;
                int previousCount = pairs.Count;
                if (!TryExpression(ref i, end, 0, out _))
                {
                    pairs.RemoveRange(previousCount, pairs.Count - previousCount);
                    i = Math.Max(first + 1, i);
                }
                for (int j = first; j < i && j < end; j++)
                {
                    int close = closers[j];
                    if (close < 0 || close >= end) continue;
                    ScanScope(j + 1, close, depth + 1);
                    j = close;
                    i = Math.Max(i, close + 1);
                }
            }
        }

        private bool TryExpression(ref int i, int end, int depth, out Expression expression)
        {
            expression = default;
            if (depth >= MaximumDepth || i >= end) return false;
            int start = i;
            if (!TryOperand(ref i, end)) return false;
            while (i < end && Binary.Contains(tokens[i].Text))
            {
                string op = tokens[i++].Text;
                if (i < end && (op == "is" && tokens[i].Text == "not" || op == "and" && tokens[i].Text == "then")) i++;
                if (!TryOperand(ref i, end)) return false;
            }
            int pairIndex = -1;
            if (i < end && tokens[i].Text == "?")
            {
                int question = tokens[i++].Start;
                if (!TryExpression(ref i, end, depth + 1, out var whenTrue) || i >= end || tokens[i].Text != ":") return false;
                int colon = tokens[i++].Start;
                if (!TryExpression(ref i, end, depth + 1, out var whenFalse)) return false;
                MarkBranch(whenTrue);
                MarkBranch(whenFalse);
                pairIndex = pairs.Count;
                pairs.Add(new Pair(question, colon, tokens[start].Start, tokens[i - 1].End, 0, false));
            }
            expression = new Expression(tokens[start].Start, tokens[i - 1].End, pairIndex);
            return true;
        }

        private void MarkBranch(Expression branch)
        {
            if (branch.PairIndex >= 0)
                pairs[branch.PairIndex] = pairs[branch.PairIndex] with { NeedsGrouping = true };
        }

        private bool TryGroup(ref int i, int end, string open)
        {
            if (i >= end || tokens[i].Text != open || closers[i] < 0 || closers[i] >= end) return false;
            i = closers[i] + 1;
            return true;
        }

        private bool TryOperand(ref int i, int end)
        {
            while (i < end && tokens[i].Text is "!" or "~" or "+" or "-" or "not" or "++" or "--" or "new") i++;
            if (i >= end) return false;
            if (tokens[i].Operand) i++;
            else if (tokens[i].Text == "function")
            {
                i++;
                if (i + 1 < end && tokens[i].Operand && tokens[i + 1].Text == "(") i++;
                if (!TryGroup(ref i, end, "(")) return false;
                if (i < end && tokens[i].Text == ":")
                {
                    i++;
                    if (i >= end || !tokens[i].Operand) return false;
                    i++;
                    if (!TryGroup(ref i, end, "(")) return false;
                }
                if (i < end && tokens[i].Text == "constructor") i++;
                if (!TryGroup(ref i, end, "{")) return false;
            }
            else if (tokens[i].Text is "(" or "[" or "{")
            {
                if (closers[i] < 0 || closers[i] >= end) return false;
                i = closers[i] + 1;
            }
            else return false;
            while (i < end)
            {
                string text = tokens[i].Text;
                if (text is "(" or "[")
                {
                    if (closers[i] < 0 || closers[i] >= end) return false;
                    i = closers[i] + 1;
                }
                else if (text is "." or "?.")
                {
                    if (i + 1 >= end || !tokens[i + 1].Operand) return false;
                    i += 2;
                }
                else if (text is "++" or "--") i++;
                else break;
            }
            return true;
        }
    }
}
