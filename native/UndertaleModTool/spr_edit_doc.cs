using System;
using System.Collections.Generic;
using System.Linq;
using ImageMagick;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

internal sealed class NativeSpriteEditDocument
{
    internal sealed class Frame
    {
        public byte[] Rgba;
        public byte[] OriginalRgba;
        public UndertaleSprite.TextureEntry Source;
        public bool Changed => !Rgba.AsSpan().SequenceEqual(OriginalRgba);
    }

    private sealed class Snapshot
    {
        public int FrameIndex;
        public int OriginX;
        public int OriginY;
        public List<byte[]> Frames;
    }

    private readonly List<Snapshot> undo = new();
    private readonly List<Snapshot> redo = new();
    internal readonly List<Frame> Frames = new();
    internal UndertaleSprite Sprite
    {
        get; private set;
    }
    internal readonly UndertaleData Data;
    internal readonly int Width;
    internal readonly int Height;
    internal int LogicalWidth => checked((int)Sprite.Width);
    internal int LogicalHeight => checked((int)Sprite.Height);
    internal int FrameIndex
    {
        get; private set;
    }
    internal int OriginX
    {
        get; private set;
    }
    internal int OriginY
    {
        get; private set;
    }
    private int originalOriginX, originalOriginY;
    private bool OriginChanged => OriginX != originalOriginX || OriginY != originalOriginY;
    internal bool CanUndo => undo.Count > 0;
    internal bool CanRedo => redo.Count > 0;
    internal bool HasChanges => OriginChanged || Frames.Any(f => f.Changed);
    internal Frame Current => Frames.Count > 0 ? Frames[FrameIndex] : null;

    private NativeSpriteEditDocument(UndertaleData data, UndertaleSprite sprite)
    {
        Data = data;
        Sprite = sprite;
        (Width, Height) = canvas_size(sprite);
        OriginX = sprite.OriginXWrapper;
        OriginY = sprite.OriginYWrapper;
        originalOriginX = OriginX;
        originalOriginY = OriginY;
    }

    internal static (int Width, int Height) canvas_size(UndertaleSprite sprite)
    {
        int width = checked((int)sprite.Width), height = checked((int)sprite.Height);
        foreach (var entry in sprite.Textures)
        {
            var item = entry?.Texture;
            if (item == null)
                continue;
            width = Math.Max(width, Math.Max((int)item.BoundingWidth, item.TargetX + item.TargetWidth));
            height = Math.Max(height, Math.Max((int)item.BoundingHeight, item.TargetY + item.TargetHeight));
        }
        return (width, height);
    }

    internal static (int Width, int Height) frame_bounds(UndertaleTexturePageItem item,
        int canvasWidth, int canvasHeight, int contentWidth = 0, int contentHeight = 0)
    {
        if (item == null)
            return (canvasWidth, canvasHeight);
        int width = item.BoundingWidth == 0 ? canvasWidth : Math.Max((int)item.BoundingWidth, item.TargetX + item.TargetWidth);
        int height = item.BoundingHeight == 0 ? canvasHeight : Math.Max((int)item.BoundingHeight, item.TargetY + item.TargetHeight);
        return (Math.Min(canvasWidth, Math.Max(width, contentWidth)), Math.Min(canvasHeight, Math.Max(height, contentHeight)));
    }

    internal static NativeSpriteEditDocument load(UndertaleData data, UndertaleSprite sprite)
    {
        if (data == null || sprite == null)
            throw new ArgumentNullException(nameof(data));
        if (sprite.SSpriteType != UndertaleSprite.SpriteType.Normal)
            throw new NotSupportedException("This sprite is not a normal raster sprite. Use the separate editor.");
        var result = new NativeSpriteEditDocument(data, sprite);
        if (result.LogicalWidth < 1 || result.LogicalHeight < 1 || result.Width < 1 || result.Height < 1 ||
            result.Width > 4096 || result.Height > 4096 ||
            (long)result.Width * result.Height * 4 * Math.Max(1, sprite.Textures.Count) > 512L * 1024 * 1024)
            throw new NotSupportedException("This sprite is too large for the experimental native edit buffer.");
        using var worker = new TextureWorker();
        foreach (UndertaleSprite.TextureEntry entry in sprite.Textures)
        {
            byte[] rgba = new byte[checked(result.Width * result.Height * 4)];
            if (entry?.Texture != null)
            {
                var item = entry.Texture;
                using var cropped = new MagickImage(worker.GetTextureFor(item, sprite.Name.Content, false));
                byte[] source = cropped.ToByteArray(MagickFormat.Rgba);
                int sw = checked((int)cropped.Width), sh = checked((int)cropped.Height);
                for (int sy = 0; sy < sh; sy++)
                {
                    int dy = sy + item.TargetY;
                    if (dy < 0 || dy >= result.Height)
                        continue;
                    int sx = Math.Max(0, -item.TargetX);
                    int dx = Math.Max(0, (int)item.TargetX);
                    int length = Math.Min(sw - sx, result.Width - dx);
                    if (length > 0)
                        Buffer.BlockCopy(source, (sy * sw + sx) * 4, rgba,
                            (dy * result.Width + dx) * 4, length * 4);
                }
            }
            result.Frames.Add(new Frame { Rgba = rgba, OriginalRgba = (byte[])rgba.Clone(), Source = entry });
        }
        return result;
    }

