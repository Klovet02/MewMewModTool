using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Text;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Compiler;

namespace UndertaleModTool;

internal sealed class FeatherEmbeddedDeclarations
{
    internal sealed record Index(Dictionary<string, HashSet<string>> Members, HashSet<string> Macros, Dictionary<string, Dictionary<string, HashSet<string>>> MacroDefinitions);
    internal sealed record macro_definition(string Source, string Expansion);
    private UndertaleData project;
    private long revision = -1;
    private Task<Index> pending;
    internal event Action<UndertaleData> Published;

    internal void clear()
    {
        project = null;
        revision = -1;
        pending = null;
    }

    internal Index request(UndertaleData data)
    {
        if (data == null)
            return null;
        if (!ReferenceEquals(project, data) || revision != data.compilation_revision || pending == null)
        {
            project = data;
            revision = data.compilation_revision;
            string[] encoded = data.Strings?.Select(value => value?.Content)
                .Where(value => value?.StartsWith("mewsrc:2:", StringComparison.Ordinal) == true)
                .ToArray() ?? Array.Empty<string>();
            pending = Task.Run(() => make(encoded));
            publish(data, revision, pending);
        }
        return ready(data);
    }

    internal Index ready(UndertaleData data) => ReferenceEquals(project, data) && data != null &&
        revision == data.compilation_revision && pending?.IsCompletedSuccessfully == true ? pending.Result : null;

    private async void publish(UndertaleData data, long requestedRevision, Task<Index> task)
    {
        try
        {
            await task;
            if (ReferenceEquals(project, data) && ReferenceEquals(pending, task) &&
                revision == requestedRevision && data.compilation_revision == requestedRevision)
                Published?.Invoke(data);
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }

    internal static Index make(IEnumerable<string> encoded)
    {
        var perCode = new Dictionary<string, Dictionary<string, HashSet<string>>>(StringComparer.Ordinal);
        var perCodeMacros = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var definitions = new Dictionary<string, Dictionary<string, HashSet<string>>>(StringComparer.Ordinal);
        foreach (string value in encoded)
        {
            if (!Mewsrc.TryDecodeEmbeddedSourceRecord(value, out var record) || record.Version != 2)
                continue;
            string source = record.Source ?? string.Empty;
            if (source.IndexOf("enum", StringComparison.Ordinal) < 0 &&
                source.IndexOf("#macro", StringComparison.Ordinal) < 0)
            {
                perCode.Remove(record.CodeName);
                perCodeMacros.Remove(record.CodeName);
                definitions.Remove(record.CodeName);
                continue;
            }
            var snapshot = GmlSourceSymbols.analyze(source);
            perCode[record.CodeName] = snapshot.EnumMembers;
            perCodeMacros[record.CodeName] = snapshot.MacroNames;
            if (snapshot.MacroNames.Count > 0)
                definitions[record.CodeName] = macro_def(source);
            else
                definitions.Remove(record.CodeName);
        }
        return new Index(merge_definitions(perCode), new HashSet<string>(
            perCodeMacros.Values.SelectMany(names => names), StringComparer.Ordinal), definitions);
    }

    private static readonly Regex macro_directive = new(@"(?m)^[ \t]*#macro[ \t]+(?:[A-Za-z_][A-Za-z0-9_]*:)?(?<name>[A-Za-z_][A-Za-z0-9_]*)[ \t]+");
    private static readonly Regex macro_identifier = new(@"^[A-Za-z_][A-Za-z0-9_]*$");

    internal static Dictionary<string, HashSet<string>> macro_def(string source)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(source) || !source.Contains("#macro", StringComparison.Ordinal))
            return result;
        string clean = GmlLexicalText.MaskCommentsAndStrings(source, true, true);
        int consumed = 0;
        foreach (Match match in macro_directive.Matches(clean))
        {
            if (match.Index < consumed)
                continue;
            int start = match.Index + match.Length;
            var value = new StringBuilder();
            while (start < source.Length)
            {
                int end = clean.IndexOf('\n', start);
                if (end < 0)
                    end = source.Length;
                int meaningful = end;
                while (meaningful > start && char.IsWhiteSpace(clean[meaningful - 1]))
                    meaningful--;
                bool continued = meaningful > start && clean[meaningful - 1] == '\\' &&
                    source.AsSpan(meaningful, end - meaningful).Trim().IsEmpty && end < source.Length;
                int length = meaningful - start - (continued ? 1 : 0);
                value.Append(source, start, length);
                consumed = end + 1;
                if (!continued)
                    break;
                start = end + 1;
            }
            string name = match.Groups["name"].Value;
            string definition = value.ToString().Trim();
            if (definition.Length == 0)
                continue;
            if (!result.TryGetValue(name, out var values))
                result[name] = values = new(StringComparer.Ordinal);
            values.Add(definition);
        }
        return result;
    }

    internal static macro_definition get_macro(Index index, string code_name, string source, string name)
    {
        var local = macro_def(source);
        string find(string identifier, out bool conflict)
        {
            conflict = false;
            string value = null;
            bool add(HashSet<string> values)
            {
                if (values.Count != 1)
                    return false;
                string candidate = values.First();
                if (value != null && value != candidate)
                    return false;
                value = candidate;
                return true;
            }

            if (local.TryGetValue(identifier, out var own) && !add(own))
            {
                conflict = true;
                return null;
            }
            if (index != null)
                foreach (var entry in index.MacroDefinitions)
                {
                    if (entry.Key == code_name)
                        continue;
                    if (entry.Value.TryGetValue(identifier, out var values) && !add(values))
                    {
                        conflict = true;
                        return null;
                    }
                }
            return value;
        }
        string direct = find(name, out _);
        if (direct == null)
            return null;
        string current = direct;
        var seen = new HashSet<string>(StringComparer.Ordinal) { name };
        while (macro_identifier.IsMatch(current))
        {
            if (!seen.Add(current))
                return new(direct, null);
            string next = find(current, out bool conflict);
            if (conflict)
                return new(direct, null);
            if (next == null)
                break;
            current = next;
        }
        return new(direct, current == direct ? null : current);
    }

    private static Dictionary<string, HashSet<string>> merge_definitions(
        Dictionary<string, Dictionary<string, HashSet<string>>> perCode)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        foreach (var code in perCode.Values)
            foreach (var pair in code)
            {
                if (ambiguous.Contains(pair.Key))
                    continue;
                if (!result.TryGetValue(pair.Key, out var members))
                    result[pair.Key] = pair.Value;
                else if (!members.SetEquals(pair.Value))
                {
                    result.Remove(pair.Key);
                    ambiguous.Add(pair.Key);
                }
            }
        return result;
    }

}
