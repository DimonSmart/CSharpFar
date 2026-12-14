using CSharpFar.Console.Ansi;

namespace CSharpFar.Console.Ansi.Tests;

public sealed class KittyCaptureTests
{
    private const string Cursor = "\x1b[?25h\x1b[1;1H\x1b[1 q";

    [Fact]
    public void RemoteResponseRequiresSuccessfulFramedText()
    {
        Assert.Equal("hello", KittyRemoteClient.DecodeResponse("\x1bP@kitty-cmd{\"ok\":true,\"data\":\"hello\"}\x1b\\", true));
        Assert.Throws<IOException>(() => KittyRemoteClient.DecodeResponse("\x1bP@kitty-cmd{\"ok\":false,\"error\":\"secret\"}\x1b\\", true));
        Assert.Throws<IOException>(() => KittyRemoteClient.DecodeResponse("\x1bP@kitty-cmd{\"ok\":true}\x1b\\", true));
        Assert.Throws<IOException>(() => KittyRemoteClient.DecodeResponse("{}", true));
    }

    [Fact]
    public void MatchedWindowMetadataRequiresExactlyTheRequestedIdentity()
    {
        const string json = """[{"tabs":[{"windows":[{"id":7,"created_at":42.5,"columns":80,"lines":24,"in_alternate_screen":false}]}]}]""";
        Assert.Equal(new KittyWindowIdentity(7, "42.5", 80, 24, false), KittyRemoteClient.DecodeWindowIdentity(json, 7));
        Assert.Throws<IOException>(() => KittyRemoteClient.DecodeWindowIdentity(json, 8));
        Assert.Throws<IOException>(() => KittyRemoteClient.DecodeWindowIdentity("[]", 7));
    }

