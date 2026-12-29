using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using UndertaleModLib;

namespace UndertaleModTool.Collaboration
{
    internal static partial class BridgeResourceBundleApply
    {
        internal static async Task<ApplyResult> ApplyRenameManifestAsync(
            MainWindow main, string root, string upstreamRef, bool incoming,
            string expectedUpstreamRevision = null, IReadOnlyList<string> acceptedPaths = null)
        {
            root = Prepare(main, root, incoming ? acceptedPaths : new[] { RenameManifest.Path }, out var original);
            if (original.IsYYC() || main.IsSaving)
                throw new InvalidDataException();
            if (UndertaleSpriteEditor.HasPendingFrameEdits)
                throw new InvalidOperationException("Apply or discard the pending sprite frame edits before replacing the loaded WIN.");
            Mewsrc.verify_legacy_recovery(original);
            string winPath = main.FilePath;
            string head = git_commit(root, "HEAD");
            string remote = incoming ? git_commit(root, upstreamRef) : null;
            if (incoming && remote != expectedUpstreamRevision)
                throw new InvalidDataException();
            string manifest = ReadRenameManifest(root, remote);
            var already = RenameReceipt.Contains(original, manifest) &&
                RenameManifest.already_applied(manifest, AssetRename.Inventory(original), out _);
            var targets = already ? RenameManifest.ReadForPublication(manifest) : VerifyRenameManifest(original, manifest);
            var transaction = new ResourceTransaction();
            AssetRename.EventRename[] events = Array.Empty<AssetRename.EventRename>();
            bool accepted = false;
            void CheckWorkspace()
            {
                check_owner(main, root, original);
                if (!ReferenceEquals(main.Data, original) || main.FilePath != winPath ||
                    git_commit(root, "HEAD") != head ||
                    (incoming && git_commit(root, upstreamRef) != remote) ||
                    ReadRenameManifest(root, remote) != manifest)
                    throw new InvalidDataException();
            }
            try
            {
                main.IsSaving = true;
                main.IsEnabled = false;
                CheckWorkspace();
                void Install()
                {
                    CheckWorkspace();
                    if (already)
                        return;
                    if (RenameManifest.HasOverlappingNames(targets))
                        throw new InvalidDataException();
                    events = AssetRename.apply_rename(original, targets, transaction, currentRoots =>
                        rename_source_sync.Prepare(original, root, targets,
                            Array.Empty<AssetRename.Target>(), currentRoots).Changes);
                }
                if (incoming)
                    await Task.Run(() => IncomingFiles.AcceptUnifiedAsync(root, upstreamRef, remote, acceptedPaths,
                        null, () => main.Dispatcher.InvokeAsync(Install).Task, manifest));
                else
                    Install();
                accepted = true;
                transaction.Complete();
                RenameReceipt.Mark(main.Data, manifest);
                if (!already && original.Code != null)
                    original.mark_compiled();
                AssetCollections.apply_resource_renames(main.Data,
                    targets.Select(target => (AssetRename.ResourceAt(main.Data, target.Kind, target.Index), target.From, target.To))
                        .Concat(events.Select(change => ((object)change.Code, change.From, change.To))));
                if (!already)
                {
                    main.UpdateTree();
                    main.UpdateObjectLabel(main.Selected);
                    _ = MainWindow.refresh_code_editors_async(original);
                }
                return new ApplyResult(already ? 0 : targets.Length, already ? targets.Length : 0,
                    targets.Select(target => target.Kind + " " + target.To).ToArray());
            }
            catch (Exception error)
            {
                Exception failure = accepted ? error : transaction.Rollback(error);
                if (accepted || failure is AggregateException || original.ToolInfo.rollback_failed)
                {
                    main.CanSave = false;
                    main.CanSafelySave = false;
                    if (main.Data != null)
                        main.Data.ToolInfo.rollback_failed = true;
                }
                if (!ReferenceEquals(error, failure))
                    throw failure;
                throw;
            }
            finally
            {
                main.IsSaving = false;
                main.IsEnabled = true;
            }
        }

        internal static AssetRename.Target[] VerifyRenameManifest(UndertaleData data, string manifest)
        {
            var targets = RenameManifest.ReadAndVerify(manifest, AssetRename.Inventory(data));
            var requests = targets.Select(t => new AssetRename.Rename(t.Kind, t.From, t.To)).ToArray();
            if (!AssetRename.make_plan(data, requests, out var verified, out _) || !targets.SequenceEqual(verified))
                throw new InvalidDataException();
            return verified;
        }

