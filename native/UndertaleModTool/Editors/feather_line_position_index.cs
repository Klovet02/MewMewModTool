using System;
using System.Collections.Generic;

internal sealed class FeatherLinePositionIndex
{
    private readonly int[] lineStarts;
    private readonly int sourceLength;

    internal FeatherLinePositionIndex(string source)
    {
        source ??= string.Empty;
        sourceLength = source.Length;
        var starts = new List<int> { 0 };
        for (int i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                starts.Add(i + 1);
        lineStarts = starts.ToArray();
    }

    internal void GetLineColumn(int offset, out int line, out int column)
    {
        offset = Math.Max(0, Math.Min(offset, sourceLength));
        int index = Array.BinarySearch(lineStarts, offset);
        if (index < 0)
            index = ~index - 1;
        line = index + 1;
        column = offset - lineStarts[index] + 1;
    }
}
