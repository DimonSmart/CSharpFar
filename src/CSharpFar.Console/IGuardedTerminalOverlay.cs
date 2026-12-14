using CSharpFar.Console.Models;

namespace CSharpFar.Console;

/// <summary>
/// Optional lossless transient-overlay transaction on a terminal-owned main screen.
/// Unlike the legacy screen capture API, an implementation can refuse a capture or
/// restoration and must not imply that the renderer owns the whole external screen.
/// All methods are called by the application's synchronous UI/output owner.
/// </summary>
public interface IGuardedTerminalOverlay
{
    void Configure(bool enabled);
    bool Enabled { get; }
    string Status { get; }
    bool? GetViewportAtBottom();
    bool TryScrollToBottom();
    bool TryPrepare(ConsoleViewport viewport, Rect popup, Rect commandLine);
    bool TryCommit();
    bool TryRemove();
    void Invalidate();
}
