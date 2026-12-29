using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class TileAnimationDocument
{
    private const int MaxEntries = 4000000;
    private const int MaxFrames = 1024;
    private readonly uint[] original;
    private readonly int originalFrameCount;
    private readonly long originalFrameLength;
    private uint[] frames;

    internal int TileCount { get; }
    internal int FrameCount { get; private set; }
    internal long FrameLength { get; private set; }
    internal bool Changed => FrameCount != originalFrameCount || FrameLength != originalFrameLength || !frames.SequenceEqual(original);

    private TileAnimationDocument(int tileCount, int frameCount, long frameLength, uint[] ids)
    {
        TileCount = tileCount;
        FrameCount = originalFrameCount = frameCount;
        FrameLength = originalFrameLength = frameLength;
        original = ids;
        frames = (uint[])ids.Clone();
    }

    internal static bool IsSupported(uint tiles, uint count, int length) =>
        tiles > 0 && count > 0 && count <= MaxFrames && tiles <= MaxEntries &&
        (long)tiles * count == length && length <= MaxEntries;

    internal static TileAnimationDocument create_anim(uint tiles, uint count, long frameLength, IEnumerable<uint> ids)
    {
        if (ids == null || tiles == 0 || tiles > MaxEntries || count == 0 || count > MaxFrames ||
            (long)tiles * count > MaxEntries)
            return null;
        uint[] values = ids.ToArray();
        return IsSupported(tiles, count, values.Length)
            ? new TileAnimationDocument((int)tiles, (int)count, frameLength, values)
            : null;
    }

    internal uint Get(int tile, int frame) => frames[checked(tile * FrameCount + frame)];

    internal bool Set(int tile, int frame, uint id)
    {
        if (tile < 0 || tile >= TileCount || frame <= 0 || frame >= FrameCount ||
            id >= TileCount || Get(tile, 0) == 0)
            return false;
        frames[tile * FrameCount + frame] = id;
        return true;
    }

    internal bool Resize(int count)
    {
        if (count <= 0 || count > MaxFrames || (long)TileCount * count > MaxEntries)
            return false;
        if (count == FrameCount)
            return true;
        var replacement = new uint[TileCount * count];
        for (int tile = 0; tile < TileCount; tile++)
            for (int frame = 0; frame < count; frame++)
                replacement[tile * count + frame] = Get(tile, frame % FrameCount);
        frames = replacement;
        FrameCount = count;
        return true;
    }

    internal bool SetFps(double fps)
    {
        if (!double.IsFinite(fps) || fps <= 0)
            return false;
        double duration = Math.Round(1000000.0 / fps);
        if (!double.IsFinite(duration) || duration < 1 || duration >= long.MaxValue)
            return false;
        FrameLength = (long)duration;
        return true;
    }

    internal bool Matches(uint tiles, uint count, long length, IEnumerable<uint> ids) =>
        tiles == TileCount && count == originalFrameCount && length == originalFrameLength &&
        ids != null && original.SequenceEqual(ids);

    internal int FindLogicalTile(uint id)
    {
        for (int tile = 0; tile < TileCount; tile++)
            if (Get(tile, 0) == id)
                return tile;
        return -1;
    }

    internal uint[] ToArray() => (uint[])frames.Clone();
}
