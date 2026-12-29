using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using UndertaleModLib;
using UndertaleModLib.Decompiler;

namespace UndertaleModTool.Collaboration
{
    internal static class GmlIncomingReview
    {
        internal sealed record Item(string Path, string State, string Reason,
            string BaseSource, string CurrentSource, string IncomingSource,
            bool SourceVerified = false, string WorkspaceHash = null,
            baseline_check Bridge = null)
        {
            public override string ToString() => State + "  " + Path;
        }

        internal sealed record Review(string Root, string BaseCommit,
            string LocalCommit, string UpstreamCommit, string BaselineIdentity,
            string BridgeIdentity, IReadOnlyList<Item> Items, string Branch, string Upstream);

        internal static Review Analyze(string root, UndertaleData data,
            CancellationToken cancel, IProgress<string> progress,
            IReadOnlyList<string> selectedPaths = null, string expectedHead = null,
            string expectedUpstream = null, string expectedBranch = null)
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data));

            string currentIdentity = GmlBaselineIdentity.Calculate(data);
            string bridgeIdentity = ReadBridgeIdentity(root);
            string manifestPath = baseline_check.SafePath(root, ProjectState.BridgeDirectoryName + "/manifest.json");
            string manifestHash = baseline_check.Hash(manifestPath);

            string branch = Run(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim();
            string upstream = Run(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}").Trim();
            string upstreamCommit = Run(root, "rev-parse", "--verify", upstream + "^{commit}").Trim();
            string localHead = Run(root, "rev-parse", "HEAD").Trim();
            if ((expectedHead != null && expectedHead != localHead) ||
                (expectedUpstream != null && expectedUpstream != upstreamCommit) ||
                (expectedBranch != null && expectedBranch != branch))
                throw new InvalidOperationException("Git references changed during review. Refresh and retry.");
            string baseCommit = Run(root, "merge-base", localHead, upstreamCommit).Trim();

            if (Run(root, "rev-parse", "HEAD").Trim() != localHead ||
                Run(root, "rev-parse", "@{upstream}").Trim() != upstreamCommit ||
                Run(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim() != branch ||
                Run(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}").Trim() != upstream)
                throw new InvalidOperationException(
                    "Git references changed during review. Refresh and retry.");
            if (upstreamCommit == baseCommit)
                return new Review(root, baseCommit, localHead, upstreamCommit, currentIdentity,
                    bridgeIdentity, Array.Empty<Item>(), branch, upstream);
            if (localHead != baseCommit)
                progress.Report(
                    "The local and remote histories differ. Reviewing without merging.");

            var paths = Run(root, "diff", "--name-only", "-z",
                baseCommit, upstreamCommit, "--", "scripts/", "objects/")
                .Split('\0').Where(x => !string.IsNullOrEmpty(x)).ToArray();
            if (selectedPaths != null)
            {
                var wanted = new HashSet<string>(selectedPaths, StringComparer.OrdinalIgnoreCase);
                paths = paths.Where(wanted.Contains).ToArray();
            }
            if (paths.Length > 200)
                throw new InvalidOperationException(
                    "Over 200 incoming code paths. Review changes in smaller branches.");

            var sourceEntries = IncomingInventory.ByPath(data);
            var context = new GlobalDecompileContext(data);
            var sourceIndex = new Mewsrc.SourceIndex(data);
            var bridgeSource = gml_bridge_enums.Load(root);
            var items = new List<Item>();
            long cumulativeReviewBytes = 0;

            for (int i = 0; i < paths.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                string path = paths[i];
                progress.Report("Comparing incoming GML " + (i + 1) + "/" +
                    paths.Length + ": " + path);

                if (!SafeCodePath(path))
                {
                    items.Add(new Item(path, "Unsupported",
                        "Unsafe or unsupported GML path.", "", "", ""));
                    continue;
                }
                if (!sourceEntries.TryGetValue(path, out var entry) || entry.Code.ParentEntry != null)
                {
                    items.Add(new Item(path, "Unsupported",
                        "New, deleted, renamed, or unmapped code resource. " +
                        "Existing loaded-WIN code resources only.", "", "", ""));
                    continue;
                }

                string baseline;
                string incoming;
                try
                {
                    baseline = GmlWorkspaceApply.ReadGitSource(root, baseCommit, path);
                    incoming = GmlWorkspaceApply.ReadGitSource(root, upstreamCommit, path);
                }
                catch (Exception ex)
                {
                    items.Add(new Item(path, "Unsupported",
                        "Source blob missing or unreadable: " + ex.Message,
                        "", "", ""));
                    continue;
                }

                string raw = new Underanalyzer.Decompiler.DecompileContext(context, entry.Code, data.ToolInfo.DecompilerSettings).DecompileToString();
                Mewsrc.require_decompiled(raw, entry.CodeName);
                var local = Mewsrc.ResolveDecompiled(entry.CodeName, raw, sourceIndex);
                string projectedLocal = bridgeSource.ProjectForWorkspace(local.Source);
                try
                {
                    bridgeSource.PrepareStandalone(incoming, path);
                }
                catch (Exception ex)
                {
                    items.Add(new Item(path, "Unsupported",
                        "Incoming source cannot be reconstructed safely for .win compilation: " + ex.Message,
                        baseline, projectedLocal, incoming));
                    continue;
                }
                string status;
                string reason;
                bool sourceExactlyBase = GmlExport.Hash(projectedLocal) ==
                    GmlExport.Hash(baseline);
                bool sourceExactlyIncoming = GmlExport.Hash(projectedLocal) ==
                    GmlExport.Hash(incoming);

                if (sourceExactlyIncoming)
                {
                    status = "Already applied";
                    reason = "Current WIN GML is identical to incoming source.";
                }
                else if (sourceExactlyBase)
                {
                    status = "Clean";
                    reason = "Current WIN GML matches the Git common-base source.";
                }
                else if (local.Provenance == "underanalyzer-decompiled" &&
                         Mewsrc.BuildSignature(projectedLocal) ==
                         Mewsrc.BuildSignature(baseline))
                {
                    status = "Clean (compiled)";
                    reason = "No verified source text in this .win. " +
                        "Compiled code matches the base. Formatting may differ.";
                }
                else
                {
                    status = "Conflict";
                    reason = "The loaded WIN has divergent source or comments.";
                }

                if (status.StartsWith("Clean", StringComparison.Ordinal) &&
                    !string.IsNullOrEmpty(Run(root, "status", "--porcelain=v1",
                        "--untracked-files=all", "--", path)))
                {
                    status = "Workspace conflict";
                    reason = "Git working tree/index has local edits to this path.";
                }

                cumulativeReviewBytes += Encoding.UTF8.GetByteCount(baseline) +
                    Encoding.UTF8.GetByteCount(projectedLocal) +
                    Encoding.UTF8.GetByteCount(incoming);
                if (cumulativeReviewBytes > 64L * 1024 * 1024)
                    throw new InvalidOperationException(
                        "Incoming comparison exceeded the 64 MiB review memory limit. " +
                        "Split the changes into smaller groups.");

                string workspaceHash = null;
                baseline_check bridge = null;
                try
                {
                    string workspacePath = baseline_check.SafePath(root, path);
                    workspaceHash = baseline_check.Hash(workspacePath);
                    string headSource = GmlWorkspaceApply.ReadGitSource(root, localHead, path);
                    if (workspaceHash == null)
                        throw new InvalidOperationException("A local resource is unexpectedly missing: " + path);
                    string workspaceSource = GmlWorkspaceApply.ReadWorkspaceSource(root, path);
                    bool Same(string a, string b) => GmlExport.Hash(a.Replace("\r\n", "\n").TrimEnd('\r', '\n')) ==
                        GmlExport.Hash(b.Replace("\r\n", "\n").TrimEnd('\r', '\n'));
                    if (!Same(workspaceSource, projectedLocal))
                    {
                        if (!Same(workspaceSource, headSource))
                            throw new InvalidOperationException("Selected file has uncommitted changes. Review it first: " + path);
                        if (!Same(headSource, baseline) && !Same(headSource, projectedLocal))
                        {
                            var includesHead = GmlMerge.Preview(baseline, projectedLocal, headSource);
                            if (!includesHead.Clean || !Same(includesHead.MergedSource, projectedLocal))
                                throw new InvalidOperationException("Your loaded .win does not match local Git HEAD for " + path + ". Commit, revert, or reload so your .win matches HEAD before resolving Incoming.");
                        }
                    }
                    if (Same(headSource, incoming))
                        throw new InvalidOperationException("These files already match Incoming. Refresh Collaboration.");
                    string fingerprint = entry.Key.Split(new[] { ":event:" }, StringSplitOptions.None)[0];
                    bridge = new baseline_check(root, new[] { path }, new[] { fingerprint }, minimumVersion: 1);
                    if (baseline_check.Hash(workspacePath) != workspaceHash)
                        throw new InvalidOperationException("Git references, Bridge identity, or the loaded WIN changed during review. Retry.");
                }
                catch (Exception ex)
                {
                    status = "Unsupported";
                    reason = ex.Message;
                }
                items.Add(new Item(path, status, reason,
                    baseline, projectedLocal, incoming,
                    local.Provenance.EndsWith("-verified", StringComparison.Ordinal), workspaceHash, bridge));
            }

            if (Run(root, "rev-parse", "HEAD").Trim() != localHead ||
                Run(root, "rev-parse", "@{upstream}").Trim() != upstreamCommit ||
                Run(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim() != branch ||
                Run(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}").Trim() != upstream ||
                GmlBaselineIdentity.Calculate(data) != currentIdentity ||
                baseline_check.Hash(manifestPath) != manifestHash ||
                !string.Equals(ReadBridgeIdentity(root), bridgeIdentity,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Git references, Bridge identity, or the loaded WIN changed during review. Retry.");

            return new Review(root, baseCommit, localHead, upstreamCommit,
                currentIdentity, bridgeIdentity, items, branch, upstream);
        }

        internal static string ReadBridgeIdentity(string root)
        {
            string path = baseline_check.SafePath(root, ProjectState.BridgeDirectoryName + "/manifest.json");
            if (!File.Exists(path))
                throw new InvalidOperationException(
                    "This workspace has no completed GameMaker Bridge manifest. " +
                    "Export the open WIN project first.");

            using var document = JsonDocument.Parse(
                File.ReadAllText(path, Encoding.UTF8));
            var manifest = document.RootElement;
            if (!manifest.TryGetProperty("DataIdentitySha256", out var identityElement))
                throw new InvalidOperationException(
                    "GameMaker Bridge manifest has no structural identity.");
            string identity = identityElement.GetString();
            if (string.IsNullOrWhiteSpace(identity))
                throw new InvalidOperationException(
                    "GameMaker Bridge manifest has an empty structural identity.");
            if (File.Exists(baseline_check.SafePath(root, ProjectState.BridgeDirectoryName + "/EXPORT_INCOMPLETE.txt")))
                throw new InvalidOperationException(
                    "The local GameMaker Bridge is marked incomplete.");
            return identity;
        }

        private static bool SafeCodePath(string path) =>
            !string.IsNullOrEmpty(path) &&
            ProjectState.IsReviewablePath(path) &&
            path.EndsWith(".gml", StringComparison.OrdinalIgnoreCase) &&
            (path.StartsWith("scripts/", StringComparison.Ordinal) ||
             path.StartsWith("objects/", StringComparison.Ordinal));

        private static string Run(string root, params string[] args)
        {
            using var proc = GitProcess.Create(root);
            proc.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            proc.StartInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            proc.StartInfo.ArgumentList.Add("--literal-pathspecs");
            proc.StartInfo.ArgumentList.Add("-c");
            proc.StartInfo.ArgumentList.Add("core.quotepath=false");
            proc.StartInfo.ArgumentList.Add("-c");
            proc.StartInfo.ArgumentList.Add("core.longpaths=true");
            foreach (var a in args)
                proc.StartInfo.ArgumentList.Add(a);
            var result = GitProcess.Run(proc, 20000, "Git executable unavailable.", () => "Git review timed out.");
            if (result.Exit != 0)
                throw new InvalidOperationException(
                    "Git " + args[0] + ": " + result.Error);
            return result.Output;
        }
    }
}
