using System;
using System.Collections.Generic;
using UndertaleModLib;
using UndertaleModLib.Models;
using static UndertaleModTool.SplitCodeNavigation;

namespace UndertaleModTool;

internal sealed class SplitHistory<TResource> where TResource : class, UndertaleNamedResource
{
    private UndertaleData project;
    private readonly List<TResource> entries = new();
    internal int Position { get; private set; } = -1;
    internal IReadOnlyList<TResource> Entries => entries;

    internal void clear()
    {
        project = null;
        entries.Clear();
        Position = -1;
    }

    internal void init(UndertaleData data)
    {
        if (ReferenceEquals(project, data))
            return;
        clear();
        project = data;
    }

    internal void restore(UndertaleData data, IEnumerable<TResource> resources, TResource current, int position)
    {
        clear();
        project = data;
        int index = 0;
        foreach (var resource in resources)
        {
            if (resource != null && data?.IndexOf(resource, false) >= 0)
            {
                if (index == position)
                    Position = entries.Count;
                entries.Add(resource);
            }
            index++;
        }
        if (!ReferenceEquals(at(Position), current))
            record(data, current);
    }

    internal TResource at(int index) => index >= 0 && index < entries.Count ? entries[index] : null;

    internal bool record(UndertaleData data, TResource code, int position = -1)
    {
        init(data);
        if (code == null || data == null || data.IndexOf(code, false) < 0)
            return false;
        if (position >= 0)
        {
            if (!ReferenceEquals(at(position), code))
                return false;
            Position = position;
            return true;
        }
        if (ReferenceEquals(at(Position), code))
            return true;
        int next = Position + 1;
        if (next < entries.Count)
            entries.RemoveRange(next, entries.Count - next);
        entries.Add(code);
        Position = entries.Count - 1;
        if (entries.Count > 100)
        {
            entries.RemoveAt(0);
            Position--;
        }
        return true;
    }

    internal int target(UndertaleData data, TResource primary, TResource secondary, bool forward)
    {
        init(data);
        int step = forward ? 1 : -1;
        for (int i = Position + step; i >= 0 && i < entries.Count; i += step)
        {
            var code = entries[i];
            if (data != null && data.IndexOf(code, false) >= 0 && !same_resource(primary, code) && !same_resource(secondary, code))
                return i;
        }
        return -1;
    }
}

internal sealed class SplitTabs<TResource, TState> where TResource : class, UndertaleNamedResource
{
    internal sealed class Entry
    {
        internal TResource Resource { get; }
        internal TState State { get; set; }
        internal SplitHistory<TResource> History { get; }

        internal Entry(TResource resource, SplitHistory<TResource> history = null)
        {
            Resource = resource;
            History = history ?? new();
        }
    }

    private readonly List<Entry> entries = new();
    internal IReadOnlyList<Entry> Entries => entries;
    internal Entry find(TResource resource) => entries.Find(entry => same_resource(entry.Resource, resource));

    internal Entry open(TResource resource)
    {
        if (resource is UndertaleCode code)
            resource = (TResource)(UndertaleNamedResource)(code.ParentEntry ?? code);
        if (resource == null)
            return null;
        var entry = find(resource);
        if (entry != null)
            return entry;
        entry = new Entry(resource);
        entries.Add(entry);
        return entry;
    }

    internal Entry open(Entry entry, int index)
    {
        if (entry == null)
            return null;
        var existing = find(entry.Resource);
        if (existing != null && !ReferenceEquals(existing, entry))
            return existing;
        entries.Remove(entry);
        entries.Insert(Math.Clamp(index, 0, entries.Count), entry);
        return entry;
    }

    internal Entry replace(Entry entry, TResource resource)
    {
        if (resource is UndertaleCode code)
            resource = (TResource)(UndertaleNamedResource)(code.ParentEntry ?? code);
        var existing = find(resource);
        if (existing != null)
            return existing;
        int index = entries.IndexOf(entry);
        if (resource == null || index < 0)
            return open(resource);
        var replacement = new Entry(resource, entry.History);
        entries[index] = replacement;
        return replacement;
    }

    internal Entry remove(Entry entry)
    {
        int index = entries.IndexOf(entry);
        if (index < 0)
            return null;
        entries.RemoveAt(index);
        return entries.Count == 0 ? null : entries[Math.Min(index, entries.Count - 1)];
    }

    internal void clear() => entries.Clear();
}
