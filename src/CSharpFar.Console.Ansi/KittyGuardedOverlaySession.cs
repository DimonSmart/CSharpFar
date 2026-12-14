using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using CSharpFar.Console.Models;

namespace CSharpFar.Console.Ansi;

/// <summary>Single UI-owner transaction. No background output or independent input reader.</summary>
internal sealed class KittyGuardedOverlaySession
{
    private readonly Func<ConsoleViewport> _viewport;
    private readonly Func<bool> _synchronize;
    private readonly Action<string> _restore;
    private Func<bool, KittyViewportState>? _read;
    private Action? _scroll;
    private KittyOverlayLease? _lease;
    private KittyRegion _requested;
    private KittyRegion _commandLine;
    private bool _awaitingCommit;
    private bool _faulted;
    private long _generation;
    internal bool Enabled { get; private set; }
    internal string Status { get; private set; } = "Disabled";

    internal KittyGuardedOverlaySession(Func<ConsoleViewport> viewport, Func<bool> synchronize, Action<string> restore)
    {
        _viewport = viewport;
        _synchronize = synchronize;
        _restore = restore;
    }

    internal void Configure(bool enabled, string? windowId, string? listenOn)
    {
        if (_lease is not null)
            throw new InvalidOperationException("Cannot configure an active terminal overlay");
        Enabled = enabled && int.TryParse(windowId, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && id > 0;
        _read = null;
        _scroll = null;
        _faulted = false;
        Status = enabled ? "NotApplicable: no interactive Kitty window" : "Disabled";
        if (!Enabled)
            return;
        if (listenOn is null || !listenOn.StartsWith("unix:/", StringComparison.Ordinal))
        {
            Status = "Unavailable: no local Unix socket";
            return;
        }
        var client = new KittyRemoteClient(listenOn[5..], int.Parse(windowId!, CultureInfo.InvariantCulture));
        _read = capture => client.GetViewportStateAsync(capture).GetAwaiter().GetResult();
        _scroll = () => client.ScrollToBottomAsync().GetAwaiter().GetResult();
        Status = "Unavailable: viewport helper not yet verified (Unix socket)";
    }

    // Test seam: all actual state transitions use the same path as the live driver.
    internal void ConfigureForTest(Func<bool, KittyViewportState> read, Action scroll)
    {
        Enabled = true;
        _read = read;
        _scroll = scroll;
        _faulted = false;
    }

    private KittyViewportState? Read(bool capture)
    {
        if (_read is null || _faulted)
            return null;
        try
        {
            if (capture && !_synchronize())
            {
                Fault("terminal output synchronization failed");
                return null;
            }
            var state = _read(capture);
            var view = _viewport();
            if (view.Width != state.Identity.Columns || view.Height != state.Identity.Rows)
            {
                Fault("viewport geometry changed");
                return null;
            }
            if (state.PixelScrollEnabled)
            {
                Fault("pixel_scroll must be disabled explicitly");
                return null;
            }
            if (state.Identity.AlternateScreen)
                return null;
            Status = state.IsAtBottom ? "Ready: Unix socket viewport helper" : "Detached: scrollback";
            return state;
        }
        catch (Exception ex) when (IsRemoteFailure(ex))
        {
            Fault("viewport helper failed (" + ex.GetType().Name + ")");
            return null;
        }
    }

    internal bool? GetViewportAtBottom() => Read(false)?.IsAtBottom;

    internal bool TryScrollToBottom()
    {
        var before = Read(false);
        if (before is null || before.IsAtBottom || _scroll is null)
            return false;
        try
        {
            _scroll();
            return Read(false)?.IsAtBottom == true;
        }
        catch (Exception ex) when (IsRemoteFailure(ex))
        {
            Fault("scroll request failed (" + ex.GetType().Name + ")");
            return false;
        }
    }

    internal bool TryPrepare(ConsoleViewport viewport, Rect popup, Rect commandLine)
    {
        if (viewport != _viewport() || _faulted || _awaitingCommit)
            return false;
        var region = new KittyRegion(popup.X, popup.Y, popup.Width, popup.Height);
        var allowed = new KittyRegion(commandLine.X, commandLine.Y, commandLine.Width, commandLine.Height);
        if (_lease is not null)
        {
            if (_requested == region && _commandLine == allowed)
            {
                var current = Read(true);
                if (current is null || !current.IsAtBottom)
                    return false;
                var snapshot = Parse(current);
                if (snapshot is null || !_lease.TryBuildRestore(current.Identity, _generation, true, snapshot, out _))
                {
                    Fault("existing popup no longer matches physical screen");
                    return false;
                }
                _awaitingCommit = true;
                return true; // Reuse the original underlay, not the existing popup.
            }
            if (!TryRemove())
                return false;
        }

        var state = Read(true);
        if (state is null || !state.IsAtBottom)
            return false;
        var original = Parse(state);
        if (original is null)
            return false;
        try
        {
            _lease = KittyOverlayLease.TryCreate(state.Identity, _generation, true, original, region,
                allowedOutside: allowed, preserveCurrentCursor: true);
        }
        catch (Exception ex) when (IsRemoteFailure(ex))
        {
            Status = "Unavailable: unsupported popup geometry";
            return false;
        }
        if (_lease is null)
        {
            Status = "Unavailable: popup region not safely restorable";
            return false;
        }
        // The current CSharpFar popup covers full rows. For other shapes,
        // refuse unless the renderer also owns any expanded wide-cell boundary.
        if (_lease.Region != region)
        {
            _lease = null;
            Status = "Unavailable: popup crosses a wide-cell boundary";
            return false;
        }
        _requested = region;
        _commandLine = allowed;
        _awaitingCommit = true;
        return true;
    }

    internal bool TryCommit()
    {
        if (!_awaitingCommit)
            return !_faulted;
        _awaitingCommit = false;
        var state = Read(true);
        var painted = state is { IsAtBottom: true } ? Parse(state) : null;
        if (state is null || painted is null || _lease is null ||
            !_lease.TryCommit(state.Identity, _generation, state.IsAtBottom, painted))
        {
            Fault("popup commit could not be verified; physical cells may remain");
            return false;
        }
        return true;
    }

    internal bool TryRemove()
    {
        if (_lease is null)
            return !_faulted;
        if (_awaitingCommit)
        {
            Fault("interrupted popup frame; physical cells may remain");
            return false;
        }
        var state = Read(true);
        if (state is null)
            return false;
        if (!state.IsAtBottom)
            return false; // Keep a detached lease; never replay in scrollback.
        var current = Parse(state);
        if (current is null || !_lease.TryBuildRestore(state.Identity, _generation, true, current, out string? restore))
        {
            Fault("stale popup refused; physical cells may remain");
            return false;
        }
        try
        {
            _restore(restore!);
            var restored = Read(true);
            var verified = restored is { IsAtBottom: true } ? Parse(restored) : null;
            if (restored is null || restored.Identity != state.Identity || verified is null ||
                !_lease.VerifyRestored(current, verified))
            {
                Fault("popup restoration could not be verified");
                return false;
            }
            _lease = null;
            return true;
        }
        catch (Exception ex) when (IsRemoteFailure(ex))
        {
            Fault("restore failed (" + ex.GetType().Name + ")");
            return false;
        }
    }

    internal void Invalidate()
    {
        _generation++;
        if (_lease is not null || _awaitingCommit)
            Fault("terminal changed during popup; physical cells may remain");
    }

    private KittyTextSnapshot? Parse(KittyViewportState state)
    {
        try
        {
            return state.Screen is null ? null : KittyTextSnapshot.Parse(state.Screen, state.Identity.Columns, state.Identity.Rows);
        }
        catch (Exception ex) when (IsRemoteFailure(ex))
        {
            Status = "Unavailable: unsupported screen snapshot (" + ex.GetType().Name + ")";
            return null;
        }
    }

    private void Fault(string reason)
    {
        _lease = null;
        _awaitingCommit = false;
        _faulted = true;
        Status = "Faulted: " + reason;
    }

    private static bool IsRemoteFailure(Exception ex) =>
        ex is IOException or SocketException or JsonException or OperationCanceledException or
            NotSupportedException or ArgumentException or FormatException or OverflowException or InvalidOperationException;
}
