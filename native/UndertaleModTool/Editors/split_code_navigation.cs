using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class SplitCodeNavigation
{
    internal sealed class CodeNavigationEntry
    {
        public string Kind { get; set; }
        public string Name { get; set; }
        public string Source { get; set; }
        public string SearchText { get; set; }
        public UndertaleCode Target { get; set; }
    }
    private static readonly string[] DeltaruneItemInfoScriptFamily =
    {
        "scr_armorinfo",
        "scr_weaponinfo",
        "scr_itemuse",
        "scr_iteminfo",
        "scr_keyiteminfo",
        "scr_litemuseb",
        "scr_litemdesc",
        "scr_spellcomment",
        "scr_spellinfo"
    };

    private static UndertaleScript find_script(UndertaleData data, UndertaleCode code)
    {
        if (data?.Scripts == null || code == null)
            return null;
        string codeName = code?.Name?.Content;
        return data.Scripts.FirstOrDefault(script =>
            script != null && script.Code != null &&
            (ReferenceEquals(script.Code, code) ||
             string.Equals(script.Code?.Name?.Content, codeName, StringComparison.Ordinal)));
    }

    internal static List<CodeNavigationEntry> function_family(UndertaleData data, UndertaleCode currentCode)
    {
        var relatedScripts = item_info_family(data, currentCode);
        if (relatedScripts.Count > 1)
            return relatedScripts;

        var result = new List<CodeNavigationEntry>();
        if (currentCode == null)
            return result;

        UndertaleCode root = currentCode.ParentEntry ?? currentCode;
        if (root?.ChildEntries == null || root.ChildEntries.Count == 0)
            return result;

        UndertaleScript script = find_script(data, root);
        string rootName = script?.Name?.Content ?? function_name(root);
        result.Add(new CodeNavigationEntry
        {
            Kind = "Script",
            Name = rootName,
            SearchText = ("script " + rootName + " " + root?.Name?.Content).ToLowerInvariant(),
            Target = root
        });

        foreach (UndertaleCode child in root.ChildEntries
                     .Where(child => child != null)
                     .OrderBy(child => child.Offset))
        {
            string childName = function_name(child);
            result.Add(new CodeNavigationEntry
            {
                Kind = "Function",
                Name = childName,
                SearchText = ("function " + childName + " " + child?.Name?.Content).ToLowerInvariant(),
                Target = child
            });
        }

        return result;
    }

    private static List<CodeNavigationEntry> item_info_family(UndertaleData data, UndertaleCode currentCode)
    {
        var result = new List<CodeNavigationEntry>();
        if (data?.Scripts == null || currentCode == null || currentCode.ParentEntry != null)
            return result;

        UndertaleScript currentScript = find_script(data, currentCode);
        string currentName = currentScript?.Name?.Content;
        if (string.IsNullOrEmpty(currentName) ||
            !DeltaruneItemInfoScriptFamily.Contains(currentName, StringComparer.Ordinal))
            return result;

        foreach (string scriptName in DeltaruneItemInfoScriptFamily)
        {
            UndertaleScript script = data.Scripts.FirstOrDefault(candidate =>
                candidate?.Code != null &&
                string.Equals(candidate.Name?.Content, scriptName, StringComparison.Ordinal));
            if (script?.Code == null)
                continue;

            result.Add(new CodeNavigationEntry
            {
                Kind = "Function",
                Name = scriptName,
                SearchText = ("function " + scriptName + " " + script.Code?.Name?.Content).ToLowerInvariant(),
                Target = script.Code
            });
        }

        return result;
    }

    private static string function_name(UndertaleCode code)
    {
        string name = code?.Name?.Content;
        if (string.IsNullOrEmpty(name))
            return "(unnamed function)";

        const string globalScriptPrefix = "gml_GlobalScript_";
        if (name.StartsWith(globalScriptPrefix, StringComparison.Ordinal))
            return name.Substring(globalScriptPrefix.Length);

        const string scriptPrefix = "gml_Script_";
        if (name.StartsWith(scriptPrefix, StringComparison.Ordinal))
            return name.Substring(scriptPrefix.Length);

        return name;
    }

    internal static UndertaleGameObject attached_owner(
        UndertaleData data, UndertaleCode code)
    {
        if (data?.GameObjects == null || code == null)
            return null;
        UndertaleGameObject owner = null;
        foreach (UndertaleGameObject obj in data.GameObjects)
        {
            if (obj?.Events == null)
                continue;
            bool ownsCode = obj.Events.Any(events =>
                events != null && events.Any(evt =>
                    evt?.Actions != null &&
                    evt.Actions.Any(action => ReferenceEquals(action?.CodeId, code))));
            if (!ownsCode)
                continue;
            if (owner != null && !ReferenceEquals(owner, obj))
                return null;
            owner = obj;
        }
        return owner;
    }

    internal static List<CodeNavigationEntry> object_entries(UndertaleGameObject gameObject, UndertaleData data, Func<int, UndertaleGameObject.Event, UndertaleData, string> event_label)
    {
        var result = new List<CodeNavigationEntry>();
        if (gameObject?.Events == null || data == null)
            return result;

        var seen = new HashSet<UndertaleCode>();
        for (int eventType = 0; eventType < gameObject.Events.Count; eventType++)
        {
            var events = gameObject.Events[eventType];
            if (events == null)
                continue;
            foreach (var evt in events)
            {
                if (evt?.Actions == null)
                    continue;
                UndertaleCode code = evt.Actions
                    .Select(action => action?.CodeId)
                    .FirstOrDefault(candidate => candidate != null);
                if (code == null || !seen.Add(code))
                    continue;
                string label = event_label(eventType, evt, data);
                result.Add(new CodeNavigationEntry
                {
                    Kind = "Event",
                    Name = label,
                    SearchText = (label + " " + code?.Name?.Content).ToLowerInvariant(),
                    Target = code
                });
            }
        }
        return result;
    }

    internal static NativeIdentifierScope.DeclarationSymbol child_declaration(string source, UndertaleCode child)
    {
        if (source == null || child?.ParentEntry == null)
            return null;

        string childName = function_name(child);
        if (string.IsNullOrWhiteSpace(childName))
            return null;

        List<NativeIdentifierScope.DeclarationSymbol> declarations = NativeIdentifierScope.collect_gml_declarations(source)
            .Where(symbol => symbol != null &&
                (string.Equals(symbol.Kind, "function", StringComparison.Ordinal) ||
                 string.Equals(symbol.Kind, "constructor", StringComparison.Ordinal)))
            .OrderBy(symbol => symbol.Offset)
            .ToList();
        if (declarations.Count == 0)
            return null;

        static bool names_match(string declarationName, string codeName)
        {
            if (string.Equals(declarationName, codeName, StringComparison.Ordinal))
                return true;
            const string globalPrefix = "global.";
            return declarationName?.StartsWith(globalPrefix, StringComparison.Ordinal) == true &&
                   string.Equals(declarationName.Substring(globalPrefix.Length), codeName, StringComparison.Ordinal);
        }

        List<NativeIdentifierScope.DeclarationSymbol> named = declarations
            .Where(symbol => names_match(symbol.Name, childName))
            .ToList();

        if (named.Count > 0)
        {
            List<UndertaleCode> sameNamedChildren = child.ParentEntry.ChildEntries
                .Where(candidate => candidate != null &&
                    string.Equals(function_name(candidate), childName, StringComparison.Ordinal))
                .OrderBy(candidate => candidate.Offset)
                .ToList();
            int ordinal = sameNamedChildren.FindIndex(candidate => ReferenceEquals(candidate, child));
            return named[Math.Max(0, Math.Min(ordinal < 0 ? 0 : ordinal, named.Count - 1))];
        }

        List<UndertaleCode> orderedChildren = child.ParentEntry.ChildEntries
            .Where(candidate => candidate != null)
            .OrderBy(candidate => candidate.Offset)
            .ToList();
        int index = orderedChildren.FindIndex(candidate => ReferenceEquals(candidate, child));
        return index >= 0 && index < declarations.Count ? declarations[index] : null;
    }

    internal static bool same_resource(UndertaleNamedResource a, UndertaleNamedResource b)
    {
        if (a is UndertaleCode left && b is UndertaleCode right)
            return same_resource(left, right);
        return a != null && b != null && ReferenceEquals(a, b);
    }

    internal static bool same_resource(UndertaleCode a, UndertaleCode b)
    {
        if (a == null || b == null)
            return false;
        a = a.ParentEntry ?? a;
        b = b.ParentEntry ?? b;
        return ReferenceEquals(a, b) || split_nav.same_resource(a.Name?.Content, b.Name?.Content);
    }

    internal static UndertaleCode preview_code(UndertaleData data, object resource)
    {
        if (resource is UndertaleCode code)
            return code;
        if (data == null || resource == null)
            return null;
        if (resource is UndertaleScript script && script.Code != null)
            return script.Code;
        if (resource is not (UndertaleScript or UndertaleGameObject or UndertaleFunction) || resource is not UndertaleNamedResource named)
            return null;
        string name = named.Name?.Content;
        if (string.IsNullOrEmpty(name) || data.Code == null)
            return null;
        foreach (string directName in new[] { "gml_GlobalScript_" + name, "gml_Script_" + name })
        {
            var found = data.Code.FirstOrDefault(candidate => candidate?.Name?.Content == directName);
            if (found != null)
                return found;
        }
        if (resource is UndertaleFunction)
            return data.Code.FirstOrDefault(candidate => candidate?.Name?.Content == name);
        string objectPrefix = "gml_Object_" + name + "_";
        UndertaleCode firstObjectCode = null;
        foreach (var candidate in data.Code)
        {
            string codeName = candidate?.Name?.Content;
            if (string.IsNullOrEmpty(codeName) || !codeName.StartsWith(objectPrefix, StringComparison.Ordinal))
                continue;
            if (codeName.Equals(objectPrefix + "Create_0", StringComparison.Ordinal))
                return candidate;
            firstObjectCode ??= candidate;
        }
        return firstObjectCode;
    }

    internal static UndertaleCode asset_open_code(object resource) => resource switch
    {
        UndertaleCode code => code,
        UndertaleScript script => script.Code,
        _ => null
    };

    internal static UndertaleCode code_for(object resource) => resource switch
    {
        UndertaleCode code => code.ParentEntry ?? code,
        UndertaleScript script => script.Code?.ParentEntry ?? script.Code,
        UndertaleGameObject obj => FeatherObjectMembers.enumerate_event_code(obj).FirstOrDefault().Code,
        _ => null
    };
}
