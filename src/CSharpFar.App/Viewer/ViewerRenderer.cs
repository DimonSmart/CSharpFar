using CSharpFar.App.Rendering;
using CSharpFar.Console;
using CSharpFar.Console.Models;
using CSharpFar.Ui;

namespace CSharpFar.App.Viewer;

// Paints prepared content only. File I/O, async completion and viewport invalidation
// remain in the viewer coordinator.
internal sealed class ViewerRenderer(CSharpFarPalette palette)
{
    internal static readonly FunctionKeyBarController<ConsoleKeyInfo> FunctionKeysController =
        new(new UiTargetScope("viewer").Child("function-key-bar"));

    private readonly CSharpFarPalette _palette = palette;

    public LargeFileRenderView Draw(
        IUiCanvas canvas,
        string filePath,
        long length,
        LargeFileViewerState state,
        int contentHeight,
        ConsoleSize size,
        ViewerPreparedContent? prepared,
        string placeholder)
    {
        DrawHeader(canvas, filePath, length, state, size);

        LargeFileRenderView view;
        if (prepared is null)
        {
            DrawLoadingContent(canvas, contentHeight, size.Width, placeholder);
            view = new LargeFileRenderView([], state.TopByteOffset, []);
        }
        else
        {
            view = prepared switch
            {
                ViewerPreparedHexContent hex =>
                    DrawBinaryContent(canvas, state, hex, contentHeight, size.Width),
                ViewerPreparedWrappedContent wrapped =>
                    DrawWrappedTextContent(canvas, length, state, wrapped, contentHeight, size.Width),
                ViewerPreparedTextContent text =>
                    DrawUnwrappedTextContent(canvas, state, text, contentHeight, size.Width),
                _ => throw new InvalidOperationException("Unknown prepared viewer content."),
            };
        }

        DrawFooter(canvas, size, state);
        return view;
    }

    private void DrawHeader(
        IUiCanvas canvas,
        string filePath,
        long length,
        LargeFileViewerState state,
        ConsoleSize size)
    {
        string mode = state.IsHexMode ? " HEX" : $" TEXT {state.LineScanner.EncodingDisplayName}";
        string wrap = !state.IsHexMode && state.WrapLines
            ? state.WordWrap ? " WRAP-W" : " WRAP-C"
            : string.Empty;
        string live = state.LiveMode switch
        {
            ViewerLiveMode.Watch => " WATCH",
            ViewerLiveMode.Tail => " TAIL",
            _ => string.Empty,
        };
        string found = state.SearchMatch is not null ? " FIND" : string.Empty;
        string posSection = length == 0
            ? $" 0%{mode}{wrap}{live}{found} "
            : $" {FormatPercent(state.TopByteOffset, length)}%{mode}{wrap}{live}{found} ";

        int nameWidth = Math.Max(0, size.Width - ConsoleTextMetrics.GetCellWidth(posSection));
        string nameSection = FormatHeaderPath(filePath, nameWidth);

        string header = ConsoleTextMetrics.FitToCells(nameSection, nameWidth) + posSection;
        canvas.WriteForced(0, 0, header, CSharpFarPaletteStyles.PathHeaderActive(_palette));
    }

    private static string FormatHeaderPath(string filePath, int width)
    {
        if (width <= 0)
            return string.Empty;

        string text = $" {filePath} ";
        if (ConsoleTextMetrics.GetCellWidth(text) <= width)
            return text;

        return ConsoleTextMetrics.TruncateEndToCells(text, width);
    }

    private void DrawLoadingContent(IUiCanvas canvas, int contentHeight, int width, string placeholder)
    {
        string loading = width <= 0
            ? string.Empty
            : ConsoleTextMetrics.FitToCells(placeholder, width);
        for (int row = 0; row < contentHeight; row++)
        {
            string text = row == 0 ? loading : string.Empty;
            canvas.WriteForced(
                0,
                row + 1,
                text.PadRight(Math.Max(0, width)),
                CSharpFarPaletteStyles.CommandLine(_palette));
        }
    }

