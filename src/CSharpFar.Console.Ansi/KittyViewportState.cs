namespace CSharpFar.Console.Ansi;

/// <summary>State and optional screen text read in one Kitty server event-loop invocation.</summary>
internal sealed record KittyViewportState(KittyWindowIdentity Identity, int ScrolledBy,
    bool PixelScrollEnabled, bool ScrollAnimation, string? Screen)
{
    internal bool IsAtBottom => ScrolledBy == 0 && !PixelScrollEnabled && !ScrollAnimation && !Identity.AlternateScreen;
}
