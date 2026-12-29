using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Underanalyzer.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;

namespace UndertaleModLib.Compiler;

internal sealed class macro_sources
{
    private sealed class cache
    {
        internal Dictionary<string, Mewsrc.SourceRecord> Records = new(ReferenceEqualityComparer.Instance);
        internal bool Initialized;
    }

    private static readonly ConditionalWeakTable<UndertaleData, cache> caches = new();
    private static readonly IReadOnlyDictionary<string, object> no_globals = new Dictionary<string, object>();

    internal readonly Dictionary<string, string> Definitions = new(StringComparer.Ordinal);
    internal readonly Dictionary<UndertaleCode, CompileContext.MacroSource> Sources = new(ReferenceEqualityComparer.Instance);
    internal readonly HashSet<UndertaleCode> Preserve = new(ReferenceEqualityComparer.Instance);
    internal readonly List<(UndertaleCode Code, string Source)> Dependents = new();
    internal readonly List<CompileError> Errors = new();

    private readonly cache state;

    private macro_sources(cache state) => this.state = state;

    private static CompileContext.MacroSource scan(GlobalDecompileContext global, string source) =>
        new CompileContext(source, CompileScriptKind.Script, null, global).scan_macros();

    private static bool mentions(string source, HashSet<string> names) =>
        names.Any(name => source.Contains(name, StringComparison.Ordinal));

