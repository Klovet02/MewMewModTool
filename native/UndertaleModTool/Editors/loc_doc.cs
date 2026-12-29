using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;

namespace UndertaleModTool;

internal sealed class loc_doc
{
    internal sealed record entry(string Key, string Raw, int Start, int End, int KeyStart, int KeyLength, int ValueStart, int ValueLength);
    internal sealed record lang_file(string Path, string Label)
    {
        public override string ToString() => Label;
    }

    private enum doc_kind { txt, flat_json, tree_json, csv }

    private static readonly Regex txt_key = new(@"^[A-Za-z_][A-Za-z0-9_.-]*$");
    private static readonly JsonSerializerOptions json_options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly doc_kind kind;
    private readonly bool json;
    private readonly string path;
    private readonly Encoding encoding;
    private readonly byte[] preamble;
    private byte[] baseline;
    private string text;
    private string saved_text;
    private readonly bool allow_top_json_edits;
    private int close;
    private List<bool> csv_quoted = [];
    private List<(int Start, int End)> top_members = [];
    private Dictionary<int, int> top_entry_index = [];
    internal IReadOnlyList<entry> Entries { get; private set; }
    internal string Path => path;
    internal bool Dirty => text != saved_text;
    internal bool CanRenameKeys => kind is doc_kind.txt or doc_kind.flat_json;
    internal bool CanAddDelete => kind is doc_kind.txt or doc_kind.flat_json || allow_top_json_edits;
    internal bool CanModifyEntry(int index) =>
        kind is doc_kind.txt or doc_kind.flat_json ||
        (allow_top_json_edits && top_entry_index.ContainsKey(index));

