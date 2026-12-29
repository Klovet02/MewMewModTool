using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using DeclarationSymbol = UndertaleModLib.Compiler.NativeIdentifierScope.DeclarationSymbol;
using InstanceInference = UndertaleModTool.FeatherInstanceInference.InstanceInference;
using ObjectMemberCandidate = UndertaleModTool.FeatherObjectMembers.ObjectMemberCandidate;

namespace UndertaleModTool;

internal static class FeatherMemberDiagnostics
{
    private static List<string> find_objects(string expression, string resource, UndertaleData data, FeatherResourceCache cache, Dictionary<string, InstanceInference> inference)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(expression) || data == null)
            return result.ToList();
        string owner = cache.find_owner(data, resource);
        if (expression == "self" || expression == "id")
        {
            if (!string.IsNullOrEmpty(owner))
                result.Add(owner);
            return result.ToList();
        }
        if (expression == "other" || expression == "global")
            return result.ToList();
        cache.init(data);
        if (cache.ResourceTypeCache.TryGetValue(expression, out string type) && type == "Asset.GMObject")
        {
            result.Add(expression);
            return result.ToList();
        }
        if (inference != null && inference.TryGetValue(expression, out var info))
            result.UnionWith(info.Objects);
        return result.ToList();
    }

    internal static void unknown_members(string source, string clean, string resource, UndertaleData data, FeatherResourceCache cache, Dictionary<string, InstanceInference> inference, Func<string, List<ObjectMemberCandidate>> get_members, Action<string, int> add)
    {
        string currentOwner = cache.find_owner(data, resource);
        var liveMembers = new Dictionary<string, ObjectMemberCandidate>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(currentOwner))
            FeatherObjectMembers.collect_members(data.BuiltinList, source, currentOwner, "current event (unsaved)", false, liveMembers);
        foreach (Match match in Regex.Matches(clean, @"\b([A-Za-z_][A-Za-z0-9_]*)[ \t]*\.[ \t]*([A-Za-z_][A-Za-z0-9_]*)"))
        {
            string expression = match.Groups[1].Value;
            string member = match.Groups[2].Value;
            var objects = find_objects(expression, resource, data, cache, inference);
            if (objects.Count == 0)
                continue;
            bool known = false;
            foreach (string objectName in objects)
            {
                if ((objectName.Equals(currentOwner, StringComparison.Ordinal) && liveMembers.ContainsKey(member)) ||
                    get_members(objectName).Any(x => x.Name.Equals(member, StringComparison.Ordinal)))
                {
                    known = true;
                    break;
                }
            }
            if (known)
                continue;
            string ownerText = objects.Count == 1 ? objects[0] : string.Join(" / ", objects.OrderBy(x => x, StringComparer.Ordinal));
            add("'" + member + "' is not a known variable of " + ownerText + ".", match.Groups[2].Index);
        }
    }

    private static IEnumerable<(string Name, int Offset)> parameters(string source, string clean)
    {
        foreach (Match function in Regex.Matches(clean, @"\bfunction(?:[ \t]+[A-Za-z_][A-Za-z0-9_]*)?[ \t]*\("))
        {
            int open = clean.IndexOf('(', function.Index);
            int close = open >= 0 ? NativeIdentifierScope.find_matching_paren(clean, open) : -1;
            if (open < 0 || close <= open)
                continue;
            string args = source.Substring(open + 1, close - open - 1);
            int cursor = open + 1;
            foreach (string part in NativeIdentifierScope.split_top_level_arguments(args))
            {
                Match name = Regex.Match(part ?? string.Empty, @"^[ \t]*([A-Za-z_][A-Za-z0-9_]*)");
                if (name.Success)
                {
                    int relative = args.IndexOf(part, Math.Max(0, cursor - (open + 1)), StringComparison.Ordinal);
                    if (relative < 0)
                        relative = Math.Max(0, cursor - (open + 1));
                    yield return (name.Groups[1].Value, open + 1 + relative + name.Groups[1].Index);
                    cursor = open + 1 + relative + part.Length + 1;
                }
            }
        }
    }

    internal static void shadowing(string source, string clean, string resource, UndertaleData data, FeatherResourceCache cache, IReadOnlyList<DeclarationSymbol> localDeclarations, Func<string, List<ObjectMemberCandidate>> get_members, Action<string, int> add)
    {
        string owner = cache.find_owner(data, resource);
        if (string.IsNullOrEmpty(owner))
            return;
        var members = new HashSet<string>(get_members(owner).Select(x => x.Name), StringComparer.Ordinal);
        foreach (var declaration in localDeclarations ?? Array.Empty<DeclarationSymbol>())
        {
            if (members.Contains(declaration.Name))
                add("Local '" + declaration.Name + "' shadows an instance variable with the same name.", declaration.Offset);
        }
        foreach (var parameter in parameters(source, clean))
        {
            if (members.Contains(parameter.Name))
                add("Parameter '" + parameter.Name + "' shadows an instance variable with the same name.", parameter.Offset);
        }
    }

}
