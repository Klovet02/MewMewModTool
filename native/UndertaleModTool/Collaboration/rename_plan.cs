using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal sealed class rename_plan
    {
        private readonly string root;
        private readonly string backupRoot;
        private readonly string manifestPath;
        private readonly byte[] manifestBefore;
        private readonly bool hadManifest;
        private readonly List<(string Original, string Backup)> moved = new();
        private bool manifestWritten;
        private bool complete;

        private rename_plan(string root)
        {
            this.root = root;
            backupRoot = Path.Combine(root, ".mmmt-bridge",
                "asset-renames-" + Guid.NewGuid().ToString("N"));
            manifestPath = Path.Combine(root, ".mmmt", "asset-renames.json");
            hadManifest = File.Exists(manifestPath);
            string manifestDirectory = Path.GetDirectoryName(manifestPath);
            if ((Directory.Exists(manifestDirectory) &&
                 (File.GetAttributes(manifestDirectory) & FileAttributes.ReparsePoint) != 0) ||
                (hadManifest &&
                 (File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidDataException();
            manifestBefore = hadManifest ? File.ReadAllBytes(manifestPath) : null;
        }

        internal static rename_plan Apply(
            string root, IReadOnlyList<AssetRename.Target> plan,
            Func<string[], string> git, IReadOnlyList<AssetRename.Target> projected = null)
        {
            projected ??= Array.Empty<AssetRename.Target>();
            if (plan == null || plan.Count == 0)
                return null;
            if (git == null)
                throw new InvalidDataException();
            var combined = RenameManifest.MergePending(projected, plan);

            var transaction = new rename_plan(Path.GetFullPath(root));
            try
            {
                transaction.Prepare(plan, git, projected, combined);
                return transaction;
            }
            catch (Exception error)
            {
                try
                {
                    transaction.Rollback();
                }
                catch (Exception rollback)
                {
                    throw new AggregateException(error, rollback);
                }
                throw;
            }
        }

        private void Prepare(IReadOnlyList<AssetRename.Target> plan,
            Func<string[], string> git, IReadOnlyList<AssetRename.Target> projected,
            IReadOnlyList<AssetRename.Target> combined)
        {
            if (hadManifest &&
                (File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();
            var pending = RenameManifest.ReadPending(root, git);
            if (projected.Count == 0 && !string.IsNullOrWhiteSpace(git(new[]
                { "status", "--porcelain=v1", "--untracked-files=all", "--", RenameManifest.Path })))
                throw new InvalidOperationException("Pending resource rename changes must be resolved: " + RenameManifest.Path);
            if (!pending.SequenceEqual(projected))
                throw new InvalidOperationException("Pending resource renames changed during export: " + RenameManifest.Path);
            if (projected.Count > 0)
                RenameManifest.check_plan(root, projected, git);
            RenameManifest.ReadForPublication(RenameManifest.Serialize(combined));

            foreach (var target in plan)
            {
                string kind = AssetRenameTracking.Folder(target.Kind);
                string oldPrefix = kind + "/" + target.From + "/";
                string oldMetadata = oldPrefix + target.From + ".yy";
                string newPrefix = kind + "/" + target.To + "/";
                string newMetadata = newPrefix + target.To + ".yy";
                string sourceName = RenameManifest.plan_source_name(target, projected);
                if (sourceName != target.From)
                    RenameManifest.ValidateIntermediateSource(root, kind, sourceName, git);
                string oldDir = Path.Combine(root, kind, sourceName);
                string newDir = Path.Combine(root, kind, target.To);
                string newFile = Path.Combine(root,
                    newMetadata.Replace('/', Path.DirectorySeparatorChar));

                bool oldPresent = Directory.Exists(oldDir);
                bool oldTracked = !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--",
                    oldMetadata })) || (target.Kind == AssetRename.Kind.Script &&
                    !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--",
                        oldPrefix + target.From + ".gml" })));
                if ((!oldPresent &&
                     (target.Kind is not (AssetRename.Kind.Script or AssetRename.Kind.Object) || File.Exists(oldDir))) ||
                    !Directory.Exists(newDir) ||
                    !File.Exists(newFile) ||
                    (oldPresent && (File.GetAttributes(oldDir) & FileAttributes.ReparsePoint) != 0) ||
                    (File.GetAttributes(newDir) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(newFile) & FileAttributes.ReparsePoint) != 0 ||
                    !oldTracked ||
                    !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--", newPrefix })) ||
                    !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--others",
                        "--exclude-standard", "--", oldPrefix })))
                    throw new InvalidDataException("Cannot verify resource rename " + target.From + " → " + target.To +
                        ": " + oldPrefix + " or " + newPrefix);
                if (!oldPresent)
                {
                    string[] priorFiles = Split(git(new[] { "ls-files", "-z", "--", oldPrefix }));
                    string[] missing = Split(git(new[] { "diff", "--name-only", "--no-renames",
                        "--diff-filter=D", "-z", "HEAD", "--", oldPrefix }));
                    if (priorFiles.Length == 0 ||
                        priorFiles.Any(path => !missing.Contains(path, StringComparer.OrdinalIgnoreCase)))
                        throw new InvalidDataException("Original rename files have not been deleted: " + oldPrefix);
                }

                using JsonDocument metadata = JsonDocument.Parse(File.ReadAllText(newFile),
                    new JsonDocumentOptions
                    {
                        AllowTrailingCommas = true,
                        CommentHandling = JsonCommentHandling.Disallow,
                        MaxDepth = 256
                    });
                if (!metadata.RootElement.TryGetProperty("name", out var name) ||
                    name.ValueKind != JsonValueKind.String ||
                    !string.Equals(name.GetString(), target.To, StringComparison.Ordinal))
                    throw new InvalidDataException("Resource metadata name mismatch: " + newMetadata + ". Expected: " + target.To);
            }

            string manifestDirectory = Path.GetDirectoryName(manifestPath);
            string bridgeDirectory = Path.GetDirectoryName(backupRoot);
            if ((Directory.Exists(manifestDirectory) &&
                 (File.GetAttributes(manifestDirectory) & FileAttributes.ReparsePoint) != 0) ||
                (Directory.Exists(bridgeDirectory) &&
                 (File.GetAttributes(bridgeDirectory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidDataException();
            Directory.CreateDirectory(backupRoot);
            for (int i = 0; i < plan.Count; i++)
            {
                var target = plan[i];
                string kind = AssetRenameTracking.Folder(target.Kind);
                string previous = Path.Combine(root, kind, RenameManifest.plan_source_name(target, projected));
                string backup = Path.Combine(backupRoot, i.ToString());
                if (Directory.Exists(previous))
                {
                    Directory.Move(previous, backup);
                    moved.Add((previous, backup));
                }
            }

            string json = RenameManifest.Serialize(combined);
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath));
            string temporary = manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, json, new UTF8Encoding(false));
                File.Move(temporary, manifestPath, true);
                manifestWritten = true;
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }

            RenameManifest.check_plan(root, combined, git);
        }

        private static string[] Split(string text) =>
            (text ?? string.Empty).Split('\0', StringSplitOptions.RemoveEmptyEntries);

        internal void Complete()
        {
            complete = true;
            if (Directory.Exists(backupRoot))
            {
                try
                {
                    Directory.Delete(backupRoot, true);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        internal void Rollback()
        {
            if (complete)
                return;
            if (manifestWritten)
            {
                if (hadManifest)
                {
                    string restore = manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllBytes(restore, manifestBefore);
                        File.Move(restore, manifestPath, true);
                    }
                    finally
                    {
                        if (File.Exists(restore))
                            File.Delete(restore);
                    }
                }
                else if (File.Exists(manifestPath))
                    File.Delete(manifestPath);
            }
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                var item = moved[i];
                if (!Directory.Exists(item.Backup) ||
                    Directory.Exists(item.Original) || File.Exists(item.Original))
                    throw new IOException();
                Directory.Move(item.Backup, item.Original);
            }
            if (Directory.Exists(backupRoot))
                Directory.Delete(backupRoot);
            complete = true;
        }
    }
}