    [Theory]
    [InlineData(0, false, false, false, true)]
    [InlineData(1, false, false, false, false)]
    [InlineData(0, true, false, false, false)]
    [InlineData(0, false, true, false, false)]
    [InlineData(0, false, false, true, false)]
    public void ViewportHelperFailsClosed(int scrolled, bool pixels, bool animation, bool alternate, bool expected)
    {
        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            protocol = 1, id = 7, created_at = 42, columns = 80, lines = 24,
            in_alternate_screen = alternate, scrolled_by = scrolled, pixel_scroll = pixels,
            scroll_animation = animation, screen = expected ? "fixture" : null
        });
        var result = KittyRemoteClient.DecodeViewportState(json, 7, capture: true);
        Assert.Equal(expected, result.IsAtBottom);
        Assert.Throws<IOException>(() => KittyRemoteClient.DecodeViewportState(json, 8, capture: true));
        if (expected)
            Assert.Throws<IOException>(() => KittyRemoteClient.DecodeViewportState(json, 7, capture: false));
    }

    [Fact]
    public void RestoreGuardRejectsConflictingOutputAndChangedIdentity()
    {
        var original = KittyTextSnapshot.Parse("original\r\n" + Cursor, 8, 2);
        var painted = KittyTextSnapshot.Parse("popup   \r\n" + Cursor, 8, 2);
        var conflicting = KittyTextSnapshot.Parse("changed \r\n" + Cursor, 8, 2);
        var window = new KittyWindowIdentity(7, "42.5", 8, 2, false);
        var lease = KittyOverlayLease.TryCreate(window, 10, true, original, new KittyRegion(0, 0, 8, 1));
        Assert.NotNull(lease);
        Assert.True(lease!.TryCommit(window, 10, true, painted));
        Assert.False(lease.TryBuildRestore(window, 11, true, painted, out _));
        Assert.False(lease.TryBuildRestore(window with { AlternateScreen = true }, 10, true, painted, out _));
        Assert.False(lease.TryBuildRestore(window, 10, false, painted, out _));
        Assert.False(lease.TryBuildRestore(window, 10, true, conflicting, out _));
        Assert.True(lease.TryBuildRestore(window, 10, true, painted, out string? restore));
        Assert.NotNull(restore);
        Assert.Contains("original", restore);
    }

    [Fact]
    public async Task DisabledCapabilityNeverConnects()
    {
        var probe = await KittyRemoteClient.ProbeAsync(false, true, "1", "unix:/nonexistent", 80, 24);
        Assert.Equal(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()
            ? KittyCaptureStatus.Disabled : KittyCaptureStatus.NotApplicable, probe.Status);
        Assert.Null(probe.Client);
    }

    [Fact]
    public void WideCellBoundaryExpandsAndRestoreRetainsRgbAndCombiningText()
    {
        var snapshot = KittyTextSnapshot.Parse("\x1b[38;2;12;34;56mA界e\u0301\x1b[0m\r\n" + Cursor, 8, 2);
        var region = snapshot.Expand(new KittyRegion(2, 0, 2, 1));
        Assert.Equal(new KittyRegion(1, 0, 3, 1), region);
        string restore = snapshot.Restore(region);
        Assert.Contains("38:2:12:34:56", restore);
        Assert.Contains("界e\u0301", restore);
        Assert.EndsWith(Cursor, restore);
    }

    [Fact]
    public void ImplicitBlanksAndExplicitSpacesAreDifferent()
    {
        var implicitBlank = KittyTextSnapshot.Parse("A\r\n" + Cursor, 8, 2);
        var explicitSpace = KittyTextSnapshot.Parse("A \r\n" + Cursor, 8, 2);
        Assert.Equal(1, implicitBlank.Difference(explicitSpace, null));
        Assert.Contains("\x1b[1X", implicitBlank.Restore(new KittyRegion(1, 0, 1, 1)));
    }

    [Fact]
    public void HyperlinkIsEncodedFromParsedState()
    {
        var snapshot = KittyTextSnapshot.Parse("\x1b]8;;https://example.test\x1b\\A\x1b]8;;\x1b\\\r\n" + Cursor, 8, 2);
        Assert.Contains("\x1b]8;;https://example.test\x1b\\A", snapshot.Restore(new KittyRegion(0, 0, 1, 1)));
    }

    [Theory]
    [InlineData("\x1b[2J")]
    [InlineData("\x1b]52;c;Zm9v\a")]
    [InlineData("tab\tcharacter")]
    [InlineData("\x1b[38m")]
    [InlineData("\x1b[38;2;999;0;0m")]
    [InlineData("x\u200dy")]
    public void UnsupportedContentIsRejected(string content)
    {
        Assert.Throws<NotSupportedException>(() => KittyTextSnapshot.Parse(content + "\r\n" + Cursor, 8, 2));
    }

    [Fact]
    public void AlternateVisualFrameDisplaysWrappedRowsWithoutCapturedCursorOrHyperlinks()
    {
        const string capturedCursor = "\x1b[?25l\x1b[2;8H\x1b[1 q";
        var snapshot = KittyTextSnapshot.Parse(
            "\x1b[38;2;12;34;56m12345678\r\x1b]8;;https://example.test\x1b\\界e\u0301\x1b]8;;\x1b\\\r\n" +
            capturedCursor, 8, 2);
        var frame = snapshot.BuildAlternateVisualFrame();
        Assert.Contains("38:2:12:34:56", frame);
        Assert.Contains("12345678", frame);
        Assert.Contains("\x1b[2;1H", frame);
        Assert.Contains("界e\u0301", frame);
        Assert.DoesNotContain("https://", frame);
        Assert.DoesNotContain(capturedCursor, frame);
        Assert.DoesNotContain("\x1b[?1049", frame);
    }

    [Fact]
    public void AlternateCellComparisonAllowsDroppedLinksAndBlankEncodingButRequiresTextAndStyle()
    {
        var captured = KittyTextSnapshot.Parse(
            "\x1b]8;;https://example.test\x1b\\A\x1b]8;;\x1b\\\r\n" + Cursor, 4, 2);
        var displayed = KittyTextSnapshot.Parse("A   \r\n" + Cursor, 4, 2);
        var changedText = KittyTextSnapshot.Parse("B   \r\n" + Cursor, 4, 2);
        var changedStyle = KittyTextSnapshot.Parse("\x1b[31mA\x1b[0m   \r\n" + Cursor, 4, 2);

        Assert.True(captured.SameVisualCells(displayed));
        Assert.False(captured.SameVisualCells(changedText));
        Assert.False(captured.SameVisualCells(changedStyle));
    }

    [Fact]
    public void WrappedRowAndRightEdgeCursorAreRejectedForRestore()
    {
        var wrapped = KittyTextSnapshot.Parse("12345678\rabc\r\n" + Cursor, 8, 2);
        Assert.Throws<NotSupportedException>(() => wrapped.Restore(new KittyRegion(1, 0, 2, 1)));
        var pendingWrap = KittyTextSnapshot.Parse("abc\r\n\x1b[?25h\x1b[1;8H\x1b[1 q", 8, 2);
        Assert.Throws<NotSupportedException>(() => pendingWrap.Restore(new KittyRegion(1, 0, 2, 1)));
    }
}
