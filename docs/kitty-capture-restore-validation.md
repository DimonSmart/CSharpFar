# Kitty Capture/Restore macOS validation

**Recommendation: keep Capture/Restore disabled by default; the implementation is not production-ready.** Kitty 0.51.1 now launches and the supported, stable-geometry path passed live tests in the Release CSharpFar app. The run also reproduced output corruption after resize reflow (P0) and a stale popup after a long, fast command paste at 80×24 (P2). The opt-in setting remains `false` by default.

## Test environment

| Item | Observed value |
| --- | --- |
| Date | 2026-12-14 (Europe/Madrid) |
| macOS | 27.2.1, build 26B131, arm64 |
| Kitty | 0.51.1, Homebrew cask; upgraded from 0.49.2 for this validation |
| .NET SDK / runtime | 10.0.400 / 10.0.11 |
| CSharpFar code under test | `ce88551de2b9c17b01fb9436dbe3a110aac52609` |
| PR #58 merge | `eaa6132d0409f4c174143b27ac6831ccce8c9184` (ancestor of tested code) |
| Pre-PR comparison | `e815d6a7ae358a6ed1f11f826794d3fa3182a3bb` |
| Validation branch | `codex/kitty-capture-restore-macos-validation` |

Kitty was verified with `codesign --verify --deep --strict` and Gatekeeper assessment after upgrade. Tests ran against copied macOS Release apphosts in portable mode, with separate temporary settings for `kittyScreenCaptureEnabled: false` and `true`. Kitty used `--config NONE`, `allow_remote_control=socket-only`, a dedicated Unix socket per test instance, and `pixel_scroll=no` except in the explicit pixel-scroll refusal test. Kitty was launched with an allowlisted environment. No permanent Kitty configuration was changed and global `allow_remote_control=yes` was not enabled. The reviewed read-only `csharpfar_viewport.py` helper was installed in the temporary Kitty config directory.

The temporary validation directory and Kitty config directory were mode `0700`. Kitty created the test socket as owner `501`, mode `0755` (`srwxr-xr-x`); group/other have no write permission, and the private parent prevents traversal. These observations apply to the temporary socket only. Raw captures and timing samples remain in the local temporary test directory and are not committed because they contain machine paths. No confidential terminal data was used.

Kitty’s native window could not be opened through the computer-use interface, and `screencapture -l` could not capture it. No screenshots are attached. Physical screen comparisons use Kitty `get-text` and the read-only helper capture, including ANSI attributes, spaces, wrap markers, cursor metadata, geometry, alternate-screen state, and scroll offset.

## Checks performed

The following checks ran against the actual CSharpFar macOS Release apphost inside Kitty 0.51.1. The Kitty integration executable itself was not run on macOS; CI results below were supplied by the requester and were not rerun.

