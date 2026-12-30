using System.Globalization;
using System.Text;
using CSharpFar.Ui;

namespace CSharpFar.App.Viewer;

internal sealed class StreamingWrappedLineBuilder
{
    private const int MaxPendingSourceChars = 64 * 1024;

    private readonly int _width;
    private readonly bool _wordWrap;
    private readonly int _captureStartSegment;
    private readonly int _captureSegmentCount;
    private readonly StringBuilder _pendingText = new();
    private readonly List<PendingRune> _pendingRunes = [];
    private readonly List<WrappedTextSegment> _captured = [];
    private int _pendingCellWidth;
    private int _nextSourceIndex;
    private int _segmentCount;

    public StreamingWrappedLineBuilder(
        int width,
        bool wordWrap,
        int captureStartSegment,
        int captureSegmentCount)
    {
        _width = Math.Max(1, width);
        _wordWrap = wordWrap;
        _captureStartSegment = Math.Max(0, captureStartSegment);
        _captureSegmentCount = Math.Max(0, captureSegmentCount);
    }

    public void Append(string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            int cellWidth = GetRenderedCellWidth(rune);
            while (_pendingRunes.Count > 0 &&
                   _pendingCellWidth + cellWidth > _width)
            {
                EmitSegment(moreText: true);
            }

            AddRune(rune, cellWidth);

            if ((_pendingRunes.Count == 1 && cellWidth > _width) ||
                _pendingText.Length >= MaxPendingSourceChars)
            {
                EmitPrefix(_pendingRunes.Count);
            }
        }
    }

    public LongWrappedLineLayout Complete()
    {
        if (_pendingRunes.Count > 0)
            EmitPrefix(_pendingRunes.Count);
        else if (_segmentCount == 0)
            CaptureSegment(0, string.Empty);

        return new LongWrappedLineLayout(_segmentCount, _captured);
    }

    private void EmitSegment(bool moreText)
    {
        int breakCount = _pendingRunes.Count;
        if (moreText && _wordWrap)
        {
            for (int i = _pendingRunes.Count - 1; i >= 0; i--)
            {
                if (_pendingRunes[i].IsWhitespace)
                {
                    breakCount = i + 1;
                    break;
                }
            }
        }

        EmitPrefix(Math.Max(1, breakCount));
    }

    private void EmitPrefix(int runeCount)
    {
        runeCount = Math.Clamp(runeCount, 1, _pendingRunes.Count);
        int charCount = 0;
        int cellWidth = 0;
        for (int i = 0; i < runeCount; i++)
        {
            charCount += _pendingRunes[i].CharLength;
            cellWidth += _pendingRunes[i].CellWidth;
        }

        PendingRune first = _pendingRunes[0];
        string? capturedText = ShouldCaptureCurrentSegment()
            ? _pendingText.ToString(0, charCount)
            : null;

        _pendingText.Remove(0, charCount);
        _pendingRunes.RemoveRange(0, runeCount);
        _pendingCellWidth -= cellWidth;

        CaptureSegment(first.SourceStart, capturedText);
    }

    private bool ShouldCaptureCurrentSegment() =>
        _captureSegmentCount > 0 &&
        _segmentCount >= _captureStartSegment &&
        _segmentCount < _captureStartSegment + _captureSegmentCount;

    private void CaptureSegment(int sourceStart, string? text)
    {
        if (text is not null)
            _captured.Add(new WrappedTextSegment(sourceStart, text));
        _segmentCount++;
    }

    private void AddRune(Rune rune, int cellWidth)
    {
        Span<char> chars = stackalloc char[2];
        int charLength = rune.EncodeToUtf16(chars);
        _pendingText.Append(chars[..charLength]);
        _pendingRunes.Add(new PendingRune(
            _nextSourceIndex,
            charLength,
            cellWidth,
            Rune.IsWhiteSpace(rune)));
        _nextSourceIndex += charLength;
        _pendingCellWidth += cellWidth;
    }

    private static int GetRenderedCellWidth(Rune rune)
    {
        if (rune.Value == '\t')
            return 4;
        if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control)
            return 1;
        return ConsoleTextMetrics.GetCellWidth(rune);
    }

    private readonly record struct PendingRune(
        int SourceStart,
        int CharLength,
        int CellWidth,
        bool IsWhitespace);
}
