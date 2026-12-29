using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using UndertaleModLib;
using UndertaleModLib.Util;

namespace UndertaleModTool.Collaboration
{
    internal static class WinTracking
    {
        internal static bool Available => PrivateConfiguration.PrivateMode;

        private sealed record State(string Path, bool Enabled, string LastKnownSha256,
            string Workspace = null, bool needs_plan = false,
            bool ShareNativeFolders = false, bool SharedLayoutExists = false,
            string SharedLayoutSha256 = null, string LastIncomingLayoutCommit = null);
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        private static string StatePath(string winPath)
        {
            string normalized = Path.GetFullPath(winPath).ToUpperInvariant();
            string id = Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
            return Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
                "MewMewModTool", "Collaboration", id + ".json");
        }

        private static string AcceptedFolderSnapshotPath(string winPath) =>
            Path.ChangeExtension(StatePath(winPath), ".native-folders.json");

        private static State Read(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            try
            {
                string file = StatePath(path);
                if (!File.Exists(file))
                    return null;
                var value = JsonSerializer.Deserialize<State>(File.ReadAllText(file));
                return value != null && !string.IsNullOrWhiteSpace(value.Path) &&
                    string.Equals(Path.GetFullPath(value.Path), Path.GetFullPath(path),
                        StringComparison.OrdinalIgnoreCase) ? value : null;
            }
            catch (Exception ex)
            {
                error_log.Report("[MMMT Collaboration] Could not read project state: ", ex);
                return null;
            }
        }

        internal static bool IsEnabled(string path) =>
            Available && Read(path)?.Enabled == true;

        internal static bool needs_plan(string path) =>
            Available && Read(path)?.needs_plan == true;

        internal static bool AreNativeFoldersShared(string path) =>
            Available && PrivateConfiguration.IsOsmo && Read(path) is { Enabled: true, ShareNativeFolders: true };

