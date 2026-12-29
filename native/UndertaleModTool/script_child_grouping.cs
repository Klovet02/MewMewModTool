using System;
using System.Collections.Generic;

internal sealed class ScriptHierarchyGrouping<TCode, TScript>
    where TCode : class
    where TScript : class
{
    private readonly Dictionary<TCode, TScript> owners = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TScript> visible = new(ReferenceEqualityComparer.Instance);
    private readonly Func<TCode, TCode> parentOf;

    private ScriptHierarchyGrouping(Func<TCode, TCode> parentOf) => this.parentOf = parentOf;

    internal static ScriptHierarchyGrouping<TCode, TScript> make(IEnumerable<TScript> scripts,
        Func<TScript, TCode> codeOf, Func<TCode, TCode> parentOf,
        Func<TCode, bool> isScriptRoot = null)
    {
        var result = new ScriptHierarchyGrouping<TCode, TScript>(parentOf);
        if (scripts == null)
            return result;
        foreach (TScript script in scripts)
        {
            if (script == null)
                continue;
            TCode code = codeOf(script);
            if (code == null)
            {
                result.visible.Add(script);
                continue;
            }
            TCode root = result.Root(code);
            if (isScriptRoot != null && !isScriptRoot(root))
                continue;
            if (!result.owners.TryGetValue(root, out TScript previous))
            {
                result.owners.Add(root, script);
                result.visible.Add(script);
            }
            else if (parentOf(code) == null && parentOf(codeOf(previous)) != null)
            {
                result.visible.Remove(previous);
                result.visible.Add(script);
                result.owners[root] = script;
            }
        }
        return result;
    }

    internal TCode Root(TCode code)
    {
        for (int depth = 0; code != null && depth < 32; depth++)
        {
            TCode parent = parentOf(code);
            if (parent == null || ReferenceEquals(parent, code))
                break;
            code = parent;
        }
        return code;
    }

    internal bool Shows(TScript script) => script != null && visible.Contains(script);
    internal bool OwnsCode(TCode code) => code != null && owners.ContainsKey(Root(code));
    internal int ContainerCount => owners.Count;
}
