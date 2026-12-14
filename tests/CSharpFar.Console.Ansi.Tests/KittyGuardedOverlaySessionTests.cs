using CSharpFar.Console.Ansi;
using CSharpFar.Console.Models;

namespace CSharpFar.Console.Ansi.Tests;

public sealed class KittyGuardedOverlaySessionTests
{
    private const string Cursor = "\x1b[?25h\x1b[3;2H\x1b[1 q";
    private static readonly ConsoleViewport Viewport = new(0, 0, 12, 3);
    private static readonly Rect Popup = new(0, 0, 12, 1);
    private static readonly Rect Prompt = new(0, 2, 12, 1);

    [Fact]
    public void SameSizeUpdateRetainsOriginalAndClosingDoesNotRestoreOldPrompt()
    {
        var f = new Fixture();
        Assert.True(f.Session.TryPrepare(Viewport, Popup, Prompt));
        f.Screen = "POPUP\r\nmiddle\r\nnew prompt\r\n" + Cursor;
        Assert.True(f.Session.TryCommit());
        Assert.True(f.Session.TryPrepare(Viewport, Popup, Prompt));
        Assert.Empty(f.Writes);
        f.Screen = "UPDATED\r\nmiddle\r\nnext prompt\r\n" + Cursor;
        Assert.True(f.Session.TryCommit());
        Assert.True(f.Session.TryRemove());
        string restore = Assert.Single(f.Writes);
        Assert.Contains("history", restore);
        Assert.DoesNotContain("old prompt", restore);
        Assert.EndsWith(Cursor, restore);
        Assert.True(f.Session.TryRemove());
        Assert.Single(f.Writes);
    }

    [Fact]
    public void ScrolledViewportRetainsLeaseButNeverWritesUntilVerifiedAtBottom()
    {
        var f = new Fixture();
        Assert.True(f.Session.TryPrepare(Viewport, Popup, Prompt));
        f.Screen = "POPUP\r\nmiddle\r\nnew prompt\r\n" + Cursor;
        Assert.True(f.Session.TryCommit());
        f.Scrolled = 2;
        Assert.False(f.Session.GetViewportAtBottom());
        Assert.False(f.Session.TryRemove());
        Assert.False(f.Session.TryPrepare(Viewport, Popup, Prompt));
        Assert.Empty(f.Writes);
        Assert.True(f.Session.TryScrollToBottom());
        Assert.True(f.Session.TryRemove());
        Assert.Single(f.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConflictingOutputOrInvalidationNeverReplaysStaleUnderlay(bool invalidate)
    {
        var f = new Fixture();
        Assert.True(f.Session.TryPrepare(Viewport, Popup, Prompt));
        f.Screen = "POPUP\r\nmiddle\r\nnew prompt\r\n" + Cursor;
        Assert.True(f.Session.TryCommit());
        if (invalidate)
            f.Session.Invalidate();
        else
            f.Screen = "POPUP\r\nexternal\r\nnew prompt\r\n" + Cursor;
        Assert.False(f.Session.TryRemove());
        Assert.Empty(f.Writes);
        Assert.False(f.Session.TryPrepare(Viewport, Popup, Prompt));
        Assert.Contains("Faulted", f.Session.Status);
    }

    private sealed class Fixture
    {
        internal readonly List<string> Writes = [];
        internal string Screen = "history\r\nmiddle\r\nold prompt\r\n" + Cursor;
        internal int Scrolled;
        internal KittyGuardedOverlaySession Session { get; }

        internal Fixture()
        {
            Session = new(() => Viewport, () => true, restore =>
            {
                Writes.Add(restore);
                Screen = "history" + Screen[Screen.IndexOf('\r')..];
            });
            Session.ConfigureForTest(capture => new KittyViewportState(
                new KittyWindowIdentity(1, "123", 12, 3, false),
                Scrolled, false, false, capture && Scrolled == 0 ? Screen : null),
                () => Scrolled = 0);
        }
    }
}
