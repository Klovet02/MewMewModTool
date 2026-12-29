using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using UndertaleModLib.Models;

namespace UndertaleModLib.Compiler;

public static class NativeIdentifierScope
{
    private static readonly Lazy<HashSet<string>> metadata_names = new(load_metadata_names);

    private static HashSet<string> load_metadata_names()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void scan(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    if (property.NameEquals("FunctionArguments") && property.Value.ValueKind == JsonValueKind.Object)
                        foreach (var fn in property.Value.EnumerateObject())
                            names.Add(normalize_function_metadata_name(fn.Name));
                    scan(property.Value);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
                foreach (var item in element.EnumerateArray())
                    scan(item);
        }
        try
        {
            string directory = Path.Combine(Decompiler.GameSpecificResolver.BaseDirectory, "GameSpecificData", "Underanalyzer");
            if (Directory.Exists(directory))
                foreach (string file in Directory.GetFiles(directory, "*.json"))
                    try
                    {
                        using var document = JsonDocument.Parse(File.ReadAllText(file));
                        scan(document.RootElement);
                    }
                    catch (Exception error)
                    {
                        System.Diagnostics.Debug.WriteLine(error);
                    }
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
        return names;
    }

    public static bool is_resource(UndertaleData data, string identifier)
    {
        if (data == null || string.IsNullOrEmpty(identifier))
            return false;
        foreach (IEnumerable collection in new IEnumerable[] { data.GameObjects, data.Sprites, data.Sounds,
            data.Rooms, data.Shaders, data.Scripts, data.Fonts, data.Paths, data.Timelines, data.Sequences, data.AnimationCurves })
            if (collection != null && collection.Cast<object>().OfType<UndertaleNamedResource>()
                .Any(resource => resource.Name?.Content == identifier))
                return true;
        return false;
    }

    private static bool is_known_function(UndertaleData data, string identifier) =>
        data.Functions?.Any(function => function?.Name?.Content is string name &&
            string.Equals(normalize_function_metadata_name(name), identifier, StringComparison.OrdinalIgnoreCase)) == true ||
        data.GlobalFunctions?.GetFunctionNames().Contains(identifier, StringComparer.OrdinalIgnoreCase) == true ||
        (data.BuiltinList?.Functions?.Keys.Contains(identifier, StringComparer.OrdinalIgnoreCase) == true &&
            !GameMakerVersionCompatibility.is_incompatible(identifier, data)) ||
        metadata_names.Value.Contains(identifier);

    public static bool is_function(UndertaleData data, string source, string identifier) =>
        try_extract_function_signature(source, identifier, out _, out _, out _) || is_known_function(data, identifier);

    public static bool is_builtin_variable(UndertaleData data, string name) =>
        data.BuiltinList?.GlobalVars?.Keys.Contains(name, StringComparer.OrdinalIgnoreCase) == true ||
        data.BuiltinList?.GlobalArrayVars?.Keys.Contains(name, StringComparer.OrdinalIgnoreCase) == true ||
        data.BuiltinList?.InstanceVars?.Keys.Contains(name, StringComparer.OrdinalIgnoreCase) == true ||
        data.BuiltinList?.InstanceLimitedVars?.Keys.Contains(name, StringComparer.OrdinalIgnoreCase) == true;

