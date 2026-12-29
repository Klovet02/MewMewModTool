using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;

internal static class NativeObjectSearchScope
{
    internal static UndertaleCode? code_root(UndertaleCode? code)
    {
        if (code?.ParentEntry == null)
            return code;
        var seen = new HashSet<UndertaleCode>(ReferenceEqualityComparer.Instance);
        while (code.ParentEntry != null && seen.Add(code))
            code = code.ParentEntry;
        return code.ParentEntry == null ? code : null;
    }

    private static IEnumerable<UndertaleCode> event_roots(UndertaleGameObject obj)
    {
        if (obj.Events == null)
            yield break;
        foreach (var events in obj.Events)
        {
            if (events == null)
                continue;
            foreach (var evt in events)
            {
                if (evt?.Actions == null)
                    continue;
                foreach (var action in evt.Actions)
                {
                    if (code_root(action?.CodeId) is UndertaleCode root)
                        yield return root;
                }
            }
        }
    }

    internal static UndertaleGameObject? find_owner(UndertaleData? data, UndertaleCode code)
    {
        if (code_root(code) is not UndertaleCode root || data?.GameObjects == null)
            return null;
        var owners = data.GameObjects.Where(obj => obj != null &&
            event_roots(obj).Any(entry => ReferenceEquals(entry, root))).Take(2).ToArray();
        return owners.Length == 1 ? owners[0] : null;
    }

    internal static UndertaleCode? standalone_root(UndertaleData data, UndertaleCode code)
    {
        if (code_root(code) is not UndertaleCode root || data?.Code == null ||
            string.IsNullOrEmpty(root.Name?.Content) ||
            !data.Code.Any(entry => ReferenceEquals(entry, code)) ||
            !data.Code.Any(entry => ReferenceEquals(entry, root)) ||
            data.Code.Any(entry => entry != null && !ReferenceEquals(entry, root) && entry.ParentEntry == null &&
                string.Equals(entry.Name?.Content, root.Name.Content, StringComparison.Ordinal)) ||
            data.GameObjects.Any(obj => obj != null && event_roots(obj).Any(entry => ReferenceEquals(entry, root))))
            return null;
        return root;
    }

    internal static HashSet<UndertaleCode> get_roots(UndertaleData data, UndertaleGameObject owner)
    {
        var roots = new HashSet<UndertaleCode>(event_roots(owner), ReferenceEqualityComparer.Instance);
        var names = new HashSet<string>(roots.Select(code => code.Name?.Content ?? ""), StringComparer.Ordinal);
        var allRoots = new HashSet<UndertaleCode>(data.Code.Where(code => code != null && code.ParentEntry == null),
            ReferenceEqualityComparer.Instance);
        if (data.GameObjects.Where(obj => obj != null && !ReferenceEquals(obj, owner))
                .SelectMany(event_roots).Any(roots.Contains) ||
            data.Scripts?.Any(script => script?.Code is UndertaleCode code &&
                (code.ParentEntry == null || script.ProjectExportable) &&
                code_root(code) is UndertaleCode root && roots.Contains(root)) == true ||
            data.GlobalInitScripts?.Any(init => code_root(init?.Code) is UndertaleCode root && roots.Contains(root)) == true ||
            names.Contains("") || names.Count != roots.Count || !roots.IsSubsetOf(allRoots) ||
            allRoots.Any(code => !roots.Contains(code) && names.Contains(code.Name?.Content ?? "")))
            throw new InvalidOperationException("The current object's code scope is ambiguous.");
        return roots;
    }
}
