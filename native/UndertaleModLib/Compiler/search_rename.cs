using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib.Models;

namespace UndertaleModLib.Compiler;

public static class AtomicSearchExecution
{
    public sealed record Replacement(UndertaleCode Code, string OriginalName, string Source);
    public sealed record RenameSlot(UndertaleCode Code, UndertaleFunction Function, UndertaleScript Script, string From, string To);

    public static CompileResult execute(UndertaleData data, IReadOnlyList<Replacement> changes,
        IReadOnlyList<RenameSlot> renames, Action<Action> main_thread, Action verify_before_commit)
    {
        ArgumentNullException.ThrowIfNull(renames);
        return apply(data, changes, renames.Select(slot =>
            new AtomicRenameMetadata.Slot(slot.Code, slot.Function, slot.Script, slot.From, slot.To)).ToArray(),
            main_thread, verify_before_commit);
    }

    internal static CompileResult apply(UndertaleData data, IReadOnlyList<Replacement> requested,
        IReadOnlyList<AtomicRenameMetadata.Slot> renames, Action<Action> main_thread,
        Action verify_before_commit)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(renames);
        ArgumentNullException.ThrowIfNull(main_thread);
        ArgumentNullException.ThrowIfNull(verify_before_commit);
        if (requested.Count == 0 || data.IsYYC() || data.Code == null)
            throw new InvalidOperationException("No code replacements were queued.");
        var changes = requested.ToArray();
        var slots = renames.ToArray();
        var roots = new HashSet<UndertaleCode>(ReferenceEqualityComparer.Instance);
        ResourceTransaction transaction = null;
        CompileGroup compiler = null;
        AtomicRenameMetadata.Plan metadata = null;
        try
        {
            main_thread(() =>
            {
                foreach (var change in changes)
                    if (change?.Code == null || change.Code.ParentEntry != null || change.Source == null ||
                        string.IsNullOrEmpty(change.OriginalName) || change.Code.Name?.Content != change.OriginalName ||
                        !roots.Add(change.Code) || data.Code.Count(code => code?.ParentEntry == null &&
                            code?.Name?.Content == change.OriginalName) != 1 || !data.Code.Contains(change.Code))
                        throw new InvalidOperationException("A planned replacement is not a root CODE entry.");
                if (slots.Length != 0)
                {
                    metadata = AtomicRenameMetadata.prepare(data, slots);
                    foreach (var slot in metadata.Slots)
                    {
                        var root = slot.Code;
                        var seen = new HashSet<UndertaleCode>(ReferenceEqualityComparer.Instance);
                        while (root.ParentEntry != null && seen.Add(root))
                            root = root.ParentEntry;
                        if (root.ParentEntry != null || !roots.Contains(root))
                            throw new InvalidOperationException("A renamed function's owning code was not queued.");
                    }
                }
                Mewsrc.verify_protected_records(data, retain_unmodified_stale: true,
                    required_current_roots: roots.Select(code => code.Name.Content).ToHashSet(StringComparer.Ordinal));
                transaction = CompilerResourceTransaction.capture(data, roots);
                if (metadata != null && metadata.RootNames.Count != 0)
                    Mewsrc.rekey_records(data, metadata.RootNames, transaction);
                if (metadata != null)
                    AtomicRenameMetadata.apply(data, metadata, transaction);
                compiler = new CompileGroup(data) { MainThreadAction = main_thread };
            });

            foreach (var change in changes)
                compiler.QueueCodeReplace(change.Code, change.Source, true);

            return compiler.compile_transactional(transaction, () =>
            {
                if (metadata != null)
                {
                    foreach (var slot in metadata.Slots)
                        if (slot.Code.Name?.Content != slot.To || slot.Function.Name?.Content != slot.To ||
                            slot.Script.Name?.Content != slot.To || !ReferenceEquals(slot.Script.Code, slot.Code) ||
                            slot.Function.NameStringID < 0 || slot.Function.NameStringID >= data.Strings.Count ||
                            !ReferenceEquals(data.Strings[slot.Function.NameStringID], slot.Function.Name))
                            throw new InvalidOperationException("A function resource was replaced during compilation. Do not save this .win.");
                    foreach (var local in metadata.Locals)
                        if (data.CodeLocals?.Contains(local.Locals) != true || local.Locals.Name?.Content != local.To)
                            throw new InvalidOperationException("A function resource was replaced during compilation. Do not save this .win.");
                }
                Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
                verify_before_commit();
            });
        }
        catch (Exception error)
        {
            Exception failure = error;
            if (transaction != null)
                main_thread(() => failure = transaction.Rollback(error));
            if (ReferenceEquals(failure, error))
                throw;
            throw failure;
        }
    }
}
