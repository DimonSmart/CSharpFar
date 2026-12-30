using CSharpFar.Console.Models;

namespace CSharpFar.App.Viewer;

internal sealed record WrappedLineLayout(
    PresentedLine PresentedLine,
    IReadOnlyList<WrappedTextSegment> Segments);

internal sealed record LongWrappedLineLayout(
    int SegmentCount,
    IReadOnlyList<WrappedTextSegment> Segments);

internal sealed record LargeFileRenderView(
    IReadOnlyList<ScannedLine> Lines,
    long NextOffset,
    IReadOnlyList<ViewerLinkHit> LinkHits);

internal sealed record ViewerLinkHit(Rect Bounds, string Target);

internal sealed record WrappedTextSegment(int StartIndex, string Text);

internal abstract record ViewerPreparedContent(ViewerRenderKey Key);

internal sealed record ViewerPreparedTextContent(
    ViewerRenderKey Key,
    ScannedLines Scanned,
    IReadOnlyList<PresentedLine> Presented) : ViewerPreparedContent(Key);

internal sealed record ViewerPreparedWrappedContent(
    ViewerRenderKey Key,
    IReadOnlyList<ScannedLine> Lines,
    IReadOnlyDictionary<long, WrappedLineLayout> Layouts,
    IReadOnlyDictionary<long, LongWrappedLineLayout> StreamingLayouts) : ViewerPreparedContent(Key);

internal sealed record ViewerPreparedHexContent(
    ViewerRenderKey Key,
    IReadOnlyList<ScannedLine> Rows,
    long NextOffset) : ViewerPreparedContent(Key)
{
    internal const int BytesPerRow = 16;
}

internal sealed record ViewerRenderKey(
    string SourcePath,
    LineScanner Scanner,
    BlockCache Cache,
    long TopByteOffset,
    int TopWrappedSegmentIndex,
    int HorizontalOffset,
    LargeFileViewMode ViewMode,
    bool WrapLines,
    bool WordWrap,
    ViewerPresentationMode PresentationMode,
    ViewerSearchMatch? SearchMatch,
    int ContentHeight,
    int Width,
    long Length);
