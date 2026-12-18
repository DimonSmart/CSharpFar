# Kitty capture/restore: opt-in integration

The branch contains an opt-in guarded popup backend connected to the hidden
command-line surface. It is not yet a production-accepted release. The
ordinary ANSI driver's legacy physical capture capability stays false; Windows
uses its existing capture/restore path.

## How it works

The driver uses direct bounded Unix-socket Remote Control, a read-only Kitty
no-UI kitten targeted at the exact window ID, the existing input owner for
private CPR synchronization, and a rich ANSI underlay. The helper returns
window identity, active buffer, geometry, scroll offset and optional screen
text together. It does not retrieve history or change the screen. The
application draws only after a valid capture, reuses the underlay for
same-size updates, and verifies the physical screen before removing the
popup. The command-line row is not restored from the popup underlay.
A known scrolled viewport is rendered logically without physical writes.
Invalidation is fail-closed; a failed restore may leave stale popup cells,
which is reported in terminal diagnostics rather than hidden by blanking.

The helper reads whole-line `screen.scrolled_by`; it does not track a fractional
pixel offset. A live macOS run on Kitty 0.51.1 confirmed that `pixel_scroll=yes`
reports no capturable screen in this helper, so the experimental path refuses
Capture whenever pixel scrolling is enabled or a scroll animation is active.
External uncontrolled writers can still race the verification and replay.

## Explicit evaluation setup

Disabled by default. In a disposable, trusted Kitty instance only:

1. Install the reviewed `tools/KittyCaptureRestore.Integration/csharpfar_viewport.py`
   in that instance's Kitty configuration directory. Kitty executes a
   custom kitten in its own process; never install untrusted code.
2. Launch Kitty with a local Unix socket in a directory accessible only to
   the current user, `allow_remote_control=socket-only` and `pixel_scroll=no`.
   Do not enable global `allow_remote_control yes`. CSharpFar does not
   modify Kitty settings or install the helper.
3. Set `application.kittyScreenCaptureEnabled` to `true` in the CSharpFar
   settings.json and restart CSharpFar in that instance.
4. Use the existing terminal diagnostics command to see the guarded terminal
   overlay status. A missing helper, refused authorization, unknown geometry,
   unsupported snapshot or timeout does not enable the popup.
5. Set the application option back to false and restart to disable it.

A socket with socket-only authorization is not least-privilege: any process
with access to the socket can invoke other Remote Control commands (including
kitten). Window matching is client-side isolation, not a server authorization
boundary. Password-scoped authorization and dedicated inherited socket-pair
isolation are not implemented. Do not point the experimental client at an
untrusted socket or grant additional rights to other programs. CSharpFar
does not create new inherited descriptors or export extra access credentials.

## Validation

The branch-specific GitHub Actions workflow runs Kitty 0.49.2 on Linux/Xvfb
at 80x24, 120x40 and 200x60, 100 measured iterations for each of two popup
sizes after five warmups. It also checks real scrollback, alternate-screen
refusal, live driver prepare/update/remove and command-line preservation,
and targeted unit tests on Linux, Windows and macOS.

    dotnet build tools/KittyCaptureRestore.Integration -c Release
    xvfb-run -a -s '-screen 0 3200x1800x24' bash tools/KittyCaptureRestore.Integration/run.sh /tmp/csf-kitty-results 80x24

The harness launches its own disposable Kitty and temporary private config.
Never direct it at an existing user terminal. Explicit scroll tests use a
separate bounded 500 ms transport; interactive capture still defaults to
100 ms per request. Reports record timing rather than asserting production
latency on a shared CI runner.

## Outstanding acceptance

Actual macOS Kitty UI acceptance, Windows and SwiftTerm end-to-end regression,
complete terminal mode/style restoration, more complete Unicode handling,
server-side command authorization and production latency targets remain
unverified or incomplete. The full integration remains opt-in pending these
checks. See IDD-0018, IDD-0022, and IDD-0064.