    public sealed class FindUsageQuery
    {
        public string Identifier;
        public string SearchLabel;
        public string RegexPattern;
        public string ScopeLabel;
        public string CurrentCodeName;
        public string ObjectName;
        public int CurrentStart;
        public int CurrentEnd;
        public bool CurrentOnly;
    }
    public sealed class DeclarationSymbol
    {
        public string Kind { get; set; }
        public string Name { get; set; }
        public string Container { get; set; }
        public int Offset { get; set; }
        public int Line { get; set; }
        public int Column { get; set; }
        public string DisplayName => string.IsNullOrEmpty(Container) ? Name : Container + " › " + Name;
        public string Location => Line + ":" + Column;
    }
    public static FindUsageQuery build_find_usage_query(UndertaleData data, string codeName, string owner, string source, string identifier, int caret)
    {
        string clean = strip_strings_and_comments(source ?? string.Empty);
        string token = identifier?.Trim();
        if (string.IsNullOrEmpty(token))
            return null;

        Match indexedGlobal = Regex.Match(token, @"^global\.([A-Za-z_][A-Za-z0-9_]*)\[(-?\d+)\]$");
        if (indexedGlobal.Success)
        {
            string name = indexedGlobal.Groups[1].Value;
            string index = indexedGlobal.Groups[2].Value;
            return new FindUsageQuery
            {
                Identifier = token,
                SearchLabel = token,
                RegexPattern = @"(?<![A-Za-z0-9_])global\s*\.\s*" + Regex.Escape(name) + @"\s*\[\s*" + Regex.Escape(index) + @"\s*\]",
                ScopeLabel = "the project",
                CurrentCodeName = codeName
            };
        }

        if (token.StartsWith("global.", StringComparison.Ordinal))
        {
            string name = token.Substring("global.".Length);
            return new FindUsageQuery
            {
                Identifier = name,
                SearchLabel = token,
                RegexPattern = @"(?<![A-Za-z0-9_])global\s*\.\s*" + Regex.Escape(name) + @"(?![A-Za-z0-9_])",
                ScopeLabel = "the project",
                CurrentCodeName = codeName
            };
        }

        int tokenStart = find_identifier_start_at(source, caret, token);
        if (tokenStart >= 7 && Regex.IsMatch(source.Substring(Math.Max(0, tokenStart - 7), Math.Min(7, tokenStart)), @"global\.$"))
        {
            return new FindUsageQuery
            {
                Identifier = token,
                SearchLabel = "global." + token,
                RegexPattern = @"(?<![A-Za-z0-9_])global\s*\.\s*" + Regex.Escape(token) + @"(?![A-Za-z0-9_])",
                ScopeLabel = "the project",
                CurrentCodeName = codeName
            };
        }

        bool projectWide = is_resource(data, token) || is_known_function(data, token);
        var declarations = collect_gml_declarations(source);
        if (declarations.Any(x => (x.Kind == "function" || x.Kind == "constructor" || x.Kind == "macro" || x.Kind == "enum" || x.Kind == "global") && string.Equals(x.Name, token, StringComparison.Ordinal)))
            projectWide = true;

        int scopeStart = 0, scopeEnd = source.Length;
        if (!projectWide && try_find_local_usage_scope(clean, declarations, token, caret, out scopeStart, out scopeEnd))
        {
            return new FindUsageQuery
            {
                Identifier = token,
                SearchLabel = token,
                RegexPattern = @"(?<![A-Za-z0-9_])" + Regex.Escape(token) + @"(?![A-Za-z0-9_])",
                ScopeLabel = scopeStart == 0 && scopeEnd == source.Length ? "the current GML" : "the current function",
                CurrentCodeName = codeName,
                CurrentStart = scopeStart,
                CurrentEnd = scopeEnd,
                CurrentOnly = true
            };
        }

        if (!projectWide && !string.IsNullOrEmpty(owner))
        {
            return new FindUsageQuery
            {
                Identifier = token,
                SearchLabel = token,
                RegexPattern = @"(?<![A-Za-z0-9_])" + Regex.Escape(token) + @"(?![A-Za-z0-9_])",
                ScopeLabel = "object " + owner,
                CurrentCodeName = codeName,
                ObjectName = owner
            };
        }

        return new FindUsageQuery
        {
            Identifier = token,
            SearchLabel = token,
            RegexPattern = @"(?<![A-Za-z0-9_])" + Regex.Escape(token) + @"(?![A-Za-z0-9_])",
            ScopeLabel = "the project",
            CurrentCodeName = codeName
        };
    }