    private Snapshot capture() => new Snapshot
    {
        FrameIndex = FrameIndex,
        OriginX = OriginX,
        OriginY = OriginY,
        Frames = Frames.Select(f => (byte[])f.Rgba.Clone()).ToList()
    };
    private void restore(Snapshot snapshot)
    {
        for (int i = 0; i < Frames.Count && i < snapshot.Frames.Count; i++)
            Frames[i].Rgba = (byte[])snapshot.Frames[i].Clone();
        FrameIndex = Math.Clamp(snapshot.FrameIndex, 0, Math.Max(0, Frames.Count - 1));
        OriginX = snapshot.OriginX;
        OriginY = snapshot.OriginY;
    }
    internal void push_undo()
    {
        undo.Add(capture());
        long snapshotBytes = (long)Width * Height * 4 * Math.Max(1, Frames.Count);
        int limit = snapshotBytes <= 0 ? 1 :
            (int)Math.Clamp((128L * 1024 * 1024) / snapshotBytes, 1, 50);
        while (undo.Count > limit)
            undo.RemoveAt(0);
        redo.Clear();
    }
    internal bool undo_edit()
    {
        if (undo.Count == 0)
            return false;
        redo.Add(capture());
        restore(undo[^1]);
        undo.RemoveAt(undo.Count - 1);
        return true;
    }
    internal bool redo_edit()
    {
        if (redo.Count == 0)
            return false;
        undo.Add(capture());
        restore(redo[^1]);
        redo.RemoveAt(redo.Count - 1);
        return true;
    }
    internal void step(int step)
    {
        if (Frames.Count > 0)
            FrameIndex = (FrameIndex + step % Frames.Count + Frames.Count) % Frames.Count;
    }
    internal bool get_pixel(int x, int y, out System.Windows.Media.Color color)
    {
        color = default;
        if (Current == null || x < 0 || y < 0 || x >= Width || y >= Height)
            return false;
        int offset = (y * Width + x) * 4;
        byte[] rgba = Current.Rgba;
        color = System.Windows.Media.Color.FromArgb(rgba[offset + 3], rgba[offset], rgba[offset + 1], rgba[offset + 2]);
        return true;
    }
    internal void set_origin(int x, int y)
    {
        OriginX = x;
        OriginY = y;
    }
    internal void paint_line(int x0, int y0, int x1, int y1, System.Windows.Media.Color color)
    {
        if (Current == null)
            return;
        byte[] rgba = Current.Rgba;
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int error = dx + dy;
        while (true)
        {
            if (x0 >= 0 && x0 < Width && y0 >= 0 && y0 < Height)
            {
                int offset = (y0 * Width + x0) * 4;
                rgba[offset] = color.R;
                rgba[offset + 1] = color.G;
                rgba[offset + 2] = color.B;
                rgba[offset + 3] = color.A;
            }
            if (x0 == x1 && y0 == y1)
                break;
            int twiceError = error * 2;
            if (twiceError >= dy)
            {
                error += dy;
                x0 += sx;
            }
            if (twiceError <= dx)
            {
                error += dx;
                y0 += sy;
            }
        }
    }
    internal void flip(bool horizontal, bool remaining = false)
    {
        if (Current == null)
            return;
        int end = remaining ? Frames.Count : FrameIndex + 1;
        for (int i = FrameIndex; i < end; i++)
            flip_frame(Frames[i], horizontal);
    }

