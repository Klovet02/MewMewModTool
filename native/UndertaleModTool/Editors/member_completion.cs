using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using static UndertaleModTool.FeatherInstanceInference;
using static UndertaleModTool.FeatherObjectMembers;

namespace UndertaleModTool;

internal static class FeatherMemberCompletion
{
    internal sealed class AutocompleteCandidate
    {
        public string Name;
        public string Category;
        public string Detail;
        public FeatherSnippets.MewMewSnippetDefinition Snippet;
    }

    internal static bool get_ctx(string source, int caret, out string expression, out string prefix)
    {
        expression = null;
        prefix = null;
        if (source == null)
            return false;
        caret = Math.Max(0, Math.Min(caret, source.Length));
        int prefixStart = caret;
        while (prefixStart > 0 && is_identifier_char(source[prefixStart - 1]))
            prefixStart--;
        if (prefixStart <= 0 || source[prefixStart - 1] != '.')
            return false;
        int dot = prefixStart - 1;
        int expressionEnd = dot;
        int expressionStart = expressionEnd;
        while (expressionStart > 0 && is_identifier_char(source[expressionStart - 1]))
            expressionStart--;
        if (expressionStart >= expressionEnd)
            return false;
        string candidate = source.Substring(expressionStart, expressionEnd - expressionStart);
        if (candidate.Length == 0 || !(char.IsLetter(candidate[0]) || candidate[0] == '_'))
            return false;
        expression = candidate;
        prefix = source.Substring(prefixStart, caret - prefixStart);
        return true;
    }

    private static bool is_identifier_char(char c) => char.IsLetterOrDigit(c) || c == '_';

    internal static List<string> find_objects(FeatherResourceCache cache, UndertaleData data, string codeName,
        string source, int caret, string expression, Dictionary<string, InstanceInference> inference)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (source == null || string.IsNullOrWhiteSpace(expression) || data == null)
            return result.ToList();
        cache.init(data);
        string owner = cache.find_owner(data, codeName);
        if (expression == "self" || expression == "id")
        {
            if (find_with_objs(cache, data, codeName, source, caret, inference, out var withObjects))
                return withObjects;
            if (!string.IsNullOrEmpty(owner))
                result.Add(owner);
            return result.ToList();
        }
        if (cache.ResourceTypeCache.TryGetValue(expression, out string assetType) && assetType == "Asset.GMObject")
        {
            result.Add(expression);
            return result.ToList();
        }
        if (expression == "other")
        {
            if (find_other_obj(cache, data, codeName, source, inference, caret, out string otherObject) && !string.IsNullOrEmpty(otherObject))
                result.Add(otherObject);
            return result.ToList();
        }
        if (inference.TryGetValue(expression, out var info))
            foreach (string objectName in info.Objects)
                if (!string.IsNullOrEmpty(objectName))
                    result.Add(objectName);
        return result.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static bool find_with_objs(FeatherResourceCache cache, UndertaleData data, string codeName,
        string source, int caret, Dictionary<string, InstanceInference> inference, out List<string> objectNames)
    {
        objectNames = new List<string>();
        if (source == null || data == null || caret < 6)
            return false;
        if (source.IndexOf("with", 0, Math.Min(source.Length, caret), StringComparison.Ordinal) < 0)
            return false;
        List<string> targets = GmlWithAutocompleteScope.find_targets(NativeIdentifierScope.strip_strings_and_comments(source), caret);
        if (targets.Count == 0)
            return false;
        cache.init(data);
        string owner = cache.find_owner(data, codeName);
        string find_target(int index)
        {
            if (index < 0)
                return owner;
            string target = targets[index];
            if (target == "self" || target == "id")
                return find_target(index - 1);
            if (target == "other")
                return find_target(index - 2);
            if (cache.ResourceTypeCache.TryGetValue(target, out string type) && type == "Asset.GMObject")
                return target;
            return find_static_obj(cache, target, inference);
        }
        string resolved = find_target(targets.Count - 1);
        if (!string.IsNullOrEmpty(resolved))
            objectNames.Add(resolved);
        return true;
    }

    internal static string script_name(UndertaleCode code)
    {
        if (code == null)
            return null;
        while (code.ParentEntry != null)
            code = code.ParentEntry;
        string name = code.Name?.Content;
        if (name == null || !(name.StartsWith("gml_GlobalScript_", StringComparison.Ordinal) ||
            name.StartsWith("gml_Script_", StringComparison.Ordinal)))
            return null;
        return GmlResourceNames.Display(name, true);
    }

    internal static List<AutocompleteCandidate> script_candidates(UndertaleData data, string script, string source)
    {
        if (data == null || string.IsNullOrEmpty(script) || string.IsNullOrEmpty(source))
            return new List<AutocompleteCandidate>();
        var members = new Dictionary<string, ObjectMemberCandidate>(StringComparer.Ordinal);
        collect_members(data.BuiltinList, source, script, "current script (unsaved)", false, members, script_scope: true);
        return members.Values.Select(member => new AutocompleteCandidate
        {
            Name = member.Name,
            Category = member.Category,
            Detail = member.Signature
        }).ToList();
    }

    internal static List<AutocompleteCandidate> make_candidates(FeatherResourceCache cache, UndertaleData data,
        IEnumerable<string> objectNames, string currentOwner, string liveSource,
        Func<UndertaleData, UndertaleCode, string> decompile,
        Func<int, UndertaleGameObject.Event, UndertaleData, string> event_label, int withCaret = -1) =>
        make_candidates_async(cache, data, objectNames, currentOwner, liveSource, decompile, event_label, null, withCaret).GetAwaiter().GetResult();

