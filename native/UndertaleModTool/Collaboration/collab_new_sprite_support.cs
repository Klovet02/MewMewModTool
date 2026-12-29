using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationNewSpriteSupport
    {
        internal static bool CanReviewUntrackedSprite(string path,
            IReadOnlyCollection<string> knownDefinitions)
        {
            if (!ProjectState.IsNewSpriteResourcePath(path) ||
                knownDefinitions == null)
                return false;
            string[] parts = path.Replace('\\', '/').Split('/');
            if (parts.Length < 3)
                return false;
            string metadata = "sprites/" + parts[1] + "/" + parts[1] + ".yy";
            return knownDefinitions.Contains(metadata, StringComparer.OrdinalIgnoreCase);
        }

        internal static void ValidateDraft(string root, IReadOnlyList<string> selectedPaths,
            IReadOnlyList<string> untrackedSpritePaths,
            IReadOnlyCollection<string> trackedSpriteDefinitions = null)
        {
            var selected = new HashSet<string>(selectedPaths, StringComparer.OrdinalIgnoreCase);
            var untracked = new HashSet<string>(untrackedSpritePaths, StringComparer.OrdinalIgnoreCase);
            var knownDefinitions = new HashSet<string>(
                trackedSpriteDefinitions ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (string path in untracked)
            {
                if (!ProjectState.IsNewSpriteResourcePath(path))
                    throw new InvalidOperationException("Unsupported new sprite file: " + path);
                string[] parts = path.Replace('\\', '/').Split('/');
                string metadata = "sprites/" + parts[1] + "/" + parts[1] + ".yy";
                if (!selected.Contains(metadata) && !knownDefinitions.Contains(metadata))
                    throw new InvalidOperationException("Sprite " + parts[1] +
                        " needs its .yy definition committed with the frame files.");
            }

            string[] names = untracked.Where(ProjectState.IsNewSpriteMetadataPath)
                .Select(path => path.Split('/')[1])
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (string name in names)
            {
                string prefix = "sprites/" + name + "/";
                string dir = baseline_check.SafePath(root, "sprites/" + name);
                string metadata = prefix + name + ".yy";
                string metadataPath = baseline_check.SafePath(root, metadata);
                if (!selected.Contains(metadata) || !File.Exists(metadataPath) ||
                    !Directory.Exists(dir) ||
                    (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("New sprite " + name + " lacks a safe .yy definition.");

                string[] frames;
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(metadataPath),
                        new JsonDocumentOptions
                        {
                            AllowTrailingCommas = true,
                            CommentHandling = JsonCommentHandling.Disallow,
                            MaxDepth = 256
                        });
                    JsonElement resource = doc.RootElement;
                    string resourceName = resource.TryGetProperty("name", out var named)
                        ? named.GetString() ?? "" : resource.GetProperty("%Name").GetString() ?? "";
                    if (resource.GetProperty("resourceType").GetString() != "GMSprite" ||
                        !string.Equals(resourceName, name, StringComparison.Ordinal) ||
                        resource.TryGetProperty("type", out var type) && type.GetInt32() != 0)
                        throw new InvalidOperationException("Invalid or unsupported sprite metadata.");
                    frames = resource.GetProperty("frames").EnumerateArray()
                        .Select(frame => frame.GetProperty("name").GetString() ?? "")
                        .ToArray();
                }
                catch (Exception ex) when (ex is JsonException or KeyNotFoundException or
                                           InvalidOperationException or FormatException)
                {
                    throw new InvalidOperationException(
                        "New sprite " + name + " has invalid or unsupported .yy metadata.", ex);
                }
                if (frames.Length == 0 || frames.Any(id =>
                    string.IsNullOrWhiteSpace(id) || id.Contains('/') || id.Contains('\\') ||
                    id == "." || id == ".." || id.Contains(':')) ||
                    frames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != frames.Length)
                    throw new InvalidOperationException("New sprite " + name + " has invalid frame identifiers.");

                foreach (string id in frames)
                {
                    string relative = prefix + id + ".png";
                    if (!selected.Contains(relative) || !File.Exists(baseline_check.SafePath(root, relative)))
                        throw new InvalidOperationException(
                            "New sprite " + name + " must include every frame PNG in the same change group.");
                }
                foreach (string path in Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories))
                {
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("New sprite " + name + " contains a symlink.");
                    if ((attributes & FileAttributes.Directory) != 0)
                        continue;
                    string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                    if (!ProjectState.IsNewSpriteResourcePath(relative) ||
                        !selected.Contains(relative))
                        throw new InvalidOperationException(
                            "New sprite " + name + " has files missing from its change group: " + relative);
                }
            }
        }
    }
}
