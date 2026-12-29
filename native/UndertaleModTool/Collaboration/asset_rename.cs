using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace UndertaleModTool.Collaboration
{
    internal static partial class AssetRename
    {
        internal enum Kind
        {
            Sprite,
            Sound,
            Shader,
            Object,
            Script
        }

        internal enum Failure
        {
            None,
            EmptySelection,
            UnsupportedKind,
            InvalidName,
            NoChange,
            DuplicateExistingName,
            DuplicateSource,
            DuplicateDestination,
            MissingSource,
            OccupiedDestination
        }

        internal readonly record struct Slot(Kind Kind, int Index, string Name);
        internal readonly record struct Rename(Kind Kind, string From, string To);
        internal readonly record struct Target(Kind Kind, int Index, string From, string To);

        private readonly record struct Key(Kind Kind, string Name);

        private static readonly Regex ValidName = new(
            @"\A[A-Za-z_][A-Za-z0-9_]*\z",
            RegexOptions.CultureInvariant);

        internal static Slot[] RebaseOrderedIndexDrift(
            IEnumerable<Slot> baseline, IEnumerable<Slot> current)
        {
            Slot[] previous = baseline?.ToArray() ?? Array.Empty<Slot>();
            if (current == null)
                return previous;

            var corrected = previous.ToArray();
            var currentByKind = current.ToLookup(slot => slot.Kind);
            foreach (var kind in previous.Select(slot => slot.Kind).Distinct())
            {
                var prior = previous.Select((slot, position) => (slot, position))
                    .Where(entry => entry.slot.Kind == kind)
                    .OrderBy(entry => entry.slot.Index).ToArray();
                var candidates = currentByKind[kind].ToArray();
                if (prior.Select(entry => entry.slot.Index).Distinct().Count() != prior.Length ||
                    prior.Select(entry => entry.slot.Name).Distinct(StringComparer.Ordinal).Count() != prior.Length ||
                    candidates.Select(slot => slot.Index).Distinct().Count() != candidates.Length)
                    continue;

                var byName = candidates.Where(slot => !string.IsNullOrEmpty(slot.Name))
                    .GroupBy(slot => slot.Name, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
                int[] indices = new int[prior.Length];
                int last = -1;
                bool proven = true;
                for (int i = 0; i < prior.Length; i++)
                {
                    string name = prior[i].slot.Name;
                    if (string.IsNullOrEmpty(name) ||
                        !byName.TryGetValue(name, out Slot[] matches) ||
                        matches.Length != 1 || matches[0].Index <= last)
                    {
                        proven = false;
                        break;
                    }
                    indices[i] = last = matches[0].Index;
                }
                if (!proven)
                    continue;
                for (int i = 0; i < prior.Length; i++)
                    corrected[prior[i].position] = prior[i].slot with { Index = indices[i] };
            }
            return corrected;
        }

        internal static Slot[] sync_ext_baseline(
            IEnumerable<Slot> baseline, IEnumerable<Slot> opened,
            IEnumerable<(Kind Kind, string Name)> tracked)
        {
            Slot[] previous = baseline?.ToArray() ?? Array.Empty<Slot>();
            if (opened == null || tracked == null)
                return previous;

            var loadedByKind = opened.ToLookup(slot => slot.Kind);
            var trackedByKind = tracked.ToLookup(entry => entry.Kind);
            var corrected = new List<Slot>();
            foreach (var kind in previous.Select(slot => slot.Kind).Distinct())
            {
                Slot[] prior = previous.Where(slot => slot.Kind == kind).ToArray();
                Slot[] loaded = loadedByKind[kind].ToArray();
                string[] names = trackedByKind[kind].Select(entry => entry.Name)
                    .Distinct(StringComparer.Ordinal).ToArray();
                if (names.Length == 0 ||
                    loaded.Any(slot => slot.Index < 0 || string.IsNullOrEmpty(slot.Name)) ||
                    loaded.Select(slot => slot.Index).Distinct().Count() != loaded.Length ||
                    loaded.Select(slot => slot.Name).Distinct(StringComparer.Ordinal).Count() != loaded.Length)
                {
                    corrected.AddRange(prior);
                    continue;
                }

                var loadedNames = new HashSet<string>(loaded.Select(slot => slot.Name),
                    StringComparer.Ordinal);
                if (names.Any(name => !loadedNames.Contains(name)))
                {
                    corrected.AddRange(prior);
                    continue;
                }
                corrected.AddRange(loaded);
            }
            return corrected.ToArray();
        }

        internal static Slot[] RecoverObjectBaseline(IEnumerable<Slot> previous, IEnumerable<Slot> opened)
        {
            Slot[] old = previous.OrderBy(slot => slot.Index).ToArray();
            Slot[] current = opened.OrderBy(slot => slot.Index).ToArray();
            if (old.Length == 0 || old.Length > current.Length ||
                old.Any(slot => slot.Kind != Kind.Object || string.IsNullOrEmpty(slot.Name)) ||
                current.Any(slot => slot.Kind != Kind.Object || string.IsNullOrEmpty(slot.Name)) ||
                old.Select(slot => slot.Name).Distinct(StringComparer.Ordinal).Count() != old.Length ||
                current.Select(slot => slot.Name).Distinct(StringComparer.Ordinal).Count() != current.Length ||
                old.Where((slot, index) => slot.Index != index).Any() ||
                current.Where((slot, index) => slot.Index != index).Any())
                return null;
            var byName = current.ToDictionary(slot => slot.Name, StringComparer.Ordinal);
            if (!old.Any(slot => byName.TryGetValue(slot.Name, out var match) && match.Index == slot.Index) ||
                old.Count(slot => current[slot.Index].Name != slot.Name) > 100 ||
                old.Any(slot => byName.TryGetValue(slot.Name, out var match) && match.Index != slot.Index))
                return null;
            var oldNames = old.Select(slot => slot.Name).ToHashSet(StringComparer.Ordinal);
            if (current.Skip(old.Length).Any(slot => oldNames.Contains(slot.Name)))
                return null;
            return old.Concat(current.Skip(old.Length)).ToArray();
        }

        internal static bool CanContinuePendingRename(Target pending, IEnumerable<Slot> baseline,
            IEnumerable<Slot> current)
        {
            var prior = baseline.Where(slot => slot.Kind == pending.Kind).ToArray();
            var all = current.ToArray();
            var loaded = all.Where(slot => slot.Kind == pending.Kind).ToArray();
            if (prior.Count(slot => slot.Index == pending.Index && slot.Name == pending.From) != 1 ||
                loaded.Length < prior.Length || loaded.Any(slot => string.IsNullOrEmpty(slot.Name)) ||
                loaded.Select(slot => slot.Index).Distinct().Count() != loaded.Length ||
                loaded.Select(slot => slot.Name).Distinct(StringComparer.Ordinal).Count() != loaded.Length)
                return false;
            var byIndex = loaded.ToDictionary(slot => slot.Index);
            if (!byIndex.TryGetValue(pending.Index, out var next) || !ValidName.IsMatch(next.Name ?? "") ||
                string.Equals(next.Name, pending.From, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(next.Name, pending.To, StringComparison.OrdinalIgnoreCase) ||
                all.Any(slot => string.Equals(slot.Name, pending.From, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(slot.Name, pending.To, StringComparison.OrdinalIgnoreCase) ||
                    (!(slot.Kind == pending.Kind && slot.Index == pending.Index) &&
                     string.Equals(slot.Name, next.Name, StringComparison.OrdinalIgnoreCase))))
                return false;
            var byName = loaded.ToDictionary(slot => slot.Name, StringComparer.Ordinal);
            return prior.Any(slot => slot.Index != pending.Index &&
                    byIndex.TryGetValue(slot.Index, out var anchor) && anchor.Name == slot.Name) &&
                prior.All(slot => byIndex.ContainsKey(slot.Index) &&
                    (!byName.TryGetValue(slot.Name, out var match) || match.Index == slot.Index));
        }

        internal static bool make_plan(IEnumerable<Slot> existing,
            IEnumerable<Rename> requests, out Target[] plan, out Failure failure)
        {
            plan = Array.Empty<Target>();
            failure = Failure.None;
            if (existing == null || requests == null)
            {
                failure = Failure.EmptySelection;
                return false;
            }

            Rename[] changes = requests.ToArray();
            if (changes.Length == 0 || changes.Length > 100)
            {
                failure = Failure.EmptySelection;
                return false;
            }

            var byName = new Dictionary<Key, Slot>();
            var duplicateNames = new HashSet<Key>();
            foreach (Slot slot in existing)
            {
                if (slot.Index < 0 || string.IsNullOrEmpty(slot.Name))
                {
                    failure = Failure.DuplicateExistingName;
                    return false;
                }
                var key = new Key(slot.Kind, slot.Name);
                if (!byName.TryAdd(key, slot))
                    duplicateNames.Add(key);
            }

            var sources = new HashSet<Key>();
            var destinations = new HashSet<Key>();
            var destinationNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (Rename change in changes)
            {
                if (change.Kind is not (Kind.Sprite or Kind.Sound or Kind.Shader or Kind.Object or Kind.Script))
                {
                    failure = Failure.UnsupportedKind;
                    return false;
                }
                if (!ValidName.IsMatch(change.From ?? "") ||
                    !ValidName.IsMatch(change.To ?? ""))
                {
                    failure = Failure.InvalidName;
                    return false;
                }
                if (string.Equals(change.From, change.To, StringComparison.Ordinal))
                {
                    failure = Failure.NoChange;
                    return false;
                }
                if (!sources.Add(new Key(change.Kind, change.From)))
                {
                    failure = Failure.DuplicateSource;
                    return false;
                }
                if (!destinations.Add(new Key(change.Kind, change.To)) ||
                    !destinationNames.Add(change.To))
                {
                    failure = Failure.DuplicateDestination;
                    return false;
                }
            }

            var proposed = new List<Target>(changes.Length);
            foreach (Rename change in changes)
            {
                Key from = new(change.Kind, change.From);
                Key to = new(change.Kind, change.To);
                if (duplicateNames.Contains(from))
                {
                    failure = Failure.DuplicateExistingName;
                    return false;
                }
                if (!byName.TryGetValue(from, out Slot slot))
                {
                    failure = Failure.MissingSource;
                    return false;
                }
                if (byName.Values.Any(other =>
                    string.Equals(other.Name, change.To, StringComparison.Ordinal) &&
                    !sources.Contains(new Key(other.Kind, other.Name))))
                {
                    failure = Failure.OccupiedDestination;
                    return false;
                }
                proposed.Add(new Target(change.Kind, slot.Index,
                    change.From, change.To));
            }

            plan = proposed.OrderBy(x => x.Kind).ThenBy(x => x.Index).ToArray();
            return true;
        }
    }
}
