using System;
using System.Linq;

namespace MewMewDockCore;

public sealed class DockGroupShape
{
    private readonly DockTabGroup group;
    private readonly string[] tools;
    private readonly bool collapsed;

    public DockGroupShape(DockTabGroup source)
    {
        group = source;
        tools = source.Tools.ToArray();
        collapsed = source.IsCollapsed;
    }

    public bool Matches(DockTabGroup candidate) =>
        ReferenceEquals(group, candidate) &&
        collapsed == candidate.IsCollapsed &&
        tools.SequenceEqual(candidate.Tools);
}

public sealed class DockSplitShape
{
    private readonly DockSplit split;
    private readonly DockNode first;
    private readonly DockNode second;
    private readonly bool fixedFirst;

    public DockSplitShape(DockSplit source)
    {
        split = source;
        first = source.First;
        second = source.Second;
        fixedFirst = DockSplitExtent.From(source).FixedFirst;
    }

    public bool Matches(DockSplit candidate) =>
        ReferenceEquals(split, candidate) &&
        ReferenceEquals(first, candidate.First) &&
        ReferenceEquals(second, candidate.Second) &&
        fixedFirst == DockSplitExtent.From(candidate).FixedFirst;
}
