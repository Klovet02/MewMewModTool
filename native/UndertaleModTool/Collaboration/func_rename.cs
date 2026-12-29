using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModLib;

namespace UndertaleModTool.Collaboration
{
    internal static class FunctionRename
    {
        internal sealed record Result(UndertaleData ValidatedData, int AlreadyApplied,
            int Applied, IReadOnlyDictionary<string, string> AuthoredSources);

        private static string Hash(string? source) => Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(source ?? string.Empty)));

        internal static Task<Result> PrepareAsync(UndertaleData loaded, string manifest,
            CancellationToken cancellationToken = default) =>
            Task.Run(() => Prepare(loaded, manifest, cancellationToken), cancellationToken);

        internal static Result Prepare(UndertaleData loaded, string manifest,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(loaded);
            cancellationToken.ThrowIfCancellationRequested();
            FunctionRename.Preflight initial =
                FunctionRename.Inspect(loaded, manifest);
            int[] initCodeIndices = NativeSearchReplace.capture_init_indices(loaded);
            string originalPath = Path.Combine(Path.GetTempPath(),
                "MMMT_FunctionRename_" + Guid.NewGuid().ToString("N") + ".win");
            string validatedPath = originalPath + ".validated";
            try
            {
                using (var output = new FileStream(originalPath, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                    UndertaleIO.Write(output, loaded, _ =>
                    {
                    });
                UndertaleData copy;
                using (var input = new FileStream(originalPath, FileMode.Open,
                    FileAccess.Read, FileShare.Read))
                    copy = UndertaleIO.Read(input, (message, important) =>
                    {
                        if (important) throw new InvalidDataException(message);
                    });
                using var copyScope = copy;
                copy.ToolInfo.DecompilerSettings = loaded.ToolInfo.DecompilerSettings;
                Mewsrc.remember_loaded_records(copy, loaded);
                if (!NativeSearchReplace.capture_init_indices(copy).SequenceEqual(initCodeIndices))
                    throw new InvalidDataException();

                FunctionRename.Preflight replay =
                    FunctionRename.Inspect(copy, manifest);
                if (replay.Applied != initial.Applied)
                    throw new InvalidDataException();

                var finalSources = new Dictionary<UndertaleCode, string>(ReferenceEqualityComparer.Instance);
                for (int i = replay.Applied; i < replay.Transactions.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    NativeSearchReplace.Plan plan =
                        FunctionRename.VerifyNext(copy,
                            replay.Transactions[i]);
                    var pairs = replay.Transactions[i].Renames.Select(slot =>
                        new NativeBatchRenameRules.Pair(slot.From, slot.To)).ToArray();
                    Func<string, string> replace = NativeBatchRenameRules.replacement(pairs);
                    var context = new GlobalDecompileContext(copy);
                    var index = new Mewsrc.SourceIndex(copy);
                    var changes = new List<NativeSearchReplace.SourceChange>();
                    foreach (object entry in plan.CodeRoots)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (entry is not UndertaleCode code || code.ParentEntry != null ||
                            string.IsNullOrWhiteSpace(code.Name?.Content))
                            throw new InvalidDataException();
                        string name = code.Name.Content;
                        string raw = new Underanalyzer.Decompiler.DecompileContext(context, code, copy.ToolInfo.DecompilerSettings).DecompileToString();
                        Mewsrc.require_decompiled(raw, name);
                        string before = Mewsrc.ResolveDecompiled(name, raw, index).Source;
                        string after = replace(before);
                        if (!string.Equals(before, after, StringComparison.Ordinal))
                            changes.Add(new NativeSearchReplace.SourceChange(
                                code, name, after, before));
                    }
                    var authoredChanges = changes.ToDictionary(change =>
                        change.Entry, ReferenceEqualityComparer.Instance);
                    if (authoredChanges.Count != replay.Transactions[i].Roots.Length)
                        throw new InvalidDataException();
                    foreach (var touched in replay.Transactions[i].Roots)
                    {
                        if (touched.CodeIndex >= copy.Code.Count ||
                            !authoredChanges.TryGetValue(copy.Code[touched.CodeIndex],
                                out NativeSearchReplace.SourceChange? change) ||
                            !string.Equals(touched.CodeName, change.CodeName,
                                StringComparison.Ordinal) ||
                            !string.Equals(touched.BeforeSha256, Hash(change.OriginalSource),
                                StringComparison.Ordinal) ||
                            !string.Equals(touched.AfterSha256, Hash(change.ReplacedSource),
                                StringComparison.Ordinal))
                            throw new InvalidDataException();
                    }
                    NativeSearchReplace.validate_sources(plan, changes);
                    var structure = new NativeSearchReplace.MetadataStructure(copy);
                    var slots = plan.CodeRenames.Select(code => new AtomicSearchExecution.RenameSlot(
                        (UndertaleCode)code.Entry,
                        (UndertaleFunction)plan.FunctionRenames.Single(item => item.From == code.From && item.To == code.To).Entry,
                        (UndertaleScript)plan.ScriptRenames.Single(item => item.From == code.From && item.To == code.To).Entry,
                        code.From, code.To)).ToArray();
                    var replacements = changes.Select(change => new AtomicSearchExecution.Replacement(
                        change.Entry, change.CodeName, change.ReplacedSource)).ToArray();
                    var compiled = AtomicSearchExecution.execute(copy, replacements, slots,
                        action => action(), () => structure.verify(plan));
                    if (!compiled.Successful)
                        throw new InvalidDataException(compiled.PrintAllErrors(true));

                    foreach (NativeSearchReplace.SourceChange change in changes)
                    {
                        if (change.Entry is not UndertaleCode code)
                            throw new InvalidDataException();
                        string? currentName = code.Name?.Content;
                        if (string.IsNullOrWhiteSpace(currentName))
                            throw new InvalidDataException();
                        finalSources[code] = GmlTernaryAnalysis.Normalize(change.ReplacedSource);
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                using (var output = new FileStream(validatedPath, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                    UndertaleIO.Write(output, copy, _ =>
                    {
                    });
                UndertaleData verified;
                using (var input = new FileStream(validatedPath, FileMode.Open,
                    FileAccess.Read, FileShare.Read))
                    verified = UndertaleIO.Read(input, (message, important) =>
                    {
                        if (important) throw new InvalidDataException(message);
                    });

                try
                {
                    verified.ToolInfo.DecompilerSettings = loaded.ToolInfo.DecompilerSettings;
                    Mewsrc.remember_loaded_records(verified, copy);
                    if (!NativeSearchReplace.capture_init_indices(verified).SequenceEqual(initCodeIndices))
                        throw new InvalidDataException();

                    FunctionRename.Preflight result =
                        FunctionRename.Inspect(verified, manifest);
                    if (result.Applied != result.Transactions.Length)
                        throw new InvalidDataException();
                    var verifyContext = new GlobalDecompileContext(verified);
                    var verifyIndex = new Mewsrc.SourceIndex(verified);
                    var validatedSources = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var entry in finalSources)
                    {
                        string? codeName = entry.Key.Name?.Content;
                        if (string.IsNullOrWhiteSpace(codeName))
                            throw new InvalidDataException();
                        UndertaleCode? code = verified.Code.FirstOrDefault(item =>
                            string.Equals(item?.Name?.Content, codeName,
                                StringComparison.Ordinal));
                        if (code == null)
                            throw new InvalidDataException();
                        string raw = new Underanalyzer.Decompiler.DecompileContext(verifyContext, code, verified.ToolInfo.DecompilerSettings).DecompileToString();
                        Mewsrc.require_decompiled(raw, codeName);
                        var restored = Mewsrc.ResolveDecompiled(codeName, raw, verifyIndex);
                        if (!string.Equals(restored.Source, entry.Value,
                            StringComparison.Ordinal) ||
                            !restored.Provenance.StartsWith("mewsrc:2", StringComparison.Ordinal) ||
                            !validatedSources.TryAdd(codeName, entry.Value))
                            throw new InvalidDataException();
                    }
                    return new Result(verified, initial.Applied,
                        result.Transactions.Length - initial.Applied, validatedSources);
                }
                catch
                {
                    verified.Dispose();
                    throw;
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(originalPath))
                        File.Delete(originalPath);
                }
                catch
                {
                }
                try
                {
                    if (File.Exists(validatedPath))
                        File.Delete(validatedPath);
                }
                catch
                {
                }
            }
        }

        internal sealed record Preflight(int Applied,
            RenameJournal.Transaction[] Transactions,
            NativeSearchReplace.Plan? NextPlan);

        internal static Preflight Inspect(UndertaleData data, string json)
        {
            if (data == null)
                throw new InvalidDataException();
            var transactions = RenameJournal.Parse(json);
            int applied = RenameJournal.find_progress(
                transactions, Names(data.Code), Names(data.Functions), Names(data.Scripts));
            var next = applied == transactions.Length ? null :
                VerifyNext(data, transactions[applied]);
            return new Preflight(applied, transactions, next);
        }

        internal static NativeSearchReplace.Plan VerifyNext(UndertaleData data,
            RenameJournal.Transaction transaction)
        {
            if (data == null || transaction == null)
                throw new InvalidDataException();
            var pairs = transaction.Renames.Select(slot =>
                new NativeBatchRenameRules.Pair(slot.From, slot.To)).ToArray();
            NativeSearchReplace.Plan plan = NativeSearchReplace.preflight_batch(data, pairs);
            if (plan.CodeRenames.Count != transaction.Renames.Length ||
                plan.FunctionRenames.Count != transaction.Renames.Length ||
                plan.ScriptRenames.Count != transaction.Renames.Length)
                throw new InvalidDataException();
            foreach (var slot in transaction.Renames)
            {
                string before = "gml_Script_" + slot.From;
                string after = "gml_Script_" + slot.To;
                var code = plan.CodeRenames.SingleOrDefault(rename =>
                    string.Equals(rename.From, before, StringComparison.Ordinal) &&
                    string.Equals(rename.To, after, StringComparison.Ordinal));
                var function = plan.FunctionRenames.SingleOrDefault(rename =>
                    string.Equals(rename.From, before, StringComparison.Ordinal) &&
                    string.Equals(rename.To, after, StringComparison.Ordinal));
                var script = plan.ScriptRenames.SingleOrDefault(rename =>
                    string.Equals(rename.From, before, StringComparison.Ordinal) &&
                    string.Equals(rename.To, after, StringComparison.Ordinal));
                if (slot.CodeIndex < 0 || slot.CodeIndex >= data.Code.Count ||
                    slot.FunctionIndex < 0 || slot.FunctionIndex >= data.Functions.Count ||
                    slot.ScriptIndex < 0 || slot.ScriptIndex >= data.Scripts.Count ||
                    code == null || function == null || script == null ||
                    !ReferenceEquals(data.Code[slot.CodeIndex], code.Entry) ||
                    !ReferenceEquals(data.Functions[slot.FunctionIndex], function.Entry) ||
                    !ReferenceEquals(data.Scripts[slot.ScriptIndex], script.Entry))
                    throw new InvalidDataException();
            }
            return plan;
        }

        private static string[] Names(IEnumerable entries) => entries.Cast<object>()
            .Select(entry => (entry as UndertaleNamedResource)?.Name?.Content ?? string.Empty)
            .ToArray();

        internal static IReadOnlyDictionary<int, string[]> make_done_map(
            UndertaleData data, string journal, string? previous)
        {
            ArgumentNullException.ThrowIfNull(data);
            var transactions = RenameJournal.Parse(journal);
            var prior = string.IsNullOrEmpty(previous) ? Array.Empty<RenameJournal.Transaction>() :
                RenameJournal.Parse(previous);
            if (prior.Length >= transactions.Length ||
                prior.Where((transaction, index) => transaction.Id != transactions[index].Id).Any())
                throw new InvalidDataException();
            var indices = RenameJournal.find_done_roots(
                transactions, prior.Length, Names(data.Code));
            var actual = make_map(data);
            var result = new Dictionary<int, string[]>();
            foreach (var entry in indices)
            {
                if (data.Code[entry.Value].ParentEntry != null ||
                    !actual.TryGetValue(entry.Value, out string[]? paths) || paths.Length == 0)
                    throw new InvalidDataException();
                result.Add(entry.Key, paths);
            }
            return result;
        }

        internal static IReadOnlyDictionary<int, string[]> make_map(UndertaleData data)
        {
            ArgumentNullException.ThrowIfNull(data);
            var codeIndices = new Dictionary<UndertaleCode, int>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < data.Code.Count; i++)
            {
                UndertaleCode code = data.Code[i];
                if (code == null || !codeIndices.TryAdd(code, i))
                    throw new InvalidDataException();
            }
            var paths = new Dictionary<int, HashSet<string>>();
            foreach (GmlResourceInventory.CodeResource resource in GmlResourceInventory.Enumerate(data))
            {
                UndertaleCode code = resource.Code;
                var seen = new HashSet<UndertaleCode>(ReferenceEqualityComparer.Instance);
                while (code.ParentEntry != null)
                {
                    if (!seen.Add(code))
                        throw new InvalidDataException();
                    code = code.ParentEntry;
                }
                if (!codeIndices.TryGetValue(code, out int index))
                    throw new InvalidDataException();
                if (!paths.TryGetValue(index, out HashSet<string>? resourcePaths))
                {
                    resourcePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    paths.Add(index, resourcePaths);
                }
                resourcePaths.Add(resource.RelativePath);
            }
            return paths.ToDictionary(x => x.Key,
                x => x.Value.Order(StringComparer.Ordinal).ToArray());
        }
    }
}