    internal static lang_file[] files(string win)
    {
        if (string.IsNullOrWhiteSpace(win))
            return [];
        string root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(win));
        if (root == null)
            return [];
        var result = new List<lang_file>();
        string lang = System.IO.Path.Combine(root, "lang");
        if (Directory.Exists(lang))
            foreach (string candidate in Directory.EnumerateFiles(lang))
                if (System.IO.Path.GetExtension(candidate).Equals(".json", StringComparison.OrdinalIgnoreCase) &&
                    System.IO.Path.GetFileNameWithoutExtension(candidate).StartsWith("lang_", StringComparison.OrdinalIgnoreCase))
                    result.Add(new(candidate, System.IO.Path.GetRelativePath(root, candidate)));
        foreach (string folder in new[] { System.IO.Path.Combine(root, "data", "lang"), lang })
        {
            if (!Directory.Exists(folder))
                continue;
            var candidates = Directory.EnumerateFiles(folder).Where(candidate =>
                System.IO.Path.GetExtension(candidate).Equals(".txt", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (!candidates.Any(candidate => System.IO.Path.GetFileNameWithoutExtension(candidate).Equals("english", StringComparison.OrdinalIgnoreCase) ||
                System.IO.Path.GetFileNameWithoutExtension(candidate).StartsWith("english-", StringComparison.OrdinalIgnoreCase)))
                continue;
            foreach (string candidate in candidates)
                result.Add(new(candidate, System.IO.Path.GetRelativePath(root, candidate)));
        }
        string mindwave_loc = System.IO.Path.Combine(root, "loc");
        if (Directory.Exists(mindwave_loc))
            foreach (string dir in Directory.EnumerateDirectories(mindwave_loc))
            {
                string candidate = System.IO.Path.Combine(dir, "lang.json");
                if (File.Exists(candidate))
                    result.Add(new(candidate, System.IO.Path.GetRelativePath(root, candidate)));
            }
        string mesmalie_loc = System.IO.Path.Combine(root, "languages");
        if (Directory.Exists(mesmalie_loc))
            foreach (string dir in Directory.EnumerateDirectories(mesmalie_loc))
            {
                string candidate = System.IO.Path.Combine(dir, "text.json");
                if (File.Exists(candidate))
                    result.Add(new(candidate, System.IO.Path.GetRelativePath(root, candidate)));
            }
        string antonblast_loc = System.IO.Path.Combine(root, "localization");
        if (Directory.Exists(antonblast_loc))
            foreach (string candidate in Directory.EnumerateFiles(antonblast_loc, "*.csv", SearchOption.AllDirectories))
                if (csv_has_en_column(candidate))
                    result.Add(new(candidate, System.IO.Path.GetRelativePath(root, candidate)));
        return result.OrderBy(item => item.Label, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool is_tree_json_path(string file)
    {
        string name = System.IO.Path.GetFileName(file);
        string parent = System.IO.Path.GetDirectoryName(file);
        string grandparent = parent == null ? null : System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(parent));
        return (name.Equals("lang.json", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(grandparent, "loc", StringComparison.OrdinalIgnoreCase)) ||
               is_mesmalie_json_path(file);
    }

    private static bool is_mesmalie_json_path(string file)
    {
        string name = System.IO.Path.GetFileName(file);
        string parent = System.IO.Path.GetDirectoryName(file);
        string grandparent = parent == null ? null : System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(parent));
        return name.Equals("text.json", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(grandparent, "languages", StringComparison.OrdinalIgnoreCase);
    }

    private static bool csv_has_en_column(string file)
    {
        try
        {
            using var reader = new StreamReader(file, new UTF8Encoding(false, true), true);
            string header = reader.ReadLine();
            if (string.IsNullOrEmpty(header))
                return false;
            return header.Split(',').Any(col => string.Equals(col.Trim().Trim('"'), "EN", StringComparison.Ordinal));
        }
        catch
        {
            return false;
        }
    }

    private static byte[] mask_json_controls(byte[] utf8)
    {
        byte[] copy = null;
        bool in_string = false;
        bool escaped = false;
        for (int i = 0; i < utf8.Length; i++)
        {
            byte b = utf8[i];
            if (in_string)
            {
                if (escaped)
                    escaped = false;
                else if (b == (byte)'\\')
                    escaped = true;
                else if (b == (byte)'"')
                    in_string = false;
                else if (b < 0x20)
                {
                    copy ??= (byte[])utf8.Clone();
                    copy[i] = (byte)' ';
                }
            }
            else if (b == (byte)'"')
            {
                in_string = true;
            }
        }
        return copy ?? utf8;
    }

    internal loc_doc(string path)
    {
        this.path = path;
        string ext = System.IO.Path.GetExtension(path);
        json = ext.Equals(".json", StringComparison.OrdinalIgnoreCase);
        kind = ext.Equals(".csv", StringComparison.OrdinalIgnoreCase)
            ? doc_kind.csv
            : json
                ? (is_tree_json_path(path) ? doc_kind.tree_json : doc_kind.flat_json)
                : doc_kind.txt;
        allow_top_json_edits = kind == doc_kind.tree_json && is_mesmalie_json_path(path);
        if (new FileInfo(path).Length > 32 * 1024 * 1024)
            throw new InvalidDataException("Localization file is too large.");
        baseline = File.ReadAllBytes(path);
        using var stream = new MemoryStream(baseline);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
        text = reader.ReadToEnd();
        encoding = (Encoding)reader.CurrentEncoding.Clone();
        encoding.DecoderFallback = DecoderFallback.ExceptionFallback;
        encoding.EncoderFallback = EncoderFallback.ExceptionFallback;
        byte[] bom = encoding.GetPreamble();
        preamble = baseline.AsSpan().StartsWith(bom) ? bom : [];
        if (!encode(text).AsSpan().SequenceEqual(baseline))
            throw new InvalidDataException("Unsupported localization file encoding.");
        Entries = parse(text, out close, out csv_quoted, out top_members, out top_entry_index);
        saved_text = text;
    }

    private byte[] encode(string source)
    {
        byte[] body = encoding.GetBytes(source);
        return [.. preamble, .. body];
    }

    private List<entry> parse(string source, out int closing, out List<bool> quoted,
        out List<(int Start, int End)> members, out Dictionary<int, int> entry_to_member)
    {
        var result = new List<entry>();
        quoted = [];
        members = [];
        entry_to_member = [];
        closing = source.Length;
        if (kind == doc_kind.txt)
        {
            foreach (Match match in localization_files.parse_entries(source))
            {
                Group key = match.Groups["key"], value = match.Groups["value"];
                result.Add(new(key.Value, value.Value, match.Index, match.Index + match.Length,
                    key.Index, key.Length, value.Index, value.Length));
            }
        }
        else if (kind == doc_kind.csv)
        {
            result = parse_csv(source, out quoted);
        }
        else if (kind == doc_kind.tree_json)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(source);
            byte[] scan = mask_json_controls(utf8);
            var reader = new Utf8JsonReader(scan, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            int previous_byte = 0, previous_char = 0;
            int offset(long position)
            {
                int next = checked((int)position);
                previous_char += Encoding.UTF8.GetCharCount(utf8.AsSpan(previous_byte, next - previous_byte));
                previous_byte = next;
                return previous_char;
            }
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                throw new InvalidDataException("Expected a JSON object of localization strings.");
            closing = parse_root_tree_json(ref reader, source, offset, result, members, entry_to_member);
            if (reader.Read())
                throw new InvalidDataException("Invalid localization JSON.");
        }
        else
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(source);
            var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            int previous_byte = 0, previous_char = 0;
            int offset(long position)
            {
                int next = checked((int)position);
                previous_char += Encoding.UTF8.GetCharCount(utf8.AsSpan(previous_byte, next - previous_byte));
                previous_byte = next;
                return previous_char;
            }
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                throw new InvalidDataException("Expected a JSON object of localization strings.");
            bool ended = false;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    closing = offset(reader.TokenStartIndex);
                    ended = true;
                    break;
                }
                if (reader.TokenType != JsonTokenType.PropertyName)
                    throw new InvalidDataException("Expected a localization key.");
                string name = reader.GetString();
                int start = offset(reader.TokenStartIndex);
                int key_end = offset(reader.TokenStartIndex + reader.ValueSpan.Length + 2);
                if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                    throw new InvalidDataException("Expected a string for " + name + ".");
                int value_start = offset(reader.TokenStartIndex) + 1;
                int end = offset(reader.BytesConsumed);
                result.Add(new(name, source.Substring(value_start, end - 1 - value_start),
                    start, end, start, key_end - start, value_start, end - 1 - value_start));
            }
            if (!ended || reader.Read())
                throw new InvalidDataException("Invalid localization JSON.");
        }
        return result;
    }

