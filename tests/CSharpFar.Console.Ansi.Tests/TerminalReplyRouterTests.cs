using CSharpFar.Console.Ansi;

namespace CSharpFar.Console.Ansi.Tests;

public sealed class TerminalReplyRouterTests
{
    [Fact]
    public void PrivateResponseDoesNotConsumeKeysFocusOrMousePackets()
    {
        byte[] before = "\x1b[1;2Ra\x1b[I\x1b[<0;5;6M"u8.ToArray();
        byte[] response = "\x1b[?12;34R"u8.ToArray();
        using var stream = new MemoryStream([.. before, .. response, (byte)'b']);
        var physical = new StreamAnsiInputByteReader(stream, null);
        var replay = new ReplayAnsiInputByteReader(physical);
        var writes = new List<string>();
        var router = new TerminalReplyRouter(physical, replay.Replay, writes.Add);

        Assert.True(router.TrySynchronize());
        Assert.Equal("\x1b[?6n", Assert.Single(writes));
        Assert.Equal(before, Enumerable.Range(0, before.Length).Select(_ => replay.ReadByte()).ToArray());
        Assert.Equal((byte)'b', replay.ReadByte());
    }

    [Fact]
    public void TimeoutDoesNotDiscardPartialUserInputOrPermitAmbiguousRetry()
    {
        byte[] input = "a\x1b[?"u8.ToArray();
        using var stream = new MemoryStream(input);
        var physical = new StreamAnsiInputByteReader(stream, null);
        var replay = new ReplayAnsiInputByteReader(physical);
        var writes = new List<string>();
        var router = new TerminalReplyRouter(physical, replay.Replay, writes.Add);

        Assert.False(router.TrySynchronize(20));
        Assert.False(router.TrySynchronize(20));
        Assert.Single(writes);
        Assert.Equal(input, Enumerable.Range(0, input.Length).Select(_ => replay.ReadByte()).ToArray());
    }

    [Fact]
    public void PrivateCursorReportIsNotDeliveredAsKeyboardInput()
    {
        using var stream = new MemoryStream("\x1b[?12;34R"u8.ToArray());
        var input = new StreamAnsiInputByteReader(stream, null);
        var parser = new AnsiConsoleInputParser();

        Assert.False(parser.TryRead(input, out var inputEvent));
        Assert.Null(inputEvent);
        Assert.False(TerminalReplyRouter.IsPrivateCursorReport("\x1b[1;2R"u8));
    }
}
