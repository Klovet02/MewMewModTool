using System.Collections.Generic;
using System.IO;
using System.Linq;
using System;

namespace UndertaleModTool.Collaboration
{
    internal static class RenameSelection
    {
        internal sealed record Change(string Path, bool Deleted);
        internal sealed record Expanded(string[] Paths, string[] Dependencies, bool ContainsTransaction);

        internal static Expanded Expand(string? manifest,
            IReadOnlyCollection<Change> available,
            IReadOnlyCollection<string> selected,
            IReadOnlyDictionary<int, string[]> rootPaths) =>
            Expand(manifest, null, available, selected, rootPaths);

        internal static Expanded Expand(string? manifest, string? previousManifest,
            IReadOnlyCollection<Change> available,
            IReadOnlyCollection<string> selected,
            IReadOnlyDictionary<int, string[]> rootPaths)
        {
            ArgumentNullException.ThrowIfNull(available);
            ArgumentNullException.ThrowIfNull(selected);
            ArgumentNullException.ThrowIfNull(rootPaths);
            var byPath = new Dictionary<string, Change>(StringComparer.OrdinalIgnoreCase);
            foreach (Change change in available)
            {
                if (change == null || !SafePath(change.Path) || !byPath.TryAdd(change.Path, change))
                    throw new InvalidDataException();
            }
            var chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in selected)
            {
                if (!SafePath(path) || !byPath.ContainsKey(path))
                    throw new InvalidDataException();
                chosen.Add(path);
            }
            if (string.IsNullOrEmpty(manifest))
            {
                if (chosen.Contains(RenameJournal.Path))
                    throw new InvalidDataException();
                return new Expanded(chosen.Order(StringComparer.Ordinal).ToArray(),
                    Array.Empty<string>(), false);
            }
            var transactions = RenameJournal.Parse(manifest);
            var previous = string.IsNullOrEmpty(previousManifest)
                ? Array.Empty<RenameJournal.Transaction>()
                : RenameJournal.Parse(previousManifest);
            if (previous.Length >= transactions.Length ||
                previous.Where((entry, i) =>
                    !string.Equals(entry.Id, transactions[i].Id, StringComparison.Ordinal)).Any())
                throw new InvalidDataException();
            if (!byPath.TryGetValue(RenameJournal.Path, out Change? marker) ||
                marker.Deleted)
                throw new InvalidDataException();

            var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                RenameJournal.Path
            };
            foreach (RenameJournal.Transaction transaction in transactions.Skip(previous.Length))
            {
                foreach (RenameJournal.Slot slot in transaction.Renames)
                {
                    IncludeScript(slot.From);
                    IncludeScript(slot.To);
                }
                foreach (RenameJournal.Root root in transaction.Roots)
                {
                    if (!rootPaths.TryGetValue(root.CodeIndex, out string[]? paths) ||
                        paths == null || paths.Length == 0)
                        throw new InvalidDataException();
                    foreach (string path in paths)
                    {
                        if (!SafePath(path) || !path.EndsWith(".gml", StringComparison.OrdinalIgnoreCase) ||
                            !byPath.ContainsKey(path))
                            throw new InvalidDataException();
                        touched.Add(path);
                    }
                }
            }

            bool triggered = chosen.Overlaps(touched);
            if (!triggered)
                return new Expanded(chosen.Order(StringComparer.Ordinal).ToArray(),
                    Array.Empty<string>(), false);
            foreach (string path in touched)
                chosen.Add(path);
            return new Expanded(chosen.Order(StringComparer.Ordinal).ToArray(),
                touched.Order(StringComparer.Ordinal).ToArray(), true);

            void IncludeScript(string name)
            {
                if (name.Length == 0 || name.IndexOfAny(new[] { '/', '\\', ':', '.', '\0' }) >= 0 ||
                    name == ".." || name == ".")
                    throw new InvalidDataException();
                string prefix = "scripts/" + name + "/";
                foreach (string path in byPath.Keys)
                    if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        touched.Add(path);
            }
        }

        internal static void ValidateComplete(string? manifest,
            IReadOnlyCollection<Change> available,
            IReadOnlyCollection<string> selected,
            IReadOnlyDictionary<int, string[]> rootPaths) =>
            ValidateComplete(manifest, null, available, selected, rootPaths);

        internal static void ValidateComplete(string? manifest, string? previousManifest,
            IReadOnlyCollection<Change> available,
            IReadOnlyCollection<string> selected,
            IReadOnlyDictionary<int, string[]> rootPaths)
        {
            Expanded resolution = Expand(manifest, previousManifest, available, selected, rootPaths);
            if (resolution.ContainsTransaction &&
                !new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase)
                    .IsSupersetOf(resolution.Dependencies))
                throw new InvalidDataException();
        }

        private static bool SafePath(string path) =>
            !string.IsNullOrWhiteSpace(path) &&
            !Path.IsPathRooted(path) &&
            !path.Contains('\\') &&
            !path.Contains(':') &&
            path.Split('/').All(part => part.Length > 0 && part != "." && part != "..");
    }
}
