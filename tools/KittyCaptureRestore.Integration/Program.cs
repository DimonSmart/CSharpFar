using System.Diagnostics;
using CSharpFar.Console.Ansi;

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
    var baseline = await Capture();
    report.Add("- Synthetic baseline captured.");

    foreach (var size in new[] { (W: 24, H: 7), (W: 60, H: 14) })
    {
        var times = new List<double>();
        var region = new KittyRegion(4, rows - size.H - 2, size.W, size.H);
        for (int i = 0; i < 105; i++)
        {
            var clock = Stopwatch.StartNew();
            var original = await Capture();
            if (!baseline.SamePhysicalContent(original))
                throw new InvalidOperationException("Baseline differs before draw");
            var lease = KittyOverlayLease.TryCreate(await client.GetWindowIdentityAsync(), i, true, original, region)
                ?? throw new InvalidOperationException("Synthetic region rejected");
            var draw = lease.Region;
            for (int y = draw.Y; y < draw.Y + draw.H; y++)
                driver.WriteRawControl($"\x1b[{y + 1};{draw.X + 1}H\x1b[44;97m{new string('#', draw.W)}\x1b[0m");
            driver.WriteRawControl("\x1b[1;1H");
            Barrier();
            var painted = await Capture();
            if (!lease.TryCommit(await client.GetWindowIdentityAsync(), i, true, painted))
                throw new InvalidOperationException("Draw escaped lease");
            var current = await Capture();
            if (!lease.TryBuildRestore(await client.GetWindowIdentityAsync(), i, true, current, out string? restore))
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
