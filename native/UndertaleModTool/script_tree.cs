using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

internal static class script_tree
{
    internal static IReadOnlyList<T> VisibleChildren<T>(IReadOnlyList<T> children)
        => children != null && children.Count >= 2
            ? children.ToArray() : Array.Empty<T>();

    internal static bool VisibleChildren<T>(IReadOnlyList<T> children, ObservableCollection<T> visible)
        where T : class
    {
        IReadOnlyList<T> next = VisibleChildren(children);
        if (next.Count == visible.Count && next.SequenceEqual(visible, ReferenceEqualityComparer.Instance))
            return false;

        bool changed = false;
        for (int index = visible.Count - 1; index >= 0; --index)
        {
            if (!next.Any(child => ReferenceEquals(child, visible[index])))
            {
                visible.RemoveAt(index);
                changed = true;
            }
        }

        for (int index = 0; index < next.Count; ++index)
        {
            if (index < visible.Count && ReferenceEquals(visible[index], next[index]))
                continue;
            int existing = index + 1;
            while (existing < visible.Count && !ReferenceEquals(visible[existing], next[index]))
                ++existing;
            if (existing < visible.Count)
                visible.Move(existing, index);
            else
                visible.Insert(index, next[index]);
            changed = true;
        }
        while (visible.Count > next.Count)
        {
            visible.RemoveAt(visible.Count - 1);
            changed = true;
        }
        return changed;
    }
}
