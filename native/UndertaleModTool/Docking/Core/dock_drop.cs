using System;

namespace MewMewDockCore;

public readonly record struct DockDropRect(double X, double Y, double Width, double Height)
{
    public bool IsValid => double.IsFinite(X) && double.IsFinite(Y) &&
        double.IsFinite(Width) && double.IsFinite(Height) &&
        Width > 0 && Height > 0;
    public bool Contains(double x, double y) => IsValid && double.IsFinite(x) &&
        double.IsFinite(y) && x >= X && x <= X + Width && y >= Y && y <= Y + Height;
}

public static class DockDropGeometry
{
    private static DockEdge? NearestEdge(DockDropRect r, double x, double y, double fraction)
    {
        if (!r.Contains(x, y))
            return null;
        double left = (x - r.X) / r.Width;
        double right = (r.X + r.Width - x) / r.Width;
        double top = (y - r.Y) / r.Height;
        double bottom = (r.Y + r.Height - y) / r.Height;
        double nearest = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
        if (nearest > fraction)
            return null;
        if (nearest == left)
            return DockEdge.Left;
        if (nearest == right)
            return DockEdge.Right;
        if (nearest == top)
            return DockEdge.Top;
        return DockEdge.Bottom;
    }

    public static bool TabStripMergeZone(DockDropRect r, double x, double y)
        => r.Contains(x, y) && y <= r.Y + Math.Min(30, r.Height);

    public static DockEdge? GroupZone(DockDropRect r, double x, double y)
    {
        if (!r.Contains(x, y))
            return null;
        return NearestEdge(r, x, y, .23) ?? DockEdge.Center;
    }

    public static DockEdge? EditorLocalZone(DockDropRect r, double x, double y)
    {
        if (r.Width < 120 || r.Height < 100)
            return null;
        return NearestEdge(r, x, y, .20);
    }
}