    private static int find_identifier_start_at(string source, int caret, string token)
    {
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(token))
            return -1;
        int probe = Math.Min(Math.Max(0, caret), source.Length);
        if (probe == source.Length && probe > 0)
            probe--;
        while (probe > 0 && (char.IsLetterOrDigit(source[probe - 1]) || source[probe - 1] == '_'))
            probe--;
        return probe;
    }

    private static bool try_find_local_usage_scope(string clean, List<DeclarationSymbol> declarations, string identifier, int caret, out int start, out int end)
    {
        start = 0;
        end = clean?.Length ?? 0;
        if (string.IsNullOrEmpty(clean) || declarations == null)
            return false;
        var local = declarations.Where(x => (x.Kind == "local" || x.Kind == "static") && string.Equals(x.Name, identifier, StringComparison.Ordinal)).ToList();
        if (try_get_containing_function_range(clean, caret, out int functionStart, out int functionEnd))
        {
            bool parameter = function_range_has_parameter(clean, functionStart, identifier);
            bool declaredBeforeCaret = local.Any(x => x.Offset >= functionStart && x.Offset <= functionEnd && x.Offset <= caret);
            if (parameter || declaredBeforeCaret)
            {
                start = functionStart;
                end = functionEnd;
                return true;
            }
            return false;
        }
        if (local.Count == 0)
            return false;
        if (local.Any(x => x.Offset <= caret && !is_offset_inside_any_function(clean, x.Offset)))
        {
            start = 0;
            end = clean.Length;
            return true;
        }
        return false;
    }

    public static bool try_get_containing_function_range(string clean, int offset, out int start, out int end)
    {
        start = -1;
        end = -1;
        if (string.IsNullOrEmpty(clean))
            return false;
        var ranges = get_function_ranges(clean);
        var containing = ranges.Where(x => offset >= x.Start && offset <= x.End).OrderByDescending(x => x.Start).FirstOrDefault();
        if (containing.End <= containing.Start)
            return false;
        start = containing.Start;
        end = containing.End;
        return true;
    }

    private static bool function_range_has_parameter(string clean, int functionStart, string identifier)
    {
        if (string.IsNullOrEmpty(clean) || string.IsNullOrEmpty(identifier) || functionStart < 0 || functionStart >= clean.Length)
            return false;
        int openParen = clean.IndexOf('(', functionStart);
        if (openParen < 0)
            return false;
        int closeParen = find_matching_paren(clean, openParen);
        if (closeParen <= openParen)
            return false;
        string parameters = clean.Substring(openParen + 1, closeParen - openParen - 1);
        foreach (string raw in split_top_level_arguments(parameters))
        {
            string parameter = raw.Trim();
            int equals = parameter.IndexOf('=');
            if (equals >= 0)
                parameter = parameter.Substring(0, equals).Trim();
            var match = Regex.Match(parameter, @"^([A-Za-z_][A-Za-z0-9_]*)$");
            if (match.Success && string.Equals(match.Groups[1].Value, identifier, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static bool is_offset_inside_any_function(string clean, int offset)
    {
        return get_function_ranges(clean).Any(x => offset >= x.Start && offset <= x.End);
    }

    public static List<(int Start, int End)> get_function_ranges(string clean, bool includeConstructors = false)
    {
        var result = new List<(int Start, int End)>();
        if (string.IsNullOrEmpty(clean))
            return result;
        foreach (Match match in Regex.Matches(clean, @"(?<![A-Za-z0-9_])function(?:[ \t]+[A-Za-z_][A-Za-z0-9_]*)?[ \t]*\("))
        {
            int openParen = clean.IndexOf('(', match.Index);
            if (openParen < 0)
                continue;
            int closeParen = find_matching_paren(clean, openParen);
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
                    int baseClose = find_matching_paren(clean, baseOpen);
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
            int closeBrace = find_matching_brace(clean, openBrace);
            if (closeBrace > openBrace)
                result.Add((match.Index, closeBrace + 1));
        }
        return result;
    }

    public static List<DeclarationSymbol> collect_gml_declarations(string source) =>
        collect_gml_declarations(source, strip_strings_and_comments(source));

    private static List<DeclarationSymbol> collect_gml_declarations(string source, string clean)
    {
        var result = new List<DeclarationSymbol>();
        if (string.IsNullOrEmpty(source))
            return result;
        clean ??= strip_strings_and_comments(source);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void add(string kind, string name, int offset)
        {
            if (string.IsNullOrWhiteSpace(name) || offset < 0 || offset >= source.Length)
                return;
            string key = kind + "|" + name + "|" + offset;
            if (!seen.Add(key))
                return;
            get_feather_line_column(source, offset, out int line, out int column);
            result.Add(new DeclarationSymbol { Kind = kind, Name = name, Offset = offset, Line = line, Column = column });
        }

        foreach (Match match in Regex.Matches(clean, @"(?m)(?<![A-Za-z0-9_])function[ \t]+([A-Za-z_][A-Za-z0-9_]*)[ \t]*\("))
        {
            string lineText = get_source_line_at(clean, match.Index);
            add(Regex.IsMatch(lineText, @"\bconstructor\b") ? "constructor" : "function", match.Groups[1].Value, match.Groups[1].Index);
        }

        foreach (Match match in Regex.Matches(clean, @"(?m)^[ \t]*((?:global\.)?[A-Za-z_][A-Za-z0-9_]*)[ \t]*=[ \t]*function(?:[ \t]+[A-Za-z_][A-Za-z0-9_]*)?[ \t]*\("))
            add("function", match.Groups[1].Value, match.Groups[1].Index);

        foreach (Match match in Regex.Matches(clean, @"(?m)^[ \t]*static[ \t]+([A-Za-z_][A-Za-z0-9_]*)[ \t]*=[ \t]*function(?:[ \t]+[A-Za-z_][A-Za-z0-9_]*)?[ \t]*\("))
            add("function", match.Groups[1].Value, match.Groups[1].Index);

        foreach (Match match in Regex.Matches(clean, @"(?m)^[ \t]*#macro[ \t]+([A-Za-z_][A-Za-z0-9_]*)"))
            add("macro", match.Groups[1].Value, match.Groups[1].Index);

        foreach (Match match in Regex.Matches(clean, @"(?m)^[ \t]*enum[ \t]+([A-Za-z_][A-Za-z0-9_]*)"))
            add("enum", match.Groups[1].Value, match.Groups[1].Index);

        foreach (Match match in Regex.Matches(clean, @"(?<![A-Za-z0-9_])var[ \t]+"))
            add_declaration_variable_list(clean, source, match.Index + match.Length, "local", add);

        foreach (Match match in Regex.Matches(clean, @"(?<![A-Za-z0-9_])globalvar[ \t]+"))
            add_declaration_variable_list(clean, source, match.Index + match.Length, "global", add);

        foreach (Match match in Regex.Matches(clean, @"(?m)^[ \t]*static[ \t]+"))
        {
            int start = match.Index + match.Length;
            int probe = start;
            while (probe < clean.Length && char.IsWhiteSpace(clean[probe]) && clean[probe] != '\r' && clean[probe] != '\n')
                probe++;
            var nameMatch = Regex.Match(clean.Substring(probe, Math.Min(256, clean.Length - probe)), @"^([A-Za-z_][A-Za-z0-9_]*)");
            if (!nameMatch.Success)
                continue;
            int nameOffset = probe + nameMatch.Groups[1].Index;
            int afterName = probe + nameMatch.Length;
            int q = afterName;
            while (q < clean.Length && (clean[q] == ' ' || clean[q] == '\t'))
                q++;
            bool isFunction = q < clean.Length && clean[q] == '=' && Regex.IsMatch(clean.Substring(q, Math.Min(128, clean.Length - q)), @"^=[ \t]*function\b");
            if (!isFunction)
                add("static", nameMatch.Groups[1].Value, nameOffset);
        }

        result = result.OrderBy(x => x.Offset).ThenBy(x => x.Kind, StringComparer.Ordinal).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        apply_constructor_declaration_context(clean, result);
        return result;
    }

    private static void apply_constructor_declaration_context(string clean, List<DeclarationSymbol> declarations)
    {
        if (string.IsNullOrEmpty(clean) || declarations == null || declarations.Count == 0)
            return;
        var spans = new List<(string Name, int Open, int Close)>();
        foreach (var ctor in declarations.Where(x => x.Kind == "constructor"))
        {
            int openParen = clean.IndexOf('(', ctor.Offset);
            if (openParen < 0)
                continue;
            int closeParen = find_matching_paren(clean, openParen);
            if (closeParen < 0)
                continue;
            int openBrace = clean.IndexOf('{', closeParen + 1);
            if (openBrace < 0)
                continue;
            int closeBrace = find_matching_brace(clean, openBrace);
            if (closeBrace > openBrace)
                spans.Add((ctor.Name, openBrace, closeBrace));
        }
        foreach (var symbol in declarations)
        {
            var containing = spans
                .Where(x => symbol.Offset > x.Open && symbol.Offset < x.Close)
                .OrderByDescending(x => x.Open)
                .FirstOrDefault();
            if (!string.IsNullOrEmpty(containing.Name))
                symbol.Container = containing.Name;
        }
    }

    private static string get_source_line_at(string text, int offset)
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

    private static void add_declaration_variable_list(string clean, string source, int start, string kind, Action<string, string, int> add)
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

    public static string strip_strings_and_comments(string text) =>
        GmlLexicalText.MaskCommentsAndStrings(text, true);

    public static int find_matching_paren(string text, int open) =>
        GmlLexicalText.FindMatchingDelimiter(text, open, '(', ')');

    public static List<string> split_top_level_arguments(string text)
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

    public static string identifier_at(string text, int offset)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        if (offset >= text.Length)
            offset = text.Length - 1;
        if (offset < 0)
            return null;
        if (!is_identifier_char(text[offset]) && offset > 0 && is_identifier_char(text[offset - 1]))
            offset--;
        if (!is_identifier_char(text[offset]))
            return null;
        int start = offset, end = offset + 1;
        while (start > 0 && is_identifier_char(text[start - 1]))
            start--;
        while (end < text.Length && is_identifier_char(text[end]))
            end++;
        return text.Substring(start, end - start);
    }

    private static bool is_identifier_char(char c) => char.IsLetterOrDigit(c) || c == '_';


    private static void get_feather_line_column(string source, int offset, out int line, out int column)
    {
        line = 1;
        column = 1;
        if (string.IsNullOrEmpty(source))
            return;

        offset = Math.Max(0, Math.Min(offset, source.Length));
        int lineStart = 0;
        for (int i = 0; i < offset; i++)
        {
            if (source[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }
        column = offset - lineStart + 1;
    }
    private static bool try_extract_function_signature(string source, string identifier, out string signature, out int minArgs, out int maxArgs)
    {
        return try_extract_function_signature(source, strip_strings_and_comments(source), identifier, out signature, out minArgs, out maxArgs);
    }

    public static bool try_extract_function_signature(string source, string clean, string identifier, out string signature, out int minArgs, out int maxArgs)
    {
        signature = null;
        minArgs = maxArgs = -1;
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(clean) || string.IsNullOrEmpty(identifier))
            return false;

        var match = Regex.Match(clean, @"\bfunction\s+" + Regex.Escape(identifier) + @"\s*\(");
        if (!match.Success)
            return false;
        int open = clean.IndexOf('(', match.Index + match.Length - 1);
        if (open < 0)
            return false;
        int close = find_matching_paren(clean, open);
        if (close < 0)
            return false;

        string argText = source.Substring(open + 1, close - open - 1).Trim();
        var args = string.IsNullOrWhiteSpace(argText) ? new List<string>() : split_top_level_arguments(argText);
        maxArgs = args.Count;
        minArgs = args.Count(x => !contains_top_level_assignment(x));
        int bodyStart = close + 1;
        while (bodyStart < clean.Length && char.IsWhiteSpace(clean[bodyStart]))
            bodyStart++;
        if (bodyStart < clean.Length && clean[bodyStart] == '{')
        {
            int bodyEnd = find_matching_brace(clean, bodyStart);
            if (bodyEnd > bodyStart)
            {
                string body = clean.Substring(bodyStart + 1, bodyEnd - bodyStart - 1);
                if (Regex.IsMatch(body, @"\bargument(?:_count|\s*\[)"))
                    maxArgs = int.MaxValue;
            }
        }
        signature = identifier + "(" + argText + ")";
        return true;
    }

    private static bool contains_top_level_assignment(string text)
    {
        int paren = 0, bracket = 0, brace = 0;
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
            else if (c == '=' && paren == 0 && bracket == 0 && brace == 0)
            {
                char prev = i > 0 ? text[i - 1] : '\0';
                char next = i + 1 < text.Length ? text[i + 1] : '\0';
                if (prev != '=' && prev != '!' && prev != '<' && prev != '>' && next != '=')
                    return true;
            }
        }
        return false;
    }

    private static int find_matching_brace(string text, int open) =>
        GmlLexicalText.FindMatchingDelimiter(text, open, '{', '}');

    private static string normalize_function_metadata_name(string name)
    {
        const string prefix = "gml_Script_";
        return name.StartsWith(prefix, StringComparison.Ordinal) ? name.Substring(prefix.Length) : name;
    }




}
