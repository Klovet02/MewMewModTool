using System;
using System.Collections.Generic;
using System.Linq;

namespace UndertaleModTool.Collaboration
{
    internal static class IncomingCommitSelection
    {
        internal static Dictionary<string, HashSet<string>> ParsePaths(string output)
        {
            var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> current = null;
            bool readCommit = false, firstPath = false;
            foreach (string field in (output ?? string.Empty).Split('\0'))
            {
                if (field.Length == 0)
                {
                    readCommit = true;
                    current = null;
                    continue;
                }
                if (readCommit)
                {
                    readCommit = false;
                    if (field.Length < 4 || !field.All(Uri.IsHexDigit))
                        continue;
                    current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    result[field] = current;
                    firstPath = true;
                    continue;
                }
                if (current == null)
                    continue;
                string path = field;
                if (firstPath)
                {
                    firstPath = false;
                    if (path.StartsWith("\n", StringComparison.Ordinal))
                        path = path.Substring(1);
                }
                if (path.Length != 0)
                    current.Add(path.Replace('\\', '/'));
            }
            return result;
        }

        internal static bool Matches(ISet<string> changedPaths, IEnumerable<string> outstandingParts) =>
            changedPaths != null && outstandingParts.Any(path => changedPaths.Contains(path));
    }
}
