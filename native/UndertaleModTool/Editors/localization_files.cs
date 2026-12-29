using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Underanalyzer.Compiler;
using UndertaleModLib;
using UndertaleModLib.Decompiler;

namespace UndertaleModTool;

internal static class localization_files
{
    private static readonly Regex entries = new(
        @"^[ \t]*(?<key>[A-Za-z_][A-Za-z0-9_.-]*)[ \t]*=[ \t]*""(?<value>(?:\\[^\r\n]|[^""\\])*)""[ \t]*(?:#[^\r\n]*)?\r?$",
        RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex identifier = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly ConditionalWeakTable<UndertaleData, cache> caches = new();

    internal sealed record snapshot(IReadOnlyDictionary<string, string> Values, IReadOnlySet<string> Aliases)
    {
        internal string lookup(string key)
        {
            if (Values == null)
                return null;
            if (Values.TryGetValue(key, out string value))
                return value;
            if (key.Contains('.') && Values.TryGetValue(key.Replace('.', '/'), out value))
                return value;
            return "<localization fetch error>";
        }
    }

    private sealed class cache
    {
        internal long revision = -1;
        internal string[] files = [];
        internal (long Length, long Modified)[] stamps = [];
        internal Dictionary<string, string> values;
        internal IReadOnlySet<string> aliases = new HashSet<string>(StringComparer.Ordinal);
        internal Dictionary<string, string> macro_owners = new(StringComparer.Ordinal);
    }

    internal static MatchCollection parse_entries(string text) => entries.Matches(text ?? "");

    internal static void invalidate(UndertaleData data)
    {
        if (data != null && caches.TryGetValue(data, out var state))
            lock (state)
                state.stamps = [];
    }

    internal static Dictionary<string, string> parse(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in parse_entries((text ?? "").TrimStart('\uFEFF')))
        {
            string raw = match.Groups["value"].Value;
            var value = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '\\' && i + 1 < raw.Length && raw[i + 1] is '"' or '\\')
                    value.Append(raw[++i]);
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < raw.Length && raw[i + 1] == '\n')
                        i++;
                    value.Append(@"\n");
                }
                else
                    value.Append(c);
            }
            result.TryAdd(match.Groups["key"].Value, value.ToString());
        }
        return result;
    }

    private static string[] english_files(string win_path)
    {
        if (string.IsNullOrWhiteSpace(win_path))
            return [];
        string root = Path.GetDirectoryName(Path.GetFullPath(win_path));
        foreach (string folder in new[] { Path.Combine(root, "data", "lang"), Path.Combine(root, "lang") })
        {
            if (!Directory.Exists(folder))
                continue;
            string[] found = Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly)
                .Where(file => Path.GetExtension(file).Equals(".txt", StringComparison.OrdinalIgnoreCase) &&
                    (Path.GetFileNameWithoutExtension(file).Equals("english", StringComparison.OrdinalIgnoreCase) ||
                     Path.GetFileNameWithoutExtension(file).StartsWith("english-", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(file => Path.GetFileName(file).Equals("english.txt", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(file => file, StringComparer.OrdinalIgnoreCase).ThenBy(file => file, StringComparer.Ordinal).ToArray();
            if (found.Length != 0)
                return found;
        }
        string mindwave = Path.Combine(root, "loc", "en", "lang.json");
        if (File.Exists(mindwave))
            return [mindwave];
        string mesmalie = Path.Combine(root, "languages", "en", "text.json");
        if (File.Exists(mesmalie))
            return [mesmalie];
        string antonblast = Path.Combine(root, "localization");
        if (Directory.Exists(antonblast))
        {
            string[] csvs = Directory.EnumerateFiles(antonblast, "*.csv", SearchOption.AllDirectories)
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file, StringComparer.Ordinal)
                .ToArray();
            if (csvs.Length != 0)
                return csvs;
        }
        return [];
    }

    internal static Dictionary<string, string> load_pizza_tower(string win_path) => load(english_files(win_path));

    private static string escape_single_line(string text) =>
        (text ?? "").Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\n");

    private static string sanitize_json_controls(string raw)
    {
        var output = new StringBuilder(raw.Length);
        bool in_string = false;
        bool escaped = false;
        foreach (char c in raw)
        {
            if (in_string)
            {
                if (escaped)
                {
                    output.Append(c);
                    escaped = false;
                    continue;
                }
                if (c == '\\')
                {
                    output.Append(c);
                    escaped = true;
                    continue;
                }
                if (c == '"')
                {
                    in_string = false;
                    output.Append(c);
                    continue;
                }
                if (c == '\t')
                    output.Append("\\t");
                else if (c == '\r')
                    output.Append("\\r");
                else if (c == '\n')
                    output.Append("\\n");
                else if (c < 0x20)
                    output.Append("\\u").Append(((int)c).ToString("x4"));
                else
                    output.Append(c);
                continue;
            }
            if (c == '"')
                in_string = true;
            output.Append(c);
        }
        return output.ToString();
    }

    private static void flatten_json(JsonElement element, string prefix, Dictionary<string, string> values)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    string key = prefix.Length == 0 ? property.Name : prefix + "/" + property.Name;
                    flatten_json(property.Value, key, values);
                }
                break;
            case JsonValueKind.String:
                if (prefix.Length != 0)
                    values.TryAdd(prefix, escape_single_line(element.GetString()));
                break;
            case JsonValueKind.Array:
                if (prefix.Length == 0)
                    break;
                var items = new List<string>();
                bool all_strings = true;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                    {
                        all_strings = false;
                        break;
                    }
                    items.Add(escape_single_line(item.GetString()));
                }
                if (all_strings && items.Count > 0)
                    values.TryAdd(prefix, string.Join(" | ", items));
                break;
        }
    }

    private static List<List<string>> parse_csv_rows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool in_quotes = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (in_quotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                        in_quotes = false;
                }
                else
                    cell.Append(c);
                continue;
            }
            if (c == '"')
                in_quotes = true;
            else if (c == ',')
            {
                row.Add(cell.ToString());
                cell.Clear();
            }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                row.Add(cell.ToString());
                cell.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            else
                cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }
        return rows;
    }

    private static Dictionary<string, string> parse_json(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string clean = sanitize_json_controls((text ?? "").TrimStart('\uFEFF'));
        using var document = JsonDocument.Parse(clean);
        flatten_json(document.RootElement, "", result);
        return result;
    }

    private static Dictionary<string, string> parse_csv(string file, string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var rows = parse_csv_rows((text ?? "").TrimStart('\uFEFF'));
        if (rows.Count < 2)
            return result;
        int en_index = rows[0].FindIndex(col => string.Equals(col, "EN", StringComparison.Ordinal));
        if (en_index < 0)
            return result;
        string prefix = Path.GetFileNameWithoutExtension(file);
        for (int r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.Count <= en_index)
                continue;
            string key = row[0].Trim();
            if (key.Length == 0)
                continue;
            result.TryAdd(prefix + ":" + key, escape_single_line(row[en_index]));
        }
        return result;
    }

    private static Dictionary<string, string> load(string[] files)
    {
        Dictionary<string, string> values = null;
        foreach (string file in files)
        {
            try
            {
                if (new FileInfo(file).Length > 16 * 1024 * 1024)
                    continue;
                string raw = File.ReadAllText(file);
                string ext = Path.GetExtension(file);
                var parsed = ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
                    ? parse_json(raw)
                    : ext.Equals(".csv", StringComparison.OrdinalIgnoreCase)
                        ? parse_csv(file, raw)
                        : parse(raw);
                if (parsed.Count == 0)
                    continue;
                values ??= new(StringComparer.Ordinal);
                foreach (var pair in parsed)
                    values.TryAdd(pair.Key, pair.Value);
            }
            catch (Exception error)
            {
                Debug.WriteLine(error);
            }
        }
        return values;
    }

    internal static snapshot get(UndertaleData data, string win_path)
    {
        if (data == null)
            return new(null, new HashSet<string>());
        var state = caches.GetValue(data, _ => new cache());
        lock (state)
        {
            try
            {
                string[] files = english_files(win_path);
                var stamps = files.Select(path =>
                {
                    var file = new FileInfo(path);
                    return (file.Length, file.LastWriteTimeUtc.Ticks);
                }).ToArray();
                if (!state.files.SequenceEqual(files, StringComparer.Ordinal) || !state.stamps.SequenceEqual(stamps))
                {
                    state.files = files;
                    state.stamps = stamps;
                    bool previously_available = state.values != null;
                    state.values = load(files);
                    if (!previously_available)
                        state.revision = -1;
                }
                if (state.values != null && state.revision != data.compilation_revision)
                {
                    state.aliases = aliases(data, state);
                    state.revision = data.compilation_revision;
                }
                return new(state.values, state.aliases);
            }
            catch (Exception error)
            {
                Debug.WriteLine(error);
                return new(null, new HashSet<string>());
            }
        }
    }

    private static IReadOnlySet<string> aliases(UndertaleData data, cache state)
    {
        var next = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string encoded in Mewsrc.capture_records(data))
        {
            if (!state.macro_owners.TryGetValue(encoded, out string owner))
                owner = Mewsrc.TryDecodeEmbeddedSourceRecord(encoded, out var record) &&
                    record?.Source?.Contains("#macro", StringComparison.Ordinal) == true ? record.CodeName : null;
            next[encoded] = owner;
        }
        state.macro_owners = next;
        var owners = next.Values.Where(name => name != null).ToHashSet(StringComparer.Ordinal);
        if (owners.Count == 0)
            return new HashSet<string>(StringComparer.Ordinal);
        var global = new GlobalDecompileContext(data);
        var definitions = new List<CompileContext.MacroSource>();
        foreach (var code in data.Code.Where(code => code?.ParentEntry == null && owners.Contains(code?.Name?.Content)))
        {
            try
            {
                string raw = new Underanalyzer.Decompiler.DecompileContext(global, code, data.ToolInfo.DecompilerSettings).DecompileToString();
                var resolved = Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false);
                if (resolved.Provenance == "underanalyzer-decompiled")
                    continue;
                definitions.Add(new CompileContext(resolved.Source, CompileScriptKind.Script, null, global).scan_macros());
            }
            catch (Exception error)
            {
                Debug.WriteLine(error);
            }
        }
        return find_aliases(definitions);
    }

    internal static IReadOnlySet<string> find_aliases(IEnumerable<CompileContext.MacroSource> sources)
    {
        var definitions = sources.SelectMany(source => source.Definitions)
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(group => (Name: group.Key, Values: group.Select(pair => pair.Value.Source.Trim()).Distinct(StringComparer.Ordinal).ToArray()))
            .Where(group => group.Values.Length == 1 && identifier.IsMatch(group.Values[0]))
            .ToDictionary(group => group.Name, group => group.Values[0], StringComparer.Ordinal);
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in definitions.Keys)
        {
            string current = name;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (visited.Add(current) && definitions.TryGetValue(current, out string next))
            {
                if (next is "lang_get_value" or "lang_get_value_newline")
                {
                    result.Add(name);
                    break;
                }
                current = next;
            }
        }
        return result;
    }
}