    private static Dictionary<string, HashSet<string>> definitions(
        IEnumerable<CompileContext.MacroSource> sources)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var source in sources)
            foreach (var pair in source.Definitions)
            {
                if (!result.TryGetValue(pair.Key, out var values))
                    result.Add(pair.Key, values = new(StringComparer.Ordinal));
                values.Add(pair.Value.Source);
            }
        return result;
    }

    internal static macro_sources prepare(UndertaleData data, GlobalDecompileContext global,
        IReadOnlyDictionary<UndertaleCode, string> queued)
    {
        var state = caches.GetValue(data, _ => new cache());
        var plan = new macro_sources(state);
        if (queued.Count == 0)
            return plan;

        var roots = data.Code?.Where(code => code?.ParentEntry == null && code?.Name?.Content != null)
            .GroupBy(code => code.Name.Content, StringComparer.Ordinal).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal) ?? new(StringComparer.Ordinal);

        var records = new Dictionary<string, Mewsrc.SourceRecord>(ReferenceEqualityComparer.Instance);
        var per_code = new Dictionary<UndertaleCode, List<Mewsrc.SourceRecord>>(ReferenceEqualityComparer.Instance);
        foreach (string encoded in Mewsrc.capture_records(data))
        {
            if (!state.Records.TryGetValue(encoded, out var record) && !Mewsrc.TryDecodeEmbeddedSourceRecord(encoded, out record))
                continue;
            records[encoded] = record;
            if (!roots.TryGetValue(record.CodeName, out var root))
                continue;
            if (!per_code.TryGetValue(root, out var sources))
                per_code.Add(root, sources = new());
            sources.Add(record);
        }
        state.Records = records;

        var previous = new Dictionary<UndertaleCode, CompileContext.MacroSource>(ReferenceEqualityComparer.Instance);
        var resolved = new Dictionary<UndertaleCode, string>(ReferenceEqualityComparer.Instance);
        string resolve(UndertaleCode root)
        {
            if (!resolved.TryGetValue(root, out string source))
                resolved.Add(root, source = ResourceCallerRecompile.find_source(data, root, global));
            return source;
        }

        void error(UndertaleCode root, Exception exception) => plan.Errors.Add(new CompileError(root,
            new InvalidOperationException(root.Name.Content + ": " + exception.Message, exception)));

        foreach (var pair in per_code)
        {
            if (!pair.Value.Any(record => record.Source.Contains("#macro", StringComparison.Ordinal)))
                continue;
            try
            {
                var old = pair.Value.OrderByDescending(record => record.Version).First();
                var symbols = scan(global, old.Source);
                if (symbols.Definitions.Count == 0 && !pair.Value.Skip(1).Any(record =>
                    scan(global, record.Source).Definitions.Count > 0))
                    continue;
                previous[pair.Key] = queued.ContainsKey(pair.Key) ? symbols : scan(global, resolve(pair.Key));
            }
            catch (Exception exception)
            {
                error(pair.Key, exception);
            }
        }

        foreach (var pair in queued)
            try
            {
                plan.Sources[pair.Key] = scan(global, pair.Value);
            }
            catch (Exception exception)
            {
                error(pair.Key, exception);
            }
        if (plan.Errors.Count != 0)
            return plan;

        var current = new Dictionary<UndertaleCode, CompileContext.MacroSource>(previous, ReferenceEqualityComparer.Instance);
        foreach (var pair in plan.Sources)
            current[pair.Key] = pair.Value;
        var before = definitions(previous.Values);
        var after = definitions(current.Values);
        foreach (var pair in after)
        {
            if (pair.Value.Count == 1)
                plan.Definitions.Add(pair.Key, pair.Value.Single());
            else
            {
                var owners = current.Where(item => item.Value.Definitions.ContainsKey(pair.Key)).Select(item => item.Key).ToArray();
                string message = $"Conflicting macro definitions for {pair.Key} in {string.Join(", ", owners.Select(code => code.Name.Content))}.";
                foreach (var owner in owners)
                    plan.Errors.Add(new CompileError(owner, new InvalidOperationException(message)));
            }
        }
        if (plan.Errors.Count != 0)
            return plan;

        var changed = before.Keys.Concat(after.Keys).Where(name =>
            !before.TryGetValue(name, out var old) || !after.TryGetValue(name, out var next) || !old.SetEquals(next))
            .ToHashSet(StringComparer.Ordinal);
        bool expanded;
        do
        {
            expanded = false;
            foreach (var source in current.Values.Concat(previous.Values))
                foreach (var pair in source.Definitions)
                    if (pair.Value.References.Overlaps(changed) && changed.Add(pair.Key))
                        expanded = true;
        } while (expanded);

        var related = before.Keys.Concat(after.Keys).ToHashSet(StringComparer.Ordinal);
        foreach (var pair in plan.Sources)
            if (pair.Value.Definitions.Count > 0 || pair.Value.References.Overlaps(related) || previous.ContainsKey(pair.Key) ||
                per_code.TryGetValue(pair.Key, out var prior) && prior.Any(record =>
                    mentions(record.Source, related) && scan(global, record.Source).References.Overlaps(related)))
                plan.Preserve.Add(pair.Key);

        var compiled_names = new HashSet<string>(changed, StringComparer.Ordinal);
        if (!state.Initialized)
            compiled_names.UnionWith(after.Keys);

        if (changed.Count == 0 && compiled_names.Count == 0)
            return plan;

        foreach (var root in roots.Values)
        {
            if (queued.ContainsKey(root))
                continue;

            per_code.TryGetValue(root, out var authors);
            bool authored = changed.Count > 0 && authors != null && authors.Any(record => mentions(record.Source, changed));
            bool compiled = compiled_names.Count > 0 &&
                ResourceCallerRecompile.has_compiled_symbol_reference(root, compiled_names, no_globals);
            if (!authored && !compiled)
                continue;
            try
            {
                if (!compiled && !authors.Any(record => scan(global, record.Source).References.Overlaps(changed)))
                    continue;
                string source = resolve(root);
                if (authors == null && !ResourceCallerRecompile.source_calls_new_resource(source,
                    compiled_names.Select(name => new ResourceCallerRecompile.NewResourceSymbol(name, false)).ToArray()))
                    continue;
                var symbols = scan(global, source);
                if (!symbols.References.Overlaps(changed) && !(compiled && symbols.References.Overlaps(compiled_names)))
                    continue;
                plan.Sources[root] = symbols;
                plan.Preserve.Add(root);
                plan.Dependents.Add((root, source));
            }
            catch (Exception exception)
            {
                error(root, exception);
            }
        }
        return plan;
    }

    internal IEnumerable<KeyValuePair<string, string>> external(UndertaleCode code) =>
        Definitions.Where(pair => !Sources.TryGetValue(code, out var source) || !source.Definitions.ContainsKey(pair.Key));

    internal void committed() => state.Initialized = true;
}
