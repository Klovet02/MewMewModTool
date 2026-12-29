using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool.Collaboration
{
    internal static partial class RenameManifest
    {
        internal const string Path = ".mmmt/asset-renames.json";
        internal const int Version = 1;
        private sealed record Entry(string Kind, int Index, string From, string To);
        private sealed record Document(int Version, Entry[] Renames);

        internal static string Serialize(IReadOnlyList<AssetRename.Target> plan)
        {
            if (plan == null || plan.Count == 0 || plan.Count > 100)
                throw new InvalidDataException();
            var items = plan.OrderBy(x => x.Kind).ThenBy(x => x.Index)
                .Select(x => new Entry(x.Kind.ToString(), x.Index, x.From, x.To)).ToArray();
            return JsonSerializer.Serialize(new Document(Version, items));
        }

        private static AssetRename.Target[] ParseTargets(string json)
        {
            if (string.IsNullOrEmpty(json) || json.Length > 64 * 1024)
                throw new InvalidDataException();

            Document document;
            try
            {
                document = JsonSerializer.Deserialize<Document>(json);
            }
            catch (JsonException)
            {
                throw new InvalidDataException();
            }
            if (document == null || document.Version != Version ||
                document.Renames == null || document.Renames.Length == 0 ||
                document.Renames.Length > 100)
                throw new InvalidDataException();

            var indexed = new List<AssetRename.Target>();
            foreach (Entry entry in document.Renames)
            {
                if (entry == null ||
                    !Enum.TryParse(entry.Kind, false, out AssetRename.Kind kind) ||
                    !Enum.IsDefined(kind))
                    throw new InvalidDataException();
                indexed.Add(new(kind, entry.Index, entry.From, entry.To));
            }
            return indexed.OrderBy(x => x.Kind).ThenBy(x => x.Index).ToArray();
        }

        internal static AssetRename.Target[] ReadForPublication(string json)
        {
            var targets = ParseTargets(json);
            var proposed = targets.Select(t =>
                new AssetRename.Rename(t.Kind, t.From, t.To)).ToArray();
            var original = targets.Select(t =>
                new AssetRename.Slot(t.Kind, t.Index, t.From)).ToArray();
            if (targets.Select(t => (t.Kind, t.Index)).Distinct().Count() != targets.Length ||
                !AssetRename.make_plan(original, proposed,
                    out var verified, out _) || !verified.SequenceEqual(targets))
                throw new InvalidDataException();
            return targets;
        }

        internal static AssetRename.Target[] ReadAndVerify(
            string json, IEnumerable<AssetRename.Slot> recipientSlots)
        {
            if (recipientSlots == null)
                throw new InvalidDataException();
            var targets = ParseTargets(json);
            var requests = targets.Select(t =>
                new AssetRename.Rename(t.Kind, t.From, t.To)).ToArray();
            if (!AssetRename.make_plan(recipientSlots, requests,
                out var planned, out _) || !planned.SequenceEqual(targets))
                throw new InvalidDataException();
            return planned;
        }

        internal static bool already_applied(string json,
            IEnumerable<AssetRename.Slot> recipientSlots,
            out AssetRename.Target[] targets)
        {
            targets = ParseTargets(json);
            var parsed = targets;
            if (recipientSlots == null)
                return false;

            var slots = recipientSlots.ToArray();
            var bySlot = slots.ToDictionary(s => (s.Kind, s.Index));
            if (parsed.Any(target =>
                !bySlot.TryGetValue((target.Kind, target.Index), out var current) ||
                !string.Equals(current.Name, target.To, StringComparison.Ordinal)))
                return false;

            var original = slots.Select(slot =>
            {
                var target = parsed.FirstOrDefault(t =>
                    t.Kind == slot.Kind && t.Index == slot.Index);
                return target == default ? slot : slot with { Name = target.From };
            }).ToArray();
            var requests = parsed.Select(t =>
                new AssetRename.Rename(t.Kind, t.From, t.To)).ToArray();
            return AssetRename.make_plan(original, requests,
                out var verified, out _) && verified.SequenceEqual(parsed);
        }
    }
}
