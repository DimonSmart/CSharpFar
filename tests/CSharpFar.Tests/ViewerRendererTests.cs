using System.Text;
using CSharpFar.App.Viewer;
using CSharpFar.Console.Models;
using CSharpFar.Testing;

namespace CSharpFar.Tests;

public sealed class ViewerRendererTests
{
    [Fact]
    public async Task Draw_PreparedTextUsesVisibleLinkBoundsAndCommittedSearchMatch()
    {
        var reader = new MemoryFileByteReader(Encoding.UTF8.GetBytes("ABCDE\n"));
        var cache = new BlockCache(reader);
        var scanner = await LineScanner.CreateAsync(cache, reader);
        var state = new LargeFileViewerState(cache, scanner)
        {
            HorizontalOffset = 1,
            SearchMatch = new ViewerSearchMatch(0, 0, 2, 1, 2, 1, "C", false),
        };
        var line = new ScannedLine(0, reader.Length, "ABCDE");
        var presented = PresentedLine.Raw(line) with
        {
            LinkSpans = [new PresentedLinkSpan(1, 3, "target.md")],
            StyleSpans = [new PresentedStyleSpan(1, 3, ViewerTextStyle.Link)],
        };
        var key = new ViewerRenderKey(
            "source.md", scanner, cache, 0, 0, 1, state.ViewMode, false, true,
            state.PresentationMode, state.SearchMatch, 2, 80, reader.Length);
        var prepared = new ViewerPreparedTextContent(key, new ScannedLines([line], reader.Length), [presented]);
        var renderer = new ViewerRenderer(CSharpFarPaletteRegistry.Default);
        var driver = new FakeConsoleDriver(80, 4);
        LargeFileRenderView? view = null;
        var host = UiTestHost.Create(driver, context =>
            view = renderer.Draw(context.Canvas, key.SourcePath, key.Length, state, 2, context.Size, prepared, " Loading..."));

        host.Composition.Render();

        Assert.NotNull(view);
        Assert.Equal(reader.Length, view.NextOffset);
        Assert.Equal(line, Assert.Single(view.Lines));
        var hit = Assert.Single(view.LinkHits);
        Assert.Equal(new Rect(0, 1, 3, 1), hit.Bounds);
        Assert.Equal("target.md", hit.Target);
        Assert.StartsWith("BCDE", driver.GetRegionText(new Rect(0, 1, 80, 1)));
        Assert.Equal(CSharpFarPaletteRegistry.Default.MarkdownLinkFg, driver.GetCell(0, 1).Foreground);
        Assert.Equal(CSharpFarPaletteStyles.InputHighlight(CSharpFarPaletteRegistry.Default).Background, driver.GetCell(1, 1).Background);
        Assert.Equal(1, state.HorizontalOffset);
    }

    [Fact]
    public async Task Draw_NoPreparedContentClearsRowsAndReturnsNoStaleHits()
    {
        var reader = new MemoryFileByteReader(Encoding.UTF8.GetBytes("ABCDE\n"));
        var cache = new BlockCache(reader);
        var scanner = await LineScanner.CreateAsync(cache, reader);
        var state = new LargeFileViewerState(cache, scanner);
        var line = new ScannedLine(0, reader.Length, "ABCDE");
        var key = new ViewerRenderKey(
            "source.md", scanner, cache, 0, 0, 0, state.ViewMode, false, true,
            state.PresentationMode, null, 2, 80, reader.Length);
        ViewerPreparedContent? prepared = new ViewerPreparedTextContent(
            key, new ScannedLines([line], reader.Length),
            [PresentedLine.Raw(line) with { LinkSpans = [new PresentedLinkSpan(0, 5, "target.md")] }]);
        var renderer = new ViewerRenderer(CSharpFarPaletteRegistry.Default);
        var driver = new FakeConsoleDriver(80, 4);
        LargeFileRenderView? view = null;
        var host = UiTestHost.Create(driver, context =>
            view = renderer.Draw(context.Canvas, key.SourcePath, key.Length, state, 2, context.Size, prepared, " Read error: offline"));

        host.Composition.Render();
        Assert.NotNull(view);
        Assert.Single(view.LinkHits);

        prepared = null;
        host.Composition.Render();

        Assert.NotNull(view);
        Assert.Empty(view.LinkHits);
        Assert.Empty(view.Lines);
        Assert.Equal(state.TopByteOffset, view.NextOffset);
        Assert.Contains("Read error: offline", driver.GetRegionText(new Rect(0, 1, 80, 1)));
        Assert.DoesNotContain("ABCDE", driver.GetRegionText(new Rect(0, 1, 80, 2)));
    }
}
