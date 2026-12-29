using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

internal static class DeltaruneSemanticNameIndex
{
    private static readonly Regex Cases = new(
        @"(?m)^(?<indent>[ \t]*)(?:case[ \t]+(?<id>[0-9]+)|default)[ \t]*:",
        RegexOptions.CultureInvariant);
    private static readonly Regex EnglishName = new(
        @"^\s*(?:stringset(?:loc|jp)?\s*\(\s*)?""(?<value>(?:\\.|[^""\\])*)""",
        RegexOptions.CultureInvariant);
    private static readonly Regex LightNames = new(
        @"(?m)^[ \t]*if[ \t]*\([ \t]*itemid[ \t]*==[ \t]*(?<id>[0-9]+)[ \t]*\)" +
        @"[ \t]*(?:\{[ \t]*)?\r?\n[ \t]*global\.litemname\[[^\]\r\n]+\][ \t]*=[ \t]*(?<value>[^\r\n;]+)",
        RegexOptions.CultureInvariant);
    private static readonly Regex EmptyLightName = new(
        @"(?m)^[ \t]*global\.litemname\[0\][ \t]*=[ \t]*(?<value>[^\r\n;]+)",
        RegexOptions.CultureInvariant);

    internal static Dictionary<int, string> CaseNames(string source, string nameVariable,
        IReadOnlyDictionary<int, string> knownFallbacks)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(nameVariable))
            return new Dictionary<int, string>();

        Match[] all = Cases.Matches(source).Cast<Match>().ToArray();
        Match[] actual = all.Where(m => m.Groups["id"].Success).ToArray();
        if (actual.Length == 0)
            return new Dictionary<int, string>();

        int indent = actual.Min(m => m.Groups["indent"].Length);
        Match[] blocks = all.Where(m => m.Groups["indent"].Length == indent).ToArray();
        var results = new Dictionary<int, string>();
        var assignment = new Regex(@"(?m)^(?<indent>[ \t]*)" +
            Regex.Escape(nameVariable) +
            @"[ \t]*=[ \t]*(?<value>[^\r\n;]+)", RegexOptions.CultureInvariant);

        for (int i = 0; i < blocks.Length; i++)
        {
            Match block = blocks[i];
            if (!block.Groups["id"].Success ||
                !int.TryParse(block.Groups["id"].Value, out int id))
                continue;
            int from = block.Index + block.Length;
            int to = i + 1 < blocks.Length ? blocks[i + 1].Index : source.Length;
            if (to < from)
                continue;
            Match value = assignment.Matches(source.Substring(from, to - from))
                .Cast<Match>()
                .OrderBy(m => m.Groups["indent"].Length)
                .ThenBy(m => m.Index)
                .FirstOrDefault();
            if (value != null && find_name(value.Groups["value"].Value, out string name))
                results[id] = name;
            else if (knownFallbacks != null &&
                     knownFallbacks.TryGetValue(id, out string known))
                results[id] = known;
        }
        return results;
    }

    internal static Dictionary<int, string> LightItemNames(string source,
        IReadOnlyDictionary<int, string> knownFallbacks)
    {
        var results = new Dictionary<int, string>();
        if (string.IsNullOrWhiteSpace(source))
            return results;

        Match empty = EmptyLightName.Match(source);
        if (empty.Success && find_name(empty.Groups["value"].Value, out string blank))
            results[0] = blank;

        foreach (Match match in LightNames.Matches(source))
        {
            if (!int.TryParse(match.Groups["id"].Value, out int id))
                continue;
            if (find_name(match.Groups["value"].Value, out string name))
                results[id] = name;
            else if (knownFallbacks != null &&
                     knownFallbacks.TryGetValue(id, out string known))
                results[id] = known;
        }
        return results;
    }

    internal static Dictionary<int, string> CharacterNames(string source,
        IReadOnlyDictionary<int, string> knownFallbacks)
    {
        var results = new Dictionary<int, string>();
        if (string.IsNullOrWhiteSpace(source))
            return results;

        var assignments = new Regex(
            @"(?m)^[ \t]*global\.charname[ \t]*\[[ \t]*(?<id>[0-9]+)[ \t]*\][ \t]*=[ \t]*(?<value>[^\r\n;]+)",
            RegexOptions.CultureInvariant);
        foreach (Match match in assignments.Matches(source))
        {
            if (!int.TryParse(match.Groups["id"].Value, out int id))
                continue;
            if (find_name(match.Groups["value"].Value, out string name))
                results[id] = name;
            else if (!results.ContainsKey(id) && knownFallbacks != null &&
                     knownFallbacks.TryGetValue(id, out string known))
                results[id] = known;
        }
        return results;
    }

    private static bool find_name(string expression, out string name)
    {
        name = null;
        Match match = EnglishName.Match(expression ?? string.Empty);
        if (!match.Success)
            return false;
        var value = new StringBuilder(match.Groups["value"].Length);
        string quoted = match.Groups["value"].Value;
        for (int i = 0; i < quoted.Length; i++)
        {
            char c = quoted[i];
            if (c == '\\' && i + 1 < quoted.Length &&
                (quoted[i + 1] == '"' || quoted[i + 1] == '\\'))
            {
                value.Append(quoted[++i]);
                continue;
            }
            value.Append(c);
        }
        name = value.ToString();
        return true;
    }
}
