using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;

public static class TextureReferenceCleanup
{
    internal readonly struct Result
    {
        internal int RemovedPageItems { get; }
        internal int RemovedTexturePages { get; }

        internal Result(int removedPageItems, int removedTexturePages)
        {
            RemovedPageItems = removedPageItems;
            RemovedTexturePages = removedTexturePages;
        }
    }

    public static (int RemovedPageItems, int RemovedTexturePages) RemoveUnusedTextureData(UndertaleData data)
    {
        Result result = remove_unused(data);
        return (result.RemovedPageItems, result.RemovedTexturePages);
    }

    internal static Result remove_unused(
        UndertaleData data,
        IEnumerable<UndertaleTexturePageItem> pageItemCandidates = null,
        IEnumerable<UndertaleEmbeddedTexture> texturePageCandidates = null)
    {
        if (data == null)
            throw new ArgumentNullException(nameof(data));

        bool globalPageCleanup = pageItemCandidates == null;
        bool globalTextureCleanup = texturePageCandidates == null;
        HashSet<UndertaleTexturePageItem> usedPageItems = used_page_items(data);
        HashSet<UndertaleTexturePageItem> candidatePageItems = globalPageCleanup
            ? new HashSet<UndertaleTexturePageItem>(data.TexturePageItems ?? Array.Empty<UndertaleTexturePageItem>())
            : new HashSet<UndertaleTexturePageItem>(pageItemCandidates.Where(x => x != null));

        int removedPageItems = 0;
        if (data.TexturePageItems != null)
        {
            for (int i = data.TexturePageItems.Count - 1; i >= 0; i--)
            {
                UndertaleTexturePageItem item = data.TexturePageItems[i];
                if (candidatePageItems.Contains(item) && !usedPageItems.Contains(item))
                {
                    data.TexturePageItems.RemoveAt(i);
                    removedPageItems++;
                }
            }

            if (globalPageCleanup)
            {
                int pageItemIndex = 0;
                foreach (UndertaleTexturePageItem pageItem in data.TexturePageItems)
                    if (pageItem != null)
                        pageItem.Name = new UndertaleString("PageItem " + (pageItemIndex++).ToString());
            }
        }

        HashSet<UndertaleEmbeddedTexture> usedTexturePages = new();
        if (data.TexturePageItems != null)
        {
            foreach (UndertaleTexturePageItem pageItem in data.TexturePageItems)
                if (pageItem?.TexturePage != null)
                    usedTexturePages.Add(pageItem.TexturePage);
        }

        HashSet<UndertaleEmbeddedTexture> candidateTexturePages = globalTextureCleanup
            ? new HashSet<UndertaleEmbeddedTexture>(data.EmbeddedTextures ?? Array.Empty<UndertaleEmbeddedTexture>())
            : new HashSet<UndertaleEmbeddedTexture>(texturePageCandidates.Where(x => x != null));

        HashSet<UndertaleEmbeddedTexture> removableTexturePages =
            new(candidateTexturePages.Where(page => !usedTexturePages.Contains(page)));

        if (data.TextureGroupInfo != null && removableTexturePages.Count > 0)
        {
            foreach (UndertaleTextureGroupInfo textureGroup in data.TextureGroupInfo)
            {
                if (textureGroup?.TexturePages == null)
                    continue;
                for (int i = textureGroup.TexturePages.Count - 1; i >= 0; i--)
                {
                    UndertaleEmbeddedTexture groupedTexture = textureGroup.TexturePages[i]?.Resource;
                    if (groupedTexture != null && removableTexturePages.Contains(groupedTexture))
                        textureGroup.TexturePages.RemoveAt(i);
                }
            }
        }

        int removedTexturePages = 0;
        if (data.EmbeddedTextures != null)
        {
            for (int i = data.EmbeddedTextures.Count - 1; i >= 0; i--)
            {
                UndertaleEmbeddedTexture texture = data.EmbeddedTextures[i];
                if (removableTexturePages.Contains(texture))
                {
                    data.EmbeddedTextures.RemoveAt(i);
                    removedTexturePages++;
                }
            }

            if (globalTextureCleanup)
            {
                int textureIndex = 0;
                foreach (UndertaleEmbeddedTexture texture in data.EmbeddedTextures)
                    if (texture != null)
                        texture.Name = new UndertaleString("Texture " + (textureIndex++).ToString());
            }
        }

        return new Result(removedPageItems, removedTexturePages);
    }

    private static HashSet<UndertaleTexturePageItem> used_page_items(UndertaleData data)
    {
        HashSet<UndertaleTexturePageItem> usedPageItems = new();

        if (data.Sprites != null)
        {
            foreach (UndertaleSprite sprite in data.Sprites)
            {
                if (sprite?.Textures == null)
                    continue;
                foreach (UndertaleSprite.TextureEntry entry in sprite.Textures)
                    if (entry?.Texture != null)
                        usedPageItems.Add(entry.Texture);
            }
        }

        if (data.Backgrounds != null)
            foreach (UndertaleBackground background in data.Backgrounds)
                if (background?.Texture != null)
                    usedPageItems.Add(background.Texture);

        if (data.Fonts != null)
            foreach (UndertaleFont font in data.Fonts)
                if (font?.Texture != null)
                    usedPageItems.Add(font.Texture);

        if (data.EmbeddedImages != null)
            foreach (UndertaleEmbeddedImage embeddedImage in data.EmbeddedImages)
                if (embeddedImage?.TextureEntry != null)
                    usedPageItems.Add(embeddedImage.TextureEntry);

        if (data.Rooms != null)
        {
            foreach (UndertaleRoom room in data.Rooms)
            {
                if (room == null)
                    continue;
                if (room.Tiles != null)
                {
                    foreach (UndertaleRoom.Tile tile in room.Tiles)
                        if (tile?.Tpag != null)
                            usedPageItems.Add(tile.Tpag);
                }
                if (room.Layers == null)
                    continue;
                foreach (UndertaleRoom.Layer layer in room.Layers)
                {
                    if (layer?.AssetsData?.LegacyTiles == null)
                        continue;
                    foreach (UndertaleRoom.Tile tile in layer.AssetsData.LegacyTiles)
                        if (tile?.Tpag != null)
                            usedPageItems.Add(tile.Tpag);
                }
            }
        }

        return usedPageItems;
    }
}
