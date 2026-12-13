# Kitty Capture/Restore feasibility spike

Isolated .NET 10 probe: no dependency on CSharpFar and no application renderer changes.
Real Kitty 0.49.2; synthetic screen; targeted Remote Control; restore via PTY stdout.
The native poll/DSR barrier bounds PTY processing. Reports are checkpointed.
Run locally on Linux with Kitty, kitten, .NET 10, ImageMagick, DejaVu Sans Mono and X11:
```sh
dotnet build tools/KittyCaptureRestore.Spike -c Release
xvfb-run -a -s '-screen 0 3200x1800x24' bash tools/KittyCaptureRestore.Spike/run.sh "$PWD/kitty-results"
```
On macOS use the same shell script without Xvfb from a GUI session:
```sh
HUSKY=0 dotnet build tools/KittyCaptureRestore.Spike -c Release
bash tools/KittyCaptureRestore.Spike/run.sh "$PWD/kitty-capture-restore-results-macos"
```
The macOS runner uses `--config NONE`, Menlo 11 pt, a temporary private socket,
and `allow_remote_control=socket-only`. Kitty's screenshot Remote Control command
writes PNGs directly to the private results directory with a no-response request;
no Screen Recording permission is requested. No user config changes.

To check the app-bundle/LaunchServices path without a socket or user config:
```sh
bash tools/KittyCaptureRestore.Spike/run-pty-probe.sh "$PWD/kitty-capture-restore-results-macos/pty-remote-control"
bash tools/KittyCaptureRestore.Spike/run-launchservices-probe.sh "$PWD/kitty-capture-restore-results-macos/launchservices-probe"
```
The second command uses `open -n -g -a /Applications/Kitty.app` with `--config NONE`;
its private Kitty instance is closed by the probe after it records its child environment.

Stage 1: parse physical rows (CR, CRLF), OSC 8, expand wide boundaries; preserve
implicit blanks via ECH where possible. T21 real resize, T22 actual scrollback
navigation, T22b output scroll, T23b buffer switch, T27 external write and T26 real
socket/target errors verify fail-closed behavior; they do not prove removal of a
stale popup. T28 refuses ambiguous right-edge cursor and checks subsequent output
against an independent no-popup control. T24 records independent image pixel
comparison; image limitations are research outcomes, not infrastructure errors.
All other scenarios must PASS for the job to succeed. The T24 result remains visible
even when the job succeeds.

Benchmark: 200 samples per transport per viewport (100 per popup size).
Cycle includes actual popup rendering, PTY barriers and the extra reference capture;
final comparison is outside the measurement. Matrix jobs remain bounded by 100s
cooperative, 120s shell and 3min step budgets within a 10min job.

Limits: Unicode width is fixture-scoped, not a general grapheme/ZWJ implementation.
No arbitrary active SGR/mode restoration. The guard compares observed screen/history/
size immediately before restore; does not provide an atomic check-and-write or
detect identical-state ABA changes. Production needs input/output ownership,
viewport generation and a no-popup fallback for unavailable capture or stale state.
A successful CI run is not proof of macOS or arbitrary terminal-state equivalence.
The current production SnapshotCell uses char and ConsoleColor; lossless RGB and
graphemes need an extended representation. Do not enable Remote Control globally.
The push trigger is confined to the experimental branch and paths.

T24 uses Kitty graphics acknowledgement and the exact target window (the native
X11 ID on Linux and a window ID match for Kitty's Remote Control screenshot on
macOS). It verifies fixture-colored pixels independently, checks image visibility
during the popup, and distinguishes a failed fixture (ERROR) from a graphics
limitation (FAIL).

Stage 2 was run on macOS 27.2.1 / arm64 / Apple M4 Pro with Kitty 0.49.2 and
.NET SDK 10.0.400. It exercises 80×24, 120×40, and 200×60. The T24 macOS screenshots
confirm that z=-1 graphics are under text, while z=0 and z=1 graphics remain visible
over the popup. The text restore itself is pixel-identical before/after for all three
layers. See `macos-report.md` for the decision, architecture findings, performance
comparison, and Stage 3 constraints. Machine-local detail is written to the ignored
`kitty-capture-restore-results-macos/` directory; screenshots and raw output are not
committed as a bulk test fixture.
