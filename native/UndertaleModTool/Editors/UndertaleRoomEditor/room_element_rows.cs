using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class RoomElementRows
{
    internal static string element_text(object obj) => obj switch
    {
        UndertaleRoom.GameObject instance =>
            (instance.ObjectDefinition?.Name?.Content ?? "?") + " [" +
            instance.InstanceID.ToString(CultureInfo.InvariantCulture) + "]",
        UndertaleRoom.Tile tile => "Tile [" + tile.InstanceID.ToString(CultureInfo.InvariantCulture) + "]",
        UndertaleRoom.SpriteInstance sprite => sprite.Name?.Content ?? sprite.Sprite?.Name?.Content ?? "Sprite",
        UndertaleRoom.ParticleSystemInstance particle => particle.Name?.Content ?? "Particle system",
        _ => obj?.ToString() ?? string.Empty
    };

    internal static IEnumerable<IEnumerable> sources(UndertaleRoom.Layer layer)
    {
        if (layer?.InstancesData?.Instances != null)
            yield return layer.InstancesData.Instances;
        else if (layer?.AssetsData != null)
        {
            if (layer.AssetsData.LegacyTiles != null)
                yield return layer.AssetsData.LegacyTiles;
            if (layer.AssetsData.Sprites != null)
                yield return layer.AssetsData.Sprites;
            if (layer.AssetsData.Sequences != null)
                yield return layer.AssetsData.Sequences;
            if (layer.AssetsData.NineSlices != null)
                yield return layer.AssetsData.NineSlices;
            if (layer.AssetsData.ParticleSystems != null)
                yield return layer.AssetsData.ParticleSystems;
        }
    }

    internal static bool matches(object item, string query) =>
        element_text(item).IndexOf(query?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase) >= 0;
}
