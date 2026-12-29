using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace UndertaleModTool.Collaboration
{
    internal sealed class RenameBackup : IDisposable
    {
        private readonly string directory;
        private readonly List<(string Original, string Copy)> folders = new();
        private bool restoreChecked;
        private bool disposed;

        private RenameBackup()
        {
            directory = Path.Combine(Path.GetTempPath(),
                "MMMT_Collaboration_Rename_" + Guid.NewGuid().ToString("N"));
        }

        internal static RenameBackup Capture(
            string root, IReadOnlyList<AssetRename.Target> renames,
            Func<string[], string> git, IReadOnlyList<AssetRename.Target> projected = null)
        {
            if (renames == null || renames.Count == 0)
                return null;
            if (git == null)
                throw new ArgumentNullException(nameof(git));

            RenameManifest.MergePending(projected, renames);
            if (projected?.Count > 0)
                RenameManifest.check_plan(root, projected, git);

            var backup = new RenameBackup();
            root = Path.GetFullPath(root);
            try
            {
                for (int i = 0; i < renames.Count; i++)
                {
                    var rename = renames[i];
                    string kind = AssetRenameTracking.Folder(rename.Kind);
                    string relative = kind + "/" + rename.From + "/";
                    string oldMetadata = relative + rename.From + ".yy";
                    string sourceName = RenameManifest.plan_source_name(rename, projected);
                    if (sourceName != rename.From)
                        RenameManifest.ValidateIntermediateSource(root, kind, sourceName, git);
                    string original = Path.Combine(root, kind, sourceName);
                    string destination = Path.Combine(root, kind, rename.To);
                    bool tracked = !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--", oldMetadata })) ||
                        (rename.Kind == AssetRename.Kind.Script &&
                         !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--",
                             relative + rename.From + ".gml" })));
                    if (!tracked || File.Exists(original) || File.Exists(destination) ||
                        (Directory.Exists(destination) &&
                         (rename.Kind is not (AssetRename.Kind.Script or AssetRename.Kind.Object) ||
                          (File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0 ||
                          !string.IsNullOrWhiteSpace(git(new[] { "ls-files", "--",
                              kind + "/" + rename.To + "/" })))))
                        throw new InvalidDataException();
                    if (rename.Kind == AssetRename.Kind.Object && Directory.Exists(destination))
                    {
                        string metadata = Path.Combine(destination, rename.To + ".yy");
                        if (!File.Exists(metadata) || (File.GetAttributes(metadata) & FileAttributes.ReparsePoint) != 0 ||
                            Directory.EnumerateDirectories(destination).Any() ||
                            Directory.EnumerateFiles(destination).Any(path =>
                                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                                !(Path.GetFileName(path) == rename.To + ".yy" ||
                                  path.EndsWith(".gml", StringComparison.OrdinalIgnoreCase))))
                            throw new InvalidDataException(destination);
                        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(metadata),
                            new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true });
                        if (!document.RootElement.TryGetProperty("name", out var name) ||
                            name.ValueKind != System.Text.Json.JsonValueKind.String || name.GetString() != rename.To)
                            throw new InvalidDataException(metadata);
                    }
                    if (Directory.Exists(original))
                    {
                        string copy = Path.Combine(backup.directory, i.ToString());
                        CopyTree(original, copy);
                        backup.folders.Add((original, copy));
                    }
                    else
                    {
                        if (rename.Kind is not (AssetRename.Kind.Script or AssetRename.Kind.Object))
                            throw new InvalidDataException();
                        string[] prior = git(new[] { "ls-files", "-z", "--", relative })
                            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
                        string[] deleted = git(new[] { "diff", "--name-only", "--no-renames",
                            "--diff-filter=D", "-z", "HEAD", "--", relative })
                            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
                        if (prior.Length == 0 ||
                            prior.Any(path => !deleted.Contains(path, StringComparer.OrdinalIgnoreCase)))
                            throw new InvalidDataException();
                    }
                }
                return backup;
            }
            catch
            {
                backup.DeleteCopies();
                throw;
            }
        }

        internal void RestoreMissingSources()
        {
            if (disposed)
                throw new ObjectDisposedException(nameof(RenameBackup));
            foreach (var folder in folders)
            {
                if (Directory.Exists(folder.Original))
                {
                    if ((File.GetAttributes(folder.Original) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException();
                    continue;
                }
                if (File.Exists(folder.Original))
                    throw new InvalidDataException();
                try
                {
                    CopyTree(folder.Copy, folder.Original);
                }
                catch
                {
                    if (Directory.Exists(folder.Original))
                        try
                        {
                            Directory.Delete(folder.Original, true);
                        }
                        catch
                        {
                        }
                    throw;
                }
            }
            restoreChecked = true;
        }

        internal void Release()
        {
            if (disposed)
                return;
            if (!restoreChecked)
                throw new InvalidOperationException();
            DeleteCopies();
            disposed = true;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            try
            {
                if (!restoreChecked)
                    RestoreMissingSources();
                Release();
            }
            catch (Exception ex)
            {
                throw new IOException("Resource rename recovery copy remains at " +
                    directory, ex);
            }
        }

        private static void CopyTree(string from, string to)
        {
            if ((File.GetAttributes(from) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();
            Directory.CreateDirectory(to);
            foreach (string file in Directory.EnumerateFiles(from))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException();
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), false);
            }
            foreach (string child in Directory.EnumerateDirectories(from))
                CopyTree(child, Path.Combine(to, Path.GetFileName(child)));
        }

        private void DeleteCopies()
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }
}
