using System;
using System.Collections.Generic;

namespace UndertaleModTool;

internal sealed class MusicPlaybackHistory
{
    private const int Limit = 100;
    private readonly List<string> tracks = new();
    private int position = -1;

    internal string at(int index) => index >= 0 && index < tracks.Count ? tracks[index] : null;

    internal int find(IEnumerable<string> available, bool forward)
    {
        var paths = new HashSet<string>(available, StringComparer.OrdinalIgnoreCase);
        int step = forward ? 1 : -1;
        for (int index = position + step; index >= 0 && index < tracks.Count; index += step)
        {
            if (paths.Contains(tracks[index]) && !string.Equals(tracks[index], at(position), StringComparison.OrdinalIgnoreCase))
                return index;
        }
        return -1;
    }

    internal void record(string path, int target = -1)
    {
        if (target >= 0 && string.Equals(at(target), path, StringComparison.OrdinalIgnoreCase))
        {
            position = target;
            return;
        }
        if (string.Equals(at(position), path, StringComparison.OrdinalIgnoreCase))
            return;
        tracks.RemoveRange(position + 1, tracks.Count - position - 1);
        tracks.Add(path);
        if (tracks.Count > Limit)
            tracks.RemoveAt(0);
        position = tracks.Count - 1;
    }

    internal void clear()
    {
        tracks.Clear();
        position = -1;
    }
}
