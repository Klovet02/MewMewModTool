using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationExporterMetadata
    {
        internal const string GeneratedEnumHelperBundle = "scripts/__mmmt_bridge_helper_enums";
        internal const string GeneratedEnumHelperSourcePath =
            GeneratedEnumHelperBundle + "/__mmmt_bridge_helper_enums.gml";

        internal static bool is_enum_file(string path) =>
            string.Equals(path, GeneratedEnumHelperSourcePath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, GeneratedEnumHelperBundle + "/__mmmt_bridge_helper_enums.yy",
                StringComparison.OrdinalIgnoreCase);

        private static readonly Regex GridCoordinateEdit = new(
            @"^[+-]\s*""grid[XY]""\s*:\s*\d+\s*,?\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static bool is_banner_diff(string path, string unifiedDiff)
        {
            if (!string.Equals(path, GeneratedEnumHelperSourcePath,
                StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(unifiedDiff))
                return false;

            bool changed = false;
            foreach (string line in unifiedDiff.Split('\n'))
            {
                if (line.StartsWith("+++", StringComparison.Ordinal) ||
                    line.StartsWith("---", StringComparison.Ordinal))
                    continue;
                if (!line.StartsWith("+", StringComparison.Ordinal) &&
                    !line.StartsWith("-", StringComparison.Ordinal))
                    continue;
                string content = line.Substring(1).TrimEnd('\r');
                if (content != "// MMMT GameMaker Bridge generated helper enums." &&
                    content != "// Regenerated from the compiled WIN; do not edit by hand." &&
                    content != "// Regenerated from the compiled .win; do not edit by hand." &&
                    content != "// Do not edit this. Mew Mew created this from the GM Exporter." &&
                    content != "// Do not edit this. Mew Mew created this from the data file.")
                    return false;
                changed = true;
            }
            return changed;
        }

        internal static HashSet<string> FindGridOnlyRoomPaths(string unifiedDiff)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string path = null;
            bool changed = false, onlyGrid = true;
            void Finish()
            {
                if (path != null && changed && onlyGrid)
                    result.Add(path);
            }
            foreach (string line in (unifiedDiff ?? "").Split('\n'))
            {
                if (line.StartsWith("diff --git a/", StringComparison.Ordinal))
                {
                    Finish();
                    int b = line.IndexOf(" b/", StringComparison.Ordinal);
                    path = b < 0 ? null : line.Substring(b + 3).TrimEnd('\r');
                    if (path == null || !path.StartsWith("rooms/", StringComparison.OrdinalIgnoreCase) ||
                        !path.EndsWith(".yy", StringComparison.OrdinalIgnoreCase))
                        path = null;
                    changed = false;
                    onlyGrid = true;
                }
                else if (path != null &&
                         (line.StartsWith("+", StringComparison.Ordinal) ||
                          line.StartsWith("-", StringComparison.Ordinal)) &&
                         !line.StartsWith("+++", StringComparison.Ordinal) &&
                         !line.StartsWith("---", StringComparison.Ordinal))
                {
                    changed = true;
                    if (!GridCoordinateEdit.IsMatch(line.TrimEnd('\r')))
                        onlyGrid = false;
                }
            }
            Finish();
            return result;
        }
    }
}
