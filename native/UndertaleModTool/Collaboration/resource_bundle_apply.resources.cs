using System;
using System.Collections.Generic;

namespace UndertaleModTool.Collaboration
{
    internal static partial class BridgeResourceBundleApply
    {
        internal enum ResourceKind
        {
            Sprite, Sound, Shader, Room
        }

        internal sealed record ApplyResult(int Applied, int AlreadyApplied,
            IReadOnlyList<string> AppliedResources);

        private sealed record ResourceId(ResourceKind Kind, string Name, string Prefix)
        {
            internal string Label => Kind + " " + Name;
        }

        internal static bool IsApplicableResourcePath(string path) =>
            get_bundle_res(path, out _);

        internal static string ResourceLabelForPath(string path) =>
            get_bundle_res(path, out var resource) ? resource.Label : null;

        private static bool get_bundle_res(string path, out ResourceId resource)
        {
            resource = null;
            if (string.IsNullOrWhiteSpace(path) || !ProjectState.IsReviewablePath(path))
                return false;
            string normalized = path.Replace('\\', '/');
            string[] parts = normalized.Split('/');
            if (parts.Length < 3 || string.IsNullOrWhiteSpace(parts[1]))
                return false;
            ResourceKind kind;
            if (parts[0].Equals("sprites", StringComparison.OrdinalIgnoreCase))
                kind = ResourceKind.Sprite;
            else if (parts[0].Equals("sounds", StringComparison.OrdinalIgnoreCase))
                kind = ResourceKind.Sound;
            else if (parts[0].Equals("shaders", StringComparison.OrdinalIgnoreCase))
                kind = ResourceKind.Shader;
            else if (ProjectState.IsRoomResourcePath(normalized))
                kind = ResourceKind.Room;
            else
                return false;
            string name = parts[1];
            resource = new ResourceId(kind, name, parts[0].ToLowerInvariant() + "/" + name + "/");
            return true;
        }

        internal static bool IsRenameManifestPath(string path) =>
            string.Equals(path?.Replace('\\', '/'),
                RenameManifest.Path, StringComparison.Ordinal);
    }
}
