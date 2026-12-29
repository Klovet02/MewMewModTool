using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Util;

namespace UndertaleModTool.Collaboration
{
    internal static partial class GmlWorkspaceApply
    {
        internal sealed record ApplyResult(int Applied, int AlreadyApplied,
            IReadOnlyList<string> AppliedCodeNames, IReadOnlyList<CollaborationNewGmlImport.CodeChange> Changes);

        private sealed record Pending(string Path, string CodeName,
            string WorkspaceSource, string CompileSource, bool IsNew,
            string ObjectMetadata);

        internal static Task<ApplyResult> ApplyAsync(UndertaleData data, string root,
            IReadOnlyList<string> selectedPaths, ResourceTransaction sharedTransaction,
            IReadOnlyDictionary<string, string> reviewedHashes = null)
        {
            if (data == null || data.IsYYC() || data.UnsupportedBytecodeVersion ||
                data.ToolInfo.rollback_failed || sharedTransaction == null || selectedPaths == null || selectedPaths.Count == 0)
                throw new InvalidDataException();

            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            string ReadSource(string path, bool optional = false)
            {
                if (!sources.TryGetValue(path, out string source))
                {
                    string full = baseline_check.SafePath(root, path);
                    if (reviewedHashes != null)
                    {
                        if (!reviewedHashes.TryGetValue(path, out string hash) || !File.Exists(full) ||
                            new FileInfo(full).Length > 4 * 1024 * 1024)
                            throw new InvalidOperationException("Refresh and retry.");
                        byte[] bytes = File.ReadAllBytes(full);
                        if (bytes.Length > 4 * 1024 * 1024 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash)
                            throw new InvalidOperationException("Refresh and retry.");
                        using var stream = new MemoryStream(bytes);
                        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
                        sources[path] = source = reader.ReadToEnd();
                    }
                    else
                        sources[path] = source = optional && !File.Exists(full) ? null : ReadWorkspaceSource(root, path);
                }
                return source;
            }
            void Revalidate()
            {
                foreach (var item in sources)
                {
                    string latest = File.Exists(baseline_check.SafePath(root, item.Key))
                        ? ReadWorkspaceSource(root, item.Key) : null;
                    if (!string.Equals(latest, item.Value, StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            "Workspace GML changed during validation. Review it again before applying: " + item.Key);
                }
            }
            var result = ApplyCoreAsync(root, data, selectedPaths, path => ReadSource(path),
                _ => Revalidate(), path => ReadObjectMetadata(root, path, relative => ReadSource(relative, true)), sharedTransaction);
            Revalidate();
            return Task.FromResult(result);
        }

        internal static Task<ApplyResult> ApplyIncomingAsync(UndertaleData data, string root,
            string upstreamRef, string expectedUpstreamRevision, IReadOnlyList<string> selectedPaths,
            ResourceTransaction sharedTransaction)
        {
            if (data == null || data.IsYYC() || data.UnsupportedBytecodeVersion ||
                data.ToolInfo.rollback_failed || sharedTransaction == null || selectedPaths == null || selectedPaths.Count == 0)
                throw new InvalidDataException();
            if (string.IsNullOrWhiteSpace(upstreamRef) || upstreamRef == "(not configured)")
                throw new InvalidOperationException("This Collaboration project has no incoming tracking branch.");

            string commit = git_commit(root, upstreamRef);
            if (!string.Equals(commit, expectedUpstreamRevision, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Incoming changed during validation. Review the updated Repository changes before applying.");
            reject_fn_dep(data, root, commit, selectedPaths);

            string[] paths = selectedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length != selectedPaths.Count ||
                !ExpandIncomingNewObjectEvents(data, root, commit, paths, false).ToHashSet(StringComparer.Ordinal).SetEquals(paths))
                throw new InvalidDataException();
            foreach (string path in paths)
                if (!SafeCodePath(path) && !CollaborationCodeMetadataSync.IsCodeMetadataPath(path))
                    throw new InvalidOperationException("Apply supports script/object GML and resource metadata only: " + path);
            string[] metadataPaths = NewObjectNames(data, paths).Select(owner =>
            {
                string name = GmlExport.EscapeSegment(owner);
                return "objects/" + name + "/" + name + ".yy";
            }).ToArray();
            var tree = CollaborationIncomingAcceptance.ReadTree(root, commit,
                paths.Concat(metadataPaths).Distinct(StringComparer.Ordinal), includeSize: true);
            var absent = paths.Where(path => !tree.ContainsKey(path)).ToHashSet(StringComparer.Ordinal);
            if (absent.Count != 0)
            {
                var before = CollaborationIncomingAcceptance.ReadTree(root, "HEAD", absent);
                var inventory = IncomingInventory.ByPath(data);
                foreach (string path in absent)
                {
                    string gml = Path.ChangeExtension(path, ".gml");
                    if (!ProjectState.is_script_path(path) || !before.ContainsKey(path) ||
                        !absent.Contains(gml) || !inventory.ContainsKey(gml))
                        throw new InvalidDataException(path);
                }
            }
            var prefetched = new Dictionary<string, string>(StringComparer.Ordinal);
            var batch = new List<(string Path, string Blob, int Size)>();
            long bytes = 0;
            foreach (var pair in tree)
            {
                var entry = pair.Value;
                bool codeMetadata = pair.Key.EndsWith(".yy", StringComparison.OrdinalIgnoreCase);
                if (entry.Type != "blob" || entry.Mode != "100644" ||
                    !int.TryParse(entry.Size, out int size) || size < 0 ||
                    size > (codeMetadata ? 1024 * 1024 : 4 * 1024 * 1024))
                    continue;
                bytes += size;
                batch.Add((pair.Key, entry.Blob, size));
            }
            if (bytes <= 16 * 1024 * 1024)
                GitProcess.read_blobs(root, batch.Select(item => (item.Blob, item.Size)).ToArray(),
                    (i, payload) =>
                    {
                        try
                        {
                            prefetched[batch[i].Path] = new UTF8Encoding(false, true).GetString(payload);
                        }
                        catch (DecoderFallbackException)
                        {
                        }
                    });
            var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            string ReadMetadata(string path)
            {
                if (!metadata.TryGetValue(path, out string source))
                    metadata[path] = source = prefetched.TryGetValue(path, out var text)
                        ? text : ReadGitResource(root, path, tree);
                return source;
            }
            return Task.FromResult(ApplyCoreAsync(root, data, selectedPaths,
                path => absent.Contains(path) ? string.Empty :
                    CollaborationCodeMetadataSync.IsCodeMetadataPath(path)
                    ? ReadMetadata(path)
                    : prefetched.TryGetValue(path, out string text) ? text : ReadGitSource(root, commit, path, tree),
                _ =>
                {
                    string latest = git_commit(root, upstreamRef);
                    if (!string.Equals(latest, commit, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(
                            "Incoming changed during validation. Review the updated Repository changes before applying.");
                }, path => ReadObjectMetadata(root, path, ReadMetadata), sharedTransaction, absent));
        }

        private static ApplyResult ApplyCoreAsync(string root,
            UndertaleData data, IReadOnlyList<string> selectedPaths,
            Func<string, string> readSource, Action<IReadOnlyList<Pending>> revalidateSource,
            Func<string, string> readObjectMetadata, ResourceTransaction sharedTransaction,
            IReadOnlySet<string> absent = null)
        {
            string[] paths = selectedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            var timer = Stopwatch.StartNew();
            void LogPhase(string phase)
            {
                CollaborationExportLog.Write("GML APPLY " + phase + " " +
                    timer.ElapsedMilliseconds + " ms");
                timer.Restart();
            }
            var entries = IncomingInventory.ByPath(data);
            GlobalDecompileContext context = null;
            Mewsrc.SourceIndex sourceIndex = null;
            var bridgeSource = gml_bridge_enums.Load(root);
            var pending = new List<Pending>(paths.Length);
            var activeRoots = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in paths)
                if (absent?.Contains(path) != true && entries.TryGetValue(path, out var mapped) &&
                    !activeRoots.Add(mapped.CodeName))
                    throw new InvalidDataException(path);
            int alreadyApplied = 0;
            long totalBytes = 0;

            foreach (string path in paths)
            {
                if (absent?.Contains(path) == true &&
                    (CollaborationCodeMetadataSync.IsCodeMetadataPath(path) ||
                        activeRoots.Contains(entries[path].CodeName)))
                    continue;
                string metadataName = CollaborationNewGmlImport.ObjectNameForMetadataPath(path);
                bool metadataOnly = CollaborationCodeMetadataSync.IsCodeMetadataPath(path);
                if (!SafeCodePath(path) && !metadataOnly)
                    throw new InvalidOperationException("Apply supports script/object GML and resource metadata only: " + path);
                bool known = entries.TryGetValue(path, out var entry);
                bool isNew = metadataOnly
                    ? metadataName != null && data.GameObjects.ByName(metadataName) == null
                    : !known;
                string codeName = metadataOnly ? null : isNew
                    ? CollaborationNewGmlImport.CodeNameForMissing(data, path)
                    : entry.CodeName;

                string source = readSource(path);
                if (metadataOnly && string.IsNullOrWhiteSpace(source))
                    throw new InvalidOperationException("Empty GameMaker resource definition: " + path);
                string compileSource = metadataOnly ? null : GmlTernaryAnalysis.Normalize(bridgeSource.PrepareStandalone(source, path));
                totalBytes += Encoding.UTF8.GetByteCount(compileSource ?? source);
                if (totalBytes > 16 * 1024 * 1024)
                    throw new InvalidOperationException("Selected GML exceeds the 16 MiB apply limit.");

                string projectedCurrent = null;
                if (!isNew && !metadataOnly)
                {
                    if (entry.Code.ParentEntry != null)
                        throw new InvalidDataException(path);
                    context ??= new GlobalDecompileContext(data);
                    sourceIndex ??= new Mewsrc.SourceIndex(data);
                    string raw = new Underanalyzer.Decompiler.DecompileContext(context, entry.Code, data.ToolInfo.DecompilerSettings).DecompileToString();
                    Mewsrc.require_decompiled(raw, entry.CodeName);
                    projectedCurrent = bridgeSource.ProjectForWorkspace(Mewsrc.ResolveDecompiled(entry.CodeName, raw, sourceIndex).Source);
                }
                if (!isNew && !metadataOnly && string.Equals(projectedCurrent, source, StringComparison.Ordinal))
                {
                    alreadyApplied++;
                    continue;
                }
                string objectMetadata = metadataOnly ? source : isNew &&
                    CollaborationNewGmlImport.ObjectNameForPath(path) is string owner &&
                    data.GameObjects.ByName(owner) == null
                    ? readObjectMetadata(path) : null;
                pending.Add(new Pending(path, codeName, source, compileSource, isNew,
                    objectMetadata));
            }

            LogPhase("prepare");
            var changes = pending.Select(item => new CollaborationNewGmlImport.CodeChange(
                item.Path, item.CodeName, item.CompileSource, item.IsNew, item.ObjectMetadata)).ToArray();
            var transaction = sharedTransaction;
            ApplyResult Apply()
            {
                revalidateSource(pending);
                if (pending.Count == 0)
                    return new ApplyResult(0, alreadyApplied, Array.Empty<string>(), changes);
                var compiler = CollaborationNewGmlImport.CaptureTransaction(data, changes, transaction);
                LogPhase("revalidate");
                CollaborationNewGmlImport.Import(data, changes);
                LogPhase("import");
                CollaborationCodeMetadataSync.Verify(data, changes);
                var liveEntries = IncomingInventory.ByPath(data);
                foreach (Pending item in pending)
                {
                    string owner = CollaborationNewGmlImport.ObjectNameForMetadataPath(item.Path);
                    bool metadata = CollaborationCodeMetadataSync.IsCodeMetadataPath(item.Path);
                    if (owner != null ? data.GameObjects.ByName(owner) == null :
                        metadata ? !IncomingInventory.HasScript(
                            data, CollaborationCodeMetadataSync.ScriptNameForMetadataPath(item.Path)) :
                        !liveEntries.ContainsKey(item.Path))
                        throw new InvalidOperationException(
                            "Imported code did not create the expected WIN resource: " + item.Path);
                }

                LogPhase("inventory");
                var appliedNameSet = new HashSet<string>(StringComparer.Ordinal);
                var recorded = new Dictionary<string, (string CodeName, string Raw)>(StringComparer.OrdinalIgnoreCase);
                GlobalDecompileContext postCompileContext = null;
                foreach (Pending item in pending)
                {
                    if (CollaborationCodeMetadataSync.IsCodeMetadataPath(item.Path))
                        continue;
                    string canonicalCodeName, raw;
                    postCompileContext ??= new GlobalDecompileContext(data);
                    var code = liveEntries[item.Path].Code;
                    if (code.ParentEntry != null)
                        throw new InvalidDataException(item.Path);
                    canonicalCodeName = code.Name.Content;
                    raw = new Underanalyzer.Decompiler.DecompileContext(postCompileContext, code, data.ToolInfo.DecompilerSettings).DecompileToString();
                    Mewsrc.require_decompiled(raw, canonicalCodeName);
                    Mewsrc.store(data, canonicalCodeName, raw, item.CompileSource, compiler);
                    recorded.Add(item.Path, (canonicalCodeName, raw));
                    if (!string.IsNullOrWhiteSpace(canonicalCodeName))
                        appliedNameSet.Add(canonicalCodeName);
                }

                LogPhase("record");
                var verifyIndex = recorded.Count == 0 ? null : new Mewsrc.SourceIndex(data);
                foreach (Pending item in pending)
                {
                    if (CollaborationCodeMetadataSync.IsCodeMetadataPath(item.Path))
                        continue;
                    var code = liveEntries[item.Path].Code;
                    var seen = new HashSet<UndertaleModLib.Models.UndertaleCode>();
                    while (code.ParentEntry != null)
                    {
                        if (!seen.Add(code))
                            throw new InvalidOperationException("Circular parent code entry.");
                        code = code.ParentEntry;
                    }
                    var saved = recorded[item.Path];
                    if (!string.Equals(code.Name?.Content, saved.CodeName, StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            "Applied GML compiled, but its authored comments/plaintext could not be recovered from the WIN: " + item.Path);
                    var resolved = Mewsrc.ResolveDecompiled(saved.CodeName, saved.Raw, verifyIndex);
                    if (!string.Equals(resolved.Source, item.CompileSource, StringComparison.Ordinal) ||
                        !resolved.Provenance.StartsWith("mewsrc:2", StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            "Applied GML compiled, but its authored comments/plaintext could not be recovered from the WIN: " + item.Path);
                }

                Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
                LogPhase("verify");
                return new ApplyResult(pending.Count, alreadyApplied, appliedNameSet.ToArray(), changes);
            }

            return Apply();
        }
    }
}
