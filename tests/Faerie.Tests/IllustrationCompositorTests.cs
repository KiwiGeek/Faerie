using Avalonia;
using Faerie.Terminal.Avalonia;
using Xunit;

namespace Faerie.Tests;

public sealed class IllustrationCompositorTests
{
    [Theory]
    [InlineData(255, 0, 255, 0)]
    [InlineData(230, 10, 220, 0)]
    [InlineData(218, 19, 214, 0)]
    [InlineData(235, 5, 221, 0)]
    public void MagentaAlpha_KeysDustyFuchsia(int r, int g, int b, int expected) =>
        Assert.Equal(expected, IllustrationCompositor.MagentaAlpha(r, g, b));

    [Fact]
    public void MagentaAlpha_KeepsSkinAndNavy()
    {
        Assert.Equal(255, IllustrationCompositor.MagentaAlpha(209, 130, 59));
        Assert.Equal(255, IllustrationCompositor.MagentaAlpha(40, 40, 90));
        Assert.Equal(255, IllustrationCompositor.MagentaAlpha(250, 248, 245));
    }

    [Fact]
    public void MagentaAlpha_KeysMagentaFringe()
    {
        Assert.Equal(0, IllustrationCompositor.MagentaAlpha(242, 127, 235));
    }

    [Fact]
    public void IsSitOverlay_UsesASitTokenInTheFilename()
    {
        Assert.True(IllustrationCompositor.IsSitOverlay("avares://MyGame/Assets/hero-sit-wary.png"));
        Assert.False(IllustrationCompositor.IsSitOverlay("avares://MyGame/Assets/hero-stand-wary.png"));
    }

    [Fact]
    public void SpriteDest_StandingIsTallerThanTheOldSidePortrait()
    {
        var bg = new PixelSize(1600, 900);
        var spr = new PixelSize(1024, 1536);
        Rect dest = IllustrationCompositor.SpriteDest(bg, spr, sit: false);
        Assert.True(dest.Height >= 900, $"stand height {dest.Height} should fill the still");
        Assert.True(dest.Bottom > 900, $"bottom {dest.Bottom} should clip past 900");
        Assert.True(dest.Right > 1600, $"right {dest.Right} should clip past 1600");
    }

    [Fact]
    public void SpriteDest_SittingIsAMidFigureCrop()
    {
        var bg = new PixelSize(1600, 900);
        var spr = new PixelSize(1024, 1536);
        Rect sit = IllustrationCompositor.SpriteDest(bg, spr, sit: true);
        double visible = (900 - sit.Y) / sit.Height;
        Assert.InRange(visible, 0.60, 0.78);
        Assert.True(sit.Bottom > 900);
    }
}
