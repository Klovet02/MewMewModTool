using System;
using System.Collections.Generic;

namespace UndertaleModTool;

internal sealed class InspectorPinHistory
{
    private readonly List<object> entries = new();
    internal int Index { get; private set; } = -1;
    internal int Count => entries.Count;
    internal object Current => Index >= 0 && Index < entries.Count ? entries[Index] : null;

    internal void clear()
    {
        entries.Clear();
        Index = -1;
    }

    internal void replace(object resource)
    {
        if (resource == null || ReferenceEquals(resource, Current))
            return;
        int forward = Index + 1;
        if (forward < entries.Count)
            entries.RemoveRange(forward, entries.Count - forward);
        entries.Add(resource);
        if (entries.Count > 48)
            entries.RemoveAt(0);
        Index = entries.Count - 1;
    }

    internal object navigate(int direction)
    {
        int next = Index + direction;
        if (next < 0 || next >= entries.Count)
            return null;
        Index = next;
        return Current;
    }

    internal object[] capture() => entries.ToArray();

    internal bool restore(object[] history, int index)
    {
        if (history == null || history.Length == 0 || history.Length > 48 ||
            Array.Exists(history, resource => resource == null) || index < 0 || index >= history.Length)
            return false;
        entries.Clear();
        entries.AddRange(history);
        Index = index;
        return true;
    }
}
