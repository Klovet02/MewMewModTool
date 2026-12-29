using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

namespace UndertaleModTool.Collaboration
{
    internal static partial class AssetRename
    {
        internal static AssetRename.Slot[] Inventory(UndertaleData data)
        {
            var slots = new List<AssetRename.Slot>();
            for (int i = 0; i < data.Sprites.Count; i++)
                if (data.Sprites[i] is { } sprite)
                    slots.Add(new(AssetRename.Kind.Sprite,
                        i, sprite.Name?.Content));
            for (int i = 0; i < data.Sounds.Count; i++)
                if (data.Sounds[i] is { } sound)
                    slots.Add(new(AssetRename.Kind.Sound,
                        i, sound.Name?.Content));
            for (int i = 0; i < data.Shaders.Count; i++)
                if (data.Shaders[i] is { } shader)
                    slots.Add(new(AssetRename.Kind.Shader,
                        i, shader.Name?.Content));
            for (int i = 0; i < data.GameObjects.Count; i++)
                if (data.GameObjects[i] is { } obj)
                    slots.Add(new(AssetRename.Kind.Object,
                        i, obj.Name?.Content));
            for (int i = 0; i < data.Scripts.Count; i++)
                if (data.Scripts[i] is { } script)
                    slots.Add(new(AssetRename.Kind.Script,
                        i, script.Name?.Content));
            return slots.ToArray();
        }

        private static UndertaleString GetName(UndertaleData data,
            AssetRename.Kind kind, int index) =>
            kind switch
            {
                AssetRename.Kind.Sprite => data.Sprites[index].Name,
                AssetRename.Kind.Sound => data.Sounds[index].Name,
                AssetRename.Kind.Shader => data.Shaders[index].Name,
                AssetRename.Kind.Script => data.Scripts[index].Name,
                AssetRename.Kind.Object => data.GameObjects[index].Name,
                _ => throw new InvalidOperationException()
            };

        private static void SetName(UndertaleData data,
            AssetRename.Kind kind, int index,
            UndertaleString value)
        {
            switch (kind)
            {
                case AssetRename.Kind.Sprite:
                    data.Sprites[index].Name = value;
                    break;
                case AssetRename.Kind.Sound:
                    data.Sounds[index].Name = value;
                    break;
                case AssetRename.Kind.Shader:
                    data.Shaders[index].Name = value;
                    break;
                case AssetRename.Kind.Script:
                    data.Scripts[index].Name = value;
                    break;
                case AssetRename.Kind.Object:
                    data.GameObjects[index].Name = value;
                    break;
                default:
                    throw new InvalidOperationException();
            }
        }

        internal static object ResourceAt(UndertaleData data,
            AssetRename.Kind kind, int index) =>
            kind switch
            {
                AssetRename.Kind.Sprite => data.Sprites[index],
                AssetRename.Kind.Sound => data.Sounds[index],
                AssetRename.Kind.Shader => data.Shaders[index],
                AssetRename.Kind.Script => data.Scripts[index],
                AssetRename.Kind.Object => data.GameObjects[index],
                _ => null
            };

        internal static bool make_plan(UndertaleData data,
            IEnumerable<AssetRename.Rename> renames,
            out AssetRename.Target[] plan,
            out AssetRename.Failure failure)
        {
            if (data == null)
            {
                plan = Array.Empty<AssetRename.Target>();
                failure = AssetRename.Failure.EmptySelection;
                return false;
            }
            if (!AssetRename.make_plan(
                Inventory(data), renames, out plan, out failure))
                return false;

            foreach (var target in plan)
            {
                var existing = data.ByName(target.To);
                if (existing != null && !plan.Any(other =>
                    ReferenceEquals(ResourceAt(data, other.Kind, other.Index), existing)))
                {
                    plan = Array.Empty<AssetRename.Target>();
                    failure = AssetRename.Failure.OccupiedDestination;
                    return false;
                }
            }
            return true;
        }

        internal sealed record EventRename(UndertaleCode Code, string From, string To);