| Scenario | Result | Evidence |
| --- | --- | --- |
| Capture enabled: hidden mode, history matches, colored multi-line underlay | **Passed** | Popup displayed over existing main-buffer output; helper capture after Escape matched all serialized physical rows outside the command-line row. |
| Prompt text and cursor while popup is open/closed | **Passed** | Current command text remained in the managed row; Escape closed the popup while retaining the typed text. Kitty cursor metadata was read before and after. |
| Popup open, one-match shrink, Backspace re-expansion, Escape close | **Passed** | Repeated 100 times at 120×40; observed match counts `2 → 1 → 2 → 0`. |
| 100 open/update/close cycles at 80×24 | **Passed** | Five warmups plus 100 measured live-app cycles; no timeout, restore refusal, or changed physical rows outside the prompt in the recorded run. |
| 100 open/update/close cycles at 120×40 | **Passed** | Five warmups plus 100 measured cycles; Kitty capture showed exact equality outside the prompt after each close. A second 100-cycle run also included Backspace re-expansion with the same result. |
| 100 open/update/close cycles at 200×60 | **Passed** | Five warmups plus 100 measured live-app cycles; exact serialized screen equality outside the prompt. |
| Repeated-cycle artifact accumulation | **Passed for stable geometry** | No frame or row differences accumulated in the three stable-geometry cycle runs. This does not cover resize/reflow. |
| Enter, selection, Delete, Backspace, no matches | **Passed** | Enter retained existing completion semantics; Delete removed the selected history record; Backspace updated matches; a no-match suffix closed the popup without changing other rows. |
| Ctrl+O while popup is open; external command at 120×39 | **Passed** | Panels returned without a frame artifact; ordinary external command output was not contaminated in the observed 120×39 case. |
| External command after long fast paste at 80×24 | **Failed (P2)** | Reproduced below: popup frame remained after the command returned. |
| Capture disabled, visible-panel completion | **Passed** | Ordinary visible-panel history completion remained available in the live CSharpFar app. |
| Capture disabled, hidden-mode completion | **Passed (safe suppression)** | No popup was drawn when physical Capture was unavailable. The pre-PR control displayed a popup but could not restore the buffer, so restoring that behavior would reintroduce screen corruption. |
| Pre-PR hidden-mode control at `e815d6a` | **Failed as a correct-restoration baseline** | Popup appeared; after Escape its frame remained physically recorded over the main buffer. |
| `pixel_scroll=yes` | **Passed (safe refusal)** | Kitty reported pixel scrolling; CSharpFar did not draw the popup, and physical rows outside the prompt stayed identical. |
| Scrollback while popup is open; return without input | **Passed** | After 240 output lines, Kitty reported `scrolled_by=251`; scrolling to the top remained there for two seconds, and a Remote Control scroll-to-end returned to the bottom. |
| Return from scrollback by typing; first key preservation | **Passed** | The first typed `x` was present in the prompt after returning to the bottom; no-match completion did not consume it. |
| Up, Down, Escape, Enter, Ctrl+O after scrollback | **Passed** | Each input returned to the bottom and was handled by CSharpFar; Ctrl+O returned to the panel alternate screen. |
| Shift/Alt/Ctrl individual press and release; mouse selection in scrollback | **Not tested** | No physical mouse automation was available. |
| Background panel refresh while scrolled | **Not tested** | No automatic bottom return was observed during the two-second scroll check; a controlled panel-refresh-under-scroll test was not performed. |
| Width reflow with popup open | **Failed (P0)** | Reproduced below. |
| Height-only, simultaneous, rapid resize, maximize/restore, resize during popup update, resize while scrolled | **Not tested** | The width reflow failure is already sufficient to block production acceptance. |
| Standard/256/TrueColor ANSI, defaults, bold/dim/italic/underline/reverse; Cyrillic, Spanish ñ, combining `é`, CJK `界`, box drawing, OSC 8 hyperlink | **Passed for tested fixture** | Exact ANSI physical-screen serialization was restored outside the prompt. Only a single underline style was exercised live. |
| Tab character | **Passed (safe refusal)** | Kitty’s capture included a literal tab; the popup was refused before drawing and the physical underlay remained identical outside the prompt. |
| Composite ZWJ emoji `👩‍💻` | **Passed (safe refusal)** | Capture included the format character; the popup was refused before drawing and the physical underlay remained identical outside the prompt. |
| Other emoji, underline styles 0–5, full-width rows, all wrap positions, empty/trailing-space combinations | **Not tested** | Parser/source coverage is not treated as proof of physical Kitty restoration. |
| Fast typing, held keys, large paste under CPU load, concurrent resize/capture, unavailable socket, delayed/unexpected replies | **Not tested** | The long 80×24 paste case below was tested without injected CPU or socket faults. |
| CPR synchronization failure / timeout during stable cycles | **Passed in measured cycles** | No CPR/Remote Control timeout occurred in the 100-cycle runs. Internal parser and CPR synchronization time were not instrumented separately. |
| macOS Terminal.app, SwiftTerm GUI host, other ANSI terminals, Windows Terminal/classic Console | **Not tested** | No platform result is inferred from source or CI. |
| Kitty screenshot | **Blocked** | Native-window screenshot access was denied; Kitty API captures were used instead. |

### Live resize failure (P0)

