using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System;
using UndertaleModLib;

namespace UndertaleModTool.Collaboration
{
    internal static class RenameTracking
    {
        private const string PendingRelativePath = ".mmmt-bridge/function-renames-pending.json";
        private sealed record PendingDocument(string WinPath, string WorkspaceRoot,
            string PreviousHash, string TransactionId);

        internal sealed class Pending
        {
            private readonly UndertaleData data;
            private readonly string root;
            private readonly string winPath;
            private readonly string prior;
            private readonly string next;
            private readonly string pendingPath;
            private readonly string transactionId;
            private bool started;
            private bool completed;

            internal Pending(UndertaleData data, string root, string winPath, string prior,
                string next, string pendingPath, string transactionId)
            {
                this.data = data;
                this.root = root;
                this.winPath = winPath;
                this.prior = prior;
                this.next = next;
                this.pendingPath = pendingPath;
                this.transactionId = transactionId;
            }

            internal void MarkMutationStarted()
            {
                started = true;
            }

            internal void AbortBeforeMutation()
            {
                if (started || completed)
                    return;
                if (File.Exists(pendingPath))
                {
                    ValidatePending(pendingPath, winPath, root,
                        Hash(prior), transactionId);
                    File.Delete(pendingPath);
                }
                completed = true;
            }

            internal void RollbackAfterMutation()
            {
                if (completed || !started)
                    throw new InvalidDataException();
                ValidatePending(pendingPath, winPath, root, Hash(prior), transactionId);
                string manifestPath = ManifestPath(root);
                string current = ReadExisting(manifestPath);
                if (!string.Equals(current, prior, StringComparison.Ordinal))
                {
                    if (!string.Equals(current, next, StringComparison.Ordinal))
                        throw new InvalidDataException();
                    if (string.IsNullOrEmpty(prior))
                        File.Delete(manifestPath);
                    else
                        WriteAtomically(manifestPath, prior);
                }
                File.Delete(pendingPath);
                completed = true;
            }

            internal void Complete()
            {
                if (completed || !started)
                    throw new InvalidDataException();
                ValidatePending(pendingPath, winPath, root,
                    Hash(prior), transactionId);
                string manifestPath = ManifestPath(root);
                if (!string.Equals(ReadExisting(manifestPath), prior, StringComparison.Ordinal))
                    throw new InvalidDataException();
                var transactions = RenameJournal.Parse(next);
                int progress = RenameJournal.find_progress(
                    transactions, Names(data.Code), Names(data.Functions), Names(data.Scripts));
                if (progress != transactions.Length)
                    throw new InvalidDataException();
                WriteAtomically(manifestPath, next);
                File.Delete(pendingPath);
                completed = true;
            }
        }

