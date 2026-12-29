using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using static UndertaleModTool.FeatherMemberCompletion;

namespace UndertaleModTool;

internal sealed class FeatherCompletionCache
{
    private readonly Dictionary<string, List<AutocompleteCandidate>> buckets = new(StringComparer.OrdinalIgnoreCase);
    private UndertaleData project;
    private long revision = -1;
    private int function_count;

    internal void clear()
    {
        project = null;
        revision = -1;
        buckets.Clear();
    }

    internal void init(FeatherResourceCache cache, UndertaleData data)
    {
        cache.init(data);
        if (data == null)
            return;
        cache.init_builtin_arities(data);
        cache.ProjectFunctions.init(cache, data);
        if (ReferenceEquals(project, data) && revision == data.compilation_revision &&
            function_count == cache.ProjectFunctions.GlobalFunctionNames.Count && buckets.Count > 0)
            return;
        project = data;
        revision = data.compilation_revision;
        function_count = cache.ProjectFunctions.GlobalFunctionNames.Count;
        buckets.Clear();
        var candidates = new Dictionary<string, AutocompleteCandidate>(StringComparer.OrdinalIgnoreCase);

        void add_candidate(string name, string category, string detail = null)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length < 2 ||
                GameMakerVersionCompatibility.is_incompatible(name, data))
                return;
            var candidate = new AutocompleteCandidate { Name = name, Category = category, Detail = detail };
            if (!candidates.TryGetValue(name, out var existing) ||
                FeatherCompletionRanking.base_rank(candidate.Category) > FeatherCompletionRanking.base_rank(existing.Category))
                candidates[name] = candidate;
        }

        foreach (var pair in cache.ResourceTypeCache)
            add_candidate(pair.Key, pair.Value);
        foreach (var fn in FeatherFunctionDocs.function_names())
            add_candidate(fn, "Function");
        foreach (var fn in cache.BuiltinFunctionArityCache.Keys)
            add_candidate(fn, "Function");
        foreach (var fn in cache.ProjectFunctions.GlobalFunctionNames)
            add_candidate(fn, "Function");

        foreach (var pair in FeatherObjectMembers.builtin_variables(data.BuiltinList))
        {
            if (pair.Key == "undefined")
            {
                add_candidate(pair.Key, "Constant", "GameMaker constant");
                continue;
            }
            string detail = pair.Value.IsGlobal ? "Built-in global variable" : "Built-in instance variable";
            if (!pair.Value.CanSet)
                detail += " (read-only)";
            add_candidate(pair.Key, "BuiltIn.Variable", detail);
        }

        if (data.BuiltinList?.Constants != null)
            foreach (string name in data.BuiltinList.Constants.Keys)
                add_candidate(name, "Constant", "GameMaker constant");

        foreach (string keyword in new[]
        {
            "break", "case", "catch", "constructor", "continue", "default", "delete", "do", "else",
            "enum", "exit", "finally", "for", "function", "if", "new", "repeat", "return", "static",
            "switch", "throw", "try", "until", "var", "while", "with"
        })
            add_candidate(keyword, "Keyword", "GML keyword");

        foreach (var candidate in candidates.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            string bucket = candidate.Name.Substring(0, 2).ToLowerInvariant();
            if (!buckets.TryGetValue(bucket, out var list))
            {
                list = new List<AutocompleteCandidate>();
                buckets[bucket] = list;
            }
            list.Add(candidate);
        }

        foreach (var snippet in FeatherSnippets.definitions())
        {
            if (snippet.Prefix.Length < 2)
                continue;
            string bucket = snippet.Prefix.Substring(0, 2).ToLowerInvariant();
            if (!buckets.TryGetValue(bucket, out var list))
            {
                list = new List<AutocompleteCandidate>();
                buckets[bucket] = list;
            }
            list.Add(new AutocompleteCandidate { Name = snippet.Prefix, Category = "Snippet", Snippet = snippet });
        }
    }

    internal List<AutocompleteCandidate> matches(FeatherResourceCache cache, UndertaleData data, string prefix, bool allowAll,
        FeatherCompletionRanking ranking, IEnumerable<AutocompleteCandidate> local = null,
        IEnumerable<AutocompleteCandidate> declared = null, IEnumerable<AutocompleteCandidate> scoped = null)
    {
        prefix ??= string.Empty;
        init(cache, data);
        IEnumerable<AutocompleteCandidate> candidates;
        if (prefix.Length >= 2)
        {
            string bucket = prefix.Substring(0, 2).ToLowerInvariant();
            candidates = buckets.TryGetValue(bucket, out var bucketCandidates)
                ? bucketCandidates
                : Array.Empty<AutocompleteCandidate>();
        }
        else
        {
            candidates = buckets.Values.SelectMany(x => x);
        }

        return candidates
            .Concat(local ?? Array.Empty<AutocompleteCandidate>())
            .Concat(declared ?? Array.Empty<AutocompleteCandidate>())
            .Concat(scoped ?? Array.Empty<AutocompleteCandidate>())
            .Where(x => prefix.Length == 0 || (x.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                (x.Snippet != null || !x.Name.Equals(prefix, StringComparison.OrdinalIgnoreCase))))
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(x => ranking.rank(x.Name, x.Category, prefix, x.Snippet != null))
                .ThenBy(x => x.Category, StringComparer.OrdinalIgnoreCase)
                .First())
            .OrderByDescending(x => ranking.rank(x.Name, x.Category, prefix, x.Snippet != null))
            .ThenBy(x => x.Name.Length)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Take(allowAll ? 96 : 72)
            .ToList();
    }
}