1. In Kitty 0.51.1 with Capture enabled, keep CSharpFar at the bottom of the main buffer and print 12 colored rows of 100 columns so they fit at 120 columns.
2. Hide the panels, open the two-match completion popup, and change the Kitty window width from 120 to 80 cells while leaving height unchanged.
3. The popup frame wrapped during Kitty reflow. Escape did not remove it; duplicate prompt fragments appeared.
4. Resize back to 120 columns. The captured scrollback contained only 8 of the original 12 fixture rows, with popup frame glyphs in scrollback.

This is actual content loss and stale-frame residue. `TerminalSurfaceController.BeginHiddenResize()` invalidates the lease because its saved coordinates refer to the old geometry. Kitty reflows wrapped lines and provides no stable cell lineage to map the old snapshot to the new screen. Restoring those coordinates can overwrite unrelated output; clearing the whole display is not an acceptable workaround. A safe fix needs an overlay outside the reflowing main buffer or a Kitty API that provides stable cell mapping and a verified post-reflow transaction. Keep Capture/Restore disabled for sessions where resize may occur.

### Long paste failure (P2)

1. Use Kitty at 80×24 with Capture enabled and `pixel_scroll=no`.
2. Seed history with `sh /private/tmp/<test-dir>/simple-fixture.sh #kitty-long-a` and `sh /private/tmp/<test-dir>/simple-fixture.sh #kitty-long-b`.
3. Hide panels and send `sh /private/tmp/<test-dir>/simple-fixture.sh` plus Enter as one fast Kitty `send-text` burst.
4. The child command completes and prints its fixture output. Kitty `get-text` and helper capture still show the completion frame in the main buffer after the prompt returns. Clearing the prompt and typing a new character does not remove the frame; the new `x` itself remains visible.

A shorter relative-path burst passed; the long wrapped command reproduced the stale frame. The failure was reproduced in a live 80×24 window after the separate 100-cycle stable-geometry run. No source fix was made: a failed or ambiguous verification must not authorize replay of an unverified snapshot. The safe repair requires a verified overlay transaction that completes or cancels before child output begins, followed by a regression test for the wrapped-command case.

## Terminal formats and synchronization limits

The positive fixture printed standard ANSI colors, 256-color and RGB text, default foreground/background, bold, dim, italic, single underline and reverse; Cyrillic, Spanish diacritics, a combining mark, CJK, box drawing and an OSC 8 hyperlink. The helper’s pre/post captures matched exactly outside the command-line row. The popup renderer did not approximate or rewrite those underlay rows in the tested case.

Kitty serialized a tab as a literal tab and a ZWJ emoji as a format character. Both were rejected before the popup changed cells. This is the safe outcome. Other emoji and Kitty width-policy combinations remain unproven: the snapshot parser uses a Unicode width table, and Kitty’s text response does not provide per-cell width metadata. Full-width rows, automatic wraps and every underline style were not exhaustively exercised.

The stable-geometry runs recorded zero API timeouts and zero observed restore failures. This does not prove behavior with delayed replies, external output racing between Capture/Restore, CPU pressure, or socket loss. CPR synchronization itself and internal snapshot parsing were not separately timed. The first key after the tested scrollback return was preserved; individual modifier press/release and mouse selection were not tested.

## Performance

Each value is in milliseconds. Each size used five warmup cycles followed by 100 live CSharpFar measurements. `open`, `update`, and `close` are Kitty API-observed end-to-end transitions initiated through the running application; they include Kitty CLI/process/API and polling overhead. `full cycle` is open → one-match update → close. This is not a microbenchmark of parser or CPR internals.

