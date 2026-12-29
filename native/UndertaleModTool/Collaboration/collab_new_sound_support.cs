using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationNewSoundSupport
    {
        internal static void ValidateDraft(string root, IReadOnlyList<string> selectedPaths,
            IReadOnlyList<string> untrackedSoundPaths)
        {
            var selected = new HashSet<string>(selectedPaths, StringComparer.OrdinalIgnoreCase);
            if (selected.Any(path => path.EndsWith(".yyp", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("GameMaker .yyp files cannot be shared through Collaboration.");

            foreach (string path in untrackedSoundPaths)
            {
                if (!ProjectState.IsNewSoundResourcePath(path))
                    throw new InvalidOperationException("Unsupported new sound resource: " + path);
                string[] parts = path.Replace('\\', '/').Split('/');
                string metadataPath = "sounds/" + parts[1] + "/" + parts[1] + ".yy";
                if (!selected.Contains(metadataPath) ||
                    !untrackedSoundPaths.Contains(metadataPath, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "New sound " + parts[1] + " must include its untracked .yy definition and audio payload.");
            }

            string[] newSounds = untrackedSoundPaths
                .Where(ProjectState.IsNewSoundMetadataPath)
                .Select(path => path.Replace('\\', '/').Split('/')[1])
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            foreach (string name in newSounds)
            {
                string prefix = "sounds/" + name + "/";
                string metadata = prefix + name + ".yy";
                if (!selected.Contains(metadata))
                    throw new InvalidOperationException(
                        "New sound " + name + " is missing its .yy metadata in the change group.");

                string directory = baseline_check.SafePath(root, "sounds/" + name);
                string metadataFile = baseline_check.SafePath(root, "sounds/" + name + "/" + name + ".yy");
                if (!Directory.Exists(directory) ||
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
                    Directory.EnumerateDirectories(directory).Any() ||
                    !File.Exists(metadataFile))
                    throw new InvalidOperationException("New sound " + name + " has an incomplete or unsafe resource folder.");

                string soundFile;
                int compression;
                bool preload;
                string audioGroup;
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(metadataFile),
                        new JsonDocumentOptions
                    {
                        AllowTrailingCommas = true,
                        CommentHandling = JsonCommentHandling.Disallow,
                        MaxDepth = 256
                    });
                    JsonElement soundMetadata = document.RootElement;
                    soundFile = soundMetadata.GetProperty("soundFile").GetString();
                    compression = soundMetadata.TryGetProperty("compression", out var compressionValue) &&
                                  compressionValue.TryGetInt32(out int mode) ? mode : 0;
                    preload = !soundMetadata.TryGetProperty("preload", out var preloadValue) ||
                              preloadValue.ValueKind != JsonValueKind.False;
                    audioGroup = soundMetadata.TryGetProperty("audioGroupId", out var groupValue) &&
                                 groupValue.ValueKind == JsonValueKind.Object &&
                                 groupValue.TryGetProperty("name", out var nameValue)
                        ? nameValue.GetString() : "audiogroup_default";
                }
                catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException ||
                                            ex is InvalidOperationException)
                {
                    throw new InvalidOperationException("New sound " + name + " has invalid .yy metadata.", ex);
                }

                if (compression < 0 || compression > 2 || !preload ||
                    !(string.IsNullOrWhiteSpace(audioGroup) ||
                      string.Equals(audioGroup, "audiogroup_default", StringComparison.Ordinal)))
                    throw new InvalidOperationException(
                        "New sound " + name + " uses streaming or an external audio group, which Collaboration cannot import.");
                if (string.IsNullOrWhiteSpace(soundFile) ||
                    !string.Equals(soundFile, Path.GetFileName(soundFile), StringComparison.Ordinal) ||
                    !ProjectState.IsNewSoundResourcePath(prefix + soundFile) ||
                    !selected.Contains(prefix + soundFile) ||
                    !File.Exists(baseline_check.SafePath(root, "sounds/" + name + "/" + soundFile)))
                    throw new InvalidOperationException(
                        "New sound " + name + " needs its audio payload in the same change group.");

                foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
                {
                    string relative = prefix + Path.GetFileName(file);
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 ||
                        (!relative.Equals(metadata, StringComparison.OrdinalIgnoreCase) &&
                         !relative.Equals(prefix + soundFile, StringComparison.OrdinalIgnoreCase)) ||
                        !selected.Contains(relative))
                        throw new InvalidOperationException(
                            "New sound " + name + " has an unsupported or unselected file: " + relative);
                    if (new FileInfo(file).Length > 128L * 1024 * 1024)
                        throw new InvalidOperationException(
                            "New sound " + name + " has a file over the 128 MiB resource-apply limit.");
                }
            }
        }
    }
}
