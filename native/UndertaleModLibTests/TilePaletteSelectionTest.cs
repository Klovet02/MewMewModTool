using System.Linq;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class TilePaletteSelectionTest
{
    [Fact]
    public void LogicalIdsUseOneIdPerAnimatedTile()
    {
        Assert.Equal(new uint[] { 0, 12, 90 }, TilePaletteSelection.logical_ids(new uint[] { 0, 1, 12, 13, 90, 91 }, 2));
    }

    [Fact]
    public void UsedTilesIgnoreFlagsEmptyTilesAndUnknownIdsAndKeepPaletteOrder()
    {
        uint[][] room = { new uint[] { 0x40000009, 0, 99, 0x10000004, 9 }, new uint[] { 4 } };
        Assert.Equal(new uint[] { 4, 9 }, TilePaletteSelection.used(new uint[] { 0, 4, 2, 9 }, room));
        Assert.Equal(0x40000009u, room[0][0]);
    }

    [Fact]
    public void NearbyUsesLogicalPositionsAndClampsAtEnds()
    {
        var ids = Enumerable.Range(0, 80).Select(i => (uint)(i * 2)).ToList();
        Assert.Equal(ids.Skip(16).Take(49), TilePaletteSelection.nearby(ids, 80));
        Assert.Equal(ids.Take(25), TilePaletteSelection.nearby(ids, 999));
        Assert.Equal(ids.Skip(55), TilePaletteSelection.nearby(ids, 0, 0x2000009e));
    }
}