        internal static void SetNativeFolderSharing(string path, bool shared,
            NativeAssetFolderPortableIO.FileStamp reviewed = null)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) ||
                !string.Equals(Path.GetExtension(path), ".win", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Open a saved .win before changing folder sharing.");
            var state = Read(path);
            if (shared)
            {
                if (!Available || state?.Enabled != true)
                    throw new InvalidOperationException("Enable Collaboration for this WIN before sharing folders.");
                ValidateWorkspace(state.Workspace);
            }

            if (state != null)
            {
                var stamp = shared
                    ? FolderSync.Capture(state.Workspace)
                    : null;
                if (shared && reviewed != null &&
                    FolderSync.HasChanged(reviewed, stamp))
                    throw new IOException("The team folder layout changed during review. Reopen sharing to merge the latest version.");
                if (shared)
                    FolderSnapshot.Capture(
                        AcceptedFolderSnapshotPath(path),
                        FolderSync.GetPath(state.Workspace), stamp);
                Write(state with
                {
                    ShareNativeFolders = shared,
                    SharedLayoutExists = stamp?.Exists == true,
                    SharedLayoutSha256 = stamp?.Sha256,
                    LastIncomingLayoutCommit = shared ? state.LastIncomingLayoutCommit : null
                });
            }
        }

        internal static string LastIncomingNativeFolderCommit(string path)
        {
            if (!Available)
                return null;
            var state = Read(path);
            return state?.Enabled == true && state.ShareNativeFolders
                ? state.LastIncomingLayoutCommit : null;
        }

        internal static void MarkIncomingNativeFolderCommit(string path, string commit)
        {
            if (string.IsNullOrWhiteSpace(commit) ||
                (commit.Length != 40 && commit.Length != 64) ||
                !commit.All(Uri.IsHexDigit))
                throw new ArgumentException("A verified Git commit is required.", nameof(commit));
            var state = Read(path);
            if (state?.Enabled != true || !state.ShareNativeFolders)
                throw new InvalidOperationException("Folder sharing is not enabled for this WIN.");
            Write(state with
            {
                LastIncomingLayoutCommit = commit
            });
        }

        internal static NativeAssetFolderPortableLayout.Layout GetAcceptedNativeFolderLayout(string path)
        {
            if (!Available)
                return null;
            var state = Read(path);
            if (state?.Enabled != true || !state.ShareNativeFolders)
                return null;
            try
            {
                return FolderSnapshot.Read(
                    AcceptedFolderSnapshotPath(path),
                    new NativeAssetFolderPortableIO.FileStamp
                    {
                        Exists = state.SharedLayoutExists,
                        Sha256 = state.SharedLayoutSha256
                    });
            }
            catch (Exception ex)
            {
                error_log.Report("[MMMT Collaboration] Accepted folder layout unavailable: ", ex);
                return null;
            }
        }

        internal static NativeAssetFolderPortableIO.FileStamp GetNativeFolderBaseline(string path)
        {
            if (!Available)
                return null;
            var state = Read(path);
            return state?.Enabled == true && state.ShareNativeFolders
                ? new NativeAssetFolderPortableIO.FileStamp
                {
                    Exists = state.SharedLayoutExists,
                    Sha256 = state.SharedLayoutSha256
                } : null;
        }

        internal static void MarkNativeFolderPublished(string path,
            NativeAssetFolderPortableIO.FileStamp expected,
            NativeAssetFolderPortableIO.FileStamp updated, string expectedWorkspace = null)
        {
            var state = Read(path);
            if (state?.Enabled != true || !state.ShareNativeFolders ||
                (expectedWorkspace != null && !string.Equals(state.Workspace, expectedWorkspace, StringComparison.OrdinalIgnoreCase)) ||
                expected == null || updated == null ||
                FolderSync.HasChanged(expected,
                    new NativeAssetFolderPortableIO.FileStamp
                    {
                        Exists = state.SharedLayoutExists,
                        Sha256 = state.SharedLayoutSha256
                    }))
                throw new IOException("Folder-sharing configuration changed during synchronization.");
            FolderSnapshot.Capture(
                AcceptedFolderSnapshotPath(path),
                FolderSync.GetPath(state.Workspace), updated);
            Write(state with
            {
                SharedLayoutExists = updated.Exists,
                SharedLayoutSha256 = updated.Sha256
            });
        }

        internal static string GetWorkspace(string path)
        {
            if (!Available)
                return null;
            var state = Read(path);
            return state?.Enabled == true ? state.Workspace : null;
        }

        internal static void SetEnabled(string path, bool enabled, string selectedWorkspace = null)
        {
            if (!Available)
            {
                if (enabled)
                    throw new InvalidOperationException("Collaboration is disabled in this build.");
                return;
            }

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) ||
                !string.Equals(Path.GetExtension(path), ".win", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Open a saved .win before configuring collaboration.");

            var old = Read(path);
            string workspace = selectedWorkspace ?? old?.Workspace;
            if (enabled)
                workspace = ValidateWorkspace(workspace);

            string baseline = old?.LastKnownSha256;
            if (enabled && string.IsNullOrWhiteSpace(baseline))
                baseline = HashFile(path);
            bool needsProjection = enabled && (old?.needs_plan == true ||
                old?.Enabled != true || !string.Equals(old?.Workspace, workspace,
                    StringComparison.OrdinalIgnoreCase));
            bool keepFolderSharing = enabled && old?.Enabled == true &&
                string.Equals(old.Workspace, workspace, StringComparison.OrdinalIgnoreCase) &&
                old.ShareNativeFolders;
            Write(new State(Path.GetFullPath(path), enabled, baseline, workspace,
                needsProjection, keepFolderSharing,
                keepFolderSharing && old.SharedLayoutExists,
                keepFolderSharing ? old.SharedLayoutSha256 : null,
                keepFolderSharing ? old.LastIncomingLayoutCommit : null));
        }

        internal static string ValidateWorkspace(string workspace)
        {
            if (!Available)
                throw new InvalidOperationException("Collaboration is disabled in this build.");

            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
                throw new InvalidOperationException("Choose an existing local Git repository for this WIN.");
            string root = Path.GetFullPath(workspace).TrimEnd(Path.DirectorySeparatorChar);
            using var git = GitProcess.Create(root);
            git.StartInfo.StandardOutputEncoding = null;
            git.StartInfo.StandardErrorEncoding = null;
            git.StartInfo.ArgumentList.Add("-c");
            git.StartInfo.ArgumentList.Add("core.longpaths=true");
            git.StartInfo.ArgumentList.Add("rev-parse");
            git.StartInfo.ArgumentList.Add("--show-toplevel");
            var result = GitProcess.Run(git, 10000, "Git executable is unavailable.",
                () => "Git did not respond while selecting a workspace.");
            if (result.Exit != 0 ||
                !string.Equals(root, Path.GetFullPath(result.Output.Trim())
                    .TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Select the Git repository root, not an ordinary folder or subdirectory.");
            return root;
        }

        internal static void VerifyOpenWinBaseline(UndertaleModLib.UndertaleData data,
            string workspace)
        {
            if (data == null)
                throw new InvalidOperationException("Wait for a WIN to finish opening.");
            if (data.IsYYC())
                throw new InvalidOperationException(
                    "YYC games cannot be projected as editable GML.");
            workspace = ValidateWorkspace(workspace);
            string manifest = Path.Combine(workspace, ".mmmt", "project.json");
            if (!File.Exists(manifest))
                return;
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            if (!doc.RootElement.TryGetProperty("baselineIdentity", out var fingerprint) ||
                fingerprint.GetString() != GmlBaselineIdentity.Calculate(data))
                throw new InvalidOperationException(
                    "This Git workspace belongs to a different WIN structure. " +
                    "Select a compatible project repository instead.");
        }

        internal static async Task CheckOnOpenAsync(MainWindow owner, string path,
            UndertaleData openedData, string loadedHash)
        {
            if (!Available || !PrivateConfiguration.PrivateMode || owner == null ||
                openedData == null || string.IsNullOrWhiteSpace(loadedHash))
                return;
            var state = Read(path);
            if (state?.Enabled != true || string.IsNullOrWhiteSpace(state.Workspace) ||
                !Directory.Exists(state.Workspace))
                return;
            try
            {
                bool changed = !string.IsNullOrWhiteSpace(state.LastKnownSha256) &&
                    !string.Equals(loadedHash, state.LastKnownSha256, StringComparison.OrdinalIgnoreCase);
                string current = await Task.Run(() =>
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return Convert.ToHexStringLower(SHA256.HashData(stream));
                });
                if (owner.IsSaving || !ReferenceEquals(owner.Data, openedData) ||
                    !string.Equals(Path.GetFullPath(owner.FilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ||
                    !PrivateConfiguration.PrivateMode || Read(path) != state ||
                    !string.Equals(current, loadedHash, StringComparison.OrdinalIgnoreCase))
                    return;
                if (string.IsNullOrWhiteSpace(state.LastKnownSha256))
                {
                    Write(state with { LastKnownSha256 = loadedHash });
                    return;
                }
                if (!changed)
                    return;
                AssetRenameTracking.ObserveExternalReplacement(openedData, path, state.Workspace);
                var choice = MessageBoxExtensions.ShowMewMewDialog(owner,
                    "This data file has been modified outside of Mew Mew.\n\n" +
                    "Open Collaboration?",
                    "External data file changes detected",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (choice == MessageBoxResult.Yes && !string.IsNullOrWhiteSpace(state.Workspace) &&
                    ReferenceEquals(owner.Data, openedData) && !owner.IsSaving && PrivateConfiguration.PrivateMode &&
                    string.Equals(Path.GetFullPath(owner.FilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) &&
                    Read(path) == state)
                    GitCollaborationWindow.OpenAtWorkspace(state.Workspace);
            }
            catch (Exception ex)
            {
                error_log.Report("[MMMT Collaboration] Could not check external WIN changes: ", ex);
            }
        }

        internal static async Task<bool> RecordSuccessfulSaveAsync(string path,
            string expectedHash = null, string expectedWorkspace = null)
        {
            if (!Available)
                return false;
            var state = Read(path);
            if (state?.Enabled != true || !File.Exists(path))
                return false;
            if (expectedWorkspace != null && !string.Equals(state.Workspace, expectedWorkspace,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Collaboration baseline changed during save.");
            string current = await Task.Run(() => HashFile(path));
            bool changed = !string.Equals(current, state.LastKnownSha256,
                StringComparison.OrdinalIgnoreCase);
            if (Read(path) != state || (expectedHash != null && !string.Equals(current, expectedHash,
                    StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Collaboration baseline changed during save.");
            Write(state with
            {
                LastKnownSha256 = current,
                needs_plan = changed || state.needs_plan
            });
            return changed || state.needs_plan;
        }

        internal static void MarkProjected(string path, string recordedSha256, string expectedWorkspace = null)
        {
            if (!Available)
                return;
            var state = Read(path);
            if (state?.Enabled != true)
                return;
            if ((expectedWorkspace != null && !string.Equals(state.Workspace, expectedWorkspace, StringComparison.OrdinalIgnoreCase)) ||
                !string.Equals(state.LastKnownSha256, recordedSha256,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(HashFile(path), recordedSha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "The data file changed during export. Review the next save.");
            Write(state with
            {
                needs_plan = false
            });
        }

        internal static string LastRecordedHash(string path) => Read(path)?.LastKnownSha256;

        private static string HashFile(string path) =>
            ProjectState.HashFile(path);

        private static void Write(State state)
        {
            string path = StatePath(state.Path);
            AtomicFileWrite.WriteText(path, JsonSerializer.Serialize(state, JsonOptions),
                new UTF8Encoding(false));
        }
    }
}
