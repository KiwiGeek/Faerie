using Faerie.Presentation;
using Faerie.Terminal;
using Xunit;

namespace Faerie.Tests;

public sealed class TerminalBufferTests
{
    [Fact]
    public void Wrap_PreservesLeadingSpacesOnALogicalLine()
    {
        TerminalBuffer buffer = new(columns: 40, rows: 25);
        buffer.Write("    |", TextStyle.Default);
        buffer.NewLine();

        GlyphCell[] row = buffer.WrappedRows()[0];
        Assert.Equal("    |", string.Concat(row.Take(5).Select(c => c.Glyph)));
    }

    [Fact]
    public void Wrap_StillDropsTheSpaceAtAWrapBoundary()
    {
        TerminalBuffer buffer = new(columns: 5, rows: 25);
        buffer.Write("hello world", TextStyle.Default);
        buffer.NewLine();

        IReadOnlyList<GlyphCell[]> rows = buffer.WrappedRows();
        string first = string.Concat(rows[0].Select(c => c.Glyph)).TrimEnd();
        string second = string.Concat(rows[1].Select(c => c.Glyph)).TrimEnd();
        Assert.Equal("hello", first);
        Assert.Equal("world", second);
    }

    [Fact]
    public void OverwriteLine_ReplacesCurrentLineWithoutAppending()
    {
        TerminalBuffer buffer = new(columns: 40, rows: 25);

        buffer.Write("first", TextStyle.Default);
        buffer.NewLine();
        buffer.OverwriteLine("!  #  *", TextStyle.Default);
        buffer.OverwriteLine("^  $  !", TextStyle.Default);
        buffer.NewLine();
        buffer.Write("done", TextStyle.Default);

        IReadOnlyList<GlyphCell[]> rows = buffer.WrappedRows();
        string text = string.Concat(rows.SelectMany(r => r.Select(c => c.Glyph)));
        Assert.Contains("first", text);
        Assert.Contains("^  $  !", text);
        Assert.DoesNotContain("!  #  *", text);
        Assert.Contains("done", text);
    }

    [Fact]
    public void WriteImage_OccupiesABlockOfWrappedRows()
    {
        TerminalBuffer buffer = new(columns: 40, rows: 25);
        buffer.Write("above", TextStyle.Default);
        buffer.NewLine();
        buffer.WriteImage("avares://MyGame/Assets/Rooms/clearing.png");
        buffer.Write("below", TextStyle.Default);
        buffer.NewLine();

        int expected = TerminalBuffer.ImageDisplayRows(
            40, TerminalBuffer.DefaultCellAspect, TerminalBuffer.DefaultImageAspect, visibleRows: 25);

        IReadOnlyList<TerminalBuffer.WrappedImage?> images = buffer.WrappedRowImages();
        IReadOnlyList<GlyphCell[]> rows = buffer.WrappedRows();
        Assert.Equal(rows.Count, images.Count);

        int pictured = images.Count(img => img is not null);
        Assert.Equal(expected, pictured);

        TerminalBuffer.WrappedImage first = images.First(img => img is not null)!.Value;
        Assert.Equal(0, first.Slice);
        Assert.Equal(expected, first.SliceCount);
        Assert.Contains("clearing.png", first.Spec, StringComparison.Ordinal);

        string text = string.Concat(rows.SelectMany(r => r.Select(c => c.Glyph)));
        Assert.Contains("above", text);
        Assert.Contains("below", text);
    }

    [Fact]
    public void ImageDisplayRows_UsesFullWidthWhenTheBlockFits()
    {
        // 40 cols × 8×16 cells × 16:9 → 11 rows, under the cap.
        int rows = TerminalBuffer.ImageDisplayRows(40, 8.0 / 16.0, 16.0 / 9.0, visibleRows: 25);
        Assert.Equal(11, rows);
    }

    [Fact]
    public void ImageDisplayRows_CapsAndLeavesRoomForTextOnAWideGrid()
    {
        // 80 cols × 8×16 × 3:2 stills would need 27 rows; cap so LOOK still has a description.
        int rows = TerminalBuffer.ImageDisplayRows(80, 8.0 / 16.0, 3.0 / 2.0, visibleRows: 25);
        Assert.Equal(TerminalBuffer.MaxImageRows, rows);
        Assert.True(rows < 27);
    }

    [Fact]
    public void WriteImage_UsesMeasuredBitmapAspect()
    {
        TerminalBuffer buffer = new(columns: 40, rows: 25);
        buffer.ResolveImageSize = _ => (1536, 1024); // 3:2 still
        buffer.WriteImage("clearing.png");

        int expected = TerminalBuffer.ImageDisplayRows(40, TerminalBuffer.DefaultCellAspect, 1.5, 25);
        Assert.Equal(13, expected);
        Assert.Equal(expected, buffer.WrappedRowImages().Count(img => img is not null));
    }

    [Fact]
    public void FitImage_PillarboxesWhenTheBoxIsTooWide()
    {
        // 3:2 still in a 200×80 box (2.5:1) → height-limited, side gaps.
        TerminalBuffer.FittedRect fit = TerminalBuffer.FitImage(200, 80, 1.5);
        Assert.Equal(80, fit.Height, 3);
        Assert.Equal(120, fit.Width, 3);
        Assert.Equal(40, fit.X, 3);
        Assert.Equal(0, fit.Y, 3);
    }

    [Fact]
    public void FitImage_LetterboxesWhenTheBoxIsTooTall()
    {
        TerminalBuffer.FittedRect fit = TerminalBuffer.FitImage(150, 200, 1.5);
        Assert.Equal(150, fit.Width, 3);
        Assert.Equal(100, fit.Height, 3);
        Assert.Equal(0, fit.X, 3);
        Assert.Equal(50, fit.Y, 3);
    }

    [Fact]
    public void OutputWriter_OverwriteLine_FlattensMarkupOntoOneLine()
    {
        InMemoryTerminal terminal = new();
        OutputWriter writer = new(terminal);

        writer.PrintLine("before");
        writer.OverwriteLine("abc");
        writer.OverwriteLine("xyz");
        writer.NewLine();
        writer.PrintLine("after");

        Assert.Equal("before\nxyz\nafter\n", terminal.Output);
    }
}
