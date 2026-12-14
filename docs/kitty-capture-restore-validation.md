# Kitty Capture/Restore macOS validation

**Result: not accepted for production use.** The current macOS Kitty installation
could not start, so none of the real Kitty/CSharpFar interaction scenarios ran.
The source and unit-test findings below are not substitutes for that acceptance
run. Keep `application.kittyScreenCaptureEnabled` disabled by default.

## Test environment

| Item | Observed value |
| --- | --- |
| Date | 2026-12-14 (Europe/Madrid) |
| macOS | 27.2.1, build 26B131 |
| Architecture | Apple Silicon, arm64 |
| Kitty | 0.49.2, Homebrew cask |
| .NET SDK | 10.0.400; MSBuild 18.9.6 |
| .NET runtime | 10.0.11 |
| Tested source commit | `ce88551de2b9c17b01fb9436dbe3a110aac52609` |
| PR #58 merge commit | `eaa6132d0409f4c174143b27ac6831ccce8c9184` (ancestor of tested commit) |
| Pre-PR comparison commit | `e815d6a7ae358a6ed1f11f826794d3fa3182a3bb` (not run) |

The working tree was clean before this validation. A private temporary directory
was prepared with mode `0700`, a copied CSharpFar Release host, a portable test
settings file (`kittyScreenCaptureEnabled: false`), a Kitty config directory,
and the reviewed `csharpfar_viewport.py` helper. The intended Kitty command used
`--config NONE`, `pixel_scroll=no`, `allow_remote_control=socket-only`, a
temporary Unix socket path, and a 120x40 viewport. No user Kitty configuration
was edited and global `allow_remote_control=yes` was not enabled. The Kitty
socket was never created, and the helper never ran.

## Startup blocker

The Kitty process did not reach a window:

- Launching the installed executable directly exited with status 134. The
macOS crash report records `SIGABRT` in `RegisterApplication` before Kitty
created its UI window.
- `open -na /Applications/kitty.app` returned `kLSNoExecutableErr`.
- `codesign --verify --deep --strict --verbose=2 /Applications/kitty.app`
  reported an invalid signature; `spctl --assess` reported an internal code
  signing error.
- The computer-use interface also refused access to the Kitty application.

No Gatekeeper or code-signing checks were bypassed. Repair the installed Kitty
application from its trusted distribution, then repeat the live checks below.

## Local automated verification

| Check | Result | Evidence |
| --- | --- | --- |
| macOS Release host build | **Passed** | `dotnet build src/CSharpFar.Host.MacOs/CSharpFar.Host.MacOs.csproj -c Release --no-restore --disable-build-servers -m:1`; 0 warnings, 0 errors |
| Kitty transport, snapshot and reply-router tests | **Passed** | 24/24 filtered tests in `CSharpFar.Console.Ansi.Tests` |
| Application hidden-surface tests | **Passed** | 45/45 filtered `ApplicationUiSurfaceTests` |
| Screen renderer tests | **Passed** | 31/31 filtered `ScreenRendererTests` |
| Kitty integration harness on this Mac | **Blocked** | Requires a running Kitty instance; no live socket/window was available |
| GitHub Actions reported in the task | **Not rerun** | Linux, Windows and macOS CI results were supplied by the requester; Linux Kitty integration is synthetic and does not establish macOS UI acceptance |

The first sandboxed testhost attempt was denied permission to bind its local
loopback port. The same targeted tests were rerun with local testhost permission
and passed. No external network access was needed by those tests.

## Repeatable live fixture (pending Kitty repair)

Run only in the disposable Kitty instance described above. Keep the fixture
strings below as terminal output; do not substitute private command history or
confidential data.

1. In CSharpFar, execute two commands with the same `printf 'kitty-capture-…'`
   prefix so completion has multiple history matches.
2. Print the style and text fixture:

   ```sh
   printf '\033[31mANSI red\033[0m | \033[38;5;202m256 orange\033[0m | \033[38;2;12;34;56mRGB\033[0m\n'
   printf '\033[1;2;3;4;7mstyles\033[0m Кириллица español ñ e\u0301 界 ── 👩‍💻\n'
   printf '\033]8;;https://example.test\033\\hyperlink\033]8;;\033\\\t tab\n\nspaces:     end\n'
   for i in $(seq 1 240); do printf '%03d long scrollback fixture: abcdefghijklmnopqrstuvwxyz\n' "$i"; done
   ```

3. Use Kitty's read-only `get-text` operation to save the full physical screen
   immediately before opening completion, while it is open, and after closing
   it. Compare parsed cell content outside the popup and command-line rows; do
   not compare approximate text alone.
4. Repeat the lifecycle matrix above at 80x24, 120x40 and 200x60. Run at least
   100 popup cycles per size, then repeat resize, scrollback and output-format
   cases. Record raw API responses only in the private test directory.

These are reproducible pending steps, not completed live tests.

## User interaction and lifecycle

All rows below require a live Kitty window. They are **Blocked**, not Passed.