        internal static Pending? Begin(UndertaleData data, string winPath,
            NativeSearchReplace.Plan plan,
            IReadOnlyList<NativeSearchReplace.SourceChange> changes)
        {
            if (data == null || plan == null || changes == null ||
                !ReferenceEquals(data, plan.Data) ||
                string.IsNullOrWhiteSpace(winPath) ||
                !WinTracking.IsEnabled(winPath))
                return null;
            string root = WinTracking.GetWorkspace(winPath);
            if (string.IsNullOrWhiteSpace(root))
                throw new InvalidDataException();
            root = WinTracking.ValidateWorkspace(root);
            winPath = Path.GetFullPath(winPath);
            RecoverCompleted(data, winPath, root);

            string manifestPath = ManifestPath(root);
            string prior = ReadExisting(manifestPath);
            var existing = string.IsNullOrEmpty(prior)
                ? Array.Empty<RenameJournal.Transaction>()
                : RenameJournal.Parse(prior);
            if (existing.Length > 0 &&
                RenameJournal.find_progress(existing,
                    Names(data.Code), Names(data.Functions), Names(data.Scripts)) != existing.Length)
                throw new InvalidDataException();

            const string prefix = "gml_Script_";
            var entries = new List<RenameJournal.Slot>();
            foreach (NativeSearchReplace.Rename rename in plan.FunctionRenames)
            {
                if (!rename.From.StartsWith(prefix, StringComparison.Ordinal) ||
                    !rename.To.StartsWith(prefix, StringComparison.Ordinal))
                    throw new InvalidDataException();
                NativeSearchReplace.Rename code = plan.CodeRenames.Single(x =>
                    string.Equals(x.From, rename.From, StringComparison.Ordinal) &&
                    string.Equals(x.To, rename.To, StringComparison.Ordinal));
                NativeSearchReplace.Rename script = plan.ScriptRenames.Single(x =>
                    string.Equals(x.From, rename.From, StringComparison.Ordinal) &&
                    string.Equals(x.To, rename.To, StringComparison.Ordinal));
                int codeIndex = IndexOfReference(data.Code, code.Entry);
                int functionIndex = IndexOfReference(data.Functions, rename.Entry);
                int scriptIndex = IndexOfReference(data.Scripts, script.Entry);
                if (codeIndex < 0 || functionIndex < 0 || scriptIndex < 0)
                    throw new InvalidDataException();
                entries.Add(new RenameJournal.Slot(codeIndex,
                    functionIndex, scriptIndex, rename.From[prefix.Length..],
                    rename.To[prefix.Length..]));
            }
            var roots = new List<RenameJournal.Root>();
            foreach (NativeSearchReplace.SourceChange change in changes)
            {
                if (change.Entry == null || change.OriginalSource == null ||
                    change.ReplacedSource == null ||
                    !plan.CodeRoots.Any(entry => ReferenceEquals(entry, change.Entry)))
                    throw new InvalidDataException();
                int index = IndexOfReference(data.Code, change.Entry);
                if (index < 0)
                    throw new InvalidDataException();
                roots.Add(new RenameJournal.Root(
                    index, change.CodeName, Hash(change.OriginalSource),
                    Hash(change.ReplacedSource)));
            }
            var transaction = RenameJournal.Append(existing, entries,
                roots, out string next);
            var probeCode = Names(data.Code);
            var probeFunctions = Names(data.Functions);
            var probeScripts = Names(data.Scripts);
            foreach (var slot in transaction.Renames)
                if (!string.Equals(probeCode[slot.CodeIndex], prefix + slot.From,
                        StringComparison.Ordinal) ||
                    !string.Equals(probeFunctions[slot.FunctionIndex], prefix + slot.From,
                        StringComparison.Ordinal) ||
                    !string.Equals(probeScripts[slot.ScriptIndex], prefix + slot.From,
                        StringComparison.Ordinal))
                    throw new InvalidDataException();

            string pendingPath = PendingPath(root);
            if (File.Exists(pendingPath))
                throw new InvalidDataException();
            var pending = new PendingDocument(winPath, root, Hash(prior), transaction.Id);
            string content = JsonSerializer.Serialize(pending);
            WriteNew(pendingPath, content);
            return new Pending(data, root, winPath, prior, next, pendingPath, transaction.Id);
        }

        internal static void VerifyReady(UndertaleData data, string winPath, string root, bool recoverCompleted = true)
        {
            if (data == null || string.IsNullOrWhiteSpace(winPath) ||
                string.IsNullOrWhiteSpace(root))
                throw new InvalidDataException();
            root = WinTracking.ValidateWorkspace(root);
            winPath = Path.GetFullPath(winPath);
            if (recoverCompleted)
                RecoverCompleted(data, winPath, root);
            if (File.Exists(PendingPath(root)))
                throw new InvalidDataException();
            string existing = ReadExisting(ManifestPath(root));
            if (string.IsNullOrEmpty(existing))
                return;
            var transactions = RenameJournal.Parse(existing);
            var codeIndices = Enumerable.Repeat(-1, data.Scripts.Count).ToArray();
            foreach (int scriptIndex in transactions.SelectMany(transaction => transaction.Renames)
                         .Select(slot => slot.ScriptIndex).Distinct())
            {
                if (scriptIndex >= data.Scripts.Count || data.Scripts[scriptIndex]?.Code == null)
                    throw new InvalidDataException();
                codeIndices[scriptIndex] = IndexOfReference(data.Code, data.Scripts[scriptIndex].Code);
            }
            if (RenameJournal.find_progress(transactions,
                    Names(data.Code), Names(data.Functions), Names(data.Scripts), codeIndices) != transactions.Length)
                throw new InvalidDataException();
        }

