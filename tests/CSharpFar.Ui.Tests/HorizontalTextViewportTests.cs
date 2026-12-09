using CSharpFar.Ui;

namespace CSharpFar.Ui.Tests;

public sealed class HorizontalTextViewportTests
{
    [Fact]
    public void MovingLeftFromEnd_KeepsTextStillUntilLeftMarginThenScrolls()
    {
        int offset = HorizontalTextViewport.CalculateOffset(40, 0, 40, 20);
        Assert.Equal(21, offset);
        for (int cursor = 39; cursor >= 25; cursor--)
            Assert.Equal(21, HorizontalTextViewport.CalculateOffset(cursor, offset, 40, 20));

        offset = HorizontalTextViewport.CalculateOffset(24, offset, 40, 20);
        Assert.Equal(20, offset);
        for (int cursor = 23; cursor >= 4; cursor--)
            offset = HorizontalTextViewport.CalculateOffset(cursor, offset, 40, 20);
        Assert.Equal(0, offset);
        Assert.Equal(0, HorizontalTextViewport.CalculateOffset(0, offset, 40, 20));
    }

    [Fact]
    public void MovingRightFromHome_IsSymmetric()
    {
        int offset = 0;
        for (int cursor = 0; cursor <= 15; cursor++)
            Assert.Equal(0, HorizontalTextViewport.CalculateOffset(cursor, offset, 40, 20));
        offset = HorizontalTextViewport.CalculateOffset(16, offset, 40, 20);
        Assert.Equal(1, offset);
        for (int cursor = 17; cursor <= 40; cursor++)
            offset = HorizontalTextViewport.CalculateOffset(cursor, offset, 40, 20);
        Assert.Equal(21, offset);
    }

    [Theory]
    [InlineData(0, 0, 0, 1, 0)]
    [InlineData(2, 20, 3, 10, 0)]
    [InlineData(40, 21, 40, 30, 11)]
    [InlineData(40, 21, 40, 1, 40)]
    public void ResizeAndShortText_ClampOffset(int cursor, int offset, int length, int width, int expected)
    {
        Assert.Equal(expected, HorizontalTextViewport.CalculateOffset(cursor, offset, length, width));
    }

    [Fact]
    public void WideGlyphAtLeftEdge_IsNotSplit()
    {
        Assert.Equal(3, HorizontalTextViewport.AlignOffset("a界b", 2));
        Assert.Equal(1, HorizontalTextViewport.AlignOffset("a界b", 1));
    }
}
