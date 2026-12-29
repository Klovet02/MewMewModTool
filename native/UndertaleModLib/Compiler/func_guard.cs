using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib.Models;

namespace UndertaleModLib.Compiler;

public static class GlobalFunctionCreationGuard
{
    public static List<(string Name, int Offset)> declarations(string source, bool topLevelOnly = false)
    {
        var result = new List<(string Name, int Offset)>();
        if (string.IsNullOrEmpty(source))
            return result;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int depth = 0;
        int cursor = 0;
        foreach (Match match in Regex.Matches(clean, @"(?<![A-Za-z0-9_])function\s+([A-Za-z_][A-Za-z0-9_]*)\s*\("))
        {
            if (topLevelOnly)
            {
                for (; cursor < match.Index; cursor++)
                {
                    if (clean[cursor] == '{')
                        depth++;
                    else if (clean[cursor] == '}')
                        depth = Math.Max(0, depth - 1);
                }
                if (depth != 0)
                    continue;
            }
            string name = match.Groups[1].Value;
            if (seen.Add(name))
                result.Add((name, match.Groups[1].Index));
        }
        return result.OrderBy(x => x.Offset).ToList();
    }

    public static string[] top_level_names(string source)
    {
        return declarations(source, topLevelOnly: true)
            .Select(match => match.Name)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string[] unregistered(
        UndertaleData data, UndertaleCode code, IEnumerable<string> expected)
    {
        if (data == null || code == null || !data.IsVersionAtLeast(2, 3) ||
            !(code.Name?.Content?.StartsWith("gml_GlobalScript_", StringComparison.Ordinal) == true))
            return Array.Empty<string>();
        return (expected ?? Array.Empty<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(name => !string.IsNullOrWhiteSpace(name) &&
                (data.GlobalFunctions?.FunctionNameExists(name) != true ||
                 data.Functions?.Any(function => string.Equals(
                     function?.Name?.Content, "gml_Script_" + name, StringComparison.Ordinal)) != true))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static HashSet<string> existing(UndertaleData data)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (data == null)
            return result;
        try
        {
            if (data.Functions != null)
            {
                foreach (var function in data.Functions)
                {
                    string name = function?.Name?.Content;
                    if (!string.IsNullOrWhiteSpace(name))
                        result.Add(normalize(name));
                }
            }
        }
        catch
        {
        }
        try
        {
            if (!data.IsVersionAtLeast(2, 3) && data.Scripts != null)
            {
                foreach (var script in data.Scripts)
                {
                    string name = script?.Name?.Content;
                    if (!string.IsNullOrWhiteSpace(name))
                        result.Add(normalize(name));
                }
            }
        }
        catch
        {
        }
        return result;
    }

    private static string normalize(string name)
    {
        const string prefix = "gml_Script_";
        return name.StartsWith(prefix, StringComparison.Ordinal) ? name.Substring(prefix.Length) : name;
    }

    public static bool applies(UndertaleData data, UndertaleCode code)
    {
        if (data == null || code == null || code.ParentEntry != null || string.IsNullOrWhiteSpace(code.Name?.Content))
            return false;
        return data.IsVersionAtLeast(2, 3)
            ? code.Name.Content.StartsWith("gml_GlobalScript_", StringComparison.Ordinal)
            : code.Name.Content.StartsWith("gml_Script", StringComparison.Ordinal) &&
                data.Scripts?.Any(script => ReferenceEquals(script?.Code, code)) == true;
    }

    public static bool has_init(UndertaleData data, UndertaleCode code) =>
        data.GlobalInitScripts?.Any(init => ReferenceEquals(init?.Code, code)) == true;
}
