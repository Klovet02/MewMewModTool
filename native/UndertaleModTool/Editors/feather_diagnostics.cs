using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using DeclarationSymbol = UndertaleModLib.Compiler.NativeIdentifierScope.DeclarationSymbol;

namespace UndertaleModTool;

internal sealed class FeatherDiagnostic
{
    public string Severity { get; set; }
    public ImageSource SeverityIcon => asset_browser_ui.GetGameMakerUiIcon(Severity switch
    {
        "Error" => "LintError",
        "Warning" => "LintWarn",
        "Suggestion" => "LintSuggestion",
        _ => null
    });
    public string Code { get; set; }
    public string Message { get; set; }
    public string Resource { get; set; }
    public string ResourceDisplay => GmlResourceNames.Display(Resource, Settings.Instance.HideGmlPrefixes);
    public int Line { get; set; }
    public int Column { get; set; }
    public int Offset { get; set; }
    public string Location => Line + ":" + Column;
    public string Display => Severity + "  " + Code + "  " + Message + "   (" + Location + ")";
}

internal static class FeatherDiagnostics
{
    internal const string AbandonedParameterCode = "MMF2103";
    internal const string BareFunctionCode = "MMF2104";
    internal const string unclosed_ini_code = "MMF2105";
    private sealed class FeatherDiagnosticBatch : List<FeatherDiagnostic>
    {
        internal readonly FeatherLinePositionIndex Positions;
        internal FeatherDiagnosticBatch(string source) => Positions = new FeatherLinePositionIndex(source);
    }

    private static List<FeatherDiagnostic> FinalizeFeatherBatch(FeatherDiagnosticBatch result)
    {
        return result.GroupBy(x => (x.Code, x.Offset, x.Message))
            .Select(x => x.First())
            .OrderBy(x => x.Line)
            .ThenBy(x => x.Column)
            .ThenBy(x => x.Code, StringComparer.Ordinal)
            .ToList();
    }

    internal static List<FeatherDiagnostic> analyze(string source, UndertaleData data, string resource, string previousSource = null)
    {
        var batch = new FeatherDiagnosticBatch(source);
        foreach (bool _ in analyze_stages(source, data, resource, batch, previousSource))
        {
        }
        return FinalizeFeatherBatch(batch);
    }

    internal static int settings_mask()
    {
        int mask = 0;
        if (Settings.Instance.feather_diag_syntax)
            mask |= 1 << 0;
        if (Settings.Instance.feather_diag_unknown_vars)
            mask |= 1 << 1;
        if (Settings.Instance.feather_diag_shadowing)
            mask |= 1 << 2;
        if (Settings.Instance.feather_diag_unused_locals)
            mask |= 1 << 3;
        if (Settings.Instance.feather_diag_overwritten)
            mask |= 1 << 4;
        if (Settings.Instance.feather_diag_types)
            mask |= 1 << 5;
        if (Settings.Instance.feather_diag_instances)
            mask |= 1 << 6;
        return mask;
    }

    internal static async Task<List<FeatherDiagnostic>> analyze_async(string source, UndertaleData data, string resource,
        CancellationToken cancellation, Func<bool> isCurrent, string previousSource = null)
    {
        var batch = new FeatherDiagnosticBatch(source);
        await FeatherDiagnosticStages.run(analyze_stages(source, data, resource, batch, previousSource), cancellation, isCurrent,
            async () => await Dispatcher.Yield(DispatcherPriority.Background));
        return FinalizeFeatherBatch(batch);
    }

