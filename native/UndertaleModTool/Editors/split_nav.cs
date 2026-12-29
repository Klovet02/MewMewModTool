using System;
using System.Threading;

namespace UndertaleModTool;

internal static class split_nav
{
    private static readonly AsyncLocal<object> CurrentScope = new();

    internal static object Current => CurrentScope.Value;

    internal static object enter(object pane)
    {
        object previous = CurrentScope.Value;
        CurrentScope.Value = pane;
        return previous;
    }

    internal static void exit(object previous)
    {
        CurrentScope.Value = previous;
    }

    internal static bool same_resource(string left, string right) =>
        !string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right) &&
        string.Equals(left, right, StringComparison.Ordinal);
}
