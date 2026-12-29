using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using Underanalyzer.Decompiler;

namespace UndertaleModTool.Collaboration
{
    internal static class AssetRenameSourceValidation
    {
        private const int MaxSourceBytes = 4 * 1024 * 1024;
        internal sealed record SourceRecord(UndertaleString Value, string Original, string CodeName,
            int Version, string Signature, string Source);
        internal sealed record SourceChange(SourceRecord[] Records, string CodeName, string Source, string Raw);
        internal static string RewriteIdentifiers(string source, IReadOnlyDictionary<string, string> names)
        {
            return RewriteIdentifiers(source, word => names.TryGetValue(word, out string name) ? name : word);
        }

        internal static string RewriteIdentifiers(string source, Func<string, string> replace)
        {
            var output = new StringBuilder(source.Length);
            int cursor = 0;
            char previous = '\0';
            for (int i = 0; i < source.Length;)
            {
                char c = source[i];
                char next = i + 1 < source.Length ? source[i + 1] : '\0';
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '/' && next == '/')
                {
                    i += 2;
                    while (i < source.Length && source[i] is not ('\r' or '\n')) i++;
                    continue;
                }
                if (c == '/' && next == '*')
                {
                    int end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? source.Length : end + 2;
                    continue;
                }
                if (c is '\'' or '"' || (c is '@' or '$' && next is '\'' or '"'))
                {
                    bool verbatim = c == '@';
                    if (c is '@' or '$') c = source[++i];
                    i++;
                    while (i < source.Length)
                    {
                        char q = source[i++];
                        if (!verbatim && q == '\\' && i < source.Length) { i++; continue; }
                        if (q == c) break;
                    }
                    previous = c;
                    continue;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    int start = i++;
                    while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) i++;
                    string word = source[start..i];
                    string name = previous == '.' ? word : replace(word);
                    if (word != name)
                    {
                        output.Append(source, cursor, start - cursor).Append(name);
                        cursor = i;
                    }
                    previous = source[i - 1];
                    continue;
                }
                previous = c;
                i++;
            }
            if (cursor == 0) return source;
            return output.Append(source, cursor, source.Length - cursor).ToString();
        }

        internal static SourceRecord ReadRecord(UndertaleString value)
        {
            string text = value?.Content;
            if (text == null || (!text.StartsWith("mewsrc:1:", StringComparison.Ordinal) &&
                !text.StartsWith("mewsrc:2:", StringComparison.Ordinal))) return null;
            string[] parts = text.Split(':', 5);
            if (parts.Length != 5) throw new InvalidDataException("Invalid authored source record.");
            string codeName = Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]));
            using var input = new MemoryStream(Convert.FromBase64String(parts[4]));
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            byte[] buffer = new byte[16384];
            int count;
            while ((count = gzip.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + count > MaxSourceBytes) throw new InvalidDataException(codeName);
                output.Write(buffer, 0, count);
            }
            return new SourceRecord(value, text, codeName, int.Parse(parts[1]), parts[3],
                new UTF8Encoding(false, true).GetString(output.ToArray()));
        }

        internal static string Encode(SourceRecord record, string raw, string source)
        {
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, CompressionLevel.Optimal, true))
                gzip.Write(Encoding.UTF8.GetBytes(source));
            return "mewsrc:2:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(record.CodeName)) + ":" +
                Mewsrc.BuildCommentSourceSignature(raw) + ":" + Convert.ToBase64String(output.ToArray());
        }

        internal static List<SourceChange> PrepareChanges(UndertaleData data,
            IReadOnlyDictionary<string, string> replacements, ISet<string> currentRoots, bool onlyInvalidated = false)
        {
            var changes = new List<SourceChange>();
            if (replacements.Count > 0)
            {
                var records = data.Strings.Select(ReadRecord).Where(record => record != null).ToLookup(record => record.CodeName, StringComparer.Ordinal);
                if (!records.Any()) return changes;
                var roots = data.Code.Where(code => code?.ParentEntry == null && code?.Name?.Content != null)
                    .ToLookup(code => code.Name.Content, StringComparer.Ordinal);
                var context = new GlobalDecompileContext(data);
                foreach (var group in records)
                {
                    if (!group.Any(record => RewriteIdentifiers(record.Source, replacements) != record.Source)) continue;
                    var candidates = roots[group.Key].ToArray();
                    if (candidates.Length == 0) continue;
                    if (candidates.Length != 1) throw new InvalidDataException("Ambiguous authored source: " + group.Key);
                    string raw = new DecompileContext(context, candidates[0], data.ToolInfo.DecompilerSettings).DecompileToString();
                    string canonical = Mewsrc.BuildCommentSourceSignature(raw);
                    string legacy = Mewsrc.BuildSignature(raw);
                    var verified = group.Where(record => string.Equals(record.Signature, record.Version == 2 ? canonical : legacy,
                        StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (onlyInvalidated && verified.Length > 0) continue;
                    var pool = verified.Length > 0 ? verified : group.ToArray();
                    int version = pool.Max(record => record.Version);
                    var preferred = pool.Where(record => record.Version == version).ToArray();
                    var sources = preferred.Select(record => record.Source).Distinct(StringComparer.Ordinal).ToArray();
                    if (sources.Length != 1) throw new InvalidDataException("Conflicting authored source records: " + group.Key);
                    string source = RewriteIdentifiers(sources[0], replacements);
                    if (source == sources[0]) continue;
                    if (currentRoots != null && !currentRoots.Contains(group.Key))
                        throw new InvalidOperationException("Could not persist source text for " + group.Key);
                    changes.Add(new SourceChange(group.ToArray(), group.Key, source, raw));
                }
                ValidateCompiled(data, changes);
            }
            return changes;
        }

        private static string Instructions(UndertaleCode code) => string.Join("\n", code.Instructions.Select(instruction => instruction.ToString(code, 0)));

        private static void ValidateCompiled(UndertaleData data, IReadOnlyList<SourceChange> changes)
        {
            if (changes.Count == 0) return;
            var entries = data.Code.Where(code => code.ParentEntry == null).ToLookup(code => code.Name.Content, StringComparer.Ordinal);
            var roots = changes.ToDictionary(change => change.CodeName, change => entries[change.CodeName].Single(), StringComparer.Ordinal);
            var before = changes.ToDictionary(change => change.CodeName, change => Instructions(roots[change.CodeName]), StringComparer.Ordinal);
            var inventory = AssetRename.Inventory(data);
            var compiler = new CompileGroup(data);
            foreach (var change in changes)
                compiler.QueueCodeReplace(roots[change.CodeName], change.Source, false);
            var transaction = CompilerResourceTransaction.capture(data, roots.Values);
            transaction.RecordList(data.GameObjects);
            var done = new InvalidOperationException();
            try
            {
                var result = compiler.compile_transactional(transaction, () =>
                {
                    if (!inventory.SequenceEqual(AssetRename.Inventory(data)))
                        throw new InvalidOperationException("Resource rename validation changed the WIN inventory.");
                    var context = new GlobalDecompileContext(data);
                    foreach (var change in changes)
                    {
                        var code = data.Code.Single(entry => entry.ParentEntry == null && entry.Name.Content == change.CodeName);
                        string raw = new DecompileContext(context, code, data.ToolInfo.DecompilerSettings).DecompileToString();
                        if (raw != change.Raw || Instructions(code) != before[change.CodeName])
                            throw new InvalidOperationException("Resource rename would change compiled code: " + change.CodeName);
                    }
                    throw done;
                });
                if (!result.Successful)
                    throw new InvalidOperationException("Resource rename source validation failed: " + result.PrintAllErrors(false));
                throw new InvalidOperationException();
            }
            catch (Exception error)
            {
                var failure = transaction.Rollback(error);
                if (!ReferenceEquals(failure, error))
                    throw failure;
                if (!ReferenceEquals(error, done))
                    throw;
            }
        }

        internal static void ApplyChanges(UndertaleData data, IEnumerable<SourceChange> changes,
            UndertaleModLib.Compiler.ResourceTransaction transaction)
        {
            foreach (var change in changes)
                Mewsrc.rewrite_validated_rename_records(data, change.CodeName, change.Records.Select(record =>
                    (record.Value, record.Original, Encode(record, change.Raw, change.Source))).ToArray(), transaction);
        }
    }
}
