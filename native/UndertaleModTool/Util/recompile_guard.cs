using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

namespace UndertaleModTool;

internal static class FullWinRecompileSaveGuard
{
    private sealed class Destinations
    {
        internal readonly HashSet<string> Paths = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly ConditionalWeakTable<object, Destinations> Recompiled = new();

    internal static void remember(object loadedData, string destination)
    {
        if (loadedData == null || string.IsNullOrWhiteSpace(destination))
            return;
        string path = Path.GetFullPath(destination);
        Destinations known = Recompiled.GetValue(loadedData, _ => new Destinations());
        lock (known.Paths)
            known.Paths.Add(path);
    }

    internal static bool would_overwrite(object loadedData, string destination)
    {
        if (loadedData == null || string.IsNullOrWhiteSpace(destination) ||
            !Recompiled.TryGetValue(loadedData, out Destinations known))
            return false;
        string path = Path.GetFullPath(destination);
        lock (known.Paths)
            return known.Paths.Contains(path);
    }
}
