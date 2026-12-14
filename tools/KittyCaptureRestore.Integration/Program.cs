using System.Diagnostics;
using CSharpFar.Console.Ansi;
using CSharpFar.Console;
using CSharpFar.Console.Models;

if (args is ["snapshot-spike-windows", var reportPath])
    return SnapshotCompositionSpike.RunWindows(reportPath);
if (args is ["snapshot-spike-exit-alt", .. var exitArgs])
    return SnapshotCompositionSpike.RunAlternateExitProbe(exitArgs.Contains("hold", StringComparer.Ordinal));
if (Environment.GetEnvironmentVariable("CSF_SNAPSHOT_SPIKE") == "1")
    return await SnapshotCompositionSpike.RunKittyAsync();

string? output = Environment.GetEnvironmentVariable("CSF_KITTY_TEST_OUTPUT");
string? socket = Environment.GetEnvironmentVariable("CSF_KITTY_TEST_SOCKET");
if (output is null || socket is null ||
    Environment.GetEnvironmentVariable("CSF_KITTY_SYNTHETIC") != "1" ||
    Environment.GetEnvironmentVariable("KITTY_LISTEN_ON") != "unix:" + socket ||
    Console.IsOutputRedirected || Console.IsInputRedirected)
    return 2;

Directory.CreateDirectory(output);
var report = new List<string> { "# Kitty production primitives: isolated synthetic screen" };
int exit = 1;
try
{
    int cols = int.Parse(Environment.GetEnvironmentVariable("CSF_KITTY_TEST_COLS")!);
    int rows = int.Parse(Environment.GetEnvironmentVariable("CSF_KITTY_TEST_ROWS")!);
    using var driver = OperatingSystem.IsMacOS()
        ? AnsiTerminalConsoleDriver.CreateMacOs(false)
        : AnsiTerminalConsoleDriver.CreateLinux(false);
    report.Add($"- Requested viewport: {cols}x{rows}");
    var startup = Stopwatch.StartNew();
    KittyCaptureProbe probe;
    do
    {
        probe = await KittyRemoteClient.ProbeAsync(true, true,
            Environment.GetEnvironmentVariable("KITTY_WINDOW_ID"),
            Environment.GetEnvironmentVariable("KITTY_LISTEN_ON"), cols, rows);
        if (probe.Client is not null || probe.Status is KittyCaptureStatus.NotApplicable or KittyCaptureStatus.Disabled)
            break;
        // Kitty can start the child before its socket/window metadata is ready.
        // Retry startup only; do not retry failed draw/restore transactions.
        await Task.Delay(100);
    } while (startup.Elapsed < TimeSpan.FromSeconds(10));
    report.Add($"- Probe: {probe.Status}: {probe.Reason}");
    var client = probe.Client ?? throw new InvalidOperationException(probe.Reason);
    var actual = driver.GetViewport();
    if (actual.Width != cols || actual.Height != rows)
        throw new InvalidOperationException($"TTY viewport {actual.Width}x{actual.Height} differs from requested {cols}x{rows}");
    void Barrier()
    {
        if (!driver.TrySynchronizeOutput())
            throw new InvalidOperationException("CPR synchronization failed");
    }
    async Task<KittyTextSnapshot> Capture() =>
        KittyTextSnapshot.Parse(await client.GetTextAsync(), cols, rows);

    driver.WriteRawControl("\x1b[0m\x1b[2J\x1b[H");
    for (int y = 1; y <= rows; y++)
        driver.WriteRawControl($"\x1b[{y};1H\x1b[38;2;80;150;220mrow {y:D3} Кириллица ─ 界 e\u0301\x1b[0m \x1b]8;;https://example.org\x1b\\link\x1b]8;;\x1b\\");
    driver.WriteRawControl("\x1b[1;1H");
    Barrier();
    await client.ScrollToBottomAsync();
    var identity = await client.GetWindowIdentityAsync();
    var initial = await client.GetViewportStateAsync(capture: true);
    if (!initial.IsAtBottom || initial.Identity != identity || initial.Screen is null)
        throw new InvalidOperationException("Viewport helper did not identify the main screen bottom");
    var baseline = KittyTextSnapshot.Parse(initial.Screen, cols, rows);
    if (!baseline.SamePhysicalContent(await Capture()))
        throw new InvalidOperationException("Atomic helper screen differs from native get-text");
    report.Add("- Synthetic baseline captured.");

    foreach (var size in new[] { (W: 24, H: 7), (W: 60, H: 14) })
    {
        var times = new List<double>();
        var region = new KittyRegion(4, rows - size.H - 2, size.W, size.H);
        for (int i = 0; i < 105; i++)
        {
            var clock = Stopwatch.StartNew();
            var before = await client.GetViewportStateAsync(capture: true);
            var original = KittyTextSnapshot.Parse(before.Screen ?? throw new InvalidOperationException("Unsafe capture"), cols, rows);
            if (!baseline.SamePhysicalContent(original))
                throw new InvalidOperationException("Baseline differs before draw");
            var lease = KittyOverlayLease.TryCreate(before.Identity, i, before.IsAtBottom, original, region)
                ?? throw new InvalidOperationException("Synthetic region rejected");
            var draw = lease.Region;
            for (int y = draw.Y; y < draw.Y + draw.H; y++)
                driver.WriteRawControl($"\x1b[{y + 1};{draw.X + 1}H\x1b[44;97m{new string('#', draw.W)}\x1b[0m");
            driver.WriteRawControl("\x1b[1;1H");
            Barrier();
            var afterDraw = await client.GetViewportStateAsync(capture: true);
            var painted = KittyTextSnapshot.Parse(afterDraw.Screen ?? throw new InvalidOperationException("Unsafe post-draw capture"), cols, rows);
            if (!lease.TryCommit(afterDraw.Identity, i, afterDraw.IsAtBottom, painted))
                throw new InvalidOperationException("Draw escaped lease");
            var beforeRestore = await client.GetViewportStateAsync(capture: true);
            var current = KittyTextSnapshot.Parse(beforeRestore.Screen ?? throw new InvalidOperationException("Unsafe pre-restore capture"), cols, rows);
            if (!lease.TryBuildRestore(beforeRestore.Identity, i, beforeRestore.IsAtBottom, current, out string? restore))
                throw new InvalidOperationException("Restore rejected");
            driver.WriteRawControl(restore!);
            Barrier();
            if (!baseline.SamePhysicalContent(await Capture()))
                throw new InvalidOperationException("Restored physical cells differ");
            if (i >= 5) times.Add(clock.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        report.Add($"- {cols}x{rows}, {size.W}x{size.H}: 100 cycles, p95 {times[94]:F2} ms.");
    }
    // Exercise the same opt-in interface used by ApplicationUiSurface.
    var overlay = (IGuardedTerminalOverlay)driver;
    overlay.Configure(true);
    var popupRect = new Rect(0, 3, cols, 2);
    var promptRect = new Rect(0, rows - 2, cols, 1);
    if (!overlay.TryPrepare(actual, popupRect, promptRect))
        throw new InvalidOperationException("Live guarded prepare failed: " + overlay.Status);
    for (int y = popupRect.Y; y < popupRect.Bottom; y++)
        driver.WriteRawControl($"\x1b[{y + 1};1H\x1b[44;97m{new string('#', cols)}\x1b[0m");
    driver.WriteRawControl($"\x1b[{promptRect.Y + 1};1Hprompt updated\x1b[2;1H");
    if (!overlay.TryCommit())
        throw new InvalidOperationException("Live guarded commit failed: " + overlay.Status);
    if (!overlay.TryPrepare(actual, popupRect, promptRect))
        throw new InvalidOperationException("Live guarded update prepare failed: " + overlay.Status);
    for (int y = popupRect.Y; y < popupRect.Bottom; y++)
        driver.WriteRawControl($"\x1b[{y + 1};1H\x1b[44;97m{new string('*', cols)}\x1b[0m");
    driver.WriteRawControl($"\x1b[{promptRect.Y + 1};1Hprompt changed\x1b[2;1H");
    if (!overlay.TryCommit() || !overlay.TryRemove())
        throw new InvalidOperationException("Live guarded update/restore failed: " + overlay.Status);
    var afterOverlay = await Capture();
    if (baseline.Difference(afterOverlay, new KittyRegion(0, 3, cols, 2)) != 0 ||
        baseline.Difference(afterOverlay, new KittyRegion(0, rows - 2, cols, 1)) == 0)
        throw new InvalidOperationException("Guarded interface restored wrong cells");
    overlay.Configure(false);
    report.Add("- Production driver interface: open, same-size update, close, and command-line preservation verified.");

    // Generate real history, open a guarded popup, and detach its viewport.
    // No restore may be issued until the original screen is verified again.
    // Explicit scroll transitions on loaded Xvfb runners are not the hot capture path.
    var scrollClient = new KittyRemoteClient(socket, identity.Id, TimeSpan.FromMilliseconds(500));
    driver.WriteRawControl($"\x1b[{rows};1H" + string.Concat(Enumerable.Repeat("\r\nHISTORY", rows + 5)) + "\x1b[1;1H");
    Barrier();
    await scrollClient.ScrollToBottomAsync();
    var atBottom = await scrollClient.GetViewportStateAsync(capture: true);
    var originalScreen = KittyTextSnapshot.Parse(atBottom.Screen!, cols, rows);
    var leaseForScroll = KittyOverlayLease.TryCreate(atBottom.Identity, 1000, atBottom.IsAtBottom, originalScreen, new KittyRegion(0, 1, 10, 2))
        ?? throw new InvalidOperationException("Scroll test lease rejected");
    driver.WriteRawControl("\x1b[2;1H##########\x1b[3;1H##########\x1b[1;1H");
    Barrier();
    var popup = await scrollClient.GetViewportStateAsync(capture: true);
    var popupScreen = KittyTextSnapshot.Parse(popup.Screen!, cols, rows);
    if (!leaseForScroll.TryCommit(popup.Identity, 1000, popup.IsAtBottom, popupScreen))
        throw new InvalidOperationException("Scroll test draw failed");
    await scrollClient.ScrollToTopForTestAsync();
    var scrolled = await scrollClient.GetViewportStateAsync(capture: true);
    if (scrolled.IsAtBottom || scrolled.ScrolledBy <= 0 || scrolled.Screen is not null ||
        leaseForScroll.TryBuildRestore(scrolled.Identity, 1000, scrolled.IsAtBottom, popupScreen, out _))
        throw new InvalidOperationException("Scrolled viewport accepted");
    var stillScrolled = await scrollClient.GetViewportStateAsync(capture: false);
    if (stillScrolled.ScrolledBy != scrolled.ScrolledBy)
        throw new InvalidOperationException("Read-only helper moved the viewport");
    await scrollClient.ScrollToBottomAsync();
    var returned = await scrollClient.GetViewportStateAsync(capture: true);
    if (!leaseForScroll.TryBuildRestore(returned.Identity, 1000, returned.IsAtBottom,
        KittyTextSnapshot.Parse(returned.Screen!, cols, rows), out string? returnedRestore))
        throw new InvalidOperationException("Returning to unchanged popup did not permit restoration");
    driver.WriteRawControl(returnedRestore!);
    Barrier();
    if (!originalScreen.SamePhysicalContent(await Capture()))
        throw new InvalidOperationException("Restoration after scrollback changed physical content");
    report.Add("- Real scrollback: detached capture refused, no scroll caused by query, guarded restore verified after return.");
    driver.EnterApplicationScreen();
    Barrier();
    var alternate = await scrollClient.GetViewportStateAsync(capture: true);
    if (!alternate.Identity.AlternateScreen || alternate.IsAtBottom || alternate.Screen is not null)
        throw new InvalidOperationException("Alternate screen capture accepted");
    driver.LeaveApplicationScreen();
    report.Add("- Alternate screen: capture refused.");
    exit = 0;
}
catch (Exception ex)
{
    // This harness owns synthetic output only. Report the failing stage and stack;
    // production transport diagnostics still never include captured screen text.
    report.Add("- FAIL: " + ex);
}
finally
{
    File.WriteAllLines(Path.Combine(output, "report.md"), report);
    File.WriteAllText(Path.Combine(output, "exit-code"), exit.ToString());
}
return exit;
