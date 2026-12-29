using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;
using System;

namespace UndertaleModTool.Collaboration
{
    internal static class RenameJournal
    {
        internal const string Path = ".mmmt/function-renames.json";
        internal static bool IsManifestPath(string? path) =>
            string.Equals(path, Path, StringComparison.OrdinalIgnoreCase);

        internal const int Version = 2;
        internal const int MaxTransactions = 256;
        internal const int MaxBytes = 4 * 1024 * 1024;

        internal sealed record Slot(int CodeIndex, int FunctionIndex, int ScriptIndex,
            string From, string To);
        internal sealed record Root(int CodeIndex, string CodeName,
            string BeforeSha256, string AfterSha256);
        internal sealed record Transaction(string Id, Slot[] Renames, Root[] Roots);
        private sealed record Document(int Version, Transaction[] Transactions);

        internal static Transaction[] Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaxBytes)
                throw new InvalidDataException();
            Document? document;
            try
            {
                document = JsonSerializer.Deserialize<Document>(json);
            }
            catch (JsonException)
            {
                throw new InvalidDataException();
            }
            if (document == null || document.Version != Version ||
                document.Transactions == null || document.Transactions.Length == 0 ||
                document.Transactions.Length > MaxTransactions)
                throw new InvalidDataException();

            string previous = string.Empty;
            var code = new Dictionary<int, string>();
            var functions = new Dictionary<int, string>();
            var scripts = new Dictionary<int, string>();
            var codeToFunction = new Dictionary<int, int>();
            var codeToScript = new Dictionary<int, int>();
            var functionToCode = new Dictionary<int, int>();
            var scriptToCode = new Dictionary<int, int>();
            foreach (Transaction transaction in document.Transactions)
            {
                Validate(transaction.Renames);
                ValidateRoots(transaction.Roots);
                string expected = Hash(previous, transaction.Renames, transaction.Roots);
                if (!string.Equals(transaction.Id, expected, StringComparison.Ordinal))
                    throw new InvalidDataException();
                foreach (Slot slot in transaction.Renames)
                {
                    if (!ConsistentPair(codeToFunction, slot.CodeIndex, slot.FunctionIndex) ||
                        !ConsistentPair(codeToScript, slot.CodeIndex, slot.ScriptIndex) ||
                        !ConsistentPair(functionToCode, slot.FunctionIndex, slot.CodeIndex) ||
                        !ConsistentPair(scriptToCode, slot.ScriptIndex, slot.CodeIndex))
                        throw new InvalidDataException();
                    if (code.TryGetValue(slot.CodeIndex, out string? existingCode) &&
                        !string.Equals(existingCode, slot.From, StringComparison.Ordinal))
                        throw new InvalidDataException();
                    if (functions.TryGetValue(slot.FunctionIndex, out string? existingFunction) &&
                        !string.Equals(existingFunction, slot.From, StringComparison.Ordinal))
                        throw new InvalidDataException();
                    if (scripts.TryGetValue(slot.ScriptIndex, out string? existingScript) &&
                        !string.Equals(existingScript, slot.From, StringComparison.Ordinal))
                        throw new InvalidDataException();
                }
                foreach (Slot slot in transaction.Renames)
                {
                    code[slot.CodeIndex] = slot.To;
                    functions[slot.FunctionIndex] = slot.To;
                    scripts[slot.ScriptIndex] = slot.To;
                }
                previous = expected;
            }
            return document.Transactions;
        }

        internal static Transaction Append(IReadOnlyList<Transaction> existing,
            IReadOnlyList<Slot> requested, IReadOnlyList<Root> roots, out string json)
        {
            if (existing == null || existing.Count >= MaxTransactions)
                throw new InvalidDataException();
            Slot[] entries = requested?.ToArray() ?? throw new InvalidDataException();
            Validate(entries);
            Root[] changed = roots?.ToArray() ?? throw new InvalidDataException();
            ValidateRoots(changed);
            string previous = existing.Count == 0 ? string.Empty : existing[^1].Id;
            Transaction next = new(Hash(previous, entries, changed), entries, changed);
            Transaction[] combined = existing.Append(next).ToArray();
            json = Serialize(combined);
            return next;
        }

        internal static string Serialize(IReadOnlyList<Transaction> transactions)
        {
            if (transactions == null || transactions.Count == 0 ||
                transactions.Count > MaxTransactions)
                throw new InvalidDataException();
            string json = JsonSerializer.Serialize(new Document(Version,
                transactions.ToArray()));
            if (Encoding.UTF8.GetByteCount(json) > MaxBytes)
                throw new InvalidDataException();
            Parse(json);
            return json;
        }

        internal static int find_progress(IReadOnlyList<Transaction> transactions,
            IReadOnlyList<string> codeNames, IReadOnlyList<string> functionNames,
            IReadOnlyList<string> scriptNames, IReadOnlyList<int>? scriptCodeIndices = null)
        {
            if (transactions == null || transactions.Count == 0 ||
                codeNames == null || functionNames == null || scriptNames == null ||
                (scriptCodeIndices != null && scriptCodeIndices.Count != scriptNames.Count))
                throw new InvalidDataException();
            Parse(Serialize(transactions));
            var code = new Dictionary<int, string>();
            var functions = new Dictionary<int, string>();
            var scripts = new Dictionary<int, string>();
            var codeToFunction = new Dictionary<int, int>();
            var codeToScript = new Dictionary<int, int>();
            var functionToCode = new Dictionary<int, int>();
            var scriptToCode = new Dictionary<int, int>();
            var actualCodeIndices = new Dictionary<int, int>();
            var actualToJournalCode = new Dictionary<int, int>();
            foreach (Transaction transaction in transactions)
            {
                foreach (Slot slot in transaction.Renames)
                {
                    if (slot.FunctionIndex >= functionNames.Count ||
                        slot.ScriptIndex >= scriptNames.Count ||
                        !ConsistentPair(codeToFunction, slot.CodeIndex, slot.FunctionIndex) ||
                        !ConsistentPair(codeToScript, slot.CodeIndex, slot.ScriptIndex) ||
                        !ConsistentPair(functionToCode, slot.FunctionIndex, slot.CodeIndex) ||
                        !ConsistentPair(scriptToCode, slot.ScriptIndex, slot.CodeIndex))
                        throw new InvalidDataException();
                    int actualCodeIndex = scriptCodeIndices == null ? slot.CodeIndex : scriptCodeIndices[slot.ScriptIndex];
                    if (actualCodeIndex < 0 || actualCodeIndex >= codeNames.Count ||
                        !ConsistentPair(actualCodeIndices, slot.CodeIndex, actualCodeIndex) ||
                        !ConsistentPair(actualToJournalCode, actualCodeIndex, slot.CodeIndex))
                        throw new InvalidDataException();
                    code.TryAdd(slot.CodeIndex, slot.From);
                    functions.TryAdd(slot.FunctionIndex, slot.From);
                    scripts.TryAdd(slot.ScriptIndex, slot.From);
                }
            }

            int matches = 0;
            int progress = -1;
            void Match(int index)
            {
                bool Equals(IReadOnlyDictionary<int, string> expected,
                    IReadOnlyList<string> actual) => expected.All(item =>
                        string.Equals(actual[item.Key], "gml_Script_" + item.Value,
                            StringComparison.Ordinal));
                if (!code.All(item => string.Equals(codeNames[actualCodeIndices[item.Key]],
                        "gml_Script_" + item.Value, StringComparison.Ordinal)) ||
                    !Equals(functions, functionNames) || !Equals(scripts, scriptNames))
                    return;
                matches++;
                progress = index;
            }

            Match(0);
            for (int i = 0; i < transactions.Count; i++)
            {
                foreach (Slot slot in transactions[i].Renames)
                {
                    if (!string.Equals(code[slot.CodeIndex], slot.From,
                            StringComparison.Ordinal) ||
                        !string.Equals(functions[slot.FunctionIndex], slot.From,
                            StringComparison.Ordinal) ||
                        !string.Equals(scripts[slot.ScriptIndex], slot.From,
                            StringComparison.Ordinal))
                        throw new InvalidDataException();
                }
                foreach (Slot slot in transactions[i].Renames)
                {
                    code[slot.CodeIndex] = slot.To;
                    functions[slot.FunctionIndex] = slot.To;
                    scripts[slot.ScriptIndex] = slot.To;
                }
                Match(i + 1);
            }
            if (matches != 1)
                throw new InvalidDataException();
            return progress;
        }

        internal static IReadOnlyDictionary<int, int> find_done_roots(
            IReadOnlyList<Transaction> transactions, int previousCount,
            IReadOnlyList<string> codeNames)
        {
            if (transactions == null || codeNames == null || previousCount < 0 ||
                previousCount >= transactions.Count)
                throw new InvalidDataException();
            Parse(Serialize(transactions));
            var names = codeNames.Select((name, index) => (name, index))
                .Where(item => !string.IsNullOrEmpty(item.name))
                .ToLookup(item => item.name, item => item.index, StringComparer.Ordinal);
            var resolved = new Dictionary<int, int>();
            var reverse = new Dictionary<int, int>();
            for (int i = previousCount; i < transactions.Count; i++)
            {
                foreach (Root root in transactions[i].Roots)
                {
                    string name = root.CodeName;
                    for (int k = i; k < transactions.Count; k++)
                    {
                        Slot? slot = transactions[k].Renames.SingleOrDefault(
                            entry => entry.CodeIndex == root.CodeIndex);
                        if (slot == null)
                            continue;
                        if (!string.Equals(name, "gml_Script_" + slot.From, StringComparison.Ordinal))
                            throw new InvalidDataException();
                        name = "gml_Script_" + slot.To;
                    }
                    int[] matches = names[name].ToArray();
                    if (matches.Length != 1 ||
                        !ConsistentPair(resolved, root.CodeIndex, matches[0]) ||
                        !ConsistentPair(reverse, matches[0], root.CodeIndex))
                        throw new InvalidDataException();
                }
            }
            return resolved;
        }

        private static bool ConsistentPair(Dictionary<int, int> pairs,
            int index, int related)
        {
            if (pairs.TryGetValue(index, out int existing))
                return existing == related;
            pairs.Add(index, related);
            return true;
        }

        private static void Validate(IReadOnlyList<Slot> entries)
        {
            if (entries == null || entries.Count is < 1 or > 10)
                throw new InvalidDataException();
            var code = new HashSet<int>();
            var funcs = new HashSet<int>();
            var scripts = new HashSet<int>();
            var from = new HashSet<string>(StringComparer.Ordinal);
            var to = new HashSet<string>(StringComparer.Ordinal);
            foreach (Slot entry in entries)
            {
                if (entry == null || entry.CodeIndex < 0 ||
                    entry.FunctionIndex < 0 || entry.ScriptIndex < 0 ||
                    !ValidName(entry.From) || !ValidName(entry.To) ||
                    string.Equals(entry.From, entry.To, StringComparison.Ordinal) ||
                    !code.Add(entry.CodeIndex) || !funcs.Add(entry.FunctionIndex) ||
                    !scripts.Add(entry.ScriptIndex) || !from.Add(entry.From) ||
                    !to.Add(entry.To))
                    throw new InvalidDataException();
            }
        }

        private static void ValidateRoots(IReadOnlyList<Root> roots)
        {
            if (roots == null || roots.Count < 1 || roots.Count > 10000)
                throw new InvalidDataException();
            var indexes = new HashSet<int>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Root root in roots)
            {
                if (root == null || root.CodeIndex < 0 ||
                    string.IsNullOrWhiteSpace(root.CodeName) ||
                    root.CodeName.Length > 256 ||
                    !indexes.Add(root.CodeIndex) || !names.Add(root.CodeName) ||
                    !ValidSha256(root.BeforeSha256) ||
                    !ValidSha256(root.AfterSha256) ||
                    string.Equals(root.BeforeSha256, root.AfterSha256,
                        StringComparison.Ordinal))
                    throw new InvalidDataException();
            }
        }

        private static bool ValidSha256(string value) =>
            value != null && value.Length == 64 &&
            value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

        private static bool ValidName(string name) =>
            name != null && name.Length <= 128 &&
            Regex.IsMatch(name, @"\A[A-Za-z_][A-Za-z0-9_]*\z");

        private static string Hash(string previous, IReadOnlyList<Slot> entries,
            IReadOnlyList<Root> roots)
        {
            string normalized = JsonSerializer.Serialize(entries);
            string sources = JsonSerializer.Serialize(roots);
            byte[] content = Encoding.UTF8.GetBytes("MMMT:function-renames:2\n" +
                previous + "\n" + normalized + "\n" + sources);
            return Convert.ToHexString(SHA256.HashData(content));
        }
    }
}
