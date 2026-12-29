using System;
using System.Collections.Generic;
using System.Linq;

namespace UndertaleModTool;

internal static class TilePaletteSelection
{
    internal const uint TileIndexMask = 0x7ffff;
    private const int NearbyRadius = 24;

    internal static List<uint> logical_ids(IEnumerable<uint> ids, int itemsPerTile) =>
        ids.Where((_, index) => index % Math.Max(1, itemsPerTile) == 0).ToList();

    internal static List<uint> used(IReadOnlyList<uint> logicalIds, uint[][] tileData)
    {
        var used = new HashSet<uint>();
        foreach (var row in tileData ?? Array.Empty<uint[]>())
            if (row != null)
                foreach (uint raw in row)
                    if ((raw & TileIndexMask) != 0)
                        used.Add(raw & TileIndexMask);
        return logicalIds.Where(used.Contains).ToList();
    }

    internal static List<uint> nearby(List<uint> logicalIds, params uint[] centers)
    {
        if (logicalIds.Count == 0)
            return new();
        int centerIndex = 0;
        foreach (uint raw in centers)
        {
            uint center = raw & TileIndexMask;
            if (center == 0) continue;
            int index = logicalIds.IndexOf(center);
            if (index < 0) continue;
            centerIndex = index;
            break;
        }
        int start = Math.Max(0, centerIndex - NearbyRadius);
        int end = Math.Min(logicalIds.Count - 1, centerIndex + NearbyRadius);
        return logicalIds.GetRange(start, end - start + 1);
    }
}
