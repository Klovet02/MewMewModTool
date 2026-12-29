using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;

internal sealed class SpriteCollisionMaskDocument
{
    private readonly UndertaleData data;
    private readonly UndertaleSprite sprite;
    private readonly List<byte[]> masks = new();

    internal int Width
    {
        get;
    }
    internal int Height
    {
        get;
    }
    internal int FrameCount
    {
        get;
    }
    internal int Left
    {
        get; private set;
    }
    internal int Top
    {
        get; private set;
    }
    internal int Right
    {
        get; private set;
    }
    internal int Bottom
    {
        get; private set;
    }
    internal uint BoundingMode
    {
        get; set;
    }
    internal UndertaleSprite.SepMaskType MaskType
    {
        get; set;
    }
    internal bool PerFrame => masks.Count > 1;
    internal int MaskCount => masks.Count;
    internal bool UsesBoundingDimensions => data.IsVersionAtLeast(2024, 6);
    internal int StoredWidth => UsesBoundingDimensions ? Right - Left + 1 : Width;
    internal int StoredHeight => UsesBoundingDimensions ? Bottom - Top + 1 : Height;

    internal SpriteCollisionMaskDocument(UndertaleData data, UndertaleSprite sprite)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data));
        this.sprite = sprite ?? throw new ArgumentNullException(nameof(sprite));
        if (sprite.IsSpecialType && sprite.SSpriteType != UndertaleSprite.SpriteType.Normal)
            throw new NotSupportedException("Only normal raster sprites support this collision mask editor.");
        Width = checked((int)sprite.Width);
        Height = checked((int)sprite.Height);
        FrameCount = sprite.Textures?.Count ?? 0;
        if (Width < 1 || Height < 1 || Width > 4096 || Height > 4096 || FrameCount < 1)
            throw new NotSupportedException("A normal sprite with frames and dimensions up to 4096 pixels is required.");
        BoundingMode = sprite.BBoxMode;
        MaskType = sprite.SepMasks;
        Left = sprite.MarginLeft;
        Top = sprite.MarginTop;
        Right = sprite.MarginRight;
        Bottom = sprite.MarginBottom;
        if (!valid_bounds(Left, Top, Right, Bottom))
            throw new InvalidOperationException("The existing collision bounds are invalid.");
        int expectedLength = checked(((StoredWidth + 7) / 8) * StoredHeight);
        if (sprite.CollisionMasks.Count > 1 && sprite.CollisionMasks.Count != FrameCount)
            throw new NotSupportedException("The sprite has a nonstandard number of collision masks.");
        foreach (var mask in sprite.CollisionMasks)
        {
            if (mask?.Data == null || mask.Data.Length != expectedLength)
                throw new InvalidOperationException("The existing collision mask byte dimensions are invalid.");
            masks.Add((byte[])mask.Data.Clone());
        }
        if (masks.Count == 0)
            masks.Add(new byte[expectedLength]);
    }

    internal bool valid_bounds(int left, int top, int right, int bottom)
        => left >= 0 && top >= 0 && right >= left && bottom >= top &&
            right < Width && bottom < Height;

    private bool pixel(byte[] mask, int x, int y, int left, int top, int right, int bottom)
    {
        if (UsesBoundingDimensions)
        {
            if (x < left || x > right || y < top || y > bottom)
                return false;
            x -= left;
            y -= top;
            int stride = (right - left + 8) / 8;
            int index = y * stride + x / 8;
            return (mask[index] & (1 << (7 - (x % 8)))) != 0;
        }
        if (x < 0 || x >= Width || y < 0 || y >= Height)
            return false;
        return (mask[y * ((Width + 7) / 8) + x / 8] & (1 << (7 - (x % 8)))) != 0;
    }

    internal bool get_pixel(int frame, int x, int y)
    {
        if (frame < 0 || frame >= FrameCount)
            return false;
        return pixel(masks[PerFrame ? frame : 0], x, y, Left, Top, Right, Bottom);
    }

    internal bool set_pixel(int frame, int x, int y, bool enabled)
    {
        if (frame < 0 || frame >= FrameCount || x < 0 || y < 0 || x >= Width || y >= Height)
            return false;
        if (UsesBoundingDimensions && (x < Left || x > Right || y < Top || y > Bottom))
            return false;
        int localX = UsesBoundingDimensions ? x - Left : x;
        int localY = UsesBoundingDimensions ? y - Top : y;
        int stride = (StoredWidth + 7) / 8;
        int index = localY * stride + localX / 8;
        byte bit = (byte)(1 << (7 - (localX % 8)));
        var mask = masks[PerFrame ? frame : 0];
        byte old = mask[index];
        mask[index] = enabled ? (byte)(old | bit) : (byte)(old & ~bit);
        return old != mask[index];
    }

    internal void clear(int frame)
    {
        if (frame < 0 || frame >= FrameCount)
            return;
        Array.Clear(masks[PerFrame ? frame : 0]);
    }

    internal void set_per_frame(bool enabled)
    {
        if (enabled && FrameCount > 1 && !PerFrame)
        {
            byte[] first = masks[0];
            for (int i = 1; i < FrameCount; i++)
                masks.Add((byte[])first.Clone());
        }
        else if (!enabled && PerFrame)
            masks.RemoveRange(1, masks.Count - 1);
    }

    internal bool set_bounds(int left, int top, int right, int bottom)
    {
        if (!valid_bounds(left, top, right, bottom))
            return false;
        if (Left == left && Top == top && Right == right && Bottom == bottom)
            return true;
        int oldLeft = Left, oldTop = Top, oldRight = Right, oldBottom = Bottom;
        var previous = masks.Select(mask => (byte[])mask.Clone()).ToList();
        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
        int length = checked(((StoredWidth + 7) / 8) * StoredHeight);
        for (int i = 0; i < masks.Count; i++)
        {
            masks[i] = new byte[length];
            for (int y = top; y <= bottom; y++)
                for (int x = left; x <= right; x++)
                    if (pixel(previous[i], x, y, oldLeft, oldTop, oldRight, oldBottom))
                        set_pixel(i, x, y, true);
        }
        return true;
    }

    internal bool auto_bounds(IReadOnlyList<byte[]> frames)
    {
        if (frames == null || frames.Count == 0)
            return false;
        int left = Width, top = Height, right = -1, bottom = -1;
        foreach (byte[] pixels in frames)
        {
            if (pixels == null || pixels.Length != checked(Width * Height * 4))
                return false;
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    if (pixels[(y * Width + x) * 4 + 3] == 0)
                        continue;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
        }
        if (right < left)
            return set_bounds(0, 0, Width - 1, Height - 1);
        return set_bounds(left, top, right, bottom);
    }

    internal bool generate(int frame, byte[] rgba)
    {
        if (rgba == null || rgba.Length != checked(Width * Height * 4) ||
            frame < 0 || frame >= FrameCount ||
            MaskType == UndertaleSprite.SepMaskType.RotatedRect)
            return false;
        clear(frame);
        if (MaskType == UndertaleSprite.SepMaskType.AxisAlignedRect)
        {
            for (int y = Top; y <= Bottom; y++)
                for (int x = Left; x <= Right; x++)
                    set_pixel(frame, x, y, true);
        }
        else
        {
            for (int y = Top; y <= Bottom; y++)
                for (int x = Left; x <= Right; x++)
                    if (rgba[(y * Width + x) * 4 + 3] != 0)
                        set_pixel(frame, x, y, true);
        }
        return true;
    }

    internal void apply(bool preserveEmpty = false)
    {
        if (!valid_bounds(Left, Top, Right, Bottom))
            throw new InvalidOperationException("Invalid collision bounds.");
        if (masks.Count != 1 && masks.Count != FrameCount)
            throw new InvalidOperationException("Invalid collision mask count.");
        int expectedLength = checked(((StoredWidth + 7) / 8) * StoredHeight);
        if (masks.Any(mask => mask.Length != expectedLength))
            throw new InvalidOperationException("Invalid collision mask dimensions.");
        var entries = new ObservableCollection<UndertaleSprite.MaskEntry>();
        foreach (byte[] mask in masks)
            entries.Add(new UndertaleSprite.MaskEntry((byte[])mask.Clone(), StoredWidth, StoredHeight));
        sprite.MarginLeft = Left;
        sprite.MarginTop = Top;
        sprite.MarginRight = Right;
        sprite.MarginBottom = Bottom;
        sprite.BBoxMode = BoundingMode;
        sprite.SepMasks = MaskType;
        if (!preserveEmpty || sprite.CollisionMasks.Count != 0)
            sprite.CollisionMasks = entries;
    }
}
