# Kitty Capture/Restore feasibility spike

Isolated .NET 10 probe: no dependency on CSharpFar and no application renderer changes.
Real Kitty 0.49.2; synthetic screen; read via targeted Remote Control; restore via
PTY stdout. The independent cursor DSR barrier avoids racing terminal rendering.
Use the results per viewport; a successful job is not proof of full terminal state.

Run locally on Linux with Kitty, kitten, .NET 10, ImageMagick, DejaVu Sans Mono and X11:
```sh
dotnet build tools/KittyCaptureRestore.Spike -c Release
xvfb-run -a -s '-screen 0 3200x1800x24' bash tools/KittyCaptureRestore.Spike/run.sh "$PWD/kitty-results"
```
On macOS run the same shell script without Xvfb, from a GUI session with Kitty/kitten
on PATH; screenshot evidence is Linux-only. No user config changes. The script uses
a private socket and terminates its own Kitty process.

The bootstrap push trigger is confined to the named experimental branch and paths,
not main; remove it after obtaining evidence. workflow_dispatch requires the workflow
on the default branch. The connector does not expose a dispatch action.

Limitations: Unicode width is intentionally fixture-scoped; no generic grapheme/ZWJ
or OSC parser; missing trailing cells treated as default blanks and checked against
raw output separately. The test restores known fixture wrap mode and default active
SGR, not arbitrary terminal modes. Wide boundaries are refused, not expanded.
T21/T22/T24/T26/T27/T28 are not implemented. Screenshot comparison is supplemental.
The current production SnapshotCell uses char and ConsoleColor; lossless RGB and
graphemes need an extended representation. Do not enable Remote Control globally.
No GO decision until actual CI evidence is available.

## CI time budget

Matrix jobs isolate the three viewports (fail-fast disabled). The shell watchdog
stops each Kitty after 120 seconds; the child has a 100-second cooperative budget
and the CI step a 3-minute limit within the unchanged 10-minute job. Native poll
bounds DSR reads independently of .NET console stream behavior. Reports and
progress are checkpointed during execution and printed even if a job fails.
A timed-out or incomplete run is not a PASS. The smoke benchmark keeps 100 socket
samples and reduces the CLI transport to 20 samples per viewport; this is a
preliminary CLI estimate, not the full 100-sample acceptance benchmark.
