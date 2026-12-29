using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace UndertaleModLib.Compiler;

public static class GmlSourceSymbols
{
    public sealed class Snapshot
    {
        public readonly HashSet<string> AllNames = new(StringComparer.Ordinal);
        public readonly Dictionary<string, HashSet<string>> EnumMembers = new(StringComparer.Ordinal);
        public readonly HashSet<int> EnumDeclarationOffsets = new();
        public readonly HashSet<string> MacroNames = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int> Root = new(StringComparer.Ordinal);
        public readonly Dictionary<int, Dictionary<string, int>> Functions = new();
        public readonly Dictionary<int, HashSet<string>> Parameters = new();
        public readonly List<(int Start, int End)> Ranges = new();
        internal string Source = string.Empty;
    }

    private static Dictionary<string, HashSet<string>> CollectSourceEnumMembers(
        string clean, HashSet<int> declarationOffsets = null)
    {
        var enums = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(clean))
            return enums;

        foreach (Match match in Regex.Matches(clean,
            @"(?<![A-Za-z0-9_])enum\s+([A-Za-z_][A-Za-z0-9_]*)\s*\{"))
        {
            string enumName = match.Groups[1].Value;
            int open = match.Index + match.Length - 1;
            int close = FindMatchingBrace(clean, open);
            if (close <= open)
                continue;

            if (!enums.TryGetValue(enumName, out var members))
            {
                members = new HashSet<string>(StringComparer.Ordinal);
                enums[enumName] = members;
            }
            declarationOffsets?.Add(match.Groups[1].Index);

            int parens = 0;
            int brackets = 0;
            int braces = 0;
            bool expectMember = true;
            for (int i = open + 1; i < close;)
            {
                char current = clean[i];
                if (expectMember)
                {
                    if (char.IsWhiteSpace(current))
                    {
                        i++;
                        continue;
                    }
                    if (!IsGmlIdentifierStart(current))
                    {
                        i++;
                        expectMember = false;
                        continue;
                    }
                    int start = i++;
                    while (i < close && IsGmlIdentifierPart(clean[i]))
                        i++;
                    int next = i;
                    while (next < close && char.IsWhiteSpace(clean[next]))
                        next++;
                    if (next == close || clean[next] == '=' || clean[next] == ',')
                    {
                        members.Add(clean.Substring(start, i - start));
                        declarationOffsets?.Add(start);
                    }
                    expectMember = false;
                    continue;
                }

                switch (current)
                {
                    case '(':
                        parens++;
                        break;
                    case ')':
                        if (parens > 0)
                            parens--;
                        break;
                    case '[':
                        brackets++;
                        break;
                    case ']':
                        if (brackets > 0)
                            brackets--;
                        break;
                    case '{':
                        braces++;
                        break;
                    case '}':
                        if (braces > 0)
                            braces--;
                        break;
                    case ',' when parens == 0 && brackets == 0 && braces == 0:
                        expectMember = true;
                        break;
                }
                i++;
            }
        }
        return enums;
    }

    private static HashSet<string> CollectSourceMacroNames(string clean)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(clean))
            return result;
        foreach (Match match in Regex.Matches(clean,
            @"(?m)^[ \t]*#macro[ \t]+(?:[A-Za-z_][A-Za-z0-9_]*:)?([A-Za-z_][A-Za-z0-9_]*)\b"))
            result.Add(match.Groups[1].Value);
        return result;
    }

    public static Snapshot analyze(string source)
    {
        var snapshot = new Snapshot { Source = source ?? string.Empty };
        if (string.IsNullOrEmpty(source))
            return snapshot;

        string clean = StripStringsAndComments(source);
        snapshot.Ranges.AddRange(GetFunctionRanges(clean, includeConstructors: true));
        foreach (var pair in CollectSourceEnumMembers(clean, snapshot.EnumDeclarationOffsets))
            snapshot.EnumMembers.Add(pair.Key, pair.Value);
        foreach (string name in CollectSourceMacroNames(clean))
            snapshot.MacroNames.Add(name);

        void add(string name, int offset)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;
            snapshot.AllNames.Add(name);
            var owner = snapshot.Ranges
                .Where(range => offset >= range.Start && offset < range.End)
                .OrderByDescending(range => range.Start)
                .FirstOrDefault();
            if (owner.End > owner.Start)
            {
                if (!snapshot.Functions.TryGetValue(owner.Start, out var bindings))
                {
                    bindings = new Dictionary<string, int>(StringComparer.Ordinal);
                    snapshot.Functions.Add(owner.Start, bindings);
                }
                if (!bindings.TryGetValue(name, out int priorFunctionOffset) || offset < priorFunctionOffset)
                    bindings[name] = offset;
            }
            else if (!snapshot.Root.TryGetValue(name, out int priorRootOffset) || offset < priorRootOffset)
                snapshot.Root[name] = offset;
        }

        foreach (Match match in Regex.Matches(clean, @"(?<![A-Za-z0-9_])var[ \t]+"))
            add_decl_vars(clean, source, match.Index + match.Length, "local", (_, name, offset) => add(name, offset));
        foreach (Match match in Regex.Matches(clean, @"(?m)^[ \t]*static[ \t]+([A-Za-z_][A-Za-z0-9_]*)"))
        {
            var name = match.Groups[1];
            if (!Regex.IsMatch(clean.Substring(name.Index + name.Length, Math.Min(128, clean.Length - name.Index - name.Length)), @"^[ \t]*=[ \t]*function\b"))
                add(name.Value, name.Index);
        }

        foreach (var range in snapshot.Ranges)
        {
            int openParen = clean.IndexOf('(', range.Start);
            if (openParen < 0)
                continue;
            int closeParen = FindMatchingParen(clean, openParen);
            if (closeParen <= openParen)
                continue;
            string args = clean.Substring(openParen + 1, closeParen - openParen - 1);
            foreach (string raw in SplitTopLevelArguments(args))
            {
                string parameter = raw.Trim();
                int equals = parameter.IndexOf('=');
                if (equals >= 0)
                    parameter = parameter.Substring(0, equals).Trim();
                if (Regex.IsMatch(parameter, @"^[A-Za-z_][A-Za-z0-9_]*$"))
                {
                    add(parameter, range.Start);
                    if (!snapshot.Parameters.TryGetValue(range.Start, out var parameters))
                    {
                        parameters = new HashSet<string>(StringComparer.Ordinal);
                        snapshot.Parameters.Add(range.Start, parameters);
                    }
                    parameters.Add(parameter);
                }
            }
        }
        return snapshot;
    }

    public static List<string> visible_names(Snapshot snapshot, int caret)
    {
        if (snapshot == null)
            return new List<string>();
        var containing = snapshot.Ranges.Where(range => caret >= range.Start && caret < range.End)
            .OrderBy(range => range.Start).ToList();
        var names = new HashSet<string>(StringComparer.Ordinal);
        int visibleUntil = caret;
        for (int i = containing.Count - 1; i >= 0; i--)
        {
            var range = containing[i];
            if (snapshot.Functions.TryGetValue(range.Start, out var bindings))
                foreach (var binding in bindings)
                    if (binding.Value <= visibleUntil)
                        names.Add(binding.Key);
            visibleUntil = range.Start;
        }
        foreach (var binding in snapshot.Root)
            if (binding.Value <= visibleUntil)
                names.Add(binding.Key);
        return names.ToList();
    }

    public enum SourceBindingKind { None, Local, Parameter }

    public static SourceBindingKind binding_at(Snapshot snapshot, string name, int offset)
    {
        if (snapshot == null || !snapshot.AllNames.Contains(name))
            return SourceBindingKind.None;
        int visibleUntil = offset;
        for (int i = snapshot.Ranges.Count - 1; i >= 0; i--)
        {
            var range = snapshot.Ranges[i];
            if (offset < range.Start || offset >= range.End)
                continue;
            if (snapshot.Functions.TryGetValue(range.Start, out var bindings) &&
                bindings.TryGetValue(name, out int declaration) && declaration <= visibleUntil)
                return snapshot.Parameters.TryGetValue(range.Start, out var parameters) && parameters.Contains(name)
                    ? SourceBindingKind.Parameter : SourceBindingKind.Local;
            visibleUntil = range.Start;
        }
        return snapshot.Root.TryGetValue(name, out int rootDeclaration) && rootDeclaration <= visibleUntil
            ? SourceBindingKind.Local : SourceBindingKind.None;
    }

    public sealed class LocalRename
    {
        public string Source { get; }
        public string Identifier { get; }
        public IReadOnlyList<int> Offsets { get; }
        private readonly int scope;

        internal LocalRename(string source, string identifier, int scope, int[] offsets)
        {
            Source = source;
            Identifier = identifier;
            this.scope = scope;
            Offsets = Array.AsReadOnly(offsets);
        }

        public string replace(string source, string replacement)
        {
            if (!string.Equals(source, Source, StringComparison.Ordinal))
                throw new InvalidOperationException("The code changed since Rename was opened.");
            if (replacement == Identifier)
                return source;
            if (string.IsNullOrEmpty(replacement) || !Regex.IsMatch(replacement, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
                throw new InvalidOperationException("Choose a valid GML identifier.");
            var snapshot = analyze(source);
            string clean = GmlLexicalText.MaskCommentsAndStrings(source, true, true);
            if (Regex.Matches(clean, @"(?<![A-Za-z0-9_])" + Regex.Escape(replacement) + @"(?![A-Za-z0-9_])")
                .Cast<Match>().Any(match => immediate_scope(snapshot, match.Index) == scope))
                throw new InvalidOperationException("The replacement name already occurs in this code scope.");
            var result = new System.Text.StringBuilder(source);
            foreach (int offset in Offsets.Reverse())
                result.Remove(offset, Identifier.Length).Insert(offset, replacement);
            return result.ToString();
        }
    }

    private static int immediate_scope(Snapshot snapshot, int offset)
    {
        for (int i = snapshot.Ranges.Count - 1; i >= 0; i--)
            if (offset >= snapshot.Ranges[i].Start && offset < snapshot.Ranges[i].End)
                return i;
        return -1;
    }

    private static int[] local_rename_offsets(Snapshot snapshot, string name, int scope)
    {
        string clean = GmlLexicalText.MaskCommentsAndStrings(snapshot.Source, true, true);
        if (snapshot.Source.Contains("@\"", StringComparison.Ordinal) || snapshot.Source.Contains("@'", StringComparison.Ordinal) ||
            snapshot.Source.Contains("$\"", StringComparison.Ordinal) || snapshot.Source.Contains('`') ||
            Regex.Matches(clean, @"\bfunction\b").Count != snapshot.Ranges.Count ||
            Regex.IsMatch(clean, @"(?m)^\s*#macro\b") ||
            Regex.IsMatch(clean, @"\bstatic\s+" + Regex.Escape(name) + @"\b") ||
            snapshot.EnumMembers.ContainsKey(name) ||
            snapshot.EnumMembers.Values.Any(members => members.Contains(name)))
            return null;
        var bindings = scope < 0 ? snapshot.Root :
            snapshot.Functions.TryGetValue(snapshot.Ranges[scope].Start, out var locals) ? locals : null;
        if (bindings == null || !bindings.TryGetValue(name, out int declaration))
            return null;
        var offsets = new List<int>();
        foreach (Match match in Regex.Matches(clean, @"(?<![A-Za-z0-9_])" + Regex.Escape(name) + @"(?![A-Za-z0-9_])"))
        {
            if (immediate_scope(snapshot, match.Index) != scope)
                continue;
            int previous = match.Index - 1;
            while (previous >= 0 && char.IsWhiteSpace(clean[previous]))
                previous--;
            if (previous >= 0 && clean[previous] == '.')
                continue;
            int next = match.Index + match.Length;
            while (next < clean.Length && char.IsWhiteSpace(clean[next]))
                next++;
            if (match.Index < declaration || (next < clean.Length && clean[next] == ':') ||
                snapshot.EnumDeclarationOffsets.Contains(match.Index))
                return null;
            offsets.Add(match.Index);
        }
        if (Regex.IsMatch(clean, @"\bcatch\s*\(\s*" + Regex.Escape(name) + @"\b"))
            return null;
        return offsets.Count > 0 ? offsets.ToArray() : null;
    }

    public static LocalRename local_rename(string source, string displayed, string name, int caret)
    {
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(displayed) || string.IsNullOrEmpty(name) ||
            !Regex.IsMatch(name, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
            return null;
        var shown = analyze(displayed);
        var original = analyze(source);
        if (shown.Ranges.Count != original.Ranges.Count)
            return null;
        int scope = immediate_scope(shown, caret);
        var selected = local_rename_offsets(shown, name, scope);
        if (selected == null || !selected.Any(offset => caret >= offset && caret <= offset + name.Length))
            return null;
        var offsets = local_rename_offsets(original, name, scope);
        return offsets != null && offsets.Length == selected.Length ? new LocalRename(source, name, scope, offsets) : null;
    }

    private static List<(int Start, int End)> GetFunctionRanges(string clean, bool includeConstructors = false)
    {
        var result = new List<(int Start, int End)>();
        if (string.IsNullOrEmpty(clean))
            return result;
        foreach (Match match in Regex.Matches(clean, @"(?<![A-Za-z0-9_])function(?:[ \t]+[A-Za-z_][A-Za-z0-9_]*)?[ \t]*\("))
        {
            int openParen = clean.IndexOf('(', match.Index);
            if (openParen < 0)
                continue;
            int closeParen = FindMatchingParen(clean, openParen);
            if (closeParen < 0)
                continue;
            int openBrace = closeParen + 1;
            while (openBrace < clean.Length && char.IsWhiteSpace(clean[openBrace]))
                openBrace++;
            if (includeConstructors && openBrace < clean.Length && clean[openBrace] != '{')
            {
                if (clean[openBrace] == ':')
                {
                    int baseOpen = clean.IndexOf('(', openBrace + 1);
                    if (baseOpen < 0 || !Regex.IsMatch(clean.Substring(openBrace + 1, baseOpen - openBrace - 1),
                        @"^\s*[A-Za-z_][A-Za-z0-9_]*\s*$"))
                        continue;
                    int baseClose = FindMatchingParen(clean, baseOpen);
                    if (baseClose < 0)
                        continue;
                    openBrace = baseClose + 1;
                    while (openBrace < clean.Length && char.IsWhiteSpace(clean[openBrace]))
                        openBrace++;
                }
                const string constructor = "constructor";
                if (openBrace + constructor.Length <= clean.Length &&
                    string.CompareOrdinal(clean, openBrace, constructor, 0, constructor.Length) == 0)
                {
                    openBrace += constructor.Length;
                    while (openBrace < clean.Length && char.IsWhiteSpace(clean[openBrace]))
                        openBrace++;
                }
            }
            if (openBrace >= clean.Length || clean[openBrace] != '{')
                continue;
            int closeBrace = FindMatchingBrace(clean, openBrace);
            if (closeBrace > openBrace)
                result.Add((match.Index, closeBrace + 1));
        }
        return result;
    }

    private static void add_decl_vars(string clean, string source, int start, string kind, Action<string, string, int> add)
    {
        if (start < 0 || start >= clean.Length)
            return;
        int end = start;
        int paren = 0, bracket = 0, brace = 0;
        for (; end < clean.Length; end++)
        {
            char c = clean[end];
            if (c == '(')
                paren++;
            else if (c == ')' && paren > 0)
                paren--;
            else if (c == '[')
                bracket++;
            else if (c == ']' && bracket > 0)
                bracket--;
            else if (c == '{')
                brace++;
            else if (c == '}' && brace > 0)
                brace--;
            else if ((c == ';' || c == '\r' || c == '\n') && paren == 0 && bracket == 0 && brace == 0)
                break;
        }

        int segmentStart = start;
        paren = bracket = brace = 0;
        for (int i = start; i <= end; i++)
        {
            char c = i < end ? clean[i] : ',';
            if (c == '(')
                paren++;
            else if (c == ')' && paren > 0)
                paren--;
            else if (c == '[')
                bracket++;
            else if (c == ']' && bracket > 0)
                bracket--;
            else if (c == '{')
                brace++;
            else if (c == '}' && brace > 0)
                brace--;
            if (c != ',' || paren != 0 || bracket != 0 || brace != 0)
                continue;
            int p = segmentStart;
            while (p < i && (clean[p] == ' ' || clean[p] == '\t'))
                p++;
            int nameStart = p;
            if (p < i && (char.IsLetter(clean[p]) || clean[p] == '_'))
            {
                p++;
                while (p < i && (char.IsLetterOrDigit(clean[p]) || clean[p] == '_'))
                    p++;
                add(kind, source.Substring(nameStart, p - nameStart), nameStart);
            }
            segmentStart = i + 1;
        }
    }

    private static string StripStringsAndComments(string text) =>
        GmlLexicalText.MaskCommentsAndStrings(text, true);

    private static int FindMatchingParen(string text, int open) =>
        GmlLexicalText.FindMatchingDelimiter(text, open, '(', ')');

    private static List<string> SplitTopLevelArguments(string text)
    {
        var result = new List<string>();
        int start = 0, paren = 0, bracket = 0, brace = 0;
        char quote = '\0';
        bool escaped = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }
            if (c == '(')
                paren++;
            else if (c == ')')
                paren--;
            else if (c == '[')
                bracket++;
            else if (c == ']')
                bracket--;
            else if (c == '{')
                brace++;
            else if (c == '}')
                brace--;
            else if (c == ',' && paren == 0 && bracket == 0 && brace == 0)
            {
                result.Add(text.Substring(start, i - start));
                start = i + 1;
            }
        }
        result.Add(text.Substring(start));
        return result;
    }

    private static int FindMatchingBrace(string text, int open) =>
        GmlLexicalText.FindMatchingDelimiter(text, open, '{', '}');

    private static bool IsGmlIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsGmlIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    public static bool is_enum_member(Snapshot snapshot, int offset, string name,
        Dictionary<string, HashSet<string>> embedded = null)
    {
        if (snapshot == null || offset < 0 || offset >= snapshot.Source.Length)
            return false;
        string source = snapshot.Source;
        if (snapshot.EnumMembers.ContainsKey(name) || snapshot.EnumDeclarationOffsets.Contains(offset))
            return true;
        int dot = offset - 1;
        while (dot >= 0 && char.IsWhiteSpace(source[dot]))
            dot--;
        if (dot < 0 || source[dot] != '.')
            return false;
        int end = dot;
        while (end > 0 && char.IsWhiteSpace(source[end - 1]))
            end--;
        int start = end;
        while (start > 0 && IsGmlIdentifierPart(source[start - 1]))
            start--;
        if (start >= end || !IsGmlIdentifierStart(source[start]))
            return false;
        string enumName = source.Substring(start, end - start);
        if (snapshot.EnumMembers.TryGetValue(enumName, out var members))
            return members.Contains(name);
        return embedded != null && embedded.TryGetValue(enumName, out members) && members.Contains(name);
    }
}
