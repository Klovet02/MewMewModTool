using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Underanalyzer.Decompiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;

namespace UndertaleModLib.Compiler;

public static class ResourceCallerRecompile
{
    public readonly record struct NewResourceSymbol(string Name, bool Callable);

    internal static bool has_compiled_symbol_reference(UndertaleCode root, HashSet<string> names,
        IReadOnlyDictionary<string, object> registeredGlobals)
    {
        if (root.Instructions == null)
            return false;
        foreach (UndertaleInstruction instruction in root.Instructions)
        {
            if (instruction == null)
                continue;
            string variable = instruction.ValueVariable?.Name?.Content;
            UndertaleFunction functionEntry = instruction.ValueFunction;
            string function = functionEntry?.Name?.Content;
            if (variable != null && names.Contains(variable) &&
                (!registeredGlobals.ContainsKey(variable) || instruction.Kind != UndertaleInstruction.Opcode.Pop))
                return true;
            if (function != null && (names.Contains(function) ||
                function.StartsWith("gml_Script_", StringComparison.Ordinal) &&
                names.Contains(function.Substring("gml_Script_".Length)) &&
                (!registeredGlobals.TryGetValue(function.Substring("gml_Script_".Length), out object registered) ||
                 !ReferenceEquals(registered, functionEntry))))
                return true;
        }
        return false;
    }

    internal static bool source_calls_new_resource(string source, IReadOnlyList<NewResourceSymbol> symbols)
    {
        if (string.IsNullOrEmpty(source))
            return false;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        var locals = GmlSourceSymbols.analyze(source).AllNames;
        foreach (var symbol in symbols)
        {
            if (locals.Contains(symbol.Name))
                continue;
            string expression = @"(?<![A-Za-z0-9_$.])" + Regex.Escape(symbol.Name) +
                (symbol.Callable ? @"\s*\(" : @"(?![A-Za-z0-9_])");
            foreach (Match occurrence in Regex.Matches(clean, expression))
            {
                if (symbol.Callable &&
                    Regex.IsMatch(clean.Substring(0, occurrence.Index),
                        @"\bfunction\s+$"))
                    continue;
                return true;
            }
        }
        return false;
    }

    internal static string find_source(UndertaleData data, UndertaleCode root, GlobalDecompileContext global)
    {
        string raw = new DecompileContext(global, root, data.ToolInfo.DecompilerSettings).DecompileToString();
        return Mewsrc.resolve_for_editor(data, root, raw, promote_legacy: false).Source;
    }

    public static List<AtomicSearchExecution.Replacement> prepare(UndertaleData data,
        IReadOnlyList<NewResourceSymbol> symbols)
    {
        var names = new HashSet<string>(symbols.Select(s => s.Name), StringComparer.Ordinal);
        var registeredGlobals = new Dictionary<string, object>(StringComparer.Ordinal);
        if (data.IsVersionAtLeast(2, 3) && data.GlobalFunctions != null)
            foreach (var symbol in symbols)
                if (symbol.Callable && data.GlobalFunctions.TryGetFunction(symbol.Name, out var function))
                    registeredGlobals[symbol.Name] = function;
        var candidates = data.Code?.Where(code => code != null && code.ParentEntry == null &&
            has_compiled_symbol_reference(code, names, registeredGlobals)).ToArray() ?? Array.Empty<UndertaleCode>();
        var changes = new List<AtomicSearchExecution.Replacement>();
        if (candidates.Length == 0)
            return changes;
        var global = new GlobalDecompileContext(data);
        foreach (UndertaleCode root in candidates)
        {
            string name = root.Name?.Content;
            if (string.IsNullOrEmpty(name))
                continue;
            string source = find_source(data, root, global);
            if (source_calls_new_resource(source, symbols))
                changes.Add(new AtomicSearchExecution.Replacement(root, name, source));
        }
        return changes;
    }
}
