using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Models;

internal static class NativeSearchReplace
{
    internal sealed record Rename(UndertaleNamedResource Entry, string From, string To);
    internal sealed record SourceChange(UndertaleCode Entry, string CodeName, string ReplacedSource, string OriginalSource);

    internal sealed class Plan
    {
        internal readonly UndertaleData Data;
        internal readonly UndertaleCode[] CodeRoots;
        internal readonly IReadOnlyList<Rename> CodeRenames;
        internal readonly IReadOnlyList<Rename> FunctionRenames;
        internal readonly IReadOnlyList<Rename> ScriptRenames;
        internal readonly string Query;
        internal readonly string Replacement;
        internal readonly bool CaseSensitive;
        internal readonly bool IsRegex;
        internal readonly bool Multiline;
        internal readonly IReadOnlyList<NativeBatchRenameRules.Pair>? BatchPairs;

        internal Plan(UndertaleData data, UndertaleCode[] roots, IReadOnlyList<Rename> codes,
            IReadOnlyList<Rename> functions, IReadOnlyList<Rename> scripts, string query,
            string replacement, bool case_sensitive, bool is_regex, bool multiline,
            IReadOnlyList<NativeBatchRenameRules.Pair>? batch_pairs = null)
        {
            Data = data;
            CodeRoots = roots;
            CodeRenames = codes;
            FunctionRenames = functions;
            ScriptRenames = scripts;
            Query = query;
            Replacement = replacement;
            CaseSensitive = case_sensitive;
            IsRegex = is_regex;
            Multiline = multiline;
            BatchPairs = batch_pairs;
        }

        internal int MetadataCount => CodeRenames.Count + FunctionRenames.Count + ScriptRenames.Count;
        internal Func<string, string> replacement() => BatchPairs != null
            ? NativeBatchRenameRules.replacement(BatchPairs)
            : NativeSearchSafety.replacement(Query, Replacement, CaseSensitive, IsRegex, Multiline);
    }

