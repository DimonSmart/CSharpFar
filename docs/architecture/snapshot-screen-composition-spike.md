# Snapshot-based screen composition — Stage 1 experiment

Status: **experimental; integration blocked until physical validation is complete.**

PR #59 reports a P0 loss of main-buffer rows and stale popup content after
resize in the previous Capture/Restore implementation. The experiment here
tests a different invariant: the snapshot is display-only, and the original
main screen is never restored by application writes. Switching back must be
performed by the terminal itself.

The existing production popup, settings and compositor are unchanged.
The new mode of the isolated integration executable uses existing ANSI
driver transitions and Kitty parser; the experimental visual serializer
produces only validated text and normalized SGR, omits hyperlink targets
and positions physical rows in the alternate buffer. It does not replay
captured cursor sequences or raw terminal control streams. Windows uses the
existing physical screen capture and cell writer. The experiment never
calls snapshot Restore.

## Reproduction

Linux (Kitty 0.49.2 in CI) or macOS with Kitty and kitten on PATH:

    dotnet build tools/KittyCaptureRestore.Integration -c Release
    CSF_SNAPSHOT_SPIKE=1 bash tools/KittyCaptureRestore.Integration/run.sh /tmp/csf-snapshot 120x40

On Linux without a graphical session, wrap the second command in
`xvfb-run -a -s '-screen 0 3200x1800x24'`. Repeat with 80x24 and 200x60.
The launcher creates a disposable Kitty instance and private socket; it
must never be pointed at an existing user's terminal.

Windows: open a **new disposable native console** and run from the repo:

    dotnet build tools/KittyCaptureRestore.Integration -c Release
    $env:CSF_SNAPSHOT_SPIKE = '1'
    dotnet tools/KittyCaptureRestore.Integration/bin/Release/net10.0/KittyCaptureRestore.Integration.dll snapshot-spike-windows "$env:TEMP/csf-snapshot-report.md"

The synthetic fixture intentionally clears its own console. Do not run
inside an existing user console with valuable history. CI launches a new
console using CREATE_NEW_CONSOLE.

## Evidence and gate

| Scenario | Automated probe | Acceptance status |
| --- | --- | --- |
| Kitty stable geometry 80x24, 120x40, 200x60 | 100 cycles each, exact screen and full history equality | Pending CI |
| Kitty width, height, rapid mixed resize | At 120x40, compare main-only control with alternate-active resize; check all fixture markers | Pending CI |
| Kitty detached scrollback and child output | Capture refusal and history equality; inherited stdout | Pending CI |
| Windows actual driver capture/write/alternate | 100 cycles at actual console geometry, exact cell equality; inherited stdout | Pending CI |
| Windows resize (120x40, width/height/mixed) | Native console API resize; compare visible cells with control; requires sufficient desktop geometry | Pending CI |
| Windows native scrollback | Not automated yet | Not verified |
| macOS Kitty 0.51.1 physical UI | Run the same probe locally | Not verified |
| Long paste + Enter, interactive child, visual flicker | Requires live integration/interactive validation | Not verified |

The CI workflow runs only the experiment. Its success is necessary but not
sufficient to approve integration. In particular Windows Terminal and macOS
Kitty require native verification, and full Windows scrollback preservation is
still outstanding. Native console resize tests compare visible cells, not Windows Terminal reflow. Rapid resize measures the sequence of requested sizes,
not a guarantee that every intermediate event was delivered. Timing includes
CPR and is reported, not used as a shared-runner performance threshold.

The test-only socket grants broader privileges than a production read-only
provider should have. The experiment does not establish server-side
least-privilege authorization. No production config is changed, and the
test child does not inherit the Kitty socket/window variables. The reports
contain only synthetic fixture results.

Do not enable the new approach in the application, alter durable product
intent, or remove the old mechanism until the preservation gate is met.


## Initial CI results (commit `72929e0`)

[Run 49303267174](https://github.com/DimonSmart/CSharpFar/actions/runs/49303267174): all four builds passed. Windows stable-geometry/child probe passed. All three Kitty jobs stopped on CPR synchronization timeout (80x24 at cycle 51; 120x40 and 200x60 during fixture setup). This is not a buffer-preservation result for the full matrix. The probe now explicitly permits a 1-second CPR timeout on loaded runners; the production default stays 100 ms and ambiguous replies are still not retried. Recheck the latest commit before interpreting the result.
