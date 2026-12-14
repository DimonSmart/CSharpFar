# Snapshot-Based Screen Composition: Local Validation

**Result: partial pass; integration is blocked.** This report records a real Kitty run on macOS, using only synthetic text. The main Kitty buffer and scrollback remained byte-for-byte unchanged through the 100-cycle runs and the tested resize controls. The original raw-child probe demonstrated that Kitty access variables are dangerous to inherit; this branch now strips them from CSharpFar's standard Unix current-console child launches and verifies the boundary. Force-killing the process that owns the alternate buffer still leaves Kitty showing that alternate buffer until a surviving owner explicitly restores it. Windows and several physical UI scenarios remain untested, and environment scrubbing is not a same-user sandbox.

This is a historical evidence record. After the experiment was closed, its
dedicated snapshot-composition harness, spike plan, and CI workflow were removed;
the commands and harness revision below describe the original run and are not
available in the current tree. The ordinary Kitty Capture/Restore integration
runner remains. Screenshots, ANSI captures, per-size summaries, and measured
results remain here because they support the recorded decision.

## Environment and revision

| Item | Value |
| --- | --- |
| Date | 2026-12-14 (Europe/Madrid) |
| OS | macOS 27.2.1, BuildVersion 26B131 |
| CPU architecture | arm64 (Apple Silicon) |
| Kitty | 0.51.1 |
| .NET SDK | 10.0.400; also installed: 9.0.317 |
| .NET runtime used | 10.0.11, arm64 |
| Main revision under test | `e1cd511ecbc84dcc2cfa32fdbf158d7ed481cc69` (`main`, PR #60 merged) |
| Validation harness revision | `aec8d85ed7b465a652296ed8900e5e219c67c749` |
| Unix child environment follow-up | `54c11cd5abd108f8b594c51a414979f7c36690ad`; it post-dates the real-Kitty runs above. |

The repository was already at the current `origin/main` revision when checked. No pre-existing working-tree changes were present. The validation harness was changed on branch `codex/snapshot-screen-composition-validation`; this report is a subsequent documentation commit on that branch.

The runner created a separate Kitty process with `--config NONE`, a temporary config directory, and a per-run Unix socket under a mode-700 temporary directory. The Kitty configuration used `allow_remote_control=socket-only`, `pixel_scroll=no`, and a fixed synthetic window size. A separate temporary Kitty process tested password-scoped Remote Control. No persistent Kitty settings were read or changed. All terminal text, child output, and input were synthetic; the runner clears its test terminal and was run only in these disposable Kitty windows.

## Commands and validation method

The harness was built with the requested command and exercised at the three requested sizes:

```bash
dotnet build tools/KittyCaptureRestore.Integration -c Release

for size in 80x24 120x40 200x60; do
  CSF_SNAPSHOT_SPIKE=1 \
  bash tools/KittyCaptureRestore.Integration/run.sh \
    /tmp/csf-snapshot-final-v7 "$size"
done
```

The runner's exit code is 1 when its raw-child negative control reproduces Remote Control access. That probe deliberately bypasses CSharpFar's standard process-start factory. All three size runs reached their completion reports; the nonzero result reflects the raw control, not a cycle or screen comparison failure. Targeted parser tests were run with:

```bash
dotnet test tests/CSharpFar.Console.Ansi.Tests -c Release \
  --filter FullyQualifiedName~KittyCaptureTests
```

Result: **21 passed, 0 failed**. The build completed with 0 warnings and 0 errors.

After the Unix child-environment change, the focused shell-launch checks also passed:

```bash
dotnet test tests/CSharpFar.Tests -c Release \
  --filter 'FullyQualifiedName~UnixShellOptionsTests|FullyQualifiedName~ShellCommandLineBuilderTests'
```

Result: **46 passed, 0 failed**. The updated panel-executable scenario launched a synthetic child with Kitty Remote Control variables set in the parent and verified those variables were absent in the child while `PATH` and unrelated Kitty shell-integration state remained intact. A deterministic policy check also verified that the Windows branch leaves all environment values unchanged. The actual Windows runtime was unavailable.

For each size, the harness performed 100 capture / alternate-buffer / copy / popup update / return cycles. It compared Kitty's ANSI text and the parser's physical cell model, including SGR state, wrap markers, cursor state, and cell widths. It also compared the complete `get-text --extent all` result to cover scrollback. For the visual copy, the comparison checks each physical cell's text, continuation cell, and normalized SGR. Hyperlink targets and the distinction between an implicit blank cell and an explicit space are intentionally excluded from that copy comparison.

## Results

| Scenario | Result | Evidence / limits |
| --- | --- | --- |
| 80×24, 100 composition cycles | **Pass** | Main physical screen and scrollback unchanged; 100 captures, switches, updates, and returns. |
| 120×40, 100 composition cycles | **Pass** | Same exact main screen and scrollback equality. |
| 200×60, 100 composition cycles | **Pass** | Same exact main screen and scrollback equality. |
| Original main screen and scrollback survive normal close | **Pass** | Compared after each cycle and after the full cycle set. |
| 120×40 → 80×40 → 120×40 | **Pass** | Composition result exactly matched the no-composition control; fixture rows remained. |
| 120×40 → 200×40 → 120×40 | **Pass** | Composition result exactly matched the no-composition control. |
| 120×40 → 120×24 → 120×40 | **Pass** | Composition result exactly matched the no-composition control. |
| Simultaneous width and height resize | **Pass** | 120×40 → 80×24 → 120×40 matched its control. |
| Rapid mixed resize | **Pass** | 120×40 → 80×24 → 100×30 → 120×40 matched its control. |
| Resize during 30 popup updates | **Pass** | Main screen and scrollback matched the same resize control. |
| Geometry changes after capture, before display | **Pass** | Stale snapshot was refused before switching buffers. |
| PR #59 lost-row regression shape | **Pass on Kitty 0.51.1** | 80 long history rows and twelve 105-character rows at 120 columns, then 120→80→120, matched the no-composition run; no rows were lost. This does not invalidate the earlier Capture/Restore regression or establish Windows behavior. |
| Main cursor and physical screen state after return | **Pass** | Exact parser comparison includes the serialized cursor and wrap metadata. |
| Snapshot rendering after injected draw error | **Pass** | Explicit close returned to the original screen and history unchanged. |
| Normal child exit while alternate buffer is active | **Pass** | The child's terminal-driver disposal returned to main; original content remained unchanged. |
| Force-killed child while alternate buffer is active | **Fail / recovery limitation** | Kitty stayed in alternate mode after SIGKILL. A surviving parent explicitly wrote the leave-alt sequence and recovered the unchanged main screen and history. SIGKILL itself did not restore the display. |
| Native physical wheel/trackpad scroll | **Not tested** | A Kitty Remote Control scroll action was used instead. Kitty may consume physical scroll without delivering an input event to the application. |
| Scroll while alternate composition is active | **Pass for the tested command path** | A Remote Control scroll attempt left the main viewport uncapturable while alt was active; closing returned to the original screen/history. Physical wheel behavior was not verified. |
| Capture with detached main viewport | **Pass** | Capture refused while scrolled away from the bottom. The detached position remained unchanged during a 1-second idle/read interval. |
| Background popup update while physically detached in scrollback | **Not tested** | The supported policy is to refuse opening while detached; a native scroll gesture concurrent with popup updates was not generated. |
| Kitty Remote Control unavailable / missing helper | **Pass** | Missing socket, stalled response timeout, and temporarily absent read-only helper all failed closed. |
| Unsupported snapshot control sequence | **Pass** | OSC 52 was rejected before visual serialization; the output path emits validated text and SGR rather than replaying captured control strings. |
| Authorization rejection | **Pass for command authorization** | In an isolated Kitty instance, the test password allowed `ls`/`get-text` and denied a title mutation. |
| Incorrect password / interactive authorization prompt | **Not tested** | Kitty may prompt interactively for an unrecognized password. This was not exercised in an unattended synthetic run. |
| Child-process Remote Control isolation | **Pass for standard Unix launch path; raw bypass remains possible** | The original raw `Process.Start` probe inherited `KITTY_LISTEN_ON` and `KITTY_WINDOW_ID` and read the synthetic parent screen. Follow-up code removes the Kitty endpoint, target ID, public key, and password variables when CSharpFar creates standard Unix current-console process start info. A real synthetic panel-executable child verified removal while preserving `PATH` and unrelated environment. The raw probe intentionally demonstrates what happens if a launch bypasses that factory. |
| Maximize / restore through macOS window manager | **Not tested** | Terminal cell dimensions were changed through Kitty Remote Control; the macOS window-manager interaction was not automated. |
| Pixel-level image diff / high-speed flicker recording | **Not tested** | Kitty PNG screenshots and ANSI snapshots were captured. Physical-cell comparisons were used for correctness; no pixel diff or high-speed recording was made. |
| Actual Windows Kitty / Windows Console validation | **Not tested** | No Windows machine was available. See Windows CI analysis below. |

The automated Kitty resize operations above were made against a real Kitty GUI process. They validate Kitty's actual buffer behavior, but they do not represent manual dragging, maximizing, or physical mouse input.

## Snapshot fidelity

The synthetic screen included standard ANSI foreground colors; 256-color foreground; TrueColor foreground and background; bold, italic, underline, and reverse; Cyrillic; CJK; a combining acute accent; a supplementary emoji; a regional-indicator flag; a skin-tone emoji modifier; box-drawing characters; an OSC 8 hyperlink; trailing spaces; empty lines; and long content that wraps at the viewport edge.

| Content / property | Result | Handling |
| --- | --- | --- |
| Standard ANSI, 256-color foreground, TrueColor foreground/background | **Pass** | SGR was normalized and physical cells matched in the alternate visual copy. |
| Bold, italic, underline, reverse | **Pass** | Cell SGR matched. |
| Cyrillic, CJK, combining mark, flag emoji, modifier emoji | **Pass for the tested Kitty/font combination** | Cell contents and wide-cell continuation matched. Other Unicode grapheme clusters/fonts are not implied. |
| Box-drawing pseudographics | **Pass** | Physical cell text matched. |
| Long lines / automatic wrap | **Limited** | The screen is copied as physical rows. The alternate frame does not recreate original wrapped-line lineage or allow those lines to reflow as the source would. Wrapped-row behavior outside this tested static view requires safe refusal or separate validation. |
| Empty lines and trailing spaces | **Pass for cell appearance** | Implicit blank cells are emitted as spaces in the visual copy. The blank-cell encoding itself is not preserved. |
| OSC 8 link label | **Pass for visible text** | Link target is omitted, so copied text is not clickable. The target did not appear in the alternate serialization. |
| Tab | **Safe refusal** | Capture refused before entering the alternate buffer. |
| ZWJ emoji sequence | **Safe refusal** | Capture refused before entering the alternate buffer. |
| Cursor in visual copy | **Limited** | The captured cursor is not reproduced in the alternate visual frame; the frame places the cursor at its neutral origin. The original cursor is restored unchanged on return. |
| Unsupported control / format characters | **Safe refusal** | Parser rejects unrecognized ESC sequences and unsupported control/format characters rather than replaying them. |

There was no pixel-by-pixel screenshot comparison. The cell/attribute comparison is the correctness evidence; screenshots show the actual Kitty-rendered states. The renderer may still differ for unsupported grapheme clusters or font configurations, which should be handled by fail-closed capture until validated.

### Kitty screenshots

The screenshots below were captured from the isolated Kitty window at 120×40. The matching raw Kitty ANSI snapshots are gzip-compressed in [`evidence/120x40`](snapshot-screen-composition-validation/evidence/120x40/) to preserve trailing blank cells and control bytes without introducing whitespace-only source lines. The three per-size run summaries are in [`evidence/reports`](snapshot-screen-composition-validation/evidence/reports/).

**Original main screen before composition**

![Original main Kitty screen](snapshot-screen-composition-validation/evidence/120x40/main-before.png)

**Alternate screen with the temporary popup**

![Alternate Kitty screen with popup](snapshot-screen-composition-validation/evidence/120x40/alternate-with-popup.png)

**Main screen after closing the popup**

![Main Kitty screen after close](snapshot-screen-composition-validation/evidence/120x40/main-after-close.png)

## Performance and update path

Times are milliseconds over 100 cycles at each viewport. Switch and return measurements include the driver's buffer command and Kitty state confirmation. `p95` popup update is below the requested 50 ms target at every size.

| Size | Operation | p50 | p95 | Max |
| --- | --- | ---: | ---: | ---: |
| 80×24 | Snapshot capture and parse | 0.93 | 1.34 | 4.22 |
|  | Visual copy preparation | 0.04 | 0.05 | 2.65 |
|  | Alternate-buffer switch and confirmation | 2.74 | 3.98 | 9.55 |
|  | Initial visual copy draw | 3.51 | 3.60 | 3.69 |
|  | Open-popup update | 3.46 | 3.53 | 3.59 |
|  | Return to main buffer | 1.06 | 4.60 | 5.62 |
| 120×40 | Snapshot capture and parse | 0.93 | 1.53 | 3.22 |
|  | Visual copy preparation | 0.04 | 0.06 | 2.14 |
|  | Alternate-buffer switch and confirmation | 2.34 | 3.91 | 6.33 |
|  | Initial visual copy draw | 3.53 | 3.61 | 3.66 |
|  | Open-popup update | 3.45 | 3.52 | 4.12 |
|  | Return to main buffer | 1.04 | 4.53 | 4.82 |
| 200×60 | Snapshot capture and parse | 1.11 | 3.75 | 7.31 |
|  | Visual copy preparation | 0.05 | 0.07 | 2.73 |
|  | Alternate-buffer switch and confirmation | 2.51 | 5.47 | 7.47 |
|  | Initial visual copy draw | 3.61 | 3.69 | 3.75 |
|  | Open-popup update | 3.46 | 3.52 | 3.61 |
|  | Return to main buffer | 1.07 | 4.65 | 5.80 |

In each normal cycle, counters recorded 100 captures, 100 initial buffer switches, 100 in-buffer popup updates, and 100 returns. Each popup update wrote only its new frame and did not capture the main screen or switch buffers. This validates the tested update path; it is not an end-to-end benchmark through the production completion UI.

No video or high-speed capture was available to assess perceived flicker. The measured switch-and-confirm plus initial draw p95 at 120×40 is about 7.5 ms, and update p95 is 3.52 ms, but those timings do not prove that the window compositor never presents a blank/intermediate frame.

## External commands and user input

After returning to main, a child command emitted stdout, 200 lines, and stderr. All output appeared in the main buffer without the popup marker. A synthetic 351-character paste plus Enter reached an interactive shell child, and the first synthetic key after composition close was preserved. These checks passed at each requested size.

An additional child-process test deliberately kept the inherited Kitty environment. It confirmed that a child could invoke `kitten @ get-text` against the parent's isolated `socket-only` endpoint. That original probe used raw `Process.Start` and bypassed CSharpFar's shell process-start factory. The follow-up implementation now removes Kitty Remote Control environment variables from the standard Unix current-console launch path (shell commands, PowerShell on Unix, and executable files opened from panels); the panel executable test verified the child cannot see those values.

The saved per-size Kitty reports are from before this follow-up, and their `FAIL (security)` line is the raw-child negative control. It remains useful evidence that a process which bypasses the standard CSharpFar start-info factory can still use the socket when it receives Kitty's environment.

This closes the demonstrated accidental-inheritance path for those launch routes. It does not sandbox a hostile same-user child: environment scrubbing cannot prevent it from finding the socket through another channel if it can access the path. `socket-only` limits the transport, but it does not restrict which Remote Control commands a process with access to that socket can request. The original raw-child check remains a negative control for any process-start path that bypasses CSharpFar's shared factory.

The isolated password-scoped Kitty test showed that Kitty can allowlist actions: `ls` and `get-text` succeeded while a window-title mutation was denied. Kitty's [fine-grained Remote Control documentation](https://sw.kovidgoyal.net/kitty/remote-control/#fine-grained-permissions-for-remote-control) describes these action allowlists and custom authorization. It also documents that a socket request has no trusted originating window (`window` is `None`) and that `extra_data['self_window']` comes from the client and is untrusted. Therefore the tested action allowlist is evidence for restricting operations, but does not demonstrate a trustworthy binding to one specific window. A process holding the read password can still request the allowed read action with its own match criteria.

**Integration recommendation:** keep the Unix child-environment boundary and verify every current-console launch route uses it. If protection from hostile same-user commands is required, prove an authorization path that limits reads to the intended window; environment scrubbing alone is insufficient. A broker that accepts a fixed window identity and exposes only validated snapshots is a candidate; it must not forward arbitrary Kitty Remote Control requests. Re-test that boundary against hostile child processes.

## Failure handling and lifecycle

Missing socket, stalled response (150 ms local test timeout), missing read-only helper, malformed OSC 52, stale geometry, and a synthetic draw failure all failed closed or restored the main buffer as expected. The parser serializes validated text and SGR; it does not write the captured ANSI stream back into Kitty.

An orderly child disposal while alternate mode was active restored main successfully. A forced termination test entered the Kitty alternate buffer in a separate process, killed that process tree, confirmed Kitty remained in alternate mode, and verified the retained main screen's cells had not changed. The still-running experiment then explicitly restored main; the full screen and scrollback matched the pre-kill capture.

This establishes that force termination did **not** overwrite the original main buffer, but it does leave the user looking at the alternate buffer if no surviving process issues cleanup. A `finally` block cannot handle SIGKILL. This is an integration blocker for an architecture whose alternate-buffer owner can be terminated unexpectedly. A lifecycle owner outside the UI process could restore the buffer after child exit; otherwise the design needs a terminal-supported recovery guarantee or must use a separate Kitty window. The owner itself must remain alive if it is expected to recover the UI process from force termination.

## Windows CI analysis

The referenced [CI run 49303881892](https://github.com/DimonSmart/CSharpFar/actions/runs/49303881892) passed the Linux/Kitty jobs. The `snapshot-windows` artifact reported an observed console viewport of 110×29 where the expanded test expected its requested geometry, then failed with `Unexpected Windows geometry` during the 120→80→120 resize setup. The earlier screen/attribute and child-output portions of that artifact passed.

The failure is best classified as a CI geometry/precondition or harness problem: the failing assertion was about the actual viewport not matching the harness's expectation. That artifact does not establish a Windows Console buffer corruption or a fundamental resize failure. It also does not prove Windows works. No real Windows environment was available, so Windows validation remains **Not tested**. A Windows rerun must log requested and observed buffer/window dimensions separately, establish the starting geometry before exercising the API, then compare identical resize controls with and without composition.

The earlier [PR #59 Capture/Restore report](https://github.com/DimonSmart/CSharpFar/pull/59) documents a four-row loss after shrinking 120 columns to 80. The new mechanism's matching 120→80→120 test on macOS Kitty retained all synthetic fixture rows and matched the control. This is a platform-specific result for Kitty 0.51.1, not evidence about Windows Console.

## Remaining checks

- Physical mouse wheel and trackpad scroll while the composition is open, including Kitty configurations that use pixel scrolling.
- macOS maximize and restore, and rapid manual drag-resize while the popup is updating.
- Video/high-speed observation for brief blank frames or perceptible flicker.
- Invalid Remote Control password behavior (Kitty can present an interactive prompt for an unrecognized password).
- Whether a same-user child can discover or otherwise access the Kitty socket after CSharpFar removes the inherited endpoint variables.
- Real Windows Console/Kitty lifecycle, resize, history, and force-termination behavior.
- Other Kitty versions, fonts, terminal emulators, and Unicode grapheme clusters beyond those in the fixture.
- Window-specific authorization that remains safe when the app launches external commands.

## Conclusions

1. **Does the original main buffer survive alternate-buffer composition?** Yes, in the tested Kitty 0.51.1 runs: 100 cycles at each size and every tested control comparison preserved main screen and scrollback. This is not yet a cross-platform claim.
2. **Does its content survive resize/reflow?** Yes for the tested Kitty width, height, simultaneous, rapid, and update-time resize scenarios compared against identical no-composition controls. Manual window-manager and Windows cases remain open.
3. **Is the snapshot reproduced accurately enough?** Text, tested physical cells, and SGR match. The overlay omits cursor position and OSC 8 link targets, flattens physical wrapped rows, and safely refuses tabs and ZWJ sequences. It is not a full-fidelity terminal clone.
4. **Is performance acceptable?** The measured popup-update p95 of 3.52–3.53 ms meets the 50 ms target at all three sizes. Perceived flicker was not assessed.
5. **What platform limits were found?** The Unix child-launch path now removes inherited Kitty Remote Control variables; hostile same-user socket discovery is not ruled out. Kitty lifecycle still needs recovery after force termination. Windows CI failed on geometry assumptions and Windows itself remains unvalidated.
6. **Can implementation proceed into CSharpFar?** **No.** First resolve force-termination recovery and Windows validation; then complete physical resize/scroll and flicker checks. If hostile same-user child processes are in scope, establish stronger authorization than environment scrubbing plus socket-only access. The current evidence supports the buffer-isolation premise on one macOS Kitty version, but does not meet the full acceptance criteria.

## References

- [PR #60: Snapshot-Based Screen Composition spike](https://github.com/DimonSmart/CSharpFar/pull/60)
- [CI run 49303881892](https://github.com/DimonSmart/CSharpFar/actions/runs/49303881892)
- [PR #59: Capture/Restore results and lost-row regression](https://github.com/DimonSmart/CSharpFar/pull/59)
- [Kitty Remote Control: fine-grained permissions](https://sw.kovidgoyal.net/kitty/remote-control/#fine-grained-permissions-for-remote-control)