    private static UndertaleCode[] roots(UndertaleData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.IsYYC() || data.Code == null)
            throw new InvalidOperationException("Search & Replace cannot modify code in a YYC game.");
        var roots = data.Code.Where(code => code != null && code.ParentEntry == null).ToArray();
        if (roots.Any(code => string.IsNullOrEmpty(code.Name?.Content)) ||
            roots.Select(code => code.Name.Content).Distinct(StringComparer.Ordinal).Count() != roots.Length)
            throw new InvalidOperationException("The current object's code scope is ambiguous.");
        return roots;
    }

    internal static Plan preflight(UndertaleData data, string query, string replacement,
        bool case_sensitive, bool is_regex, bool multiline, string? name_filter = null,
        bool name_case_sensitive = false, bool name_regex = false, HashSet<UndertaleCode>? scope = null)
    {
        var selected = roots(data);
        if (string.IsNullOrEmpty(query))
            throw new ArgumentException("Search term cannot be empty.");
        if (scope != null)
        {
            if (!scope.IsSubsetOf(selected))
                throw new InvalidOperationException("Replacement would exceed the current object scope.");
            selected = selected.Where(scope.Contains).ToArray();
        }
        if (!string.IsNullOrEmpty(name_filter))
        {
            Regex? expression = name_regex ? new Regex(name_filter,
                name_case_sensitive ? RegexOptions.None : RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)) : null;
            var comparison = name_case_sensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            selected = selected.Where(code => expression != null ? expression.IsMatch(code.Name.Content)
                : code.Name.Content.Contains(name_filter, comparison)).ToArray();
        }
        _ = NativeSearchSafety.replacement(query, replacement, case_sensitive, is_regex, multiline);
        return new Plan(data, selected, Array.Empty<Rename>(), Array.Empty<Rename>(), Array.Empty<Rename>(),
            query, replacement ?? "", case_sensitive, is_regex, multiline);
    }

    internal static Plan preflight_batch(UndertaleData data, IReadOnlyList<NativeBatchRenameRules.Pair> requested)
    {
        var selected = roots(data);
        var pairs = NativeBatchRenameRules.validate(requested);
        if (data.Functions == null || data.Scripts == null)
            throw new InvalidOperationException(NativeFunctionDeclarationGuard.UnsafeRename);
        var old_names = pairs.Select(pair => "gml_Script_" + pair.Input).ToHashSet(StringComparer.Ordinal);
        var new_names = pairs.Select(pair => "gml_Script_" + pair.Output).ToHashSet(StringComparer.Ordinal);
        var names = data.Code.Cast<UndertaleNamedResource>().Concat(data.Functions).Concat(data.Scripts)
            .Where(entry => entry != null).Select(entry => entry.Name?.Content).ToHashSet(StringComparer.Ordinal);
        if (new_names.Any(name => !old_names.Contains(name) && names.Contains(name)))
            throw new InvalidOperationException(NativeFunctionDeclarationGuard.UnsafeRename);

        var codes = new List<Rename>();
        var functions = new List<Rename>();
        var scripts = new List<Rename>();
        foreach (var pair in pairs)
        {
            string before = "gml_Script_" + pair.Input;
            string after = "gml_Script_" + pair.Output;
            var code = data.Code.Where(entry => string.Equals(entry?.Name?.Content, before, StringComparison.Ordinal)).ToArray();
            var func = data.Functions.Where(entry => string.Equals(entry?.Name?.Content, before, StringComparison.Ordinal)).ToArray();
            var script = data.Scripts.Where(entry => string.Equals(entry?.Name?.Content, before, StringComparison.Ordinal)).ToArray();
            if (code.Length != 1 || func.Length != 1 || script.Length != 1 || !ReferenceEquals(script[0].Code, code[0]))
                throw new InvalidOperationException(NativeFunctionDeclarationGuard.UnsafeRename);
            codes.Add(new Rename(code[0], before, after));
            functions.Add(new Rename(func[0], before, after));
            scripts.Add(new Rename(script[0], before, after));
        }
        return new Plan(data, selected, codes, functions, scripts, "", "", true, false, false, pairs);
    }

    internal static void validate_sources(Plan plan, IReadOnlyList<SourceChange> changes)
    {
        var roots = new HashSet<UndertaleCode>(plan.CodeRoots, ReferenceEqualityComparer.Instance);
        var seen = new HashSet<UndertaleCode>(ReferenceEqualityComparer.Instance);
        foreach (var change in changes)
            if (!roots.Contains(change.Entry) || !seen.Add(change.Entry) || change.Entry.ParentEntry != null ||
                !string.Equals(change.Entry.Name?.Content, change.CodeName, StringComparison.Ordinal) ||
                change.OriginalSource == null || change.ReplacedSource == null)
                throw new InvalidOperationException("A planned replacement is not a root CODE entry.");
        var mappings = plan.BatchPairs?.ToDictionary(pair => pair.Input, pair => pair.Output, StringComparer.Ordinal)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        NativeFunctionDeclarationGuard.validate(changes.Select(change => (change.OriginalSource, change.ReplacedSource)),
            mappings, plan.BatchPairs != null);
    }

    internal sealed class MetadataStructure
    {
        private readonly UndertaleData data;
        private readonly UndertaleCode[] code;
        private readonly UndertaleFunction[] functions;
        private readonly UndertaleScript[] scripts;
        private readonly UndertaleCode?[] parents;
        private readonly UndertaleCode[][] children;
        private readonly UndertaleCode?[] script_code;
        private readonly int[] init_indices;

        internal MetadataStructure(UndertaleData data)
        {
            this.data = data;
            code = data.Code.ToArray();
            functions = data.Functions?.ToArray() ?? Array.Empty<UndertaleFunction>();
            scripts = data.Scripts?.ToArray() ?? Array.Empty<UndertaleScript>();
            parents = code.Select(entry => entry?.ParentEntry).ToArray();
            children = code.Select(entry => entry?.ChildEntries?.ToArray() ?? Array.Empty<UndertaleCode>()).ToArray();
            script_code = scripts.Select(entry => entry?.Code).ToArray();
            init_indices = capture_init_indices(data);
        }

        internal void verify(Plan plan)
        {
            const string failure = "A function resource was replaced during compilation. Do not save this .win.";
            if (!ReferenceEquals(data, plan.Data) || !same(code, data.Code) || !same(functions, data.Functions) ||
                !same(scripts, data.Scripts))
                throw new InvalidOperationException(failure);
            for (int i = 0; i < code.Length; i++)
                if (!ReferenceEquals(code[i]?.ParentEntry, parents[i]) || !same(children[i], code[i]?.ChildEntries))
                    throw new InvalidOperationException(failure);
            for (int i = 0; i < scripts.Length; i++)
                if (!ReferenceEquals(scripts[i]?.Code, script_code[i]))
                    throw new InvalidOperationException(failure);
            if (!capture_init_indices(data).SequenceEqual(init_indices))
                throw new InvalidOperationException(failure);
            foreach (var rename in plan.CodeRenames.Concat(plan.FunctionRenames).Concat(plan.ScriptRenames))
                if (!string.Equals(rename.Entry.Name?.Content, rename.To, StringComparison.Ordinal))
                    throw new InvalidOperationException(failure);
            foreach (var rename in plan.FunctionRenames)
            {
                var function = (UndertaleFunction)rename.Entry;
                int index = function.NameStringID;
                if (index < 0 || index >= data.Strings.Count || !ReferenceEquals(data.Strings[index], function.Name))
                    throw new InvalidOperationException(failure);
            }
        }

        private static bool same<T>(T[] before, IEnumerable<T>? after) where T : class =>
            before.SequenceEqual(after ?? Array.Empty<T>(), ReferenceEqualityComparer.Instance);
    }

    internal static int[] capture_init_indices(UndertaleData data)
    {
        if (data.GlobalInitScripts == null)
            return Array.Empty<int>();
        var indices = new Dictionary<UndertaleCode, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < data.Code.Count; i++)
            if (data.Code[i] != null && !indices.TryAdd(data.Code[i], i))
                throw new InvalidOperationException("A function resource was replaced during compilation. Do not save this .win.");
        return data.GlobalInitScripts.Select(init => init?.Code != null && indices.TryGetValue(init.Code, out int index)
            ? index : throw new InvalidOperationException("A function resource was replaced during compilation. Do not save this .win.")).ToArray();
    }
}
