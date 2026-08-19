using Faerie.Terminal.Avalonia;
using Xunit;

namespace Faerie.Tests;

public sealed class WindowCellSnapTests
{
    [Fact]
    public void Snap_WithoutArtBand_UsesWholeClient()
    {
        (double w, double h) = WindowCellSnap.Snap(960, 600, 8, 16, 480, 300);
        Assert.Equal(0, w % 8);
        Assert.Equal(0, h % 16);
        Assert.True(w >= 480);
        Assert.True(h >= 300);
    }

    [Fact]
    public void Snap_WithArtBand_KeepsTerminalHeightOnTheCellGrid()
    {
        const double art = 280;
        (double w, double h) = WindowCellSnap.Snap(960, 600 + art, 8, 16, 480, 300 + art, art);
        Assert.Equal(0, w % 8);
        Assert.Equal(0, (h - art) % 16);
        Assert.True(h > art);
    }
}
