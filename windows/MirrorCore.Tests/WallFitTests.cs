using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class WallFitTests
{
    [Fact]
    public void FourPhonesInAWideWindowGoSideBySide()
    {
        var fit = WallFit.Best(4, 828, 440);
        Assert.Equal(4, fit.Columns);
        Assert.Equal(440 - 52, fit.PictureHeight, 2);
    }

    [Fact]
    public void FourPhonesInATallWindowUseTwoRows() => Assert.Equal(2, WallFit.Best(4, 500, 1400).Columns);

    [Fact]
    public void OnePhoneFillsTheHeight()
    {
        var fit = WallFit.Best(1, 1000, 600);
        Assert.Equal(1, fit.Columns);
        Assert.Equal(548, fit.PictureHeight, 2);
    }

    [Fact]
    public void ManyPhonesInASmallWindowStopShrinking() => Assert.Equal(160, WallFit.Best(8, 300, 300).PictureHeight);

    [Fact]
    public void NothingToPlace()
    {
        Assert.Equal(1, WallFit.Best(0, 800, 600).Columns);
        Assert.Equal(1, WallFit.Best(3, 0, 600).Columns);
    }
}
