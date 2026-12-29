using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib.Models;

namespace UndertaleModLib.Compiler;

internal static class AtomicRenameMetadata
{
    internal sealed record Slot(UndertaleCode Code, UndertaleFunction Function, UndertaleScript Script,
        string From, string To);
    internal sealed record LocalRename(UndertaleCodeLocals Locals, string To);

    internal sealed class Plan
    {
        internal readonly Slot[] Slots;
        internal readonly LocalRename[] Locals;
        internal readonly Dictionary<string, string> RootNames;

        internal Plan(Slot[] slots, LocalRename[] locals)
        {
            Slots = slots;
            Locals = locals;
            RootNames = slots.Where(slot => slot.Code.ParentEntry == null)
                .ToDictionary(slot => slot.From, slot => slot.To, StringComparer.Ordinal);
        }
    }

    private const string Failure = "This function rename could not be matched to its existing FUNC, CODE, and SCPT entries. No changes were made.";

    internal static Plan prepare(UndertaleData data, IReadOnlyList<Slot> requested)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(requested);
        if (requested.Count == 0 || requested.Count > 10 || data.Code == null || data.Functions == null ||
            data.Scripts == null || data.Strings == null)
            throw new InvalidOperationException(Failure);
        var slots = requested.ToArray();
        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slot in slots)
        {
            if (slot == null || !valid_name(slot.From) || !valid_name(slot.To) || slot.From == slot.To ||
                !mapping.TryAdd(slot.From, slot.To) || !targets.Add(slot.To) || slot.Code == null ||
                slot.Function == null || slot.Script == null || !ReferenceEquals(slot.Script.Code, slot.Code) ||
                slot.Code.Name?.Content != slot.From || slot.Function.Name?.Content != slot.From ||
                slot.Script.Name?.Content != slot.From ||
                !unique(data.Code, slot.Code, slot.From) || !unique(data.Functions, slot.Function, slot.From) ||
                !unique(data.Scripts, slot.Script, slot.From) || slot.Function.NameStringID < 0 ||
                slot.Function.NameStringID >= data.Strings.Count ||
                !ReferenceEquals(data.Strings[slot.Function.NameStringID], slot.Function.Name))
                throw new InvalidOperationException(Failure);
        }
        var names = data.Code.Cast<UndertaleNamedResource>().Concat(data.Functions).Concat(data.Scripts)
            .Where(entry => entry != null).Select(entry => entry.Name?.Content).ToHashSet(StringComparer.Ordinal);
        if (targets.Any(target => names.Contains(target) && !mapping.ContainsKey(target)))
            throw new InvalidOperationException(Failure);
        var locals = new List<LocalRename>();
        var local_names = new HashSet<string>(StringComparer.Ordinal);
        if (data.CodeLocals != null)
            foreach (var local in data.CodeLocals)
            {
                if (local?.Name?.Content is not string name)
                    continue;
                if (mapping.TryGetValue(name, out string destination))
                {
                    if (!local_names.Add(name))
                        throw new InvalidOperationException(Failure);
                    locals.Add(new LocalRename(local, destination));
                }
                else if (targets.Contains(name))
                    throw new InvalidOperationException(Failure);
            }
        return new Plan(slots, locals.ToArray());
    }

    internal static void apply(UndertaleData data, Plan plan, ResourceTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        plan = prepare(data, plan.Slots);
        transaction.RecordCount(data.Strings);
        foreach (var slot in plan.Slots)
        {
            var old_code = slot.Code.Name;
            var old_function = slot.Function.Name;
            var old_script = slot.Script.Name;
            int old_index = slot.Function.NameStringID;
            transaction.Record(() =>
            {
                slot.Code.Name = old_code;
                slot.Function.Name = old_function;
                slot.Function.NameStringID = old_index;
                slot.Script.Name = old_script;
            });
            UndertaleString name = data.Strings.MakeString(slot.To);
            slot.Code.Name = name;
            slot.Function.Name = name;
            slot.Function.NameStringID = data.Strings.IndexOf(name);
            slot.Script.Name = name;
        }
        foreach (var local in plan.Locals)
        {
            var old_name = local.Locals.Name;
            transaction.Record(() => local.Locals.Name = old_name);
            local.Locals.Name = data.Strings.MakeString(local.To);
        }
    }

    private static bool valid_name(string name) => name != null &&
        Regex.IsMatch(name, @"\Agml_Script_[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant);

    private static bool unique<T>(IEnumerable<T> entries, T expected, string name) where T : class, UndertaleNamedResource
    {
        var matches = entries.Where(entry => entry?.Name?.Content == name).Take(2).ToArray();
        return matches.Length == 1 && ReferenceEquals(matches[0], expected);
    }
}
