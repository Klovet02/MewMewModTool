using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;

internal static class SpriteTextureGroup
{
    internal static UndertaleTextureGroupInfo get(UndertaleData data, UndertaleSprite sprite)
    {
        if (data?.TextureGroupInfo == null || sprite == null)
            return null;
        return data.TextureGroupInfo.FirstOrDefault(g =>
            (g.Sprites?.Any(e => ReferenceEquals(e.Resource, sprite)) ?? false) ||
            (g.SpineSprites?.Any(e => ReferenceEquals(e.Resource, sprite)) ?? false));
    }

    internal static void set(UndertaleData data, UndertaleSprite sprite,
        UndertaleTextureGroupInfo destination)
    {
        if (data == null)
            throw new ArgumentNullException(nameof(data));
        if (sprite == null)
            throw new ArgumentNullException(nameof(sprite));
        if (destination != null &&
            (data.TextureGroupInfo == null || !data.TextureGroupInfo.Contains(destination)))
            throw new InvalidOperationException("The selected texture group is not part of the loaded game.");

        var sourceGroups = data.TextureGroupInfo?
            .Where(g => (g.Sprites?.Any(e => ReferenceEquals(e.Resource, sprite)) ?? false) ||
                        (g.SpineSprites?.Any(e => ReferenceEquals(e.Resource, sprite)) ?? false))
            .ToList() ?? new List<UndertaleTextureGroupInfo>();
        if (destination != null && sourceGroups.Count == 1 &&
            ReferenceEquals(sourceGroups[0], destination))
            return;
        if (destination == null && sourceGroups.Count == 0)
            return;

        var sourcePages = sprite.Textures
            .Where(t => t?.Texture?.TexturePage != null)
            .Select(t => t.Texture.TexturePage).Distinct().ToList();
        var newlyAddedPages = new List<UndertaleEmbeddedTexture>();
        try
        {
            if (destination != null)
            {
                foreach (var page in sourcePages)
                {
                    if (destination.TexturePages.Any(t => ReferenceEquals(t.Resource, page)))
                        continue;
                    destination.TexturePages.Add(new()
                    {
                        Resource = page
                    });
                    newlyAddedPages.Add(page);
                }
                if (sprite.SSpriteType is UndertaleSprite.SpriteType.Spine)
                {
                    if (!destination.SpineSprites.Any(e => ReferenceEquals(e.Resource, sprite)))
                        destination.SpineSprites.Add(new()
                        {
                            Resource = sprite
                        });
                }
                else if (!destination.Sprites.Any(e => ReferenceEquals(e.Resource, sprite)))
                    destination.Sprites.Add(new()
                    {
                        Resource = sprite
                    });
            }
            foreach (var group in sourceGroups)
            {
                if (ReferenceEquals(group, destination))
                    continue;
                for (int i = group.Sprites.Count - 1; i >= 0; i--)
                    if (ReferenceEquals(group.Sprites[i].Resource, sprite))
                        group.Sprites.RemoveAt(i);
                for (int i = group.SpineSprites.Count - 1; i >= 0; i--)
                    if (ReferenceEquals(group.SpineSprites[i].Resource, sprite))
                        group.SpineSprites.RemoveAt(i);
            }
        }
        catch
        {
            if (destination != null)
            {
                for (int i = destination.Sprites.Count - 1; i >= 0; i--)
                    if (ReferenceEquals(destination.Sprites[i].Resource, sprite))
                        destination.Sprites.RemoveAt(i);
                for (int i = destination.SpineSprites.Count - 1; i >= 0; i--)
                    if (ReferenceEquals(destination.SpineSprites[i].Resource, sprite))
                        destination.SpineSprites.RemoveAt(i);
                for (int i = destination.TexturePages.Count - 1; i >= 0; i--)
                    if (newlyAddedPages.Any(page =>
                        ReferenceEquals(destination.TexturePages[i].Resource, page)))
                        destination.TexturePages.RemoveAt(i);
            }
            foreach (var group in sourceGroups)
            {
                bool spine = sprite.SSpriteType is UndertaleSprite.SpriteType.Spine;
                if (spine)
                {
                    if (!group.SpineSprites.Any(e => ReferenceEquals(e.Resource, sprite)))
                        group.SpineSprites.Add(new()
                        {
                            Resource = sprite
                        });
                }
                else if (!group.Sprites.Any(e => ReferenceEquals(e.Resource, sprite)))
                    group.Sprites.Add(new()
                    {
                        Resource = sprite
                    });
            }
            throw;
        }
    }

}
