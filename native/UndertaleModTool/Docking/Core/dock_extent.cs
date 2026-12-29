using System;

namespace MewMewDockCore;

public readonly record struct DockSplitExtent(bool FixedFirst, bool Collapsed, double Pixels)
{
    public const double CollapsedStripPixels = 11;
    public int DefinitionIndex => FixedFirst ? 0 : 2;

    public static DockSplitExtent From(DockSplit split)
    {
        ArgumentNullException.ThrowIfNull(split);
        bool firstCollapsed = split.First is DockTabGroup { IsCollapsed: true }
            or DockSplit { IsCollapsed: true };
        bool secondCollapsed = split.Second is DockTabGroup { IsCollapsed: true }
            or DockSplit { IsCollapsed: true };
        bool collapsed = firstCollapsed || secondCollapsed;
        bool firstFixed = firstCollapsed || (!secondCollapsed && split.PreferredFirst);
        double pixels = collapsed ? CollapsedStripPixels : Math.Max(32, split.CurrentPixels);
        return new DockSplitExtent(firstFixed, collapsed, pixels);
    }
}