    private void flip_frame(Frame frame, bool horizontal)
    {
        byte[] source = frame.Rgba;
        byte[] result = new byte[source.Length];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int dx = horizontal ? Width - 1 - x : x;
                int dy = horizontal ? y : Height - 1 - y;
                Buffer.BlockCopy(source, (y * Width + x) * 4, result, (dy * Width + dx) * 4, 4);
            }
        frame.Rgba = result;
    }

    private List<UndertaleSprite.MaskEntry> generate_masks(UndertaleSprite target)
    {
        if (Frames.Count == 0)
            throw new InvalidOperationException("Cannot generate a collision mask without a sprite frame.");
        var (maskWidth, maskHeight) = target.CalculateMaskDimensions(Data);
        if (maskWidth < 1 || maskHeight < 1 || maskWidth > LogicalWidth || maskHeight > LogicalHeight)
            throw new InvalidOperationException("Sprite collision mask dimensions are invalid.");

        int xOffset = maskWidth == LogicalWidth ? 0 : target.MarginLeft;
        int yOffset = maskHeight == LogicalHeight ? 0 : target.MarginTop;
        int stride = (maskWidth + 7) / 8;
        int count = target.CollisionMasks.Count > 1 ? Frames.Count : 1;
        var result = new List<UndertaleSprite.MaskEntry>(count);

        for (int frameIndex = 0; frameIndex < count; frameIndex++)
        {
            byte[] bits = new byte[checked(stride * maskHeight)];
            byte[] pixels = Frames[frameIndex].Rgba;
            for (int y = 0; y < maskHeight; y++)
            {
                int sourceY = y + yOffset;
                if (sourceY < 0 || sourceY >= Height)
                    continue;
                for (int x = 0; x < maskWidth; x++)
                {
                    int sourceX = x + xOffset;
                    if (sourceX < 0 || sourceX >= Width)
                        continue;
                    if (pixels[(sourceY * Width + sourceX) * 4 + 3] > 0)
                        bits[y * stride + x / 8] |= (byte)(1 << (7 - (x % 8)));
                }
            }
            result.Add(new UndertaleSprite.MaskEntry(bits, maskWidth, maskHeight));
        }
        return result;
    }

    private UndertaleSprite clone_metadata(string newName)
    {
        if (Sprite.SSpriteType != UndertaleSprite.SpriteType.Normal)
            throw new NotSupportedException("Save As New currently supports normal raster sprites only.");

        var clone = new UndertaleSprite
        {
            Name = Data.Strings.MakeString(newName),
            Width = Sprite.Width,
            Height = Sprite.Height,
            MarginLeft = Sprite.MarginLeft,
            MarginRight = Sprite.MarginRight,
            MarginTop = Sprite.MarginTop,
            MarginBottom = Sprite.MarginBottom,
            Transparent = Sprite.Transparent,
            Smooth = Sprite.Smooth,
            Preload = Sprite.Preload,
            BBoxMode = Sprite.BBoxMode,
            SepMasks = Sprite.SepMasks,
            OriginX = Sprite.OriginX,
            OriginY = Sprite.OriginY,
            SVersion = Sprite.SVersion,
            SSpriteType = Sprite.SSpriteType,
            GMS2PlaybackSpeed = Sprite.GMS2PlaybackSpeed,
            GMS2PlaybackSpeedType = Sprite.GMS2PlaybackSpeedType,
            IsSpecialType = Sprite.IsSpecialType
        };

        if (Sprite.V3NineSlice != null)
        {
            clone.V3NineSlice = new UndertaleSprite.NineSlice
            {
                Enabled = Sprite.V3NineSlice.Enabled,
                Left = Sprite.V3NineSlice.Left,
                Top = Sprite.V3NineSlice.Top,
                Right = Sprite.V3NineSlice.Right,
                Bottom = Sprite.V3NineSlice.Bottom,
                TileModes = Sprite.V3NineSlice.TileModes == null
                    ? null
                    : (UndertaleSprite.NineSlice.TileMode[])Sprite.V3NineSlice.TileModes.Clone()
            };
        }

        foreach (UndertaleSprite.MaskEntry mask in Sprite.CollisionMasks)
        {
            if (mask == null)
                continue;
            byte[] data = mask.Data == null ? null : (byte[])mask.Data.Clone();
            clone.CollisionMasks.Add(new UndertaleSprite.MaskEntry(data, mask.Width, mask.Height));
        }
        return clone;
    }

    private (UndertaleEmbeddedTexture page, UndertaleTexturePageItem item) make_texture(
        Frame frame, int textureIndex, int pageIndex)
    {
        byte[] rgba = frame.Rgba;
        var (width, height) = frame_bounds(frame.Source?.Texture, Width, Height);
        if (width != Width || height != Height)
        {
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    if ((x >= width || y >= height) && rgba[(y * Width + x) * 4 + 3] != 0)
                    {
                        width = Math.Max(width, x + 1);
                        height = Math.Max(height, y + 1);
                    }
            if (width != Width || height != Height)
            {
                rgba = new byte[checked(width * height * 4)];
                for (int y = 0; y < height; y++)
                    Buffer.BlockCopy(frame.Rgba, y * Width * 4, rgba, y * width * 4, width * 4);
            }
        }
        using var image = new MagickImage(rgba,
            new PixelReadSettings((uint)width, (uint)height, StorageType.Char, "RGBA"));
        var texturePage = new UndertaleEmbeddedTexture
        {
            Name = new UndertaleString("Texture " + textureIndex)
        };
        texturePage.TextureData.Image = GMImage.FromMagickImage(image).ConvertToPng();
        var item = new UndertaleTexturePageItem
        {
            Name = new UndertaleString("PageItem " + pageIndex),
            SourceX = 0,
            SourceY = 0,
            SourceWidth = checked((ushort)width),
            SourceHeight = checked((ushort)height),
            TargetX = 0,
            TargetY = 0,
            TargetWidth = checked((ushort)width),
            TargetHeight = checked((ushort)height),
            BoundingWidth = checked((ushort)width),
            BoundingHeight = checked((ushort)height),
            TexturePage = texturePage
        };
        return (texturePage, item);
    }

    internal UndertaleSprite save_as_new(string newName, bool generateMask = false)
    {
        newName = newName?.Trim();
        if (string.IsNullOrEmpty(newName))
            throw new ArgumentException("Sprite name cannot be empty.", nameof(newName));
        if (Data.Sprites.Any(sprite => sprite != null &&
            string.Equals(sprite.Name?.Content, newName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"A sprite named \"{newName}\" already exists.");
        if (Frames.Count == 0)
            throw new InvalidOperationException("Cannot create a sprite without frames.");

        var clone = clone_metadata(newName);
        clone.OriginXWrapper = OriginX;
        clone.OriginYWrapper = OriginY;
        var newMasks = generateMask ? generate_masks(clone) : null;
        var group = Data.TextureGroupInfo?.FirstOrDefault(g =>
            (g.Sprites?.Any(x => ReferenceEquals(x.Resource, Sprite)) ?? false) ||
            (g.SpineSprites?.Any(x => ReferenceEquals(x.Resource, Sprite)) ?? false));

        var resources = new List<(UndertaleEmbeddedTexture page, UndertaleTexturePageItem item)>();
        int textureIndex = Data.EmbeddedTextures.Count;
        int pageIndex = Data.TexturePageItems.Count;
        for (int i = 0; i < Frames.Count; i++)
            resources.Add(make_texture(Frames[i], textureIndex++, pageIndex++));

        bool spriteAdded = false;
        bool groupAdded = false;
        try
        {
            Data.Sprites.Add(clone);
            spriteAdded = true;
            if (group?.Sprites != null)
            {
                group.Sprites.Add(new()
                {
                    Resource = clone
                });
                groupAdded = true;
            }

            foreach (var resource in resources)
            {
                Data.EmbeddedTextures.Add(resource.page);
                Data.TexturePageItems.Add(resource.item);
                group?.TexturePages?.Add(new()
                {
                    Resource = resource.page
                });
                clone.Textures.Add(new UndertaleSprite.TextureEntry { Texture = resource.item });
            }

            if (newMasks != null)
                clone.CollisionMasks = new System.Collections.ObjectModel.ObservableCollection<UndertaleSprite.MaskEntry>(newMasks);

            Sprite = clone;
            for (int i = 0; i < Frames.Count; i++)
            {
                Frames[i].Source = clone.Textures[i];
                Frames[i].OriginalRgba = (byte[])Frames[i].Rgba.Clone();
            }
            originalOriginX = OriginX;
            originalOriginY = OriginY;
            undo.Clear();
            redo.Clear();
            return clone;
        }
        catch
        {
            if (groupAdded && group?.Sprites != null)
            {
                for (int i = group.Sprites.Count - 1; i >= 0; i--)
                    if (ReferenceEquals(group.Sprites[i].Resource, clone))
                        group.Sprites.RemoveAt(i);
            }
            foreach (var resource in resources)
            {
                Data.TexturePageItems.Remove(resource.item);
                Data.EmbeddedTextures.Remove(resource.page);
                if (group?.TexturePages != null)
                {
                    for (int i = group.TexturePages.Count - 1; i >= 0; i--)
                        if (ReferenceEquals(group.TexturePages[i].Resource, resource.page))
                            group.TexturePages.RemoveAt(i);
                }
            }
            if (spriteAdded)
                Data.Sprites.Remove(clone);
            throw;
        }
    }

    internal void apply(bool generateMask = false)
    {
        if (!HasChanges && !generateMask)
            return;
        if (Sprite.Textures.Count != Frames.Count)
            throw new InvalidOperationException("Frame count changed outside this editor. Reopen the sprite before applying edits.");
        for (int i = 0; i < Frames.Count; i++)
            if (!ReferenceEquals(Sprite.Textures[i], Frames[i].Source))
                throw new InvalidOperationException("Sprite textures changed outside this editor. Reopen the sprite before applying edits.");

        var images = new List<(int index, UndertaleEmbeddedTexture page, UndertaleTexturePageItem item)>();
        int textureIndex = Data.EmbeddedTextures.Count;
        int pageIndex = Data.TexturePageItems.Count;
        for (int i = 0; i < Frames.Count; i++)
        {
            if (!Frames[i].Changed)
                continue;
            var (texturePage, item) = make_texture(Frames[i], textureIndex++, pageIndex++);
            images.Add((i, texturePage, item));
        }

        var newMasks = generateMask ? generate_masks(Sprite) : null;
        var originalMasks = Sprite.CollisionMasks;

        var newGroup = Data.TextureGroupInfo?.FirstOrDefault(g =>
            (g.Sprites?.Any(x => ReferenceEquals(x.Resource, Sprite)) ?? false) ||
            (g.SpineSprites?.Any(x => ReferenceEquals(x.Resource, Sprite)) ?? false));
        int oldX = Sprite.OriginXWrapper, oldY = Sprite.OriginYWrapper;
        var updated = new List<(int index, UndertaleSprite.TextureEntry original)>();
        try
        {
            foreach (var change in images)
            {
                Data.EmbeddedTextures.Add(change.page);
                Data.TexturePageItems.Add(change.item);
                newGroup?.TexturePages?.Add(new()
                {
                    Resource = change.page
                });
                updated.Add((change.index, Sprite.Textures[change.index]));
                Sprite.Textures[change.index] = new UndertaleSprite.TextureEntry { Texture = change.item };
            }
            if (OriginChanged)
            {
                Sprite.OriginXWrapper = OriginX;
                Sprite.OriginYWrapper = OriginY;
            }
            if (newMasks != null)
                Sprite.CollisionMasks = new System.Collections.ObjectModel.ObservableCollection<UndertaleSprite.MaskEntry>(newMasks);
        }
        catch
        {
            Sprite.CollisionMasks = originalMasks;
            Sprite.OriginXWrapper = oldX;
            Sprite.OriginYWrapper = oldY;
            foreach (var change in updated)
                Sprite.Textures[change.index] = change.original;
            foreach (var change in images)
            {
                Data.TexturePageItems.Remove(change.item);
                Data.EmbeddedTextures.Remove(change.page);
                if (newGroup?.TexturePages != null)
                {
                    for (int i = newGroup.TexturePages.Count - 1; i >= 0; i--)
                        if (ReferenceEquals(newGroup.TexturePages[i].Resource, change.page))
                            newGroup.TexturePages.RemoveAt(i);
                }
            }
            throw;
        }
        foreach (var frame in Frames)
        {
            frame.OriginalRgba = (byte[])frame.Rgba.Clone();
        }
        foreach (var change in images)
            Frames[change.index].Source = Sprite.Textures[change.index];
        originalOriginX = OriginX;
        originalOriginY = OriginY;
        undo.Clear();
        redo.Clear();
    }
}
