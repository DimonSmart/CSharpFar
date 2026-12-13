# Kitty capture/restore: production foundations

This branch is **not a completed production integration**. The ANSI backend
does not advertise physical capture support, and the hidden-mode suggestion
overlay is intentionally suppressed on unsupported backends. Panel-mode
completion and the Windows capture/restore backend are not intentionally changed.

## Implemented primitives

- Bounded local Unix-socket Remote Control requests targeted by window ID.
- Window identity, geometry and active-buffer checks using matched ls.
- ANSI snapshot parsing, region expansion for wide cells and bounded restoration.
- A guarded restore plan compares the expected physical screen before replay.
- Private CPR synchronization through the existing input owner.
- Unknown-shell-frame rendering writes only explicitly drawn application cells.
- Unit tests and an isolated real-terminal integration harness using the same
  implementation assembly, not the experimental copy.

## Outstanding production constraints

Kitty 0.49.2 get-text with extent=screen returns the visual viewport, and its
cursor report describes the terminal cursor. The matched ls window metadata
does not expose the current scrollback offset. Identical geometry and buffer
identity cannot establish that the visual viewport is at the bottom. Forcing
scroll-to-bottom for every capture would break intentional scrollback.
The guarded lease therefore requires independently established bottom state.
The synthetic harness establishes it by owning a fresh terminal with no external
writers; ordinary CSharpFar does not yet have that guarantee.

See [Kitty window metadata](https://github.com/kovidgoyal/kitty/blob/v0.49.2/kitty/window.py#L2332-L2365)
and [visual screen capture](https://github.com/kovidgoyal/kitty/blob/v0.49.2/kitty/screen.c#L5229-L5236).

The protocol does not provide an atomic compare-and-write. Wrapped rows,
ambiguous Unicode and unsupported formatting must not be assumed safe.
Terminal mode/style restoration, output coordination, resize and scrollback
lifecycle, socket-pair isolation and child-process permissions still require
production work. The probe is not connected to a user setting or diagnostics;
there is no supported way to enable the overlay in this branch.
No user kitty.conf changes are made.

## Validation

The branch-specific GitHub Actions workflow runs a synthetic Kitty 0.49.2
integration on Linux/Xvfb at 80x24, 120x40 and 200x60, testing two overlay
sizes with 100 measured iterations after five warmups. It also requests
targeted unit-test runs on Linux, Windows and macOS. Reports are generated
as artifacts; workflow creation alone does not establish passing results.

For an isolated Linux test with Kitty 0.49.2, .NET 10 and Xvfb installed:

    dotnet build tools/KittyCaptureRestore.Integration -c Release
    xvfb-run -a -s '-screen 0 3200x1800x24' bash tools/KittyCaptureRestore.Integration/run.sh /tmp/csf-kitty-results 80x24

The harness launches a disposable Kitty instance with a private temporary
socket and --config NONE. Never direct it at an existing user terminal.
Its commands are not a supported end-user setup.

Real CSharpFar popup lifecycle, macOS Kitty acceptance, Windows regression
acceptance, native SwiftTerm acceptance and the production latency target
remain unverified. Synthetic timings are not production acceptance evidence.
