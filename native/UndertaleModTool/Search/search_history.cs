using System;
using System.Collections.Generic;

internal sealed class NativeSearchResultHistory<TMode> where TMode : notnull
{
    internal readonly record struct Snapshot(object Results, string CodeStatus,
        string ModeStatus, int SelectedIndex);

    private readonly Dictionary<TMode, Snapshot> entries = new();

    internal void save(TMode mode, object results, string codeStatus, string modeStatus, int selectedIndex)
    {
        ArgumentNullException.ThrowIfNull(results);
        entries[mode] = new Snapshot(results, codeStatus, modeStatus, selectedIndex);
    }

    internal Snapshot get_or_create(TMode mode, Func<object> createResults)
    {
        if (entries.TryGetValue(mode, out Snapshot snapshot))
            return snapshot;
        ArgumentNullException.ThrowIfNull(createResults);
        object results = createResults() ?? throw new InvalidOperationException("No results collection was created.");
        snapshot = new Snapshot(results, "", "", -1);
        entries.Add(mode, snapshot);
        return snapshot;
    }

    internal static bool can_switch(bool isReplacing, bool codeSearchRunning) =>
        !isReplacing && !codeSearchRunning;

    internal void clear() => entries.Clear();
}