    internal static async Task<List<AutocompleteCandidate>> make_candidates_async(FeatherResourceCache cache, UndertaleData data,
        IEnumerable<string> objectNames, string currentOwner, string liveSource,
        Func<UndertaleData, UndertaleCode, string> decompile,
        Func<int, UndertaleGameObject.Event, UndertaleData, string> event_label, Func<Task<bool>> checkpoint, int withCaret = -1)
    {
        var result = new Dictionary<string, AutocompleteCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (string objectName in objectNames ?? Array.Empty<string>())
        {
            if (checkpoint != null && !await checkpoint())
                return null;
            var members = await cache.Members.get_members_async(cache, data, objectName, decompile, event_label, checkpoint);
            if (members == null)
                return null;
            foreach (var member in members)
            {
                if (result.ContainsKey(member.Name))
                    continue;
                result[member.Name] = new AutocompleteCandidate
                {
                    Name = member.Name,
                    Category = member.Category,
                    Detail = member.Signature
                };
            }

            if (withCaret < 0 && !string.IsNullOrEmpty(liveSource) &&
                !string.IsNullOrEmpty(currentOwner) &&
                string.Equals(currentOwner, objectName, StringComparison.Ordinal))
            {
                var live = new Dictionary<string, ObjectMemberCandidate>(StringComparer.Ordinal);
                collect_members(data.BuiltinList, liveSource, objectName,
                    "current event (unsaved)", false, live);
                foreach (var member in live.Values)
                {
                    result[member.Name] = new AutocompleteCandidate
                    {
                        Name = member.Name,
                        Category = member.Category,
                        Detail = member.Signature
                    };
                }
            }
        }
        if (withCaret >= 0 && !string.IsNullOrEmpty(liveSource))
        {
            var scoped = new Dictionary<string, ObjectMemberCandidate>(StringComparer.Ordinal);
            collect_members(data.BuiltinList, liveSource, currentOwner,
                "current event (unsaved)", false, scoped, withCaret);
            foreach (var member in scoped.Values)
                result[member.Name] = new AutocompleteCandidate
                {
                    Name = member.Name,
                    Category = member.Category,
                    Detail = member.Signature
                };
        }
        return result.Values.ToList();
    }

    internal static List<AutocompleteCandidate> scoped_candidates_for(IEnumerable<AutocompleteCandidate> candidates, bool withScope)
    {
        return withScope ? candidates.ToList() : candidates.Where(candidate => candidate.Category == "Member.Variable").ToList();
    }

    internal static List<AutocompleteCandidate> enum_candidates(IEnumerable<string> members, string expression, string prefix, FeatherCompletionRanking ranking)
    {
        return members
            .Where(name => string.IsNullOrEmpty(prefix) || name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(name => new AutocompleteCandidate { Name = name, Category = "Enum.Member", Detail = expression })
            .OrderByDescending(candidate => ranking.rank(candidate.Name, candidate.Category, prefix))
            .ThenBy(candidate => candidate.Name, StringComparer.OrdinalIgnoreCase)
            .Take(96).ToList();
    }

    internal static List<AutocompleteCandidate> filter(IEnumerable<AutocompleteCandidate> allCandidates, string currentPrefix, FeatherCompletionRanking ranking)
    {
        return allCandidates
            .Where(x => string.IsNullOrEmpty(currentPrefix) ||
                (x.Name.StartsWith(currentPrefix, StringComparison.OrdinalIgnoreCase) &&
                 !x.Name.Equals(currentPrefix, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => ranking.rank(x.Name, x.Category, currentPrefix))
            .ThenBy(x => x.Name.Length)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Take(96)
            .ToList();
    }
}

internal sealed class FeatherCompletionRanking
{
    private readonly Dictionary<string, long> recent = new(StringComparer.OrdinalIgnoreCase);
    private long sequence;

    private static string use_key(string name, string category) => (category ?? string.Empty) + "\0" + (name ?? string.Empty);

    internal void remember(string name, string category)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        long current_sequence = ++sequence;
        recent[use_key(name, category)] = current_sequence;
        if (recent.Count <= 160)
            return;

        long cutoff = current_sequence - 128;
        foreach (string key in recent.Where(x => x.Value < cutoff).Select(x => x.Key).ToList())
            recent.Remove(key);
    }

    internal static int base_rank(string category)
    {
        return category switch
        {
            "Local" => 1000,
            "BuiltIn.Variable" => 820,
            "Enum" => 790,
            "Enum.Member" => 790,
            "Macro" => 785,
            "Constant" => 780,
            "Function" or "Asset.GMScript" => 740,
            "Snippet" => 720,
            "Keyword" => 650,
            "Member.Method" => 900,
            "Member.Variable" or "Global variable" => 880,
            "Member.Builtin" => 700,
            _ => 500
        };
    }

    internal int rank(string name, string category, string prefix, bool snippet = false)
    {
        int rank = base_rank(category);
        name ??= string.Empty;
        prefix ??= string.Empty;

        if (prefix.Length > 0)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
                rank += 120;
            else if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                rank += 90;
            rank += Math.Max(0, 30 - Math.Max(0, name.Length - prefix.Length));
        }

        if (snippet && name.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            rank += 180;

        if (recent.TryGetValue(use_key(name, category), out long last))
        {
            long age = Math.Max(0, sequence - last);
            rank += (int)Math.Max(0, 220 - Math.Min(220, age * 12));
        }

        return rank;
    }

}
