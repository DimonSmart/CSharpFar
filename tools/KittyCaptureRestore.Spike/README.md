# Kitty Capture/Restore feasibility spike — stage 1

Isolated .NET 10 probe: no dependency on CSharpFar and no application renderer changes.
Real Kitty 0.49.2; synthetic screen; targeted Remote Control; restore via PTY stdout.
The native poll/DSR barrier bounds PTY processing. Reports are checkpointed.
Run locally on Linux with Kitty, kitten, .NET 10, ImageMagick, DejaVu Sans Mono and X11:
```sh
dotnet build tools/KittyCaptureRestore.Spike -c Release
xvfb-run -a -s '-screen 0 3200x1800x24' bash tools/KittyCaptureRestore.Spike/run.sh "$PWD/kitty-results"
```
On macOS use the same shell script without Xvfb from a GUI session; graphics screenshot
evidence is Linux-only. No user config changes. The script uses a private socket.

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

T24 uses Kitty graphics acknowledgement and the exact X11 window ID. It verifies
fixture-colored pixels independently, checks image visibility during the popup,
and distinguishes a failed fixture (ERROR) from a graphics limitation (FAIL).
