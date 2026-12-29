using System;
using System.Linq;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class RoomLayerSelection
{
    internal static UndertaleRoom.Layer find_owner(UndertaleRoom room, object selected, UndertaleRoom.Layer cached = null)
    {
        if (room?.Layers == null || selected == null)
            return null;
        if (selected is UndertaleRoom.Layer layer)
            return room.Layers.Contains(layer) ? layer : null;
        if (cached != null && room.Layers.Contains(cached) && owns(cached, selected))
            return cached;
        foreach (UndertaleRoom.Layer candidate in room.Layers)
            if (owns(candidate, selected))
                return candidate;
        return null;
    }

    private static bool owns(UndertaleRoom.Layer candidate, object selected) =>
        candidate != null && (ReferenceEquals(candidate.BackgroundData, selected) ||
            ReferenceEquals(candidate.TilesData, selected) ||
            candidate.InstancesData?.Instances?.Any(item => ReferenceEquals(item, selected)) == true ||
            candidate.AssetsData?.LegacyTiles?.Any(item => ReferenceEquals(item, selected)) == true ||
            candidate.AssetsData?.Sprites?.Any(item => ReferenceEquals(item, selected)) == true ||
            candidate.AssetsData?.Sequences?.Any(item => ReferenceEquals(item, selected)) == true ||
            candidate.AssetsData?.NineSlices?.Any(item => ReferenceEquals(item, selected)) == true ||
            candidate.AssetsData?.ParticleSystems?.Any(item => ReferenceEquals(item, selected)) == true);

    internal static bool permits(UndertaleRoom.Layer layer, UndertaleRoom.Layer active, bool activeOnly) =>
        !activeOnly || active == null || layer == null || ReferenceEquals(layer, active);

    internal static bool toggle_visibility(UndertaleRoom room, UndertaleRoom.Layer layer)
    {
        if (room?.Layers?.Contains(layer) != true || layer == null)
            return false;
        layer.IsVisible = !layer.IsVisible;
        return true;
    }

    internal static bool solo_active(bool preferred, bool visible, UndertaleRoom.Layer selected) =>
        preferred && visible && selected != null;
}