| Size | Phase | Min | Median | p95 | p99 | Max |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 80×24 | Open | 40.375 | 41.834 | 44.265 | 46.450 | 48.244 |
| 80×24 | Update | 122.910 | 146.046 | 152.184 | 154.600 | 171.582 |
| 80×24 | Close/Restore | 85.997 | 87.972 | 96.112 | 143.817 | 149.032 |
| 80×24 | Full cycle | 254.701 | 275.959 | 290.023 | 338.830 | 340.441 |
| 120×40 | Open | 42.305 | 43.923 | 45.949 | 54.365 | 54.646 |
| 120×40 | Update | 130.036 | 133.724 | 138.255 | 139.280 | 141.249 |
| 120×40 | Close/Restore | 41.411 | 42.832 | 46.624 | 47.719 | 49.083 |
| 120×40 | Full cycle | 216.377 | 220.499 | 228.715 | 231.505 | 233.525 |
| 200×60 | Open | 40.568 | 42.174 | 44.900 | 46.189 | 49.752 |
| 200×60 | Update | 196.688 | 200.916 | 224.911 | 236.147 | 237.670 |
| 200×60 | Close/Restore | 86.686 | 89.106 | 97.481 | 101.506 | 108.561 |
| 200×60 | Full cycle | 326.201 | 332.885 | 360.726 | 365.554 | 370.771 |

Separate Kitty Remote Control round trips, also five warmups plus 100 calls:

| Size | Operation | Min | Median | p95 | p99 | Max |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 80×24 | Viewport state | 19.333 | 19.897 | 20.832 | 23.046 | 23.440 |
| 80×24 | Screen capture | 19.278 | 20.237 | 22.914 | 23.624 | 24.044 |
| 80×24 | `get-text` | 19.094 | 19.785 | 20.362 | 20.963 | 21.334 |
| 120×40 | Viewport state | 20.027 | 20.945 | 23.548 | 23.975 | 24.285 |
| 120×40 | Screen capture | 20.040 | 21.052 | 22.059 | 25.629 | 28.334 |
| 120×40 | `get-text` | 19.596 | 20.579 | 22.714 | 23.458 | 24.082 |
| 200×60 | Viewport state | 19.566 | 20.028 | 20.691 | 21.359 | 21.832 |
| 200×60 | Screen capture | 19.422 | 20.314 | 22.695 | 24.416 | 24.828 |
| 200×60 | `get-text` | 19.170 | 19.843 | 20.961 | 23.690 | 29.410 |

Snapshot parsing, CPR output synchronization, and app-internal user-input latency were not independently instrumented. The measured transitions above include input handling and are the available end-to-end latency evidence. No explicit production latency target was found in the relevant IDD specs.

## Remote Control security review

| Area | Result |
| --- | --- |
| Test socket path permissions | **Passed for the isolated test** — private parent directory was `0700`; socket owner was the current user and group/other lacked write permission. Production Kitty socket paths still require operator validation. |
| Window identity | **Source-reviewed and live exercised** — requests match the window ID; the client compares creation timestamp, geometry and screen state through the transaction. This is client-side targeting, not server authorization. |
| Socket substitution / owner validation | **Candidate (not confirmed exploitable)** — `KITTY_LISTEN_ON` is accepted as an environment-provided Unix path without checking socket owner/mode, parent permissions or server identity. The opt-in feature defaults off and the test path was private. |
| Remote Control scope | **Finding / production limitation** — `socket-only` does not provide least privilege or an action allowlist. No password-scoped authorization or Kitty-side authorizer is implemented. |
| Child-process inheritance | **Confirmed in the live test** — a harmless external shell checked only whether Kitty variables existed, then issued read-only `get-text` to its parent Kitty socket with output discarded. The command could access the broad socket-only endpoint. |
| Diagnostic content | **Source-reviewed** — error/status construction uses stages, reasons and exception types rather than captured terminal text. The application ignores Kitty `ls` environment fields and does not log the raw response. Do not dump full `ls` responses in diagnostics because they contain window environment data. |
| Request bounds | **Source-reviewed** — 100 ms timeout for ordinary requests, 500 ms for explicit scroll, and a 16,000,000-byte response cap. |
| Multiple Kitty instances | **Partially tested** — test instances used distinct sockets. An explicit unauthorized cross-instance/window access attempt was **Not tested**. |

Kitty documents password-scoped authorization and `is_cmd_allowed` scripts. A production solution should authorize only the required metadata, `get-text`, the exact read-only helper operation, and a constrained scroll request. It also needs to prevent launched child commands from inheriting access to the broad Remote Control socket, or move the client to a dedicated restricted descriptor/channel. Removing environment variables alone is not server-side authorization.

