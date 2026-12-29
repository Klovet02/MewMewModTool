using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DeclarationSymbol = UndertaleModLib.Compiler.NativeIdentifierScope.DeclarationSymbol;
using InstanceInference = UndertaleModTool.FeatherInstanceInference.InstanceInference;

namespace UndertaleModTool;

internal static class FeatherAssignmentDiagnostics
{
    private static string classify_value(string value)
    {
        string text = (value ?? string.Empty).Trim();
        if (Regex.IsMatch(text, @"^(true|false)$"))
            return "boolean";
        if (Regex.IsMatch(text, @"^-?(?:\d+(?:\.\d*)?|\.\d+)$"))
            return "number";
        if ((text.StartsWith("\"") && text.EndsWith("\"")) || (text.StartsWith("'") && text.EndsWith("'")))
            return "string";
        if (Regex.IsMatch(text, @"^(instance_create_depth|instance_create_layer|instance_create|i_cr)[ \t]*\("))
            return "instance";
        if (text == "noone")
            return "noone";
        return null;
    }

    internal static void type_conflicts(string source, string clean, IReadOnlyList<DeclarationSymbol> localDeclarations, Action<string, int> add)
    {
        var locals = new HashSet<string>(
            (localDeclarations ?? Array.Empty<DeclarationSymbol>()).Select(x => x.Name),
            StringComparer.Ordinal);
        var typesByName = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);

        foreach (Match match in Regex.Matches(clean,
            @"(?<![A-Za-z0-9_\.])([A-Za-z_][A-Za-z0-9_]*)[ \t]*=[ \t]*([^;\r\n]+)"))
        {
            string name = match.Groups[1].Value;
            if (!locals.Contains(name))
                continue;
            string rawValue = source.Substring(match.Groups[2].Index,
                match.Groups[2].Length);
            string type = classify_value(rawValue);
            if (type == null || type == "noone")
                continue;
            if (!typesByName.TryGetValue(name, out var types))
            {
                types = new Dictionary<string, int>(StringComparer.Ordinal);
                typesByName[name] = types;
            }
            if (!types.ContainsKey(type))
                types[type] = match.Index;
        }

        foreach (var declaration in localDeclarations ?? Array.Empty<DeclarationSymbol>())
        {
            if (!typesByName.TryGetValue(declaration.Name, out var types) ||
                types.Count <= 1)
                continue;
            int offset = types.Values.OrderBy(x => x).Skip(1).FirstOrDefault();
            add("Local '" + declaration.Name + "' is assigned incompatible concrete value types: " + string.Join(", ", types.Keys) + ".", offset);
        }
    }

    internal static void invalid_instances(string source, string clean, Dictionary<string, InstanceInference> inference, Action<string, int> add)
    {
        foreach (var pair in inference.Where(x => x.Value.Objects.Count > 0))
        {
            string name = pair.Key;
            string escaped = Regex.Escape(name);
            foreach (Match access in Regex.Matches(clean, @"(?<![A-Za-z0-9_])" + escaped + @"[ \t]*\.[ \t]*([A-Za-z_][A-Za-z0-9_]*)"))
            {
                string before = source.Substring(0, access.Index);
                MatchCollection nulls = Regex.Matches(before, @"(?<![A-Za-z0-9_\.])" + escaped + @"[ \t]*=[ \t]*noone\b");
                if (nulls.Count == 0)
                    continue;
                int lastNull = nulls[nulls.Count - 1].Index;
                string afterNull = before.Substring(lastNull);
                MatchCollection recreations = Regex.Matches(afterNull, @"(?<![A-Za-z0-9_\.])" + escaped + @"[ \t]*=[ \t]*(?:instance_create_depth|instance_create_layer|instance_create|i_cr)[ \t]*\(");
                if (recreations.Count == 0)
                    add("'" + name + "' may still be noone when this variable is accessed.", access.Index);
            }
        }
    }

}
