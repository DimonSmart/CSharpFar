namespace CSharpFar.Ui;

/// <summary>Horizontal caret-follow policy in terminal cells.</summary>
public static class HorizontalTextViewport
{
    public static int CalculateOffset(int cursorCell, int previousOffset, int textWidth, int viewportWidth)
    {
        if (viewportWidth <= 0)
            return 0;

        int extent = Math.Max(cursorCell, textWidth);
        int maximum = Math.Max(0, extent - viewportWidth + 1);
        int offset = Math.Clamp(previousOffset, 0, maximum);
        int margin = viewportWidth / 5;
        int right = viewportWidth - 1 - margin;

        if (cursorCell - offset < margin)
            offset = cursorCell - margin;
        else if (cursorCell - offset > right)
            offset = cursorCell - right;

        return Math.Clamp(offset, 0, maximum);
    }

    /// <summary>Align an offset to a whole scalar, omitting a partially visible wide glyph.</summary>
    public static int AlignOffset(string displayText, int offset)
    {
        int index = ConsoleTextMetrics.Utf16IndexFromCellOffset(displayText, offset);
        int cell = ConsoleTextMetrics.CellOffsetFromUtf16Index(displayText, index);
        if (cell < offset && index < displayText.Length)
        {
            System.Text.Rune.DecodeFromUtf16(displayText.AsSpan(index), out var rune, out _);
            cell += ConsoleTextMetrics.GetCellWidth(rune);
        }

        return cell;
    }
}