## Regression comparison and automated evidence

| Path | Result |
| --- | --- |
| Current macOS Release host build | **Passed** — 0 warnings, 0 errors on the tested source commit. |
| Targeted Kitty transport/snapshot/reply-router tests | **Passed** — 24/24. |
| `ApplicationUiSurfaceTests` | **Passed** — 45/45. |
| `ScreenRendererTests` | **Passed** — 31/31. |
| GitHub Actions | **Not rerun** — the requester reported Windows/Linux/macOS unit jobs and Linux Kitty integration passing. |
| macOS run of `tools/KittyCaptureRestore.Integration` | **Not tested** — direct live CSharpFar app tests were used instead. |
| Capture off, visible mode | **Passed** — live visible-panel completion remained functional. |
| Capture off, hidden mode vs pre-PR | **Passed with safe suppression** — current code does not draw an unrestorable popup. The pre-PR control did draw one but Escape left it physically over the main screen. No correctly restored pre-PR hidden popup behavior was found to recover. |
| macOS Terminal.app / SwiftTerm GUI | **Not tested** |
| Other ANSI terminals | **Not tested** |
| Windows Terminal / classic Windows Console | **Not tested** |

## Defects, fixes, and readiness

No source-code changes were made. The P0 reflow case needs a different overlay ownership or stable post-reflow cell identity; replaying the old snapshot or clearing the screen would be unsafe. The P2 long-paste case remains a live, reproducible stale-frame defect. A local change must first identify the exact failed transaction stage and prove that any restore is based on a freshly verified screen; the failure path must not use an unverified snapshot.

**Can this feature be used safely now?** Only for cautious experiments in a private, trusted Kitty instance with `pixel_scroll=no`, no resize/reflow, and trusted shell commands. It is not safe for general production use because resize can lose unrelated output, long fast paste can leave popup cells, and child commands can reach an unrestricted socket-only Remote Control endpoint.

**Are there regressions with Capture disabled?** Visible completion passed. Hidden completion is suppressed safely; the pre-PR hidden popup did not restore correctly, so enabling that old behavior would reintroduce screen damage. Other terminal hosts were not tested.

**Can it be enabled by default?** No. Keep `application.kittyScreenCaptureEnabled` false.

**What is needed for production readiness?** A resize-safe overlay or verifiable post-reflow transaction; a regression-tested fix for the long wrapped paste case; server-side least-privilege Remote Control authorization and child-process isolation; broader Unicode/wrap coverage; the remaining input, mouse, scrollback and platform regression matrix; and agreed latency targets. No release or merge was performed.

### Reproducible live fixture

Use only a disposable Kitty instance with a private socket, `allow_remote_control=socket-only`, `pixel_scroll=no`, the reviewed `csharpfar_viewport.py` helper, and a portable CSharpFar copy. Seed two commands with the same prefix, then print this benign fixture before hiding panels:

```sh
printf '\033[31mANSI red\033[0m | \033[38;5;202m256 orange\033[0m | \033[38;2;12;34;56mRGB\033[0m | default fg/bg\n'
printf '\033[1mbold\033[0m \033[2mdim\033[0m \033[3mitalic\033[0m \033[4munderline\033[0m \033[7mreverse\033[0m\n'
printf 'Cyrillic Кириллица, español ñ, combining é, CJK 界, box ──\n'
printf '\033]8;;https://example.test\033\\hyperlink\033]8;;\033\\ tab follows\n'
```

Capture the hidden main-screen state with the read-only Kitty helper immediately before opening completion, while it is open, and after Escape. Compare exact ANSI cell serialization outside the managed prompt row. Repeat open → type a matching character → Backspace → Escape for 100 cycles at each requested terminal size. For the long-paste defect, use two matching absolute-path history entries whose command line exceeds 80 columns, then paste the matching wrapped command and Enter in one burst. For resize, use 100-column colored rows that reflow when changing the window from 120 to 80 columns. Never clear the full display to hide a restoration failure.
