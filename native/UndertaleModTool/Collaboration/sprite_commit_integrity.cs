using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class SpriteCommitIntegrity
    {
        internal static void Validate(string root, IReadOnlyCollection<string> selectedPaths,
            IReadOnlyCollection<string> headPaths, Func<string, string> readHeadMetadata)
        {
            if (selectedPaths == null || headPaths == null || readHeadMetadata == null)
                throw new ArgumentNullException(nameof(selectedPaths));
            var selected = new HashSet<string>(selectedPaths, StringComparer.OrdinalIgnoreCase);
            var head = new HashSet<string>(headPaths, StringComparer.OrdinalIgnoreCase);
            var grouped = selected.Where(ProjectState.IsNewSpriteResourcePath)
                .GroupBy(path => path.Replace('\\', '/').Split('/')[1],
                    StringComparer.OrdinalIgnoreCase);
            foreach (var group in grouped)
            {
                string name = group.Key;
                string prefix = "sprites/" + name + "/";
                string yyPath = prefix + name + ".yy";
                string json;
                if (selected.Contains(yyPath))
                {
                    string full = baseline_check.SafePath(root, yyPath);
                    if (!File.Exists(full) || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Sprite " + name + " has missing or unsafe .yy metadata.");
                    json = File.ReadAllText(full);
                }
                else if (head.Contains(yyPath))
                    json = readHeadMetadata(yyPath);
                else
                    throw new InvalidOperationException("Sprite " + name +
                        " has no committed .yy. Include its definition with the PNGs.");

                string[] ids;
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(json,
                        new JsonDocumentOptions
                        {
                            AllowTrailingCommas = true,
                            CommentHandling = JsonCommentHandling.Disallow,
                            MaxDepth = 256
                        });
                    JsonElement item = doc.RootElement;
                    string resourceName = item.TryGetProperty("name", out var named)
                        ? named.GetString() ?? "" :
                        item.TryGetProperty("%Name", out var legacy) ? legacy.GetString() ?? "" : "";
                    if (!string.Equals(resourceName, name, StringComparison.Ordinal) ||
                        item.GetProperty("resourceType").GetString() != "GMSprite" ||
                        (item.TryGetProperty("type", out var type) && type.GetInt32() != 0))
                        throw new InvalidOperationException("Wrong resource identity or unsupported sprite type.");
                    ids = item.GetProperty("frames").EnumerateArray()
                        .Select(frame => frame.GetProperty("name").GetString() ?? "")
                        .ToArray();
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or
                                           KeyNotFoundException or FormatException)
                {
                    throw new InvalidOperationException("Sprite " + name +
                        " has invalid .yy metadata in the effective Git commit.", ex);
                }

                if (ids.Length == 0 ||
                    ids.Any(id => string.IsNullOrWhiteSpace(id) || id == "." || id == ".." ||
                        id.Contains('/') || id.Contains('\\') || id.Contains(':')) ||
                    ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Length)
                    throw new InvalidOperationException("Sprite " + name +
                        " contains invalid or duplicate frame IDs.");

                var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string id in ids)
                {
                    string relative = prefix + id + ".png";
                    referenced.Add(relative);
                    if (selected.Contains(relative))
                    {
                        string file = baseline_check.SafePath(root, relative);
                        if (!File.Exists(file) ||
                            (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidOperationException("Sprite " + name +
                                " is missing a selected frame: " + relative);
                    }
                    else if (!head.Contains(relative))
                        throw new InvalidOperationException("Sprite " + name +
                            " would be incomplete after this commit. Missing frame: " + relative +
                            ". Include the frame in the same change group.");
                }

                foreach (string path in group)
                {
                    string suffix = path.Substring(prefix.Length);
                    if (!suffix.Contains('/') && suffix.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
                        !referenced.Contains(path))
                        throw new InvalidOperationException("Sprite " + name +
                            " contains a frame PNG not referenced by its .yy: " + path);
                }
            }
        }
    }
}
