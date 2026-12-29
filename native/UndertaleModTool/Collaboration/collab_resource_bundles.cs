using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationResourceBundles
    {
        internal sealed record Bundle(string Key, string Name, string Kind, IReadOnlyList<string> Paths)
        {
            internal string Detail => Kind + ": " + Paths.Count +
                (Paths.Count == 1 ? " file" : " files");
        }

        internal enum NameIssue { Missing, Ambiguous, Ineligible }

        internal static (string[] Keys, (string Name, NameIssue Issue)[] Unresolved) find_names(
            string input, IEnumerable<(string Key, IEnumerable<string> Names, bool Eligible)> rows)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            var index = rows.SelectMany(row => row.Names.Select(name => (Name: name, Row: row)))
                .ToLookup(entry => entry.Name, entry => entry.Row, comparer);
            var keys = new HashSet<string>(comparer);
            var unresolved = new List<(string Name, NameIssue Issue)>();
            foreach (string name in (input ?? string.Empty).Split(new[] { '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries).Select(name => name.Trim())
                .Where(name => name.Length != 0).Distinct(comparer))
            {
                var matches = index[name].GroupBy(row => row.Key, comparer).Select(group => group.First()).ToArray();
                if (matches.Length != 1)
                    unresolved.Add((name, matches.Length == 0 ? NameIssue.Missing : NameIssue.Ambiguous));
                else if (!matches[0].Eligible)
                    unresolved.Add((name, NameIssue.Ineligible));
                else
                    keys.Add(matches[0].Key);
            }
            return (keys.ToArray(), unresolved.ToArray());
        }

        internal static string KeyForPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return "file:" + (path ?? string.Empty);
            string normalized = path.Replace('\\', '/');
            if (normalized.StartsWith(".mmmt/code-tooltips/", StringComparison.Ordinal) &&
                normalized.EndsWith(".json", StringComparison.Ordinal) &&
                normalized.Split('/').Length == 4)
                return "code-tooltips";
            string[] parts = normalized.Split('/');
            if (parts.Length < 3 || parts.Any(x => string.IsNullOrWhiteSpace(x) || x == "." || x == ".."))
                return "file:" + normalized;
            string category = parts[0].ToLowerInvariant();
            string extension = Path.GetExtension(normalized);
            bool recognized = category switch
            {
                "rooms" => ProjectState.IsRoomResourcePath(normalized),
                "scripts" => parts.Length == 3 &&
                    (extension.Equals(".gml", StringComparison.OrdinalIgnoreCase) ||
                     (extension.Equals(".yy", StringComparison.OrdinalIgnoreCase) &&
                      parts[2].Equals(parts[1] + ".yy", StringComparison.OrdinalIgnoreCase))),
                "objects" => parts.Length == 3 &&
                    (extension.Equals(".gml", StringComparison.OrdinalIgnoreCase) ||
                     (extension.Equals(".yy", StringComparison.OrdinalIgnoreCase) &&
                      parts[2].Equals(parts[1] + ".yy", StringComparison.OrdinalIgnoreCase))),
                "sprites" => (parts.Length == 3 && parts[2].Equals(parts[1] + ".yy", StringComparison.OrdinalIgnoreCase)) ||
                    extension.Equals(".png", StringComparison.OrdinalIgnoreCase),
                "sounds" => parts.Length == 3 && (extension.Equals(".yy", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".wav", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".ogg", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".wma", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".flac", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".aiff", StringComparison.OrdinalIgnoreCase)),
                "shaders" => parts.Length == 3 && (extension.Equals(".yy", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".vsh", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".fsh", StringComparison.OrdinalIgnoreCase)),
                _ => false
            };
            return recognized ? category + "/" + parts[1] : "file:" + normalized;
        }

        internal static string KindForKey(string key)
        {
            if (key == "code-tooltips")
                return "Tooltips";
            if (key.StartsWith("file:", StringComparison.Ordinal))
                return "File";
            int slash = key.IndexOf('/');
            return (slash < 0 ? key : key.Substring(0, slash)) switch
            {
                "rooms" => "Room",
                "scripts" => "Script",
                "objects" => "Object",
                "sprites" => "Sprite",
                "sounds" => "Sound",
                "shaders" => "Shader",
                _ => "File"
            };
        }

        internal static string NameForKey(string key)
        {
            if (key == "code-tooltips")
                return "Tooltips";
            if (key.StartsWith("file:", StringComparison.Ordinal))
                return key.Substring(5);
            int slash = key.IndexOf('/');
            return slash >= 0 ? key.Substring(slash + 1) : key;
        }

        internal static IReadOnlyList<Bundle> GroupPaths(IEnumerable<string> paths) =>
            (paths ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .GroupBy(KeyForPath, StringComparer.OrdinalIgnoreCase)
                .Select(group => new Bundle(group.Key, NameForKey(group.Key), KindForKey(group.Key),
                    group.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray()))
                .OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray();
    }
}