    private static IEnumerable<bool> analyze_stages(string source, UndertaleData data, string resource, FeatherDiagnosticBatch result, string previousSource)
    {
        if (string.IsNullOrEmpty(source) || data == null)
            yield break;

        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        var localDeclarations = NativeIdentifierScope.collect_gml_declarations(source)
            .Where(x => x.Kind == "local").ToList();
        var identifierCounts = count_feather_idents(clean);
        var resources = new HashSet<string>(StringComparer.Ordinal);
        foreach (IEnumerable collection in new IEnumerable[] { data.GameObjects, data.Sprites, data.Sounds,
            data.Rooms, data.Shaders, data.Scripts, data.Fonts, data.Paths, data.Timelines, data.Sequences, data.AnimationCurves })
            if (collection != null)
                foreach (var named in collection.Cast<object>().OfType<UndertaleNamedResource>())
                    if (!string.IsNullOrEmpty(named.Name?.Content))
                        resources.Add(named.Name.Content);
        var builtin_variables = new Dictionary<string, VariableInfo>(StringComparer.Ordinal);
        if (data.BuiltinList != null)
            foreach (var collection in new[] { data.BuiltinList.GlobalVars, data.BuiltinList.GlobalArrayVars,
                data.BuiltinList.InstanceVars, data.BuiltinList.InstanceLimitedVars })
                if (collection != null)
                    foreach (var item in collection)
                        builtin_variables[item.Key] = item.Value;
        foreach (var match in GameMakerVersionCompatibility.find_incompatible(source, data))
            AddFeatherDiagnostic(result, source, resource, "Error", string.Empty, "THIS WILL BRICK THE DATA FILE", match.Offset);
        yield return true;

        foreach (var reference in Mewsrc.find_abandoned_parameter_references(previousSource, source))
            if (!resources.Contains(reference.Name) && !builtin_variables.ContainsKey(reference.Name) &&
                !NativeIdentifierScope.is_function(data, source, reference.Name))
                AddFeatherDiagnostic(result, source, resource, "Warning", AbandonedParameterCode,
                    $"The identifier '{reference.Name}' is no longer declared as a function parameter and will be treated as an instance variable.", reference.Offset);
        yield return true;

        var assignmentRegex = new Regex(@"(?m)(?<![A-Za-z0-9_\.])([A-Za-z_][A-Za-z0-9_]*)[ \t]*(\+\+|--|\?\?=|\+=|-=|\*=|/=|%=|&=|\|=|\^=|=(?!=|>))");
        foreach (Match match in assignmentRegex.Matches(clean))
        {
            string identifier = match.Groups[1].Value;
            int offset = match.Groups[1].Index;

            if (builtin_variables.TryGetValue(identifier, out var builtin) && !builtin.CanSet)
            {
                AddFeatherDiagnostic(result, source, resource, "Error", "GM1008",
                    $"The variable '{identifier}' is readonly and cannot be assigned to.", offset);
                continue;
            }

            if (resources.Contains(identifier))
            {
                AddFeatherDiagnostic(result, source, resource, "Error", "GM1031",
                    $"The name '{identifier}' is an asset or constant and cannot be assigned to.", offset);
            }
        }

        foreach (Match match in Regex.Matches(clean, @"(?:/|%)=?[ \t]*0(?:\.0+)?(?![0-9A-Za-z_\.])"))
        {
            AddFeatherDiagnostic(result, source, resource, "Error", "GM1015",
                "Cannot divide or modulo expression by 0.", match.Index);
        }

        foreach (Match match in Regex.Matches(clean, @";[ \t]*;"))
        {
            AddFeatherDiagnostic(result, source, resource, "Warning", "GM1033",
                "Possibly unintended or misplaced semicolon.", match.Index + match.Value.LastIndexOf(';'));
        }

        foreach (Match match in Regex.Matches(clean, @"(?m)^[ \t]*#macro\b[^\r\n]*;[ \t]*\r?$"))
        {
            int semicolon = match.Index + match.Value.LastIndexOf(';');
            AddFeatherDiagnostic(result, source, resource, "Warning", "GM1051",
                "Macro expressions should not be terminated with a ';' semicolon.", semicolon);
        }

        yield return true;

        if (Settings.Instance.feather_diag_syntax)
            AddFeatherSyntaxDiagnostics(result, source, resource);
        yield return true;
        if (Settings.Instance.feather_diag_unknown_vars)
        {
            var cache = UndertaleCodeEditor.diagnostic_cache(data);
            var inference = UndertaleCodeEditor.diagnostic_inference(data, resource, source);
            FeatherMemberDiagnostics.unknown_members(source, clean, resource, data, cache, inference,
                name => UndertaleCodeEditor.diagnostic_members(data, name),
                (message, offset) => AddFeatherDiagnostic(result, source, resource, "Warning", "MMF2002", message, offset));
        }
        yield return true;
        if (Settings.Instance.feather_diag_shadowing)
            FeatherMemberDiagnostics.shadowing(source, clean, resource, data, UndertaleCodeEditor.diagnostic_cache(data), localDeclarations,
                name => UndertaleCodeEditor.diagnostic_members(data, name),
                (message, offset) => AddFeatherDiagnostic(result, source, resource, "Warning", "MMF2003", message, offset));
        yield return true;
        if (Settings.Instance.feather_diag_unused_locals)
            AddFeatherUnusedLocalDiagnostics(result, source, resource, localDeclarations, identifierCounts);
        yield return true;
        if (Settings.Instance.feather_diag_overwritten)
            add_dead_assigns(result, source, clean, resource, localDeclarations);
        yield return true;

        if (Settings.Instance.feather_diag_types)
            FeatherAssignmentDiagnostics.type_conflicts(source, clean, localDeclarations,
                (message, offset) => AddFeatherDiagnostic(result, source, resource, "Warning", "MMF2101", message, offset));
        yield return true;
        if (Settings.Instance.feather_diag_instances)
        {
            var inference = UndertaleCodeEditor.diagnostic_inference(data, resource, source);
            FeatherAssignmentDiagnostics.invalid_instances(source, clean, inference,
                (message, offset) => AddFeatherDiagnostic(result, source, resource, "Warning", "MMF2102", message, offset));
        }
        yield return true;

        add_unreachable_hints(result, source, clean, resource);
        yield return true;

        var bareSeen = new HashSet<int>();
        void check_bare_function(string identifier, int nameOffset)
        {
            if (!bareSeen.Add(nameOffset) || localDeclarations.Any(d => string.Equals(d.Name, identifier, StringComparison.Ordinal)))
                return;
            if (data.Scripts?.ByName(identifier) == null &&
                !(data.GlobalFunctions?.TryGetFunction(identifier, out _) == true))
                return;
            AddFeatherDiagnostic(result, source, resource, "Warning", BareFunctionCode,
                $"Function '{identifier}' is referenced without ()", nameOffset);
        }
        foreach (Match match in Regex.Matches(clean, @"(?m)^[ \t]*([A-Za-z_][A-Za-z0-9_]*)[ \t]*(?:;|$)"))
            check_bare_function(match.Groups[1].Value, match.Groups[1].Index);
        foreach (Match match in Regex.Matches(clean, @"(?:\b(?:if|else|while|until|with|and|or|xor|not)\b|&&|\|\||!)[ \t]*\(?[ \t]*([A-Za-z_][A-Za-z0-9_]*)\b(?![ \t]*\()"))
        {
            string identifier = match.Groups[1].Value;
            int nameOffset = match.Groups[1].Index;
            int before = nameOffset - 1;
            while (before >= 0 && (clean[before] == ' ' || clean[before] == '\t'))
                before--;
            if (before >= 0 && clean[before] == '.')
                continue;
            int after = nameOffset + identifier.Length;
            while (after < clean.Length && (clean[after] == ' ' || clean[after] == '\t'))
                after++;
            if (after < clean.Length && (clean[after] == '.' || clean[after] == '[' || clean[after] == '='))
                continue;
            check_bare_function(identifier, nameOffset);
        }
        yield return true;

        var openInis = new List<int>();
        foreach (Match match in Regex.Matches(clean, @"\b(ini_open|ini_close)[ \t]*\("))
        {
            int offset = match.Groups[1].Index;
            int before = offset - 1;
            while (before >= 0 && char.IsWhiteSpace(clean[before]))
                before--;
            if (before >= 0 && clean[before] == '.')
                continue;
            if (match.Groups[1].Value == "ini_open")
                openInis.Add(offset);
            else if (openInis.Count > 0)
                openInis.RemoveAt(openInis.Count - 1);
        }
        foreach (int offset in openInis)
            AddFeatherDiagnostic(result, source, resource, "Warning", unclosed_ini_code,
                "ini_open() is called without a matching ini_close().", offset);
        yield return true;

        var resolvedArities = new Dictionary<string, (bool Found, int Min, int Max)>(
            StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(clean, @"\b([A-Za-z_][A-Za-z0-9_]*)[ \t]*\("))
        {
            string functionName = match.Groups[1].Value;
            int nameOffset = match.Groups[1].Index;
            int previous = nameOffset - 1;
            while (previous >= 0 && char.IsWhiteSpace(clean[previous]))
                previous--;
            if (previous >= 0 && clean[previous] == '.')
                continue;

            int open = clean.IndexOf('(', match.Index + match.Length - 1);
            if (open < 0)
                continue;
            int closeParen = NativeIdentifierScope.find_matching_paren(clean, open);
            if (closeParen < 0)
                continue;

            if (!resolvedArities.TryGetValue(functionName, out var resolved))
            {
                bool found = UndertaleCodeEditor.find_feather_arity(source, clean, data, functionName,
                    out int resolvedMin, out int resolvedMax);
                resolved = (found, resolvedMin, resolvedMax);
                resolvedArities[functionName] = resolved;
            }
            if (!resolved.Found)
                continue;
            int minArgs = resolved.Min;
            int maxArgs = resolved.Max;

            string argumentText = source.Substring(open + 1, closeParen - open - 1);
            int provided = string.IsNullOrWhiteSpace(argumentText) ? 0 : NativeIdentifierScope.split_top_level_arguments(argumentText).Count;

            if (maxArgs >= 0 && provided > maxArgs)
            {
                AddFeatherDiagnostic(result, source, resource, "Error", "GM1019",
                    $"The function '{functionName}' takes no more than {maxArgs} argument{(maxArgs == 1 ? "" : "s")} but {provided} are provided.", nameOffset);
            }
            else if (minArgs >= 0 && provided < minArgs)
            {
                string message = provided == 0
                    ? "Argument must be provided."
                    : $"The function '{functionName}' takes no less than {minArgs} argument{(minArgs == 1 ? "" : "s")} but {provided} are provided.";
                string code = provided == 0 ? "GM1005" : "GM1020";
                AddFeatherDiagnostic(result, source, resource, "Error", code, message, nameOffset);
            }
        }

        yield return true;
    }