        internal static EventRename[] PlanObjectEventRenames(UndertaleData data,
            IReadOnlyList<AssetRename.Target> plan)
        {
            var result = new Dictionary<UndertaleCode, EventRename>(ReferenceEqualityComparer.Instance);
            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var target in plan.Where(target => target.Kind == Kind.Object))
            {
                var owner = data.GameObjects[target.Index];
                if (owner.Events == null)
                    continue;
                for (int type = 0; type < owner.Events.Count; type++)
                {
                    var events = owner.Events[type];
                    if (events == null)
                        continue;
                    string eventType = ((EventType)(uint)type).ToString();
                    foreach (var evt in events)
                    {
                        if (evt?.Actions == null)
                            continue;
                        foreach (var action in evt.Actions)
                        {
                            var code = action?.CodeId;
                            if (code == null || code.ParentEntry != null)
                                continue;
                            string before = code.Name?.Content;
                            if (!global::ObjectEventCodeNamePlanner.plan(target.From, target.To,
                                eventType, evt.EventSubtype, before, out string after))
                            {
                                string prefix = "gml_Object_" + target.From + "_Collision_";
                                if (eventType != "Collision" || before?.StartsWith(prefix, StringComparison.Ordinal) != true)
                                    continue;
                                after = "gml_Object_" + target.To + "_Collision_" + before[prefix.Length..];
                            }
                            if (result.TryGetValue(code, out var earlier))
                            {
                                if (earlier.To != after)
                                    throw new InvalidDataException(before);
                                continue;
                            }
                            if (string.IsNullOrEmpty(before) || data.Code == null || !data.Code.Contains(code) ||
                                !targets.Add(after) || data.Code.Any(other => !ReferenceEquals(other, code) &&
                                    (other?.Name?.Content == before || other?.Name?.Content == after)) ||
                                (data.CodeLocals != null && data.CodeLocals.Any(locals => locals?.Name?.Content == after)))
                                throw new InvalidDataException(after);
                            foreach (var other in data.GameObjects)
                            {
                                if (other == null || ReferenceEquals(other, owner) || other.Events == null)
                                    continue;
                                foreach (var group in other.Events)
                                    if (group != null && group.Any(e => e?.Actions != null &&
                                        e.Actions.Any(a => ReferenceEquals(a?.CodeId, code))))
                                        throw new InvalidDataException(before);
                            }
                            result.Add(code, new EventRename(code, before, after));
                        }
                    }
                }
            }
            return result.Values.ToArray();
        }

        private static void ApplyObjectEventRenames(UndertaleData data,
            IReadOnlyList<EventRename> plan, ResourceTransaction transaction)
        {
            if (plan.Count == 0)
                return;
            var sourceTransaction = new UndertaleModLib.Compiler.ResourceTransaction { tool_info = data.ToolInfo };
            transaction.Record(() =>
            {
                var reason = new InvalidOperationException("Resource rename rollback");
                var failure = sourceTransaction.Rollback(reason);
                if (!ReferenceEquals(reason, failure))
                    throw failure;
            });
            Mewsrc.rekey_records(data, plan.ToDictionary(change => change.From, change => change.To,
                StringComparer.Ordinal), sourceTransaction);
            foreach (var change in plan)
            {
                UndertaleString previous = change.Code.Name;
                UndertaleString next = data.Strings.MakeString(change.To);
                transaction.Record(() => change.Code.Name = previous);
                change.Code.Name = next;
                if (data.CodeLocals != null)
                    foreach (var locals in data.CodeLocals.Where(locals => locals?.Name?.Content == change.From))
                    {
                        UndertaleString prior = locals.Name;
                        transaction.Record(() => locals.Name = prior);
                        locals.Name = next;
                    }
            }
        }

        internal static EventRename[] ApplyLocalObjectRename(UndertaleData data, UndertaleGameObject obj,
            string next, bool changeReferencedValue = false)
        {
            if (data == null || obj == null || !data.GameObjects.Contains(obj) || obj.Name == null)
                throw new InvalidOperationException("The game object has changed.");
            string previous = obj.Name.Content;
            if (previous == next)
                return Array.Empty<EventRename>();
            if (!make_plan(data, new[] { new Rename(Kind.Object, previous, next) }, out var plan, out var failure) ||
                plan.Length != 1 || !ReferenceEquals(data.GameObjects[plan[0].Index], obj))
                throw new InvalidOperationException("Could not rename the game object: " + failure);

            var current = new HashSet<string>(StringComparer.Ordinal);
            Mewsrc.verify_protected_records(data, retain_unmodified_stale: true, current_roots: current);
            var events = PlanObjectEventRenames(data, plan);
            foreach (var change in events)
                if (current.Remove(change.From))
                    current.Add(change.To);
            var transaction = new ResourceTransaction();
            try
            {
                var originalName = obj.Name;
                Apply(data, plan, transaction);
                if (changeReferencedValue)
                {
                    transaction.Record(() => originalName.Content = previous);
                    originalName.Content = next;
                    obj.Name = originalName;
                }
                var changes = AssetRenameSourceValidation.PrepareChanges(data,
                    new Dictionary<string, string>(StringComparer.Ordinal) { [previous] = next }, current, onlyInvalidated: true);
                var sourceTransaction = new UndertaleModLib.Compiler.ResourceTransaction { tool_info = data.ToolInfo };
                transaction.Record(() =>
                {
                    var reason = new InvalidOperationException("Object rename rollback");
                    var error = sourceTransaction.Rollback(reason);
                    if (!ReferenceEquals(reason, error)) throw error;
                });
                AssetRenameSourceValidation.ApplyChanges(data, changes, sourceTransaction);
                Mewsrc.verify_protected_records(data, retain_unmodified_stale: true, required_current_roots: current);
                transaction.Complete();
                sourceTransaction.Complete();
                data.mark_compiled();
                return events;
            }
            catch (Exception error)
            {
                var restored = transaction.Rollback(error);
                if (!ReferenceEquals(restored, error)) data.ToolInfo.rollback_failed = true;
                if (ReferenceEquals(restored, error)) throw;
                throw restored;
            }
        }

