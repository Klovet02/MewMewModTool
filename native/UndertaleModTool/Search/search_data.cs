using System;

internal sealed class NativeSearchDataScope
{
    private object? data;
    internal int Revision { get; private set; }

    internal bool refresh(object? current)
    {
        if (ReferenceEquals(data, current))
            return false;
        data = current;
        ++Revision;
        return true;
    }

    internal bool is_current(object? candidate, int revision) =>
        Revision == revision && ReferenceEquals(data, candidate);
}