| Scenario | Result |
| --- | --- |
| Capture disabled and enabled settings in a running CSharpFar CLI | **Blocked** |
| Seed command history with repeated prefixes; colored multiline terminal output | **Blocked** |
| Hide panels with Ctrl+O; open, update and close the popup | **Blocked** |
| Verify popup overlays existing output and leaves the current command line/cursor intact | **Blocked** |
| Restore exact physical cells, colors, spaces, cursor and history after close | **Blocked** |
| Popup shrink/grow, selection change, Escape, Enter, Delete and Backspace | **Blocked** |
| No matches, Ctrl+O with popup open, external command, and application exit | **Blocked** |
| 100 consecutive real open/update/close cycles and accumulated artifacts | **Blocked** |
| Kitty API before/after physical-screen comparison and screenshots | **Blocked**; no Kitty window existed, so no screenshot is attached |

Fake-driver tests cover guarded open/update/remove, preservation of the live
prompt, stale-output refusal and scroll detachment. They do not prove physical
macOS Kitty restoration.

## Scrollback and resize

| Scenario | Result |
| --- | --- |
| Scroll history while popup is open; return to bottom without input | **Blocked** |
| Return to bottom by meaningful keyboard input and preserve that first key | **Blocked** |
| Up, Down, Escape, Enter and Ctrl+O after scrolling | **Blocked** |
| Shift, Alt and Ctrl press/release; mouse selection in scrollback | **Blocked** |
| Background panel refresh while scrolled | **Blocked** |
| Inspect main buffer for popup residue after logical close | **Blocked** |
| `pixel_scroll=yes` live refusal | **Blocked**; unit tests verify the decoded state is not considered safe |
| Width/height changes, simultaneous/rapid resize, maximize/restore | **Blocked** |
| Resize during scrollback, popup opening or popup update | **Blocked** |

**Resize limitation found by source review (P2):** on hidden-mode resize,
`TerminalSurfaceController.BeginHiddenResize()` invalidates the active guarded
popup lease. Invalidation drops the saved lease, after which the resize path
calls `RemoveHiddenOverlay()`; there is no longer a lease from which to restore
the popup cells. This correctly prevents replaying coordinates after Kitty has
reflowed the buffer, but it can leave old popup cells visible. It does not meet
the requested no-residue resize criterion.

The saved snapshot is a cell-coordinate view of the old geometry. Kitty reflows
wrapped lines when dimensions change, so the old row/column coordinates do not
identify the same shell content afterwards. Restoring those coordinates can
overwrite unrelated text. A reliable fix needs an overlay owned outside the
reflowing main cell buffer, or a terminal API that supplies stable cell lineage
and a verified post-reflow restore transaction. The current snapshot/lease
design cannot guarantee both exact restoration and no stale popup cells during
resize. Do not repair this by clearing the full screen.

## Terminal-output format coverage

This table describes parser/source behavior only. None of the rows was restored
in a live Kitty window. `Safe refusal` means parsing or lease creation rejects
the snapshot before the renderer draws the popup.

| Output | Source/unit evidence | Live result |
| --- | --- | --- |
| Standard ANSI foreground/background; default colors | SGR state and 39/49 reset are parsed | **Not tested** |
| 256-color palette and TrueColor RGB | Extended 38/48/58 forms with byte-range components are parsed | **Not tested** |
| Bold, dim, italic, underline, reverse; underline styles 0–5 | Supported SGR state/reset codes | **Not tested** |
| Cyrillic, precomposed Spanish accents, common combining marks, CJK | Basic code points, combining attachment and a hard-coded wide-character table are parsed | **Not tested**; table is not cross-checked against Kitty's actual cell-width result |
| Emoji modifiers and regional-indicator pairs | Some known wide sequences are parsed | **Not tested** |
| Composite ZWJ emoji, text variation selector, unsupported marks/format characters | **Safe refusal** in parser for these forms | **Not tested physically** |
| Box drawing | Ordinary printable code points use the width table | **Not tested** |
| OSC 8 hyperlinks | OSC 8 URI is parsed; control characters in URI are rejected; a unit test covers restore serialization | **Not tested** |
| Tabs and unsupported control/escape sequences | **Safe refusal** when present in the text serialization | **Not tested physically** |
| Empty rows; implicit blanks vs explicit spaces | Represented separately; a unit test checks the distinction | **Not tested** |
| Full-width rows and automatic wraps | Popup regions touching a marked wrapped row, a preceding wrapped row, a wide-cell boundary or a right-edge cursor are rejected | **Not tested physically** |

The decoder refuses unknown escape sequences before draw. However, the current
Unicode width table is an approximation: Kitty does not return per-cell width
metadata in the text payload, and the client does not independently verify each
decoded cell width before its first draw. A post-draw mismatch can refuse commit
or restoration only after terminal cells have already been changed. Exact
Unicode-width safety therefore remains unproven for every configured Kitty
width policy and Unicode sequence.

## Synchronization and performance

| Check | Result |
| --- | --- |
| Fast typing, held keys, large paste, CPU load | **Blocked** |
| Resize concurrent with capture/restore | **Blocked** |
| Temporarily unavailable socket; delayed/unexpected replies | **Blocked** |
| External output between capture and restore | **Blocked** |
| No second stdin reader and private CPR separated from user input | **Passed in targeted unit tests/source review**, not live-tested |
| Failed/ambiguous CPR cannot authorize a later restore | **Passed in targeted unit tests/source review**, not live-tested |
| 80x24 / 120x40 / 200x60 real application timings | **Not measured** |