    private LargeFileRenderView DrawUnwrappedTextContent(
        IUiCanvas canvas,
        LargeFileViewerState state,
        ViewerPreparedTextContent prepared,
        int contentHeight,
        int width)
    {
        ScannedLines scanned = prepared.Scanned;
        IReadOnlyList<PresentedLine> presented = prepared.Presented;
        var linkHits = new List<ViewerLinkHit>();

        for (int row = 0; row < contentHeight; row++)
        {
            if (row < scanned.Lines.Count)
            {
                var line = ViewerTextLayout.ResolvePresentationForSearch(presented[row], state.SearchMatch);
                WriteTextLine(
                    canvas,
                    line,
                    line.Text,
                    row + 1,
                    state.HorizontalOffset,
                    width,
                    state.SearchMatch,
                    segmentStartIndex: 0,
                    linkHits);
            }
            else
            {
                canvas.WriteForced(0, row + 1, new string(' ', width), CSharpFarPaletteStyles.CommandLine(_palette));
            }
        }

        return new LargeFileRenderView(scanned.Lines, scanned.NextOffset, linkHits);
    }

    private LargeFileRenderView DrawWrappedTextContent(
        IUiCanvas canvas,
        long length,
        LargeFileViewerState state,
        ViewerPreparedWrappedContent prepared,
        int contentHeight,
        int width)
    {
        IReadOnlyList<ScannedLine> candidates = prepared.Lines;
        var lines = new List<ScannedLine>();
        var linkHits = new List<ViewerLinkHit>();
        int row = 0;
        long nextOffset = Math.Clamp(
            state.TopByteOffset,
            state.LineScanner.ContentStartOffset,
            length);
        bool firstPhysicalLine = true;

        for (int lineIndex = 0; lineIndex < candidates.Count && row < contentHeight; lineIndex++)
        {
            ScannedLine line = candidates[lineIndex];
            lines.Add(line);
            nextOffset = line.NextOffset;

            if (ViewerTextLayout.RequiresStreamingWrappedLayout(line))
            {
                if (!prepared.StreamingLayouts.TryGetValue(line.StartOffset, out LongWrappedLineLayout? streamed))
                    throw new InvalidOperationException("Streaming wrapped line layout was not prepared.");

                foreach (WrappedTextSegment segment in streamed.Segments)
                {
                    if (row >= contentHeight)
                        break;
                    WriteRawWrappedTextLine(canvas, segment.Text, row + 1, width);
                    row++;
                }
            }
            else
            {
                if (!prepared.Layouts.TryGetValue(line.StartOffset, out WrappedLineLayout? layout))
                    throw new InvalidOperationException("Wrapped line layout was not prepared.");
                PresentedLine presented = layout.PresentedLine;
                IReadOnlyList<WrappedTextSegment> segments = layout.Segments;
                int firstSegment = firstPhysicalLine
                    ? Math.Clamp(state.TopWrappedSegmentIndex, 0, Math.Max(0, segments.Count - 1))
                    : 0;

                for (int segmentIndex = firstSegment;
                     segmentIndex < segments.Count && row < contentHeight;
                     segmentIndex++)
                {
                    WrappedTextSegment segment = segments[segmentIndex];
                    WriteTextLine(
                        canvas,
                        presented,
                        segment.Text,
                        row + 1,
                        scrollLeft: 0,
                        width,
                        state.SearchMatch,
                        segment.StartIndex,
                        linkHits);
                    row++;
                }
            }

            firstPhysicalLine = false;
        }

        while (row < contentHeight)
        {
            canvas.WriteForced(0, row + 1, new string(' ', width), CSharpFarPaletteStyles.CommandLine(_palette));
            row++;
        }

        return new LargeFileRenderView(lines, nextOffset, linkHits);
    }

    private LargeFileRenderView DrawBinaryContent(
        IUiCanvas canvas,
        LargeFileViewerState state,
        ViewerPreparedHexContent prepared,
        int contentHeight,
        int width)
    {
        for (int row = 0; row < contentHeight; row++)
        {
            ScannedLine preparedRow = prepared.Rows[row];
            var style = IsHexMatchOnRow(state.SearchMatch, preparedRow.StartOffset)
                ? CSharpFarPaletteStyles.InputHighlight(_palette)
                : CSharpFarPaletteStyles.CommandLine(_palette);
            canvas.WriteForced(
                0,
                row + 1,
                FormatLine(preparedRow.Text, state.HorizontalOffset, width),
                style);
        }

        return new LargeFileRenderView(prepared.Rows, prepared.NextOffset, []);
    }

    private static bool IsHexMatchOnRow(ViewerSearchMatch? match, long rowOffset) =>
        match is { IsHex: true } &&
        match.ByteOffset < rowOffset + ViewerPreparedHexContent.BytesPerRow &&
        match.ByteOffset + match.ByteLength > rowOffset;

