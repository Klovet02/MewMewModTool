using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System;
using UndertaleModLib;

namespace UndertaleModTool.Collaboration
{
    internal static partial class IncomingRename
    {
        internal static async Task<IncomingRename.Outcome> ApplyAsync(
            MainWindow main, string workspace, string upstreamRef,
            string reviewedRevision, IReadOnlyCollection<string> selectedPaths,
            CancellationToken cancellationToken = default)
        {
            if (main == null || !main.Dispatcher.CheckAccess() ||
                main.Data is not UndertaleData original || !PrivateConfiguration.PrivateMode ||
                !main.CanSave || !main.CanSafelySave || original.ToolInfo.rollback_failed ||
                original.UnsupportedBytecodeVersion || main.Project != null || WinEditorSafety.has_pending_changes(main))
                throw new InvalidOperationException(CollaborationValidatedWinSwap.Mismatch);
            string path = main.FilePath;
            FunctionRename.Result? prepared = null;
            bool adopted = false;
            bool locked = false;
            bool committing = false;
            bool committed = false;
            try
            {
                win_owner.check_owner(main, workspace, original);
                cancellationToken.ThrowIfCancellationRequested();
                locked = true;
                main.IsSaving = true;
                main.IsEnabled = false;
                var journals = await Task.Run(() =>
                    IncomingRename.ReadJournals(
                        workspace, upstreamRef, reviewedRevision), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                prepared = await FunctionRename.PrepareAsync(
                    original, journals.Manifest, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var plan = await Task.Run(() =>
                {
                    var map = FunctionRename.make_map(
                        prepared.ValidatedData);
                    var incoming = IncomingRename.Prepare(
                        workspace, upstreamRef, reviewedRevision, selectedPaths, map);
                    if (!string.Equals(incoming.Manifest, journals.Manifest, StringComparison.Ordinal) ||
                        !string.Equals(incoming.PreviousManifest, journals.Previous, StringComparison.Ordinal))
                        throw new InvalidDataException();
                    var sources = IncomingRename.ReadGml(
                        incoming, map);
                    string[] verified = IncomingRename.VerifyGml(
                        prepared.ValidatedData, incoming.Manifest, incoming.PreviousManifest,
                        workspace, sources);
                    return (Incoming: incoming, Verified: verified);
                }, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                win_owner.check_owner(main, workspace, original);
                if (!string.Equals(main.FilePath, path, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(CollaborationValidatedWinSwap.Mismatch);
                using var staging = await Task.Run(() =>
                    IncomingRename.Stage(plan.Incoming),
                    cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                win_owner.check_owner(main, workspace, original);
                main.IsEnabled = true;
                main.IsSaving = false;
                locked = false;
                using var swap = CollaborationValidatedWinSwap.Begin(
                    main, original, prepared, path);
                adopted = true;
                cancellationToken.ThrowIfCancellationRequested();
                committing = true;
                staging.Commit();
                committed = true;
                swap.Complete();
                committing = false;
                return new IncomingRename.Outcome(
                    prepared.Applied, prepared.AlreadyApplied, plan.Verified);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (AggregateException)
            {
                if (committing)
                {
                    main.CanSave = false;
                    main.CanSafelySave = false;
                    if (main.Data != null)
                        main.Data.ToolInfo.rollback_failed = true;
                }
                throw;
            }
            catch (Exception exception)
            {
                if (committed)
                {
                    main.CanSave = false;
                    main.CanSafelySave = false;
                    if (main.Data != null)
                        main.Data.ToolInfo.rollback_failed = true;
                    throw new AggregateException(exception);
                }
                throw new InvalidOperationException(
                    CollaborationValidatedWinSwap.Mismatch, exception);
            }
            finally
            {
                if (locked)
                {
                    main.IsSaving = false;
                    main.IsEnabled = true;
                }
                if (!adopted && prepared?.ValidatedData is UndertaleData copy &&
                    !ReferenceEquals(main.Data, copy))
                    copy.Dispose();
            }
        }

        internal sealed record Outcome(int Applied, int AlreadyApplied,
            IReadOnlyList<string> VerifiedGmlPaths);

        internal static async Task<Outcome> ApplyManifestAsync(MainWindow main,
            string workspace, string manifest, string? previousManifest,
            IReadOnlyDictionary<string, string> incomingGml,
            CancellationToken cancellationToken = default)
        {
            if (main == null || !main.Dispatcher.CheckAccess() ||
                main.Data is not UndertaleData original || !PrivateConfiguration.PrivateMode ||
                !main.CanSave || !main.CanSafelySave || original.ToolInfo.rollback_failed ||
                original.UnsupportedBytecodeVersion || main.Project != null || WinEditorSafety.has_pending_changes(main))
                throw new InvalidOperationException(CollaborationValidatedWinSwap.Mismatch);
            string filePath = main.FilePath;
            FunctionRename.Result? prepared = null;
            bool completed = false;
            bool locked = false;
            try
            {
                win_owner.check_owner(main, workspace, original);
                cancellationToken.ThrowIfCancellationRequested();
                locked = true;
                main.IsSaving = true;
                main.IsEnabled = false;
                prepared = await FunctionRename.PrepareAsync(
                    original, manifest, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                string[] verifiedPaths = await Task.Run(() =>
                    IncomingRename.VerifyGml(
                        prepared.ValidatedData, manifest, previousManifest,
                        workspace, incomingGml), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                win_owner.check_owner(main, workspace, original);
                main.IsEnabled = true;
                main.IsSaving = false;
                locked = false;
                using var swap = CollaborationValidatedWinSwap.Begin(main, original, prepared, filePath);
                completed = true;
                swap.Complete();
                return new Outcome(prepared.Applied, prepared.AlreadyApplied, verifiedPaths);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(CollaborationValidatedWinSwap.Mismatch, ex);
            }
            finally
            {
                if (locked)
                {
                    main.IsSaving = false;
                    main.IsEnabled = true;
                }
                if (!completed && prepared?.ValidatedData is UndertaleData candidate &&
                    !ReferenceEquals(main.Data, candidate))
                    candidate.Dispose();
            }
        }

    }
}
