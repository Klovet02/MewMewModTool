using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using UndertaleModLib;
using UndertaleModTool;

namespace UndertaleModTool.Collaboration
{
    internal static class win_owner
    {
        internal static void check_owner(MainWindow main, string root,
            UndertaleData data)
        {
            if (data == null || !ReferenceEquals(main.Data, data))
                throw new InvalidOperationException("Open a WIN before applying Collaboration changes.");
            string winPath = main.FilePath;
            if (string.IsNullOrWhiteSpace(winPath))
                throw new InvalidOperationException("The open WIN has no file path.");

            string configured = WinTracking.GetWorkspace(winPath);
            if (string.IsNullOrWhiteSpace(configured) ||
                !string.Equals(Path.GetFullPath(configured).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "This Collaboration workspace is not configured for the open WIN.");

            string bridge = baseline_check.SafePath(root, ProjectState.BridgeDirectoryName);
            if (File.Exists(baseline_check.SafePath(bridge, "EXPORT_INCOMPLETE.txt")))
                throw new InvalidOperationException("The local GameMaker Bridge export is incomplete.");

            string manifestPath = baseline_check.SafePath(bridge, "manifest.json");
            if (!File.Exists(manifestPath))
                throw new InvalidOperationException(
                    "This workspace has no completed GameMaker Bridge manifest.");
            using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
            if (!manifest.RootElement.TryGetProperty("DataIdentitySha256", out JsonElement identity) ||
                identity.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(identity.GetString()))
                throw new InvalidOperationException(
                    "The GameMaker Bridge manifest has no structural identity.");

        }
    }
}
