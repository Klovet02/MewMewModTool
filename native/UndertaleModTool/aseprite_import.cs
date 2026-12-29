using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using ImageMagick;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

internal static class AsepriteSpriteImport
{
    private const int AtlasSize = 2048;
    private const int Padding = 2;

    private sealed class RasterFrame
    {
        internal int Index, X, Y, Width, Height;
        internal byte[] Pixels;
        internal bool Empty;
    }

    private sealed class Atlas
    {
        internal readonly List<(RasterFrame frame, int x, int y)> Entries = new();
        private int x, y, rowHeight;
        internal int Width, Height;

        internal bool add_frame(RasterFrame frame)
        {
            int nextX = x, nextY = y, nextHeight = rowHeight;
            if (nextX + frame.Width > AtlasSize)
            {
                nextX = 0;
                nextY += nextHeight + Padding;
                nextHeight = 0;
            }
            if (nextY + frame.Height > AtlasSize)
                return false;
            Entries.Add((frame, nextX, nextY));
            Width = Math.Max(Width, nextX + frame.Width);
            Height = Math.Max(Height, nextY + frame.Height);
            x = nextX + frame.Width + Padding;
            y = nextY;
            rowHeight = Math.Max(nextHeight, frame.Height);
            return true;
        }
    }

    internal static bool apply(UndertaleData data, UndertaleSprite sprite, IReadOnlyList<string> files, bool generateMask)
    {
        if (data == null || sprite == null || !data.Sprites.Any(s => ReferenceEquals(s, sprite)) ||
            sprite.SSpriteType != UndertaleSprite.SpriteType.Normal || files.Count == 0)
            throw new InvalidOperationException();

        var frames = new List<RasterFrame>(files.Count);
        int width = 0, height = 0;
        for (int i = 0; i < files.Count; i++)
        {
            using var image = new MagickImage(files[i]);
            int w = checked((int)image.Width), h = checked((int)image.Height);
            if (w < 1 || h < 1 || w > AtlasSize || h > AtlasSize ||
                (long)w * h * files.Count * 4 > 512L * 1024 * 1024 ||
                (i != 0 && (w != width || h != height)))
                throw new InvalidOperationException();
            width = w;
            height = h;
            var frame = new RasterFrame { Index = i, Pixels = image.ToByteArray(MagickFormat.Rgba) };
            if (frame.Pixels.Length != checked(width * height * 4))
                throw new InvalidOperationException();
            trim(frame, width, height);
            frames.Add(frame);
        }

        var (previousWidth, previousHeight) = NativeSpriteEditDocument.canvas_size(sprite);
        bool sameCanvas = previousWidth == width && previousHeight == height;
        int logicalWidth = sameCanvas ? checked((int)sprite.Width) : width;
        int logicalHeight = sameCanvas ? checked((int)sprite.Height) : height;
        bool preserveLogicalSize = sameCanvas && (logicalWidth != width || logicalHeight != height);
        bool sameSize = sprite.Width == (uint)logicalWidth && sprite.Height == (uint)logicalHeight;
        bool sameCount = sprite.Textures.Count == frames.Count;
        var unchanged = new bool[frames.Count];
        if (sameCanvas && sameCount)
        {
            var previous = NativeSpriteEditDocument.load(data, sprite);
            for (int i = 0; i < frames.Count; i++)
                unchanged[i] = same_pixels(frames[i].Pixels, previous.Frames[i].Rgba);
        }
        if (unchanged.All(value => value) && !generateMask)
            return false;

        int left, top, right, bottom;
        if (preserveLogicalSize)
        {
            left = sprite.MarginLeft;
            top = sprite.MarginTop;
            right = sprite.MarginRight;
            bottom = sprite.MarginBottom;
        }
        else if (sprite.BBoxMode == 2)
        {
            left = Math.Clamp(sprite.MarginLeft, 0, width - 1);
            top = Math.Clamp(sprite.MarginTop, 0, height - 1);
            right = Math.Clamp(sprite.MarginRight, left, width - 1);
            bottom = Math.Clamp(sprite.MarginBottom, top, height - 1);
        }
        else if (sprite.BBoxMode == 1 || frames.All(frame => frame.Empty))
        {
            left = top = 0;
            right = width - 1;
            bottom = height - 1;
        }
        else
        {
            var visible = frames.Where(frame => !frame.Empty).ToArray();
            left = visible.Min(frame => frame.X);
            top = visible.Min(frame => frame.Y);
            right = visible.Max(frame => frame.X + frame.Width - 1);
            bottom = visible.Max(frame => frame.Y + frame.Height - 1);
        }

        var masks = prepare_masks(data, sprite, frames, logicalWidth, logicalHeight, width, height, left, top, right, bottom, generateMask, sameSize, sameCount);
        var sequence = sprite.V2Sequence;
        var sequenceTrack = !sameCount && sequence != null ? prepare_sequence_track(sprite, frames.Count) : null;

        var atlases = new List<Atlas>();
        foreach (RasterFrame frame in frames.Where(frame => !unchanged[frame.Index])
            .OrderByDescending(frame => frame.Height).ThenByDescending(frame => frame.Width).ThenBy(frame => frame.Index))
        {
            if (atlases.Any(atlas => atlas.add_frame(frame)))
                continue;
            var next = new Atlas();
            if (!next.add_frame(frame))
                throw new InvalidOperationException();
            atlases.Add(next);
        }

        var oldTextures = sprite.Textures;
        var newEntries = new UndertaleSprite.TextureEntry[frames.Count];
        for (int i = 0; i < frames.Count; i++)
            if (unchanged[i])
                newEntries[i] = oldTextures[i];

        var pages = new List<UndertaleEmbeddedTexture>();
        var items = new List<UndertaleTexturePageItem>();
        var pageNames = new HashSet<string>(data.EmbeddedTextures.Select(page => page?.Name?.Content), StringComparer.Ordinal);
        var itemNames = new HashSet<string>(data.TexturePageItems.Select(item => item?.Name?.Content), StringComparer.Ordinal);
        int pageIndex = data.EmbeddedTextures.Count, itemIndex = data.TexturePageItems.Count;
        foreach (Atlas atlas in atlases)
        {
            int atlasWidth = power_of_two(atlas.Width), atlasHeight = power_of_two(atlas.Height);
            var pixels = new byte[checked(atlasWidth * atlasHeight * 4)];
            foreach (var entry in atlas.Entries)
            {
                var frame = entry.frame;
                for (int y = 0; y < frame.Height; y++)
                    Buffer.BlockCopy(frame.Pixels, ((frame.Y + y) * width + frame.X) * 4,
                        pixels, ((entry.y + y) * atlasWidth + entry.x) * 4, frame.Width * 4);
            }

            using var image = new MagickImage(pixels,
                new PixelReadSettings((uint)atlasWidth, (uint)atlasHeight, StorageType.Char, "RGBA"));
            var page = new UndertaleEmbeddedTexture { Name = new UndertaleString(next_name(pageNames, "Texture ", ref pageIndex)) };
            page.TextureData.Image = GMImage.FromMagickImage(image).ConvertToPng();
            pages.Add(page);
            foreach (var entry in atlas.Entries)
            {
                var frame = entry.frame;
                var (boundWidth, boundHeight) = sameCanvas && frame.Index < oldTextures.Count
                    ? NativeSpriteEditDocument.frame_bounds(oldTextures[frame.Index]?.Texture, width, height,
                        frame.X + frame.Width, frame.Y + frame.Height)
                    : (width, height);
                var item = new UndertaleTexturePageItem
                {
                    Name = new UndertaleString(next_name(itemNames, "PageItem ", ref itemIndex)),
                    SourceX = (ushort)entry.x,
                    SourceY = (ushort)entry.y,
                    SourceWidth = (ushort)frame.Width,
                    SourceHeight = (ushort)frame.Height,
                    TargetX = (ushort)frame.X,
                    TargetY = (ushort)frame.Y,
                    TargetWidth = (ushort)frame.Width,
                    TargetHeight = (ushort)frame.Height,
                    BoundingWidth = (ushort)boundWidth,
                    BoundingHeight = (ushort)boundHeight,
                    TexturePage = page
                };
                items.Add(item);
                newEntries[frame.Index] = new UndertaleSprite.TextureEntry { Texture = item };
            }
        }

        var group = data.TextureGroupInfo?.FirstOrDefault(g =>
            g?.Sprites?.Any(entry => ReferenceEquals(entry?.Resource, sprite)) == true);
        var oldMasks = sprite.CollisionMasks;
        uint oldWidth = sprite.Width, oldHeight = sprite.Height;
        int oldLeft = sprite.MarginLeft, oldTop = sprite.MarginTop,
            oldRight = sprite.MarginRight, oldBottom = sprite.MarginBottom;
        var previousSequenceKeys = sequenceTrack == null ? null : sequence.Tracks[0].Keyframes;
        float previousSequenceLength = sequence?.Length ?? 0;
        var replacedItems = new HashSet<UndertaleTexturePageItem>(oldTextures.Select(entry => entry?.Texture)
            .Where(item => item != null));
        var replacedPages = new HashSet<UndertaleEmbeddedTexture>(replacedItems.Select(item => item.TexturePage)
            .Where(page => page != null));

        try
        {
            foreach (var page in pages)
            {
                data.EmbeddedTextures.Add(page);
                group?.TexturePages?.Add(new()
                {
                    Resource = page
                });
            }
            foreach (var item in items)
                data.TexturePageItems.Add(item);

            sprite.Textures = new();
            foreach (var entry in newEntries)
                sprite.Textures.Add(entry);
            sprite.Width = (uint)logicalWidth;
            sprite.Height = (uint)logicalHeight;
            sprite.MarginLeft = left;
            sprite.MarginTop = top;
            sprite.MarginRight = right;
            sprite.MarginBottom = bottom;
            if (masks != null)
                sprite.CollisionMasks = masks;
            if (sequenceTrack != null)
            {
                sequence.Tracks[0].Keyframes = sequenceTrack;
                sequence.Length = frames.Count;
            }
        }
        catch
        {
            sprite.Textures = oldTextures;
            sprite.Width = oldWidth;
            sprite.Height = oldHeight;
            sprite.MarginLeft = oldLeft;
            sprite.MarginTop = oldTop;
            sprite.MarginRight = oldRight;
            sprite.MarginBottom = oldBottom;
            sprite.CollisionMasks = oldMasks;
            if (sequenceTrack != null)
            {
                sequence.Tracks[0].Keyframes = previousSequenceKeys;
                sequence.Length = previousSequenceLength;
            }
            foreach (var item in items)
                data.TexturePageItems.Remove(item);
            foreach (var page in pages)
            {
                if (group?.TexturePages != null)
                    for (int i = group.TexturePages.Count - 1; i >= 0; i--)
                        if (ReferenceEquals(group.TexturePages[i]?.Resource, page))
                            group.TexturePages.RemoveAt(i);
                data.EmbeddedTextures.Remove(page);
            }
            throw;
        }

        try
        {
            TextureReferenceCleanup.remove_unused(data, replacedItems, replacedPages);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        return true;
    }

    private static UndertaleSequence.SpriteFramesKeyframes prepare_sequence_track(UndertaleSprite sprite, int count)
    {
        var sequence = sprite.V2Sequence;
        if (sequence.Tracks?.Count != 1 || sequence.Tracks[0].Tracks?.Count > 0 ||
            sequence.BroadcastMessages?.Count > 0 || sequence.Moments?.Count > 0 ||
            sequence.Length != sprite.Textures.Count ||
            sequence.Tracks[0].Keyframes is not UndertaleSequence.SpriteFramesKeyframes previous ||
            previous.List?.Count != sprite.Textures.Count)
            throw new NotSupportedException();

        for (int i = 0; i < previous.List.Count; i++)
        {
            var key = previous.List[i];
            if (key.Key != i || key.Length != 1 || key.Stretch || key.Disabled ||
                key.Channels?.Count != 1 || key.Channels[0].Channel != 0 ||
                key.Channels[0].Value?.Value != i)
                throw new NotSupportedException();
        }

        var next = new UndertaleSequence.SpriteFramesKeyframes { List = new() };
        for (int i = 0; i < count; i++)
        {
            var key = new UndertaleSequence.Keyframe<UndertaleSequence.SpriteFramesKeyframes.Data> { Key = i, Length = 1 };
            key.Channels.Add(new()
            {
                Channel = 0,
                Value = new()
                {
                    Value = i
                }
            });
            next.List.Add(key);
        }
        return next;
    }

    private static ObservableCollection<UndertaleSprite.MaskEntry> prepare_masks(UndertaleData data,
        UndertaleSprite sprite, List<RasterFrame> frames, int width, int height, int canvasWidth, int canvasHeight,
        int left, int top, int right, int bottom,
        bool generate, bool sameSize, bool sameCount)
    {
        bool boundingMask = data.IsVersionAtLeast(2024, 6);
        int maskWidth = boundingMask ? right - left + 1 : width;
        int maskHeight = boundingMask ? bottom - top + 1 : height;
        int stride = (maskWidth + 7) / 8;
        int length = checked(stride * maskHeight);
        int oldCount = sprite.CollisionMasks.Count;
        bool sameBounds = sprite.MarginLeft == left && sprite.MarginTop == top &&
            sprite.MarginRight == right && sprite.MarginBottom == bottom;
        bool boundsMatch = sameBounds || (!boundingMask && sprite.SepMasks == UndertaleSprite.SepMaskType.Precise);
        if (!generate && sameSize && boundsMatch &&
            (oldCount == 1 || (sameCount && oldCount == frames.Count)) &&
            sprite.CollisionMasks.All(mask => mask?.Data?.Length == length && mask.Width == maskWidth && mask.Height == maskHeight))
            return null;
        if (!generate && oldCount == 0 && data.IsVersionAtLeast(2022, 9) &&
            sprite.SepMasks != UndertaleSprite.SepMaskType.Precise)
            return null;

        var masks = new ObservableCollection<UndertaleSprite.MaskEntry>();
        int count = oldCount > 1 ? frames.Count : 1;
        for (int maskIndex = 0; maskIndex < count; maskIndex++)
        {
            var bits = new byte[length];
            for (int y = 0; y < maskHeight; y++)
                for (int x = 0; x < maskWidth; x++)
                {
                    int sx = boundingMask ? x + left : x;
                    int sy = boundingMask ? y + top : y;
                    if (sx < left || sx > right || sy < top || sy > bottom ||
                        sx < 0 || sy < 0 || sx >= canvasWidth || sy >= canvasHeight)
                        continue;
                    int alpha = (sy * canvasWidth + sx) * 4 + 3;
                    bool set = sprite.SepMasks == UndertaleSprite.SepMaskType.AxisAlignedRect ||
                        (count > 1 ? frames[maskIndex].Pixels[alpha] != 0 :
                            frames.Any(frame => frame.Pixels[alpha] != 0));
                    if (set)
                        bits[y * stride + x / 8] |= (byte)(1 << (7 - x % 8));
                }
            masks.Add(new UndertaleSprite.MaskEntry(bits, maskWidth, maskHeight));
        }
        return masks;
    }

    private static void trim(RasterFrame frame, int width, int height)
    {
        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int offset = (y * width + x) * 4;
                if (frame.Pixels[offset + 3] == 0)
                {
                    frame.Pixels[offset] = frame.Pixels[offset + 1] = frame.Pixels[offset + 2] = 0;
                    continue;
                }
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        frame.Empty = right < 0;
        frame.X = frame.Empty ? 0 : left;
        frame.Y = frame.Empty ? 0 : top;
        frame.Width = frame.Empty ? 1 : right - left + 1;
        frame.Height = frame.Empty ? 1 : bottom - top + 1;
    }

    private static bool same_pixels(byte[] first, byte[] second)
    {
        if (first.Length != second.Length)
            return false;
        for (int i = 0; i < first.Length; i += 4)
        {
            if (first[i + 3] != second[i + 3])
                return false;
            if (first[i + 3] != 0 &&
                (first[i] != second[i] || first[i + 1] != second[i + 1] || first[i + 2] != second[i + 2]))
                return false;
        }
        return true;
    }

    private static int power_of_two(int value)
    {
        int result = 1;
        while (result < value)
            result <<= 1;
        return result;
    }

    private static string next_name(HashSet<string> names, string prefix, ref int index)
    {
        string candidate;
        do
        {
            candidate = prefix + index++;
        }
        while (!names.Add(candidate));
        return candidate;
    }
}
