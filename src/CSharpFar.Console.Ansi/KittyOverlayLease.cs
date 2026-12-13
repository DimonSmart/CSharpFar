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
    private KittyTextSnapshot? _expected;

    private KittyOverlayLease(KittyWindowIdentity identity, long generation, KittyTextSnapshot underlay,
        KittyRegion region, string restore)
    {
        _identity = identity;
        _generation = generation;
        _underlay = underlay;
        Region = region;
        _restore = restore;
    }

    internal KittyRegion Region { get; }

    internal static KittyOverlayLease? TryCreate(KittyWindowIdentity identity, long generation,
        bool viewportAtBottom, KittyTextSnapshot original, KittyRegion requested)
    {
        if (!viewportAtBottom || identity.AlternateScreen)
            return null;
        KittyRegion expanded = original.Expand(requested);
        if (!original.Safe(expanded))
            return null;
        return new(identity, generation, original, expanded, original.Restore(expanded));
    }

    internal bool TryCommit(KittyWindowIdentity identity, long generation, bool viewportAtBottom, KittyTextSnapshot painted)
    {
        if (!IsCurrent(identity, generation, viewportAtBottom) ||
            _underlay.Difference(painted, Region, outside: true) != 0)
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
        restore = _restore;
        return true;
    }

    private bool IsCurrent(KittyWindowIdentity identity, long generation, bool viewportAtBottom) =>
        viewportAtBottom && identity == _identity && generation == _generation;
}