    private void WriteTextLine(
        IUiCanvas canvas,
        PresentedLine presented,
        string line,
        int y,
        int scrollLeft,
        int width,
        ViewerSearchMatch? match,
        int segmentStartIndex,
        List<ViewerLinkHit> linkHits)
    {
        if (width <= 0)
            return;

        var layout = new ViewerTextLayout(line);
        string visible = layout.Slice(scrollLeft, width);
        canvas.WriteForced(0, y, visible, CSharpFarPaletteStyles.CommandLine(_palette));
        ApplyMarkdownStyles(canvas, presented, line, y, scrollLeft, width, segmentStartIndex, layout);
        CollectLinkHits(presented, line, y, scrollLeft, width, segmentStartIndex, layout, linkHits);
        if (match is not { IsHex: false } ||
            match.LineStartOffset != presented.Source.StartOffset ||
            !presented.TryMapSourceRange(
                match.CharacterIndex,
                match.CharacterLength,
                out int presentedMatchStart,
                out int presentedMatchLength))
        {
            return;
        }

        int segmentEndIndex = segmentStartIndex + line.Length;
        int presentedMatchEnd = presentedMatchStart + presentedMatchLength;
        if (presentedMatchEnd <= segmentStartIndex || presentedMatchStart >= segmentEndIndex)
            return;

        int localMatchStart = Math.Max(presentedMatchStart, segmentStartIndex) - segmentStartIndex;
        int localMatchEnd = Math.Min(presentedMatchEnd, segmentEndIndex) - segmentStartIndex;
        int visibleStart = scrollLeft;
        int visibleEnd = scrollLeft + width;
        int matchStart = layout.CellOffsetFromSourceIndex(localMatchStart);
        int matchEnd = layout.CellOffsetFromSourceIndex(localMatchEnd);
        int highlightStart = Math.Max(visibleStart, matchStart);
        int highlightEnd = Math.Min(visibleEnd, matchEnd);
        if (highlightEnd <= highlightStart)
            return;

        string highlight = layout.Slice(highlightStart, highlightEnd - highlightStart);
        if (ConsoleTextMetrics.GetCellWidth(highlight) > 0)
            canvas.Write(highlightStart - visibleStart, y, highlight, CSharpFarPaletteStyles.InputHighlight(_palette));
    }

    private static void CollectLinkHits(
        PresentedLine presented,
        string line,
        int y,
        int scrollLeft,
        int width,
        int segmentStartIndex,
        ViewerTextLayout layout,
        List<ViewerLinkHit> linkHits)
    {
        if (presented.LinkSpans.Count == 0)
            return;

        int segmentEndIndex = segmentStartIndex + line.Length;
        int visibleStart = scrollLeft;
        int visibleEnd = scrollLeft + width;

        foreach (PresentedLinkSpan span in presented.LinkSpans)
        {
            int spanEnd = span.Start + span.Length;
            if (spanEnd <= segmentStartIndex || span.Start >= segmentEndIndex)
                continue;

            int localStart = Math.Max(span.Start, segmentStartIndex) - segmentStartIndex;
            int localEnd = Math.Min(spanEnd, segmentEndIndex) - segmentStartIndex;
            int linkStartCell = layout.CellOffsetFromSourceIndex(localStart);
            int linkEndCell = layout.CellOffsetFromSourceIndex(localEnd);
            int hitStart = Math.Max(linkStartCell, visibleStart);
            int hitEnd = Math.Min(linkEndCell, visibleEnd);
            if (hitEnd <= hitStart)
                continue;

            linkHits.Add(new ViewerLinkHit(
                new Rect(hitStart - visibleStart, y, hitEnd - hitStart, 1),
                span.Target));
        }
    }

    private void ApplyMarkdownStyles(
        IUiCanvas canvas,
        PresentedLine presented,
        string line,
        int y,
        int scrollLeft,
        int width,
        int segmentStartIndex,
        ViewerTextLayout layout)
    {
        if (presented.StyleSpans.Count == 0)
            return;

        int segmentEndIndex = segmentStartIndex + line.Length;
        int visibleStart = scrollLeft;
        int visibleEnd = scrollLeft + width;

        foreach (PresentedStyleSpan span in presented.StyleSpans)
        {
            int spanEnd = span.Start + span.Length;
            if (spanEnd <= segmentStartIndex || span.Start >= segmentEndIndex)
                continue;

            int localStart = Math.Max(span.Start, segmentStartIndex) - segmentStartIndex;
            int localEnd = Math.Min(spanEnd, segmentEndIndex) - segmentStartIndex;
            int styleStartCell = layout.CellOffsetFromSourceIndex(localStart);
            int styleEndCell = layout.CellOffsetFromSourceIndex(localEnd);
            int drawStart = Math.Max(styleStartCell, visibleStart);
            int drawEnd = Math.Min(styleEndCell, visibleEnd);
            if (drawEnd <= drawStart)
                continue;

            string styled = layout.Slice(drawStart, drawEnd - drawStart);
            if (ConsoleTextMetrics.GetCellWidth(styled) > 0)
                canvas.Write(drawStart - visibleStart, y, styled, ResolveMarkdownStyle(span.Style));
        }
    }

