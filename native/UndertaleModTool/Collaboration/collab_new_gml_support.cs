using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationNewGmlSupport
    {
        internal static void ValidateDraft(string root, IReadOnlyList<string> selectedPaths,
            IReadOnlyList<string> allUntrackedGmlResources,
            IReadOnlyList<string> trackedGmlResources)
        {
            var selected = new HashSet<string>(selectedPaths, StringComparer.OrdinalIgnoreCase);
            var untracked = new HashSet<string>(allUntrackedGmlResources,
                StringComparer.OrdinalIgnoreCase);
            var alreadyShared = new HashSet<string>(trackedGmlResources,
                StringComparer.OrdinalIgnoreCase);
            foreach (string path in selected.Where(untracked.Contains))
            {
                if (!ProjectState.IsNewGmlResourcePath(path))
                    throw new InvalidOperationException("Unsupported untracked script/object resource: " + path);
                string[] parts = path.Split('/');
                string prefix = parts[0] + "/" + parts[1] + "/";
                string metadata = prefix + parts[1] + ".yy";
                if (path.EndsWith(".gml", StringComparison.OrdinalIgnoreCase) &&
                    untracked.Contains(metadata) && !selected.Contains(metadata))
                    throw new InvalidOperationException(
                        "New " + parts[0] + " resource " + parts[1] +
                        " has an untracked .yy definition. Include its metadata with the GML.");

                if (!path.Equals(metadata, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool newGmlSelected = selected.Any(x =>
                    x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    x.EndsWith(".gml", StringComparison.OrdinalIgnoreCase));
                bool sourcePreviouslyShared = alreadyShared.Any(x =>
                    x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    x.EndsWith(".gml", StringComparison.OrdinalIgnoreCase));
                string absolute = baseline_check.SafePath(root, path);
                if ((File.GetAttributes(absolute) & FileAttributes.ReparsePoint) != 0 ||
                    new FileInfo(absolute).Length > 1024 * 1024)
                    throw new InvalidOperationException("Unsafe or oversized resource metadata: " + metadata);
                using JsonDocument definition = JsonDocument.Parse(File.ReadAllText(absolute),
                    new JsonDocumentOptions
                    {
                        AllowTrailingCommas = true,
                        CommentHandling = JsonCommentHandling.Disallow,
                        MaxDepth = 256
                    });
                JsonElement json = definition.RootElement;
                string expectedType = parts[0].Equals("scripts", StringComparison.OrdinalIgnoreCase)
                    ? "GMScript" : "GMObject";
                if (!json.TryGetProperty("resourceType", out JsonElement type) ||
                    type.ValueKind != JsonValueKind.String ||
                    type.GetString() != expectedType ||
                    !json.TryGetProperty("name", out JsonElement name) ||
                    name.ValueKind != JsonValueKind.String ||
                    !string.Equals(name.GetString(), parts[1], StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        "Invalid GameMaker resource identity in " + metadata);

                if (!newGmlSelected && !sourcePreviouslyShared)
                {
                    bool eventlessObject = parts[0].Equals("objects", StringComparison.OrdinalIgnoreCase) &&
                        json.TryGetProperty("eventList", out JsonElement events) &&
                        events.ValueKind == JsonValueKind.Array && events.GetArrayLength() == 0;
                    if (!eventlessObject)
                        throw new InvalidOperationException(
                            "New resource definition " + metadata +
                            " requires its GML source in this change group unless that GML is already tracked.");
                }
            }
        }
    }
}