No local min/median/p95/p99/max, timeout count or restore-refusal count is
reported because a real application session never started. Do not use CI
synthetic screen timings as real-app measurements.

The implementation applies a 100 ms timeout per ordinary Remote Control
request, a 500 ms timeout for the explicit scroll-to-bottom request, and a
16,000,000-byte response limit. These are code limits, not measured macOS
latencies. A popup frame can make several serial socket requests, so end-to-end
latency may exceed one request timeout.

## Security review

| Area | Result |
| --- | --- |
| Socket and parent-directory mode/owner | **Blocked**; the temporary parent directory was mode `0700`, but Kitty never created its socket |
| Exact window selection | **Source-reviewed**; requests match the supplied window ID and compare ID, creation time, geometry and screen state across the transaction. This is client-side isolation, not server authorization |
| Socket substitution/owner validation | **Finding**; the client accepts `KITTY_LISTEN_ON` as a path and does not verify socket owner, mode, parent permissions or server identity before connecting |
| Multiple Kitty instances / foreign-window access | **Not tested live**; matching an ID does not restrict what an authorized socket client can ask Kitty to do |
| Child process access | **Finding (P1 for untrusted commands)**; external commands use `ProcessStartInfo` with inherited environment. They receive Kitty's `KITTY_LISTEN_ON`/`KITTY_WINDOW_ID` when present. Under `socket-only`, a child with the socket path can issue other Kitty Remote Control commands |
| Screen data in diagnostic logs | **Source-reviewed**; failure messages use stage/reason and exception type, not captured text |
| Request/response bounds | **Source-reviewed**; default 100 ms request timeout and 16 MB response cap, with 500 ms for scroll control |
| Password-scoped authorization | **Available in Kitty, not implemented in CSharpFar**; see below |
| Dedicated socket-pair isolation | **Not implemented**; no such descriptor isolation is used by this client |

Kitty's official documentation says `socket-only` accepts socket requests
unconditionally. It also documents `allow_remote_control=password`, action
allowlists and a custom `is_cmd_allowed` authorization script that can inspect a
request payload ([remote-control authorization](https://sw.kovidgoyal.net/kitty/remote-control/),
[Kitty configuration](https://sw.kovidgoyal.net/kitty/conf/)). This is a viable
server-side direction, but it is not a drop-in setting: CSharpFar currently
sends unauthenticated protocol requests and invokes a custom `kitten`. A secure
implementation would need an encrypted password-capable client, a Kitty-side
authorizer that permits only the required `ls`, `get-text`, exact
`csharpfar_viewport.py` state/capture operation and constrained
`scroll-window` payloads, plus secret handling that does not hand the password
to child processes. Kitty's password protocol uses `KITTY_PUBLIC_KEY` and
authenticated encryption ([remote-control protocol](https://sw.kovidgoyal.net/kitty/rc_protocol/)).
Do not treat removal of environment variables alone as an authorization
boundary.

## Regression comparison

| Platform/path | Result |
| --- | --- |
| Kitty with Capture/Restore disabled, real CSharpFar CLI | **Blocked** |
| Visible-panel completion and history | **Not tested interactively**; application fake-driver tests passed |
| Hidden ANSI terminal without physical capture | **Passed by fake-driver contract tests** for the current safe suppression behavior; no real ANSI terminal run |
| Pre-PR `e815d6a` vs post-PR behavior | **Not tested at runtime** |
| macOS Terminal.app | **Not tested** |
| CSharpFar macOS SwiftTerm host | **Not tested against this checkout**; the already-running GUI is not the Release CLI under test |
| Other ANSI terminals | **Not tested** |
| Windows Terminal / classic Windows Console | **Not tested** |

Source comparison shows the pre-PR hidden path attempted current-viewport capture
and overlay rendering even though the ANSI driver returns empty capture cells and
has a no-op restore. That older path cannot be called a correct restoration
baseline. PR #58 intentionally suppresses hidden completion when neither
physical capture nor the guarded Kitty backend is available; history navigation,
editing and execution remain separate from that popup. The product default for
Kitty Capture/Restore remains `false`.

## Defects, fixes and recommendation

No code fix was made: Kitty did not start, so there was no reproducible live
terminal defect to patch safely. The report records two unresolved product
risks: popup residue after a resize invalidates the lease, and child commands
inherit access to Kitty's broad socket-only Remote Control endpoint. A
password-scoped Kitty authorization client/authorizer and a resize-safe
terminal-owned overlay are required before production acceptance.

**Readiness:** not production-ready. The guarded feature remains opt-in and
should not be enabled by default. It should only be used experimentally in a
disposable, trusted Kitty instance with `pixel_scroll=no`, with the understanding
that resize/reflow and broad Remote Control authorization are unresolved. Full
macOS acceptance still requires the live scenario, 100-cycle, output-format,
scrollback, resize, security and performance matrices after Kitty startup is
repaired.
