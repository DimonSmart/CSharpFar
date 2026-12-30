using System.Text;
using CSharpFar.Ui;

namespace CSharpFar.App.Viewer;

internal sealed class ViewerTextLayout
{
    // This bounds normal rendering materialization only. Physical line boundaries
    // and pathological wrapped-line navigation use chunked scanning beyond it.
    internal const int MaxWrappedLineCaptureBytes = 4 * 1024 * 1024;

    internal static string SanitizeTextForConsole(string line)
    {
        line = line.Replace("\t", "    ");
        Span<char> chars = line.Length <= 1024 ? stackalloc char[line.Length] : new char[line.Length];
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            chars[i] = char.IsControl(ch) ? ' ' : ch;
        }

        return new string(chars);
    }

    private readonly string _source;
    private readonly int[] _sourceCellOffsets;

    public ViewerTextLayout(string source)
    {
        _source = source;
        _sourceCellOffsets = new int[source.Length + 1];
        var display = new StringBuilder(source.Length);
        int sourceIndex = 0;
        int cellOffset = 0;

        while (sourceIndex < source.Length)
        {
            Rune rune = Rune.GetRuneAt(source, sourceIndex);
            int length = rune.Utf16SequenceLength;
            for (int i = 0; i < length; i++)
                _sourceCellOffsets[sourceIndex + i] = cellOffset;

            string rendered = rune.Value == '\t'
                ? "    "
                : Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.Control
                    ? " "
                    : rune.ToString();
            display.Append(rendered);
            cellOffset += ConsoleTextMetrics.GetCellWidth(rendered);
            sourceIndex += length;
            _sourceCellOffsets[sourceIndex] = cellOffset;
        }

        DisplayText = display.ToString();
        CellWidth = cellOffset;
    }

    public string DisplayText { get; }
    public int CellWidth { get; }

    public int CellOffsetFromSourceIndex(int sourceIndex) =>
        _sourceCellOffsets[Math.Clamp(sourceIndex, 0, _source.Length)];

    public string Slice(int scrollLeft, int width)
    {
        if (width <= 0)
            return string.Empty;

        scrollLeft = Math.Max(0, scrollLeft);
        var result = new StringBuilder(width);
        int displayOffset = 0;
        int written = 0;
        foreach (Rune rune in DisplayText.EnumerateRunes())
        {
            int runeWidth = ConsoleTextMetrics.GetCellWidth(rune);
            int runeEnd = displayOffset + runeWidth;
            if (runeWidth == 0)
            {
                if (displayOffset >= scrollLeft && written > 0)
                    result.Append(rune.ToString());
                continue;
            }

            if (runeEnd <= scrollLeft)
            {
                displayOffset = runeEnd;
                continue;
            }

            if (displayOffset < scrollLeft)
            {
                int hiddenPart = runeEnd - scrollLeft;
                if (hiddenPart > width)
                    break;

                result.Append(' ', hiddenPart);
                written += hiddenPart;
                displayOffset = runeEnd;
                continue;
            }

            if (written + runeWidth > width)
                break;

            result.Append(rune.ToString());
            written += runeWidth;
            displayOffset = runeEnd;
        }

        return ConsoleTextMetrics.FitToCells(result.ToString(), width);
    }

    public int SourceIndexAtCellBoundary(int sourceStartIndex, int width)
    {
        int start = Math.Clamp(sourceStartIndex, 0, _source.Length);
        int startCells = CellOffsetFromSourceIndex(start);
        int index = start;
        while (index < _source.Length)
        {
            Rune rune = Rune.GetRuneAt(_source, index);
            int end = index + rune.Utf16SequenceLength;
            if (CellOffsetFromSourceIndex(end) - startCells > width)
                break;

            index = end;
        }

        return index;
    }

    public int LastWhitespaceBoundary(int sourceStartIndex, int sourceEndIndex)
    {
        int boundary = sourceStartIndex;
        for (int index = sourceStartIndex; index < sourceEndIndex;)
        {
            Rune rune = Rune.GetRuneAt(_source, index);
            index += rune.Utf16SequenceLength;
            if (Rune.IsWhiteSpace(rune))
                boundary = index;
        }

        return boundary;
    }

    internal static WrappedLineLayout CreateWrappedLineLayout(
        PresentedLine presented,
        bool wordWrap,
        int width)
    {
        WrappedTextSegment[] segments = presented.PreserveLineLayout
            ? [new WrappedTextSegment(0, presented.Text)]
            : SplitWrappedLine(presented.Text, Math.Max(1, width), wordWrap).ToArray();
        return new WrappedLineLayout(presented, segments);
    }

    private static IEnumerable<WrappedTextSegment> SplitWrappedLine(string line, int width, bool wordWrap)
    {
        if (line.Length == 0)
        {
            yield return new WrappedTextSegment(0, string.Empty);
            yield break;
        }

        var layout = new ViewerTextLayout(line);
        int index = 0;
        while (index < line.Length)
        {
            int end = layout.SourceIndexAtCellBoundary(index, width);
            if (end <= index)
                end = index + Rune.GetRuneAt(line, index).Utf16SequenceLength;

            if (wordWrap && end < line.Length)
            {
                int breakAt = layout.LastWhitespaceBoundary(index, end);
                if (breakAt > index)
                    end = breakAt;
            }

            yield return new WrappedTextSegment(index, line[index..end]);
            index = end;
        }
    }

    internal static PresentedLine ResolvePresentationForSearch(
        PresentedLine presented,
        ViewerSearchMatch? match)
    {
        if (match is not { IsHex: false } || match.LineStartOffset != presented.Source.StartOffset)
            return presented;

        return presented.TryMapSourceRange(match.CharacterIndex, match.CharacterLength, out _, out _)
            ? presented
            : PresentedLine.Raw(presented.Source) with
            {
                PreserveLineLayout = presented.PreserveLineLayout,
            };
    }

    internal static bool RequiresStreamingWrappedLayout(ScannedLine line) =>
        line.NextOffset - line.StartOffset > MaxWrappedLineCaptureBytes;
}
