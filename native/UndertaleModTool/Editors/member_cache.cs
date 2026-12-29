using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModLib.Models;
using static UndertaleModTool.FeatherObjectMembers;

namespace UndertaleModTool;

internal sealed class FeatherMemberCache
{
    private readonly object gate = new();
    private readonly Dictionary<string, List<ObjectMemberCandidate>> members_by_object = new(StringComparer.Ordinal);
    private UndertaleData data;
    private long compilation_revision = -1;
    private int generation;

    internal void clear()
    {
        lock (gate)
        {
            data = null;
            compilation_revision = -1;
            members_by_object.Clear();
            generation++;
        }
    }

    internal int get_generation(UndertaleData project)
    {
        lock (gate)
        {
            if (!ReferenceEquals(data, project) || compilation_revision != project?.compilation_revision)
            {
                data = project;
                compilation_revision = project?.compilation_revision ?? -1;
                members_by_object.Clear();
                generation++;
            }
            return generation;
        }
    }

    internal List<ObjectMemberCandidate> get_members(FeatherResourceCache cache, UndertaleData project, string objectName,
        Func<UndertaleData, UndertaleCode, string> decompile,
        Func<int, UndertaleGameObject.Event, UndertaleData, string> event_label) =>
        get_members_async(cache, project, objectName, decompile, event_label, null).GetAwaiter().GetResult();

    internal async Task<List<ObjectMemberCandidate>> get_members_async(FeatherResourceCache cache, UndertaleData project, string objectName,
        Func<UndertaleData, UndertaleCode, string> decompile,
        Func<int, UndertaleGameObject.Event, UndertaleData, string> event_label, Func<Task<bool>> checkpoint)
    {
        if (project == null || string.IsNullOrWhiteSpace(objectName))
            return new List<ObjectMemberCandidate>();
        cache.init(project);
        int current_generation;
        lock (gate)
        {
            current_generation = get_generation(project);
            if (members_by_object.TryGetValue(objectName, out var cached))
                return cached;
        }

        var members = new Dictionary<string, ObjectMemberCandidate>(StringComparer.Ordinal);
        UndertaleGameObject current = project.GameObjects?.FirstOrDefault(obj => obj != null &&
            string.Equals(obj.Name?.Content, objectName, StringComparison.Ordinal));
        var visited = new HashSet<UndertaleGameObject>();
        bool inherited = false;
        while (current != null && visited.Add(current))
        {
            string ownerName = current.Name?.Content ?? objectName;
            foreach (var item in enumerate_event_code(current).ToArray())
            {
                if (checkpoint != null)
                {
                    if (!await checkpoint())
                        return null;
                    cache.init(project);
                    if (get_generation(project) != current_generation)
                        return null;
                }
                string source = decompile(project, item.Code);
                if (string.IsNullOrEmpty(source))
                    continue;
                string eventLabel = event_label(item.EventType, item.Event, project);
                collect_members(project.BuiltinList, source, ownerName, eventLabel, inherited, members);
            }
            inherited = true;
            current = current.ParentId;
        }

        foreach (var pair in builtin_variables(project.BuiltinList))
        {
            if (pair.Value.IsGlobal || members.ContainsKey(pair.Key))
                continue;
            var doc = FeatherFunctionDocs.get(pair.Key);
            string detail = pair.Key + "\nBuilt-in instance variable";
            if (!pair.Value.CanSet)
                detail += " (read-only)";
            if (!string.IsNullOrWhiteSpace(doc?.Description))
                detail += "\n\n" + doc.Description;
            members[pair.Key] = new ObjectMemberCandidate
            {
                Name = pair.Key,
                Category = "Member.Builtin",
                Owner = "GameMaker",
                Source = "built-in",
                Signature = detail
            };
        }

        var result = members.Values
            .OrderBy(x => x.Category == "Member.Method" ? 0 : x.Category == "Member.Variable" ? 1 : 2)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        lock (gate)
        {
            if (ReferenceEquals(data, project) && get_generation(project) == current_generation)
                members_by_object[objectName] = result;
        }
        return result;
    }
}
