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
    [InlineData("\x1b[38m")]
    [InlineData("\x1b[38;2;999;0;0m")]
    [InlineData("x\u200dy")]
    public void UnsupportedContentIsRejected(string content)
    {
        Assert.Throws<NotSupportedException>(() => KittyTextSnapshot.Parse(content + "\r\n" + Cursor, 8, 2));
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