        private static void RecoverCompleted(UndertaleData data, string winPath, string root)
        {
            string path = PendingPath(root);
            if (!File.Exists(path))
                return;
            ValidateFile(path);
            PendingDocument? pending;
            try
            {
                pending = JsonSerializer.Deserialize<PendingDocument>(File.ReadAllText(path));
            }
            catch (JsonException)
            {
                throw new InvalidDataException();
            }
            if (pending == null ||
                !string.Equals(pending.WinPath, winPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(pending.WorkspaceRoot, root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            string existing = ReadExisting(ManifestPath(root));
            if (string.IsNullOrEmpty(existing))
                throw new InvalidDataException();
            var transactions = RenameJournal.Parse(existing);
            string previous = transactions.Length == 1 ? string.Empty :
                RenameJournal.Serialize(transactions[..^1]);
            if (!string.Equals(Hash(previous), pending.PreviousHash,
                    StringComparison.Ordinal) ||
                !string.Equals(transactions[^1].Id, pending.TransactionId,
                    StringComparison.Ordinal) ||
                RenameJournal.find_progress(transactions,
                    Names(data.Code), Names(data.Functions), Names(data.Scripts)) != transactions.Length)
                throw new InvalidDataException();
            File.Delete(path);
        }

        private static string[] Names(IEnumerable entries) => entries.Cast<object>()
            .Select(entry => (entry as UndertaleNamedResource)?.Name?.Content ?? string.Empty)
            .ToArray();

        private static int IndexOfReference(IEnumerable entries, object wanted)
        {
            int index = 0;
            foreach (object item in entries)
            {
                if (ReferenceEquals(item, wanted))
                    return index;
                index++;
            }
            return -1;
        }

        private static string ManifestPath(string root) =>
            Path.Combine(root, ".mmmt", "function-renames.json");

        private static string PendingPath(string root) =>
            Path.Combine(root, ".mmmt-bridge", "function-renames-pending.json");

        private static string Hash(string source) => Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(source ?? string.Empty)));

        private static void ValidatePending(string path, string winPath,
            string root, string priorHash, string transactionId)
        {
            ValidateFile(path);
            PendingDocument? pending;
            try
            {
                pending = JsonSerializer.Deserialize<PendingDocument>(File.ReadAllText(path));
            }
            catch (JsonException)
            {
                throw new InvalidDataException();
            }
            if (pending == null ||
                !string.Equals(pending.WinPath, winPath,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(pending.WorkspaceRoot, root,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(pending.PreviousHash, priorHash,
                    StringComparison.Ordinal) ||
                !string.Equals(pending.TransactionId, transactionId,
                    StringComparison.Ordinal))
                throw new InvalidDataException();
        }

        private static string ReadExisting(string path)
        {
            if (!File.Exists(path))
                return string.Empty;
            ValidateFile(path);
            return File.ReadAllText(path, Encoding.UTF8);
        }

        private static void ValidateFile(string path)
        {
            string folder = Path.GetDirectoryName(path)!;
            if (!File.Exists(path) || new FileInfo(path).Length is <= 0 or >
                RenameJournal.MaxBytes ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                !Directory.Exists(folder) ||
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();
        }

        private static void WriteNew(string path, string content)
        {
            string folder = Path.GetDirectoryName(path)!;
            if (Directory.Exists(folder) &&
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();
            Directory.CreateDirectory(folder);
            using var stream = new FileStream(path, FileMode.CreateNew,
                FileAccess.Write, FileShare.None);
            byte[] bytes = new UTF8Encoding(false).GetBytes(content);
            stream.Write(bytes);
            stream.Flush(true);
        }

        private static void WriteAtomically(string path, string content)
        {
            string folder = Path.GetDirectoryName(path)!;
            if (Directory.Exists(folder) &&
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();
            AtomicFileWrite.WriteText(path, content, new UTF8Encoding(false));
        }
    }
}