        internal static string[] VerifyRenameManifest(string root, string head, string remote,
            string manifest, IReadOnlyList<string> selectedPaths)
        {
            if (selectedPaths == null || selectedPaths.Count == 0 ||
                !string.Equals(git_commit(root, head), head, StringComparison.Ordinal) ||
                !string.Equals(git_commit(root, remote), remote, StringComparison.Ordinal) ||
                !string.Equals(ReadRenameManifest(root, remote), manifest, StringComparison.Ordinal))
                throw new InvalidDataException();
            var targets = RenameManifest.ReadForPublication(manifest);
            string[] prefixes = targets.SelectMany(target => new[]
            {
                AssetRenameTracking.Folder(target.Kind) + "/" + target.From + "/",
                AssetRenameTracking.Folder(target.Kind) + "/" + target.To + "/"
            }).Append(RenameManifest.Path).Distinct(StringComparer.Ordinal).ToArray();
            var before = CollaborationIncomingAcceptance.ReadTree(root, head, prefixes, includeSize: true, recursive: true);
            var after = CollaborationIncomingAcceptance.ReadTree(root, remote, prefixes, includeSize: true, recursive: true);
            if (before.Keys.Concat(after.Keys).Distinct(StringComparer.Ordinal).Count() !=
                before.Keys.Concat(after.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Count() ||
                before.Concat(after).Any(pair => !ProjectState.IsReviewablePath(pair.Key) ||
                    pair.Value.Mode != "100644" || pair.Value.Type != "blob"))
                throw new InvalidDataException();
            string[] deleted = before.Keys.Except(after.Keys, StringComparer.Ordinal).ToArray();
            string[] added = after.Keys.Except(before.Keys, StringComparer.Ordinal).ToArray();
            string[] changed = before.Keys.Union(after.Keys, StringComparer.Ordinal).Where(path =>
                !before.TryGetValue(path, out var previous) || !after.TryGetValue(path, out var next) ||
                previous.Blob != next.Blob).ToArray();
            if (selectedPaths.Count != selectedPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count() ||
                !selectedPaths.ToHashSet(StringComparer.Ordinal).SetEquals(changed))
                throw new InvalidDataException();
            RenameManifest.ValidatePublication(manifest, selectedPaths, before.Keys, deleted, added, path =>
            {
                if (!after.TryGetValue(path, out var entry) || !int.TryParse(entry.Size, out int length) ||
                    length <= 0 || length > 4 * 1024 * 1024)
                    throw new InvalidDataException(path);
                return new UTF8Encoding(false, true).GetString(ReadGitBlob(root, entry.Blob, length));
            });
            foreach (var target in targets)
            {
                string folder = AssetRenameTracking.Folder(target.Kind);
                string oldPrefix = folder + "/" + target.From + "/";
                string newPrefix = folder + "/" + target.To + "/";
                var previousPaths = before.Keys.Where(path => path.StartsWith(oldPrefix, StringComparison.Ordinal)).ToArray();
                var nextPaths = after.Keys.Where(path => path.StartsWith(newPrefix, StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
                foreach (string path in previousPaths)
                {
                    string relative = path[oldPrefix.Length..];
                    string extension = System.IO.Path.GetExtension(relative);
                    string mapped = relative == target.From + extension &&
                        (extension == ".yy" || target.Kind != AssetRename.Kind.Sprite && target.Kind != AssetRename.Kind.Object)
                        ? target.To + extension : relative;
                    string destination = newPrefix + mapped;
                    if (!nextPaths.Remove(destination))
                        throw new InvalidDataException(path);
                    var original = before[path];
                    var renamed = after[destination];
                    if (relative == target.From + ".yy")
                    {
                        var options = new JsonDocumentOptions { AllowTrailingCommas = true, MaxDepth = 256 };
                        JsonObject ReadMetadata(CollaborationIncomingAcceptance.TreeEntry entry)
                        {
                            if (!int.TryParse(entry.Size, out int length) || length is <= 0 or > 4 * 1024 * 1024)
                                throw new InvalidDataException(path);
                            return JsonNode.Parse(ReadGitBlob(root, entry.Blob, length), documentOptions: options) as JsonObject
                                ?? throw new InvalidDataException(path);
                        }
                        JsonObject expected = ReadMetadata(original);
                        foreach (string key in new[] { "name", "%Name" })
                            if (expected[key] is JsonValue value && value.TryGetValue<string>(out string name) && name == target.From)
                                expected[key] = target.To;
                        if (target.Kind == AssetRename.Kind.Sound && expected["soundFile"] is JsonValue sound &&
                            sound.TryGetValue<string>(out string filename) && filename == target.From + System.IO.Path.GetExtension(filename))
                            expected["soundFile"] = target.To + System.IO.Path.GetExtension(filename);
                        if (!JsonNode.DeepEquals(expected, ReadMetadata(renamed)))
                            throw new InvalidOperationException("Your version of this resource conflicts with Incoming. Resolve the conflict first.");
                    }
                    else if (original.Blob != renamed.Blob)
                        throw new InvalidOperationException("Your version of this resource conflicts with Incoming. Resolve the conflict first.");
                }
                if (nextPaths.Count != 0)
                    throw new InvalidOperationException("Your version of this resource conflicts with Incoming. Resolve the conflict first.");
            }
            return deleted;
        }

        internal static string ReadRenameManifest(string root, string commit)
        {
            if (commit != null)
            {
                string revision = git_commit(root, commit);
                var entries = CollaborationIncomingAcceptance.ReadTree(root, revision,
                    new[] { RenameManifest.Path }, includeSize: true);
                if (!entries.TryGetValue(RenameManifest.Path, out var entry) ||
                    entry.Type != "blob" || entry.Mode != "100644" ||
                    !int.TryParse(entry.Size, out int length) || length is <= 0 or > 65536)
                    throw new InvalidDataException();
                return new UTF8Encoding(false, true).GetString(ReadGitBlob(root, entry.Blob, length));
            }

            string path = baseline_check.SafePath(root, RenameManifest.Path);
            if (!File.Exists(path) || new FileInfo(path).Length is <= 0 or > 65536)
                throw new InvalidDataException();
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length is <= 0 or > 65536)
                throw new InvalidDataException();
            string text = new UTF8Encoding(false, true).GetString(bytes);
            return text.StartsWith("\uFEFF", StringComparison.Ordinal) ? text[1..] : text;
        }

    }
}