    private CellStyle ResolveMarkdownStyle(ViewerTextStyle style) =>
        style switch
        {
            ViewerTextStyle.Link => CSharpFarPaletteStyles.MarkdownLink(_palette),
            ViewerTextStyle.Bold => CSharpFarPaletteStyles.MarkdownBold(_palette),
            ViewerTextStyle.Italic => CSharpFarPaletteStyles.MarkdownItalic(_palette),
            ViewerTextStyle.InlineCode => CSharpFarPaletteStyles.MarkdownInlineCode(_palette),
            ViewerTextStyle.Heading1 => CSharpFarPaletteStyles.MarkdownHeading1(_palette),
            ViewerTextStyle.Heading2 => CSharpFarPaletteStyles.MarkdownHeading2(_palette),
            ViewerTextStyle.Heading3 => CSharpFarPaletteStyles.MarkdownHeading3(_palette),
            ViewerTextStyle.Heading4 => CSharpFarPaletteStyles.MarkdownHeading4(_palette),
            ViewerTextStyle.Heading5 => CSharpFarPaletteStyles.MarkdownHeading5(_palette),
            ViewerTextStyle.Heading6 => CSharpFarPaletteStyles.MarkdownHeading6(_palette),
            _ => CSharpFarPaletteStyles.CommandLine(_palette),
        };

    private void DrawFooter(IUiCanvas canvas, ConsoleSize size, LargeFileViewerState state)
    {
        FunctionKeysController.Render(
            canvas,
            size.Height - 1,
            size.Width,
            ViewerFunctionKeyBarActions(state));
    }

    internal static FunctionKeyBarAction<ConsoleKeyInfo>[] ViewerFunctionKeyBarActions(LargeFileViewerState state) =>
    [
        ViewerFunctionKeyAction(1, "Help", ConsoleKey.F1),
        ViewerFunctionKeyAction(2, state.WrapLines ? "Unwrap" : "Wrap", ConsoleKey.F2),
        ViewerFunctionKeyAction(3, "Close", ConsoleKey.F3),
        ViewerFunctionKeyAction(4, "Hex", ConsoleKey.F4),
        ViewerFunctionKeyAction(5, state.PresentationMode == ViewerPresentationMode.Auto ? "Raw" : "Auto", ConsoleKey.F5),
        ViewerFunctionKeyAction(6, "Edit", ConsoleKey.F6),
        ViewerFunctionKeyAction(7, "Find", ConsoleKey.F7),
        ViewerFunctionKeyAction(8, "Enc", ConsoleKey.F8),
        ViewerFunctionKeyAction(10, "Close", ConsoleKey.F10),
    ];

    private static FunctionKeyBarAction<ConsoleKeyInfo> ViewerFunctionKeyAction(
        int keyNumber,
        string label,
        ConsoleKey key) =>
        new(keyNumber, label, new ConsoleKeyInfo('\0', key, shift: false, alt: false, control: false));

    private void WriteRawWrappedTextLine(
        IUiCanvas canvas,
        string text,
        int y,
        int width)
    {
        var layout = new ViewerTextLayout(text);
        canvas.WriteForced(
            0,
            y,
            layout.Slice(0, Math.Max(1, width)),
            CSharpFarPaletteStyles.CommandLine(_palette));
    }

    private static string FormatLine(string line, int scrollLeft, int width)
    {
        if (width <= 0)
            return string.Empty;

        line = ViewerTextLayout.SanitizeTextForConsole(line);
        return new ViewerTextLayout(line).Slice(scrollLeft, width);
    }

    private static long FormatPercent(long offset, long length)
    {
        if (length <= 0)
            return 0;

        return Math.Clamp(offset * 100 / length, 0, 100);
    }
}
