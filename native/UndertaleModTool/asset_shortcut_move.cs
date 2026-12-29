using System;
using System.Collections.Generic;

internal static class AssetCollectionShortcutMove
{
    private static T find<T>(List<T> entries, T entry, Func<T, T, bool> equivalent)
        where T : class =>
        entries == null || entry == null || equivalent == null ? null :
            entries.Find(candidate => ReferenceEquals(candidate, entry)) ??
            entries.Find(candidate => candidate != null && equivalent(candidate, entry));

    internal static bool CanReorder<T>(List<T> entries, T source, T target,
        Func<T, T, bool> equivalent) where T : class
    {
        T moving = find(entries, source, equivalent);
        T anchor = find(entries, target, equivalent);
        return moving != null && anchor != null && !ReferenceEquals(moving, anchor) &&
            !equivalent(moving, anchor);
    }

    internal static bool reorder<T>(List<T> entries, T source, T target,
        Func<T, T, bool> equivalent, bool after) where T : class
    {
        if (!CanReorder(entries, source, target, equivalent))
            return false;
        T moving = find(entries, source, equivalent);
        T anchor = find(entries, target, equivalent);
        int from = entries.FindIndex(entry => ReferenceEquals(entry, moving));
        int to = entries.FindIndex(entry => ReferenceEquals(entry, anchor));
        entries.RemoveAt(from);
        if (from < to)
            to--;
        entries.Insert(to + (after ? 1 : 0), moving);
        return true;
    }

    internal static bool move<T>(
        List<T> source, List<T> destination, T item,
        Func<T, T, bool> equivalent, Action afterRemoval = null)
        where T : class
    {
        if (source == null || destination == null || item == null ||
            equivalent == null || ReferenceEquals(source, destination))
            return false;

        T entry = find(source, item, equivalent);
        if (entry == null)
            return false;

        source.RemoveAll(candidate => candidate != null && equivalent(candidate, entry));
        afterRemoval?.Invoke();
        if (!destination.Exists(candidate => candidate != null && equivalent(candidate, entry)))
            destination.Add(entry);
        return true;
    }
}
