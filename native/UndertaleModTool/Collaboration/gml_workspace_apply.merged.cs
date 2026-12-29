using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModLib.Decompiler;

namespace UndertaleModTool.Collaboration
{
    internal static partial class GmlWorkspaceApply
    {
        internal static Task<BridgeResourceBundleApply.ApplyResult> ApplyMergedAsync(MainWindow main,
            GmlIncomingReview.Review review, GmlIncomingReview.Item item, string mergedSource,
            bool explicitlyResolved = false)
        {
            if (main?.Data == null || main.IsSaving || review == null || item == null ||
                !review.Items.Any(entry => ReferenceEquals(entry, item)))
                throw new InvalidOperationException("Incoming files with conflicts cannot be applied.");
            return BridgeResourceBundleApply.ApplyMixedIncomingAsync(main, review.Root, review.Upstream,
                review.UpstreamCommit, Array.Empty<string>(), new[] { item.Path }, new[] { item.Path }, null,
                mergedReview: review, mergedItem: item, mergedSource: mergedSource, explicitlyResolved: explicitlyResolved);
        }

        internal static Task<ApplyResult> ApplyMergedAsync(UndertaleData data,
            GmlIncomingReview.Review review, GmlIncomingReview.Item item, string mergedSource,
            bool explicitlyResolved, ResourceTransaction sharedTransaction)
        {
            if (data == null || data.IsYYC() || data.UnsupportedBytecodeVersion ||
                data.ToolInfo.rollback_failed || sharedTransaction == null || review == null ||
                item == null || item.Bridge == null ||
                !review.Items.Any(entry => ReferenceEquals(entry, item)) ||
                item.State == "Unsupported" || !SafeCodePath(item.Path) ||
                !GmlMerge.IsValidCandidate(mergedSource) ||
                (!explicitlyResolved && ((!item.SourceVerified &&
                 !string.Equals(item.CurrentSource, item.BaseSource, StringComparison.Ordinal) &&
                 !string.Equals(item.CurrentSource, item.IncomingSource, StringComparison.Ordinal)) ||
                !GmlMerge.IsCleanCandidate(item.BaseSource, item.CurrentSource, item.IncomingSource, mergedSource))))
                throw new InvalidOperationException("Incoming files with conflicts cannot be applied.");

            string root = review.Root;
            VerifyMergedReview(root, data, review, item);
            reject_fn_dep(data, root, review.UpstreamCommit, new[] { item.Path });

            return Task.FromResult(ApplyCoreAsync(root, data, new[] { item.Path },
                _ => mergedSource, _ => VerifyMergedReview(root, data, review, item),
                _ => null, sharedTransaction));
        }

        internal static void VerifyMergedReview(string root, UndertaleData data,
            GmlIncomingReview.Review review, GmlIncomingReview.Item item, bool checkWorkspace = true)
        {
            if (review == null || item?.Bridge == null || item.State == "Unsupported" ||
                !review.Items.Any(entry => ReferenceEquals(entry, item)) || !SafeCodePath(item.Path) ||
                !string.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(review.Root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(GmlBaselineIdentity.Calculate(data), review.BaselineIdentity, StringComparison.Ordinal) ||
                !string.Equals(GmlIncomingReview.ReadBridgeIdentity(root), review.BridgeIdentity, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(git_commit(root, "HEAD"), review.LocalCommit, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(git_commit(root, review.Upstream), review.UpstreamCommit, StringComparison.OrdinalIgnoreCase) ||
                RunGitText(root, "symbolic-ref", "--quiet", "--short", "HEAD").Trim() != review.Branch ||
                RunGitText(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}").Trim() != review.Upstream ||
                !string.Equals(RunGitText(root, "merge-base", review.LocalCommit, review.UpstreamCommit).Trim(),
                    review.BaseCommit, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(ReadGitSource(root, review.BaseCommit, item.Path), item.BaseSource, StringComparison.Ordinal) ||
                !string.Equals(ReadGitSource(root, review.UpstreamCommit, item.Path), item.IncomingSource, StringComparison.Ordinal))
                throw new InvalidOperationException("Git references, Bridge identity, or the loaded WIN changed during review. Retry.");

            item.Bridge.Verify();
            if (checkWorkspace && baseline_check.Hash(baseline_check.SafePath(root, item.Path)) != item.WorkspaceHash)
                throw new InvalidOperationException("Git references, Bridge identity, or the loaded WIN changed during review. Retry.");

            var entries = IncomingInventory.ByPath(data);
            if (!entries.TryGetValue(item.Path, out var entry) || entry.Code.ParentEntry != null)
                throw new InvalidOperationException("Apply supports existing script and object-event GML only: " + item.Path);
            var context = new GlobalDecompileContext(data);
            string raw = new Underanalyzer.Decompiler.DecompileContext(context, entry.Code, data.ToolInfo.DecompilerSettings).DecompileToString();
            Mewsrc.require_decompiled(raw, entry.CodeName);
            var source = Mewsrc.ResolveDecompiled(entry.CodeName, raw, new Mewsrc.SourceIndex(data));
            string projected = gml_bridge_enums.Load(root).ProjectForWorkspace(source.Source);
            if (!string.Equals(projected, item.CurrentSource, StringComparison.Ordinal) ||
                item.SourceVerified != source.Provenance.EndsWith("-verified", StringComparison.Ordinal))
                throw new InvalidOperationException("Git references, Bridge identity, or the loaded WIN changed during review. Retry.");
        }
    }
}
