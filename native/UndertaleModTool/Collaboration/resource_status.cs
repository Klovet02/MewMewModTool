using System;
using System.Collections.Generic;
using System.Linq;

namespace UndertaleModTool.Collaboration
{
    [Flags]
    internal enum ResourceFlags
    {
        None = 0,
        Modified = 1,
        Added = 2,
        ReadyToPush = 4,
        Incoming = 8,
        Conflict = 16
    }

    internal static class ResourceStatus
    {
        internal sealed record Change(string Path, ResourceFlags Flags);

        internal static Dictionary<string, ResourceFlags> Group(
            IEnumerable<Change> changes)
        {
            var result = new Dictionary<string, ResourceFlags>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var change in changes ?? Enumerable.Empty<Change>())
            {
                if (change == null || string.IsNullOrWhiteSpace(change.Path) ||
                    change.Flags == ResourceFlags.None)
                    continue;
                string key = CollaborationResourceBundles.KeyForPath(change.Path);
                if (key.StartsWith("file:", StringComparison.Ordinal))
                    continue;
                result.TryGetValue(key, out var existing);
                result[key] = existing | change.Flags;
            }
            return result;
        }

        internal static ResourceFlags FromLocalStatus(string status) => status switch
        {
            "Untracked" or "Added" => ResourceFlags.Added,
            "Committed" => ResourceFlags.ReadyToPush,
            "Modified" or "Deleted" or "Changed" => ResourceFlags.Modified,
            _ => ResourceFlags.None
        };

        internal static string Marker(ResourceFlags flags)
        {
            if (flags.HasFlag(ResourceFlags.Conflict))
                return "!";
            if (flags.HasFlag(ResourceFlags.Incoming))
                return "↓";
            if (flags.HasFlag(ResourceFlags.Added))
                return "+";
            if (flags.HasFlag(ResourceFlags.Modified))
                return "●";
            if (flags.HasFlag(ResourceFlags.ReadyToPush))
                return "↑";
            return "";
        }

        internal static string Description(ResourceFlags flags)
        {
            var descriptions = new List<string>();
            if (flags.HasFlag(ResourceFlags.Conflict))
                descriptions.Add("Local and incoming changes need review");
            if (flags.HasFlag(ResourceFlags.Incoming))
                descriptions.Add("Incoming changes (last fetched)");
            if (flags.HasFlag(ResourceFlags.Added))
                descriptions.Add("New local resource");
            if (flags.HasFlag(ResourceFlags.Modified))
                descriptions.Add("Local modifications");
            if (flags.HasFlag(ResourceFlags.ReadyToPush))
                descriptions.Add("Local commits ready to push");
            return string.Join("; ", descriptions);
        }
    }
}