    private static void AddFeatherSyntaxDiagnostics(List<FeatherDiagnostic> result, string source, string resource)
    {
        FeatherSyntaxDiagnostics.analyze(source,
            (code, message, offset) => AddFeatherDiagnostic(result, source, resource, "Error", code, message, offset));
    }

    private static Dictionary<string, int> count_feather_idents(string clean)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(clean))
            return counts;
        foreach (Match match in Regex.Matches(clean, @"\b[A-Za-z_][A-Za-z0-9_]*\b"))
        {
            string name = match.Value;
            counts[name] = counts.TryGetValue(name, out int count) ? count + 1 : 1;
        }
        return counts;
    }

    private static void AddFeatherUnusedLocalDiagnostics(List<FeatherDiagnostic> result, string source, string resource, IReadOnlyList<DeclarationSymbol> localDeclarations, IReadOnlyDictionary<string, int> identifierCounts)
    {
        foreach (var declaration in localDeclarations ?? Array.Empty<DeclarationSymbol>())
        {
            int count = identifierCounts != null &&
                identifierCounts.TryGetValue(declaration.Name, out int found)
                    ? found : 0;
            if (count <= 1)
                AddFeatherDiagnostic(result, source, resource, "Suggestion", "MMF2004", "Local '" + declaration.Name + "' is declared but never used.", declaration.Offset);
        }
    }

    private static void add_dead_assigns(List<FeatherDiagnostic> result, string source, string clean, string resource, IReadOnlyList<DeclarationSymbol> localDeclarations)
    {
        var locals = (localDeclarations ?? Array.Empty<DeclarationSymbol>()).ToList();
        var localCounts = locals
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);
        var writesByName = Regex.Matches(clean,
                @"(?<![A-Za-z0-9_\.])([A-Za-z_][A-Za-z0-9_]*)[ \t]*=(?!=)")
            .Cast<Match>()
            .Where(x => localCounts.ContainsKey(x.Groups[1].Value))
            .GroupBy(x => x.Groups[1].Value, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.Ordinal);

        foreach (var declaration in locals)
        {
            if (!localCounts.TryGetValue(declaration.Name, out int declarationCount) ||
                declarationCount != 1 ||
                !writesByName.TryGetValue(declaration.Name, out var writes))
                continue;

            string escaped = Regex.Escape(declaration.Name);
            for (int i = 0; i + 1 < writes.Count; i++)
            {
                int firstEnd = clean.IndexOf(';', writes[i].Index);
                if (firstEnd < 0 || firstEnd >= writes[i + 1].Index)
                    continue;
                string between = clean.Substring(firstEnd + 1, writes[i + 1].Index - firstEnd - 1);
                if (Regex.IsMatch(between, @"\b(if|else|switch|case|for|while|repeat|with|function|return|exit|break|continue)\b"))
                    continue;
                if (Regex.IsMatch(between, @"(?<![A-Za-z0-9_])" + escaped + @"(?![A-Za-z0-9_])"))
                    continue;
                AddFeatherDiagnostic(result, source, resource, "Suggestion", "MMF2005", "The value assigned to local '" + declaration.Name + "' is overwritten before it is read.", writes[i].Index);
            }
        }
    }

    private static void add_unreachable_hints(List<FeatherDiagnostic> result, string source, string clean, string resource)
    {
        if (string.IsNullOrEmpty(clean))
            return;

        int depth = 0;
        bool pending = false;
        int pendingDepth = -1;
        int lineStart = 0;
        for (int i = 0; i <= clean.Length; i++)
        {
            bool end = i == clean.Length || clean[i] == '\n';
            if (!end)
                continue;

            int lineEnd = i;
            string line = clean.Substring(lineStart, lineEnd - lineStart);
            string trimmed = line.Trim();
            int first = lineStart;
            while (first < lineEnd && char.IsWhiteSpace(clean[first]))
                first++;

            int depthAtStart = depth;
            for (int j = lineStart; j < lineEnd; j++)
            {
                if (clean[j] == '{')
                    depth++;
                else if (clean[j] == '}')
                    depth = Math.Max(0, depth - 1);
            }

            if (pending)
            {
                if (depthAtStart < pendingDepth)
                {
                    pending = false;
                }
                else if (trimmed.Length > 0 && !trimmed.StartsWith("}", StringComparison.Ordinal) && depthAtStart == pendingDepth)
                {
                    if (!trimmed.StartsWith("case ", StringComparison.Ordinal) &&
                        !trimmed.StartsWith("case\t", StringComparison.Ordinal) &&
                        !trimmed.StartsWith("default:", StringComparison.Ordinal))
                    {
                        AddFeatherDiagnostic(result, source, resource, "Suggestion", "GM2047",
                            "Unreachable code.", first);
                    }
                    pending = false;
                }
            }

            bool standaloneExit = Regex.IsMatch(trimmed, @"^exit\s*;\s*$", RegexOptions.CultureInvariant);
            bool standaloneReturn = Regex.IsMatch(trimmed, @"^return(?:\s+.+)?\s*;\s*$", RegexOptions.CultureInvariant);
            if ((standaloneExit || standaloneReturn) && depthAtStart > 0)
            {
                pending = true;
                pendingDepth = depthAtStart;
            }

            lineStart = i + 1;
        }
    }

    internal static int GetFeatherDiagnosticSpanLength(string source, int offset)
    {
        if (string.IsNullOrEmpty(source) || offset < 0 || offset >= source.Length)
            return 1;
        char c = source[offset];
        if (char.IsLetterOrDigit(c) || c == '_')
        {
            int end = offset + 1;
            while (end < source.Length && (char.IsLetterOrDigit(source[end]) || source[end] == '_'))
                end++;
            return Math.Max(1, end - offset);
        }
        return 1;
    }

    private static void AddFeatherDiagnostic(List<FeatherDiagnostic> result, string source, string resource,
        string severity, string code, string message, int offset)
    {
        int line, column;
        if (result is FeatherDiagnosticBatch batch)
            batch.Positions.GetLineColumn(offset, out line, out column);
        else
            GetFeatherLineColumn(source, offset, out line, out column);
        result.Add(new FeatherDiagnostic
        {
            Severity = severity,
            Code = code,
            Message = message,
            Resource = resource,
            Line = line,
            Column = column,
            Offset = offset
        });
    }

    private static void GetFeatherLineColumn(string source, int offset, out int line, out int column)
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
}
