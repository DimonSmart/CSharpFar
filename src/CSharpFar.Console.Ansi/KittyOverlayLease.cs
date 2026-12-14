namespace CSharpFar.Console.Ansi;

/// <summary>
/// A guarded, pure restore plan. The caller must own the output transaction,
/// synchronize the TTY and independently establish that the visual viewport
/// is at the bottom. The checks are not an atomic compare-and-write in Kitty.
/// </summary>
internal sealed class KittyOverlayLease
{
    private readonly KittyWindowIdentity _identity;
    private readonly long _generation;
    private readonly KittyTextSnapshot _underlay;
    private readonly string _restore;
    private readonly KittyRegion? _allowedOutside;
    private readonly bool _preserveCurrentCursor;
    private KittyTextSnapshot? _expected;

    private KittyOverlayLease(KittyWindowIdentity identity, long generation, KittyTextSnapshot underlay,
        KittyRegion region, string restore, KittyRegion? allowedOutside, bool preserveCurrentCursor)
    {
        _identity = identity;
        _generation = generation;
        _underlay = underlay;
        Region = region;
        _restore = restore;
        _allowedOutside = allowedOutside;
        _preserveCurrentCursor = preserveCurrentCursor;
    }

    internal KittyRegion Region { get; }

    internal static KittyOverlayLease? TryCreate(KittyWindowIdentity identity, long generation,
        bool viewportAtBottom, KittyTextSnapshot original, KittyRegion requested,
        KittyRegion? allowedOutside = null, bool preserveCurrentCursor = false)
    {
        if (!viewportAtBottom || identity.AlternateScreen)
            return null;
        KittyRegion expanded = original.Expand(requested);
        if (!original.Safe(expanded))
            return null;
        return new(identity, generation, original, expanded, original.Restore(expanded), allowedOutside, preserveCurrentCursor);
    }

    internal bool TryCommit(KittyWindowIdentity identity, long generation, bool viewportAtBottom, KittyTextSnapshot painted)
    {
        if (!IsCurrent(identity, generation, viewportAtBottom) ||
            _underlay.Difference(painted, Region, outside: true, except: _allowedOutside) != 0)
            return false;
        _expected = painted;
        return true;
    }

    internal bool TryBuildRestore(KittyWindowIdentity identity, long generation, bool viewportAtBottom,
        KittyTextSnapshot current, out string? restore)
    {
        restore = null;
        if (!IsCurrent(identity, generation, viewportAtBottom) || _expected is null ||
            !_expected.SamePhysicalContent(current))
            return false;
        if (_preserveCurrentCursor && current.CursorAtRightEdge)
            return false;
        restore = _preserveCurrentCursor ? _underlay.Restore(Region, current.Cursor) : _restore;
        return true;
    }

    internal bool VerifyRestored(KittyTextSnapshot beforeRestore, KittyTextSnapshot restored) =>
        _underlay.MatchesRestoredRegion(beforeRestore, restored, Region);

    private bool IsCurrent(KittyWindowIdentity identity, long generation, bool viewportAtBottom) =>
        viewportAtBottom && identity == _identity && generation == _generation;
}