        internal static EventRename[] apply_rename(UndertaleData data, IReadOnlyList<Target> plan,
            ResourceTransaction transaction, Func<ISet<string>, IReadOnlyList<AssetRenameSourceValidation.SourceChange>> prepare = null)
        {
            if (data == null || data.IsYYC() || data.UnsupportedBytecodeVersion || data.ToolInfo.rollback_failed)
                throw new InvalidDataException();
            var current = new HashSet<string>(StringComparer.Ordinal);
            Mewsrc.verify_protected_records(data, retain_unmodified_stale: true, current_roots: current);
            var inventory = Inventory(data);
            var events = PlanObjectEventRenames(data, plan);
            foreach (var change in events)
                if (current.Remove(change.From))
                    current.Add(change.To);
            Apply(data, plan, transaction);
            var bySlot = plan.ToDictionary(target => (target.Kind, target.Index));
            var expected = inventory.Select(slot => bySlot.TryGetValue((slot.Kind, slot.Index), out var target)
                ? slot with { Name = target.To } : slot).ToArray();
            if (!expected.SequenceEqual(Inventory(data)))
                throw new InvalidDataException();
            var changes = prepare == null
                ? AssetRenameSourceValidation.PrepareChanges(data,
                    plan.ToDictionary(target => target.From, target => target.To, StringComparer.Ordinal), current)
                : prepare(current);
            var sourceTransaction = new UndertaleModLib.Compiler.ResourceTransaction { tool_info = data.ToolInfo };
            transaction.Record(() =>
            {
                var reason = new InvalidOperationException("Resource rename rollback");
                var failure = sourceTransaction.Rollback(reason);
                if (!ReferenceEquals(reason, failure))
                    throw failure;
            });
            AssetRenameSourceValidation.ApplyChanges(data, changes, sourceTransaction);
            Mewsrc.verify_protected_records(data, retain_unmodified_stale: true, required_current_roots: current);
            foreach (var change in events)
                if (change.Code.Name?.Content != change.To)
                    throw new InvalidDataException(change.To);
            return events;
        }

        internal static void Apply(UndertaleData data,
            IReadOnlyList<AssetRename.Target> plan)
        {
            var transaction = new ResourceTransaction();
            try
            {
                Apply(data, plan, transaction);
                transaction.Complete();
            }
            catch (Exception error)
            {
                Exception rolledBack = transaction.Rollback(error);
                if (ReferenceEquals(rolledBack, error))
                    throw;
                throw rolledBack;
            }
        }

        internal static void Apply(UndertaleData data,
            IReadOnlyList<AssetRename.Target> plan, ResourceTransaction transaction)
        {
            if (data == null || plan == null || transaction == null)
                throw new ArgumentNullException();

            var intended = plan.Select(x =>
                new AssetRename.Rename(x.Kind, x.From, x.To)).ToArray();
            if (!make_plan(data, intended, out var verified, out var failure) ||
                !verified.SequenceEqual(plan))
                throw new InvalidOperationException(failure.ToString());

            int stringCount = data.Strings.Count;
            var oldNames = plan.Select(x => GetName(data, x.Kind, x.Index)).ToArray();
            transaction.RecordCount(data.Strings);

            for (int i = 0; i < plan.Count; i++)
            {
                var item = plan[i];
                UndertaleString previous = oldNames[i];
                transaction.Record(() => SetName(data, item.Kind, item.Index, previous));
            }
            ApplyObjectEventRenames(data, PlanObjectEventRenames(data, plan), transaction);
            foreach (var item in plan)
                SetName(data, item.Kind, item.Index, data.Strings.MakeString(item.To));

            foreach (var item in plan)
                if (!string.Equals(GetName(data, item.Kind, item.Index)?.Content,
                    item.To, StringComparison.Ordinal))
                    throw new InvalidOperationException();

            if (data.Strings.Count < stringCount)
                throw new InvalidOperationException();
        }
    }
}