    private static int parse_root_tree_json(ref Utf8JsonReader reader, string source,
        Func<long, int> offset, List<entry> result, List<(int Start, int End)> members,
        Dictionary<int, int> entry_to_member)
    {
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                return offset(reader.TokenStartIndex);
            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new InvalidDataException("Expected a localization key.");
            string prop = reader.GetString();
            int member_start = offset(reader.TokenStartIndex);
            int key_end = offset(reader.TokenStartIndex + reader.ValueSpan.Length + 2);
            if (!reader.Read())
                throw new InvalidDataException("Unexpected end of localization JSON.");
            int member_index = members.Count;
            if (reader.TokenType == JsonTokenType.String)
            {
                int value_start = offset(reader.TokenStartIndex) + 1;
                int end = offset(reader.BytesConsumed);
                string raw = source.Substring(value_start, end - 1 - value_start);
                int entry_index = result.Count;
                result.Add(new(prop, raw, member_start, end, member_start, key_end - member_start, value_start, end - 1 - value_start));
                members.Add((member_start, end));
                entry_to_member[entry_index] = member_index;
            }
            else
            {
                parse_json_value(ref reader, source, offset, prop, result);
                int end = offset(reader.BytesConsumed);
                members.Add((member_start, end));
            }
        }
        throw new InvalidDataException("Unterminated JSON object.");
    }

    private static void parse_json_value(ref Utf8JsonReader reader, string source,
        Func<long, int> offset, string prefix, List<entry> result)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
            {
                int value_start = offset(reader.TokenStartIndex) + 1;
                int end = offset(reader.BytesConsumed);
                string raw = source.Substring(value_start, end - 1 - value_start);
                result.Add(new(prefix, raw, value_start - 1, end, value_start - 1, 0, value_start, end - 1 - value_start));
                break;
            }
            case JsonTokenType.StartObject:
            {
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndObject)
                        return;
                    if (reader.TokenType != JsonTokenType.PropertyName)
                        throw new InvalidDataException("Expected a localization key.");
                    string prop = reader.GetString();
                    string next = prefix.Length == 0 ? prop : prefix + "/" + prop;
                    if (!reader.Read())
                        throw new InvalidDataException("Unexpected end of localization JSON.");
                    parse_json_value(ref reader, source, offset, next, result);
                }
                throw new InvalidDataException("Unterminated JSON object.");
            }
            case JsonTokenType.StartArray:
            {
                int index = 0;
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndArray)
                        return;
                    parse_json_value(ref reader, source, offset, prefix + "[" + index + "]", result);
                    index++;
                }
                throw new InvalidDataException("Unterminated JSON array.");
            }
            case JsonTokenType.Number:
            case JsonTokenType.True:
            case JsonTokenType.False:
            case JsonTokenType.Null:
                break;
            default:
                throw new InvalidDataException("Unsupported localization JSON token.");
        }
    }

    private static List<entry> parse_csv(string source, out List<bool> quoted)
    {
        var result = new List<entry>();
        quoted = [];
        int pos = 0;
        int len = source.Length;
        int en_index = -1;
        bool first_row = true;

        while (pos < len)
        {
            int row_start = pos;
            var cells = new List<(int Start, int End, bool Quoted, string Unescaped)>();
            while (true)
            {
                int cell_start = pos;
                bool is_quoted = pos < len && source[pos] == '"';
                var unescaped = new StringBuilder();
                if (is_quoted)
                {
                    pos++;
                    bool closed = false;
                    while (pos < len)
                    {
                        char c = source[pos++];
                        if (c == '"')
                        {
                            if (pos < len && source[pos] == '"')
                            {
                                unescaped.Append('"');
                                pos++;
                            }
                            else
                            {
                                closed = true;
                                break;
                            }
                        }
                        else
                            unescaped.Append(c);
                    }
                    if (!closed)
                        throw new InvalidDataException("Unterminated quoted CSV field.");
                }
                else
                {
                    while (pos < len && source[pos] != ',' && source[pos] != '\r' && source[pos] != '\n')
                        unescaped.Append(source[pos++]);
                }
                int cell_end = pos;
                cells.Add((cell_start, cell_end, is_quoted, unescaped.ToString()));
                if (pos < len && source[pos] == ',')
                {
                    pos++;
                    continue;
                }
                if (pos < len && source[pos] == '\r')
                    pos++;
                if (pos < len && source[pos] == '\n')
                    pos++;
                break;
            }
            if (first_row)
            {
                first_row = false;
                en_index = cells.FindIndex(c => string.Equals(c.Unescaped, "EN", StringComparison.Ordinal));
                if (en_index < 0)
                    throw new InvalidDataException("CSV localization file does not contain an EN column.");
                continue;
            }
            if (cells.Count <= en_index)
                continue;
            string row_key = cells[0].Unescaped.Trim();
            if (row_key.Length == 0)
                continue;
            var en = cells[en_index];
            string display = en.Unescaped.Replace("\r\n", "\\n").Replace("\r", "\\n").Replace("\n", "\\n");
            result.Add(new(row_key, display, row_start, pos, cells[0].Start, cells[0].End - cells[0].Start,
                en.Start, en.End - en.Start));
            quoted.Add(en.Quoted);
        }
        return result;
    }

    private string key_token(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidDataException("A localization key cannot be empty.");
        if (allow_top_json_edits && key.IndexOfAny(['/', '[', ']']) >= 0)
            throw new InvalidDataException("Top-level keys cannot contain '/', '[' or ']'.");
        if (json)
            return JsonSerializer.Serialize(key, json_options);
        if (!txt_key.IsMatch(key))
            throw new InvalidDataException("Invalid localization key.");
        return key;
    }

    private string raw_value(string raw)
    {
        if (raw == null)
            raw = "";
        if (raw.Contains('\r') || raw.Contains('\n'))
            raw = raw.Replace("\r\n", "\\n").Replace("\r", "\\n").Replace("\n", "\\n");
        return raw;
    }

    private List<(string Key, string Raw)> contents() => Entries.Select(item => (item.Key, item.Raw)).ToList();

    private void stage(string next, IReadOnlyList<(string Key, string Raw)> expected)
    {
        List<entry> parsed;
        int closing;
        List<bool> quoted;
        List<(int Start, int End)> members;
        Dictionary<int, int> entry_to_member;
        try
        {
            parsed = parse(next, out closing, out quoted, out members, out entry_to_member);
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Invalid localization entry. Escape quotation marks and backslashes as needed.");
        }
        if (!parsed.Select(item => (item.Key, item.Raw)).SequenceEqual(expected))
            throw new InvalidDataException("Invalid localization entry. Escape quotation marks and backslashes as needed.");
        text = next;
        Entries = parsed;
        close = closing;
        csv_quoted = quoted;
        top_members = members;
        top_entry_index = entry_to_member;
    }

    internal void save()
    {
        if (!Dirty)
            return;
        byte[] bytes = encode(text);
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(baseline))
            throw new IOException("The localization file changed on disk. Reload it before editing.");
        AtomicFileWrite.Write(path, stream => stream.Write(bytes), _ =>
        {
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(baseline))
                throw new IOException("The localization file changed on disk. Reload it before editing.");
        });
        baseline = bytes;
        saved_text = text;
    }

    internal void discard()
    {
        text = saved_text;
        Entries = parse(text, out close, out csv_quoted, out top_members, out top_entry_index);
    }

    private string newline => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    internal entry edit(int index, string key, string value)
    {
        var item = Entries[index];
        if (!CanModifyEntry(index) && key != item.Key)
            throw new InvalidDataException("Renaming keys is not supported for this localization entry.");
        string raw = value == item.Raw ? value : raw_value(value);
        string next = text;
        if (kind == doc_kind.csv)
        {
            bool wrap = csv_quoted[index] || raw.IndexOfAny([',', '"', '\r', '\n']) >= 0;
            string encoded = wrap ? "\"" + raw.Replace("\"", "\"\"") + "\"" : raw;
            next = next.Remove(item.ValueStart, item.ValueLength).Insert(item.ValueStart, encoded);
        }
        else
        {
            if (raw != item.Raw)
                next = next.Remove(item.ValueStart, item.ValueLength).Insert(item.ValueStart, raw);
            if (key != item.Key)
                next = next.Remove(item.KeyStart, item.KeyLength).Insert(item.KeyStart, key_token(key));
        }
        var expected = contents();
        expected[index] = (key, raw);
        stage(next, expected);
        return Entries[index];
    }

    internal void add(string key, string value)
    {
        if (!CanAddDelete)
            throw new InvalidDataException("Adding keys is not supported for this localization format.");
        string raw = raw_value(value);
        string token = key_token(key);
        string next;
        if (!json)
            next = text + (text.Length == 0 || text.EndsWith('\n') ? "" : newline) + token + " = \"" + raw + "\"" + newline;
        else if (allow_top_json_edits)
        {
            if (top_members.Count == 0)
                next = text.Insert(close, newline + "    " + token + ": \"" + raw + "\"" + newline);
            else
            {
                var last = top_members[^1];
                int line = text.LastIndexOf('\n', last.Start) + 1;
                string indent = text[line..last.Start];
                if (indent.Any(c => c != ' ' && c != '\t'))
                    indent = "    ";
                next = text.Insert(last.End, "," + newline + indent + token + ": \"" + raw + "\"");
            }
        }
        else if (Entries.Count == 0)
            next = text.Insert(close, newline + "    " + token + ": \"" + raw + "\"" + newline);
        else
        {
            var last = Entries[^1];
            int line = text.LastIndexOf('\n', last.Start) + 1;
            string indent = text[line..last.Start];
            if (indent.Any(c => c != ' ' && c != '\t'))
                indent = "    ";
            next = text.Insert(last.End, "," + newline + indent + token + ": \"" + raw + "\"");
        }
        var expected = contents();
        expected.Add((key, raw));
        stage(next, expected);
    }

    private int comma(int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (text[i] == ',')
                return i;
            if (text[i] != '/' || i + 1 >= end)
                continue;
            if (text[i + 1] == '/')
            {
                int next = text.IndexOf('\n', i + 2);
                i = next < 0 ? end : next;
            }
            else if (text[i + 1] == '*')
            {
                int next = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = next < 0 ? end : next + 1;
            }
        }
        return -1;
    }

    internal void delete(int index)
    {
        if (!CanModifyEntry(index))
            throw new InvalidDataException("Deleting this localization entry is not supported.");
        var item = Entries[index];
        string next;
        if (!json)
        {
            int end = item.End;
            if (end < text.Length && text[end] == '\n')
                end++;
            next = text.Remove(item.Start, end - item.Start);
        }
        else if (allow_top_json_edits)
        {
            int member_index = top_entry_index[index];
            var member = top_members[member_index];
            int following = comma(member.End, member_index + 1 < top_members.Count ? top_members[member_index + 1].Start : close);
            int preceding = member_index == 0 ? -1 : comma(top_members[member_index - 1].End, member.Start);
            if (following >= 0)
                next = text.Remove(following, 1).Remove(member.Start, member.End - member.Start);
            else if (preceding >= 0)
                next = text.Remove(member.Start, member.End - member.Start).Remove(preceding, 1);
            else
                next = text.Remove(member.Start, member.End - member.Start);
        }
        else
        {
            int following = comma(item.End, index + 1 < Entries.Count ? Entries[index + 1].Start : close);
            int preceding = index == 0 ? -1 : comma(Entries[index - 1].End, item.Start);
            if (following >= 0)
                next = text.Remove(following, 1).Remove(item.Start, item.End - item.Start);
            else if (preceding >= 0)
                next = text.Remove(item.Start, item.End - item.Start).Remove(preceding, 1);
            else
                next = text.Remove(item.Start, item.End - item.Start);
        }
        var expected = contents();
        expected.RemoveAt(index);
        stage(next, expected);
    }
}
