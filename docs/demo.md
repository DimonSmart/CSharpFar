# Demo Mode

Normative requirements: [isolated Demo Mode](../.idd/intent/IDD-0087.spec-isolated-demo-mode.md)
and [deterministic demo recording](../.idd/intent/IDD-0088.spec-deterministic-demo-recording.md).
This page is the operational guide for running them.

Demo Mode exists for safe, reproducible product walkthroughs. CSharpFar imports
the fixture once, exposes it as the logical root `/`, and discards every
runtime mutation when the session ends.

## Manual run

Run demo mode with:

```text
csharpfar --demo <fixture-directory>
```

Example:

```text
csharpfar --demo ./docs/demo/filesystem
```

## Isolation model

- The fixture directory is read once at startup.
- The runtime file system exists only in memory and uses `/` as its logical root.
- All file changes are discarded when the session exits.
- External shell commands are disabled.
- External file launching is disabled.
- Remote filesystem modules (FTP/FTPS and SFTP) are disabled. The Processes and Ports and Network Traffic screens use synthetic demo data, never live collection.
- Demo session settings and histories are isolated from the user's normal configuration.

The physical fixture is never the live runtime state. Viewer, editor, copy,
rename, and other panel operations work only against the imported in-memory
snapshot.

## Fixture layout

The canonical README demo fixture lives in [`demo/filesystem`](demo/filesystem).
It models an AI-course professor workspace with:

- lecture drafts in `01-Lectures/`;
- incoming and reviewed student submissions in `02-Assignments/`;
- grading criteria in `02-Assignments/03-Rubrics/`;
- research notes in `03-Research/`;
- archived course notes and a reproducible ZIP fixture in `04-Archive/`;
- a small Python evaluation helper, Markdown tables and the professor’s walkthrough notes.

## What the walkthrough shows

The [2½-minute animation](images/csharpfar-demo.gif) and [MP4](images/csharpfar-demo.mp4)
use the actual application, with short explanations written in the built-in editor:

1. **Read and inspect** — Markdown heading/table presentation, Raw and Hex, text search.
2. **Edit and navigate** — Python syntax highlighting, Go to line, save, Quick View.
3. **Organize submissions** — two independent panels, multi-selection, destination-template preview and batch copy, move, create a folder and file, rename and delete confirmation.
4. **Open an archive** — navigate a ZIP, view its README and copy a file into the in-memory destination panel.
5. **Diagnose** — filtered Processes and Ports, Network Traffic with labeled synthetic data.

Local-only comparison/search, live remote connections and live system diagnostics are not simulated as successful operations.

## Documentation recording

Demo Mode is the supported source of truth for README and documentation
recordings because it isolates the walkthrough from the user's real file
system and configuration.

The removed VHS-based recording flow is no longer supported. It depended on an
external browser-hosted terminal-video stack, which made reproduction sensitive
to non-product tooling, Linux desktop libraries, terminal rendering quirks, and
environment-specific timing.

The replacement is the product-owned `CSharpFar.DemoRecorder`. It drives the
application through its own input model, captures committed frames from a
recording console driver, and renders repository-owned PNG, GIF, and MP4 demo
artifacts from the same product UI that users see.

The recorder requires .NET 10, FFmpeg on PATH, and a monospaced font (the canonical scenario uses DejaVu Sans Mono). It can run without a terminal window.

Run the recorder manually with:

```powershell
pwsh ./scripts/demo/generate-demo-assets.ps1
```

Or pass explicit paths:

```powershell
pwsh ./scripts/demo/generate-demo-assets.ps1 `
  -Fixture docs/demo/filesystem `
  -Scenario scripts/demo/readme-demo.json `
  -Output artifacts/demo
```

The recorder is intentionally manual. Demo-asset generation is not part of the
default build, test, or publish flow.

Alternatively, without PowerShell:

```bash
dotnet run --project src/CSharpFar.DemoRecorder -c Release -- \
  --fixture docs/demo/filesystem --scenario scripts/demo/readme-demo.json --output artifacts/demo
```

The implementation is in `src/CSharpFar.DemoRecorder`; the canonical
scenario is `scripts/demo/readme-demo.json`. The recorder uses the same
isolated startup as `--demo`, captures committed application frames, waits for
named screen content before sending input after async operations, renders
PNG/GIF/MP4, and verifies that the fixture files and directories are unchanged.
The script includes keyboard input and a real pointer click on the template
preview. Archive navigation derives its contents from the imported demo bytes;
any archive scratch storage is transient, not the physical fixture.
Replace the two media files under `docs/images/` after reviewing the output.
