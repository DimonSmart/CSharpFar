using System.Diagnostics;
using System.Runtime.Versioning;
using CSharpFar.Console;
using CSharpFar.Console.Ansi;
using CSharpFar.Console.Models;

// Disposable synthetic terminal only. This experiment is not invoked by CSharpFar.
internal static class SnapshotCompositionSpike
{
    private const string PopupMarker = "CSF_SPIKE_POPUP";
    private const string ChildMarker = "CSF_SPIKE_CHILD";
    private const string FixtureMarker = "CSF_FIXTURE";

    internal static async Task<int> RunKittyAsync()
    {
        string? output = Environment.GetEnvironmentVariable("CSF_KITTY_TEST_OUTPUT");
        string? socket = Environment.GetEnvironmentVariable("CSF_KITTY_TEST_SOCKET");
        if (output is null || socket is null ||
            Environment.GetEnvironmentVariable("CSF_KITTY_SYNTHETIC") != "1" ||
            Environment.GetEnvironmentVariable("KITTY_LISTEN_ON") != "unix:" + socket ||
            Console.IsOutputRedirected || Console.IsInputRedirected ||
            !int.TryParse(Environment.GetEnvironmentVariable("KITTY_WINDOW_ID"), out int id))
            return 2;

        var report = new List<string> { "# Snapshot composition spike — real Kitty" };
        int exit = 1;
        string stage = "startup";
        try
        {
            int cols = int.Parse(Environment.GetEnvironmentVariable("CSF_KITTY_TEST_COLS")!);
            int rows = int.Parse(Environment.GetEnvironmentVariable("CSF_KITTY_TEST_ROWS")!);
            using var driver = OperatingSystem.IsMacOS()
                ? AnsiTerminalConsoleDriver.CreateMacOs(false)
                : AnsiTerminalConsoleDriver.CreateLinux(false);
            var client = new KittyRemoteClient(socket, id, TimeSpan.FromSeconds(2));

            void Barrier()
            {
                Require(driver.TrySynchronizeOutput(timeoutMilliseconds: 1000), "CPR synchronization failed");
            }

            async Task<string> Remote(params string[] args)
            {
                var start = new ProcessStartInfo("kitten")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
                };
                foreach (string a in new[] { "@", "--to", "unix:" + socket }.Concat(args))
                    start.ArgumentList.Add(a);
                using var process = Process.Start(start) ?? throw new InvalidOperationException("kitten start failed");
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await process.WaitForExitAsync(deadline.Token); }
                catch (OperationCanceledException) { process.Kill(true); throw; }
                await stderr;
                Require(process.ExitCode == 0, "Kitty test control failed: " + args[0]);
                return await stdout;
            }

            async Task<string> History() => await Remote("get-text", "--match", "id:" + id,
                "--extent", "all", "--ansi", "--add-wrap-markers");

            async Task Confirm(bool alternate)
            {
                Barrier();
                var identity = await client.GetWindowIdentityAsync();
                Require(identity.AlternateScreen == alternate, "Terminal did not confirm expected buffer");
            }

            async Task WaitSize(int w, int h)
            {
                var timer = Stopwatch.StartNew();
                while (timer.Elapsed < TimeSpan.FromSeconds(5))
                {
                    var v = driver.GetViewport();
                    var state = await client.GetWindowIdentityAsync();
                    if (v.Width == w && v.Height == h && state.Columns == w && state.Rows == h)
                    {
                        await Task.Delay(150);
                        var again = driver.GetViewport();
                        if (again.Width == w && again.Height == h) return;
                    }
                    await Task.Delay(30);
                }
                throw new InvalidOperationException($"Resize did not reach {w}x{h}");
            }

            async Task Resize(int w, int h, bool wait = true)
            {
                await Remote("resize-os-window", "--match", "id:" + id, "--unit", "cells",
                    "--width", w.ToString(), "--height", h.ToString());
                if (wait) await WaitSize(w, h);
            }

            async Task<KittyTextSnapshot> Capture()
            {
                Barrier();
                var state = await client.GetViewportStateAsync(capture: true);
                var v = driver.GetViewport();
                Require(state.IsAtBottom && state.Screen is not null &&
                    state.Identity.Columns == v.Width && state.Identity.Rows == v.Height,
                    "Unsafe capture or changed geometry");
                return KittyTextSnapshot.Parse(state.Screen!, v.Width, v.Height);
            }

            void Fixture(int width, int height)
            {
                // Test-only reset: never called by the popup or on a user's terminal.
                driver.WriteRawControl("\x1b[0m\x1b[2J\x1b[3J\x1b[H");
                for (int y = 0; y < height * 2; y++)
                    driver.WriteRawControl($"history-{y:D3}\r\n");
                for (int y = 0; y < 12; y++)
                {
                    string prefix = $"{FixtureMarker}-{y:D2} Кириллица 界 e\u0301 😀 ";
                    driver.WriteRawControl("\x1b[31m" + prefix + "\x1b[38;5;202m" +
                        new string((char)('a' + y), Math.Min(width - 40, 65)) +
                        "\x1b[48;2;15;40;90m END\x1b[0m\r\n");
                }
                driver.WriteRawControl("prompt> synthetic-command\x1b[1;1H");
                Barrier();
            }

            string Popup(int i) => $"\x1b[4;5H\x1b[44;97m{PopupMarker} {i:D3}\x1b[0m\x1b[1;1H";

            async Task Open(string frame)
            {
                driver.EnterApplicationScreen();
                await Confirm(true);
                driver.WriteRawControl(frame);
            }

            async Task Close()
            {
                driver.LeaveApplicationScreen();
                await Confirm(false);
            }

            // The child may be started before Kitty's socket is listening.
            var startup = Stopwatch.StartNew();
            while (true)
            {
                try { await client.GetWindowIdentityAsync(); break; }
                catch (Exception ex) when ((ex is System.Net.Sockets.SocketException or IOException or OperationCanceledException)
                    && startup.Elapsed < TimeSpan.FromSeconds(10)) { await Task.Delay(100); }
            }

            await WaitSize(cols, rows);
            stage = "stable fixture";
            Fixture(cols, rows);
            var baseline = await Capture();
            string baselineText = await client.GetTextAsync();
            string history = await History();
            Require(history.Contains(FixtureMarker + "-00") && history.Contains(FixtureMarker + "-11") &&
                history.Contains("history-000"), "Fixture/scrollback missing before test");
            var opens = new List<double>();
            var updates = new List<double>();
            for (int i = 0; i < 100; i++)
            {
                stage = $"cycle {i + 1}";
                var watch = Stopwatch.StartNew();
                var snap = await Capture();
                Require(baseline.SamePhysicalContent(snap), "Main changed before popup");
                string frame = snap.BuildAlternateVisualFrame();
                try
                {
                    await Open(frame);
                    driver.WriteRawControl(Popup(i));
                    Barrier();
                    opens.Add(watch.Elapsed.TotalMilliseconds);
                    if (i == 0)
                    {
                        string shown = await client.GetTextAsync();
                        Require(shown.Contains(PopupMarker) && shown.Contains(FixtureMarker),
                            "Alternate screen lacks copy or popup");
                    }

                    watch.Restart();
                    driver.WriteRawControl(Popup(i + 100));
                    Barrier();
                    updates.Add(watch.Elapsed.TotalMilliseconds);
                }
                finally { await Close(); }
                Require(baselineText == await client.GetTextAsync(), "Main screen differs after popup");
            }
            Require(history == await History(), "Main scrollback differs after 100 cycles");
            opens.Sort();
            updates.Sort();
            report.Add($"- PASS: {cols}x{rows}, 100 cycles; exact main screen and history equality; open p95 {opens[94]:F2} ms, update p95 {updates[94]:F2} ms (CPR included).");

            stage = "scrollback";
            await client.ScrollToTopForTestAsync();
            var scrolled = await client.GetViewportStateAsync(capture: true);
            Require(!scrolled.IsAtBottom && scrolled.ScrolledBy > 0 && scrolled.Screen is null, "Scrolled capture not refused");
            await client.ScrollToBottomAsync();
            Require(history == await History(), "Scroll operation changed history");
            report.Add("- PASS: detached viewport capture refused; history unchanged.");

            // Compare against a separately reset main-only fixture with identical
            // resize operations. Test at 120x40 once; the stable matrix covers all sizes.
            if (cols == 120 && rows == 40)
            {
                async Task<(string Screen, string History)> ResizeScenario(bool composed, (int W, int H)[] sizes, bool rapid)
                {
                    await Resize(120, 40);
                    Fixture(120, 40);
                    var snapshot = await Capture();
                    try
                    {
                        if (composed)
                        {
                            await Open(snapshot.BuildAlternateVisualFrame());
                            driver.WriteRawControl(Popup(1));
                            Barrier();
                        }
                        foreach (var size in sizes)
                            await Resize(size.W, size.H, !rapid);
                        await WaitSize(120, 40);
                    }
                    finally { if (composed) await Close(); }
                    Barrier();
                    return (await client.GetTextAsync(), await History());
                }

                foreach (var test in new[]
                {
                    (Name: "width 120→80→120", Sizes: new[] { (80, 40), (120, 40) }, Rapid: false),
                    (Name: "height 40→24→40", Sizes: new[] { (120, 24), (120, 40) }, Rapid: false),
                    (Name: "rapid mixed resize", Sizes: new[] { (80, 24), (100, 30), (120, 40) }, Rapid: true)
                })
                {
                    stage = test.Name;
                    var control = await ResizeScenario(false, test.Sizes, test.Rapid);
                    var composed = await ResizeScenario(true, test.Sizes, test.Rapid);
                    Require(control == composed, "Main screen/history differs from resize control");
                    Require(!composed.History.Contains(PopupMarker), "Popup leaked to scrollback");
                    for (int i = 0; i < 12; i++)
                        Require(composed.History.Contains($"{FixtureMarker}-{i:D2}"), "Fixture row lost after resize");
                    report.Add("- PASS: " + test.Name + "; main and history exactly equal to control; all fixture markers retained.");
                }
            }

            stage = "child";
            var childSnapshot = await Capture();
            try
            {
                await Open(childSnapshot.BuildAlternateVisualFrame());
                driver.WriteRawControl(Popup(1));
                Barrier();
            }
            finally { await Close(); }
            using (driver.EnterChildProcessConsoleMode())
            {
                var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add("printf '\\r\\n" + ChildMarker + "\\r\\n'");
                start.Environment.Remove("KITTY_LISTEN_ON");
                start.Environment.Remove("KITTY_WINDOW_ID");
                using var child = Process.Start(start) ?? throw new InvalidOperationException("child start failed");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await child.WaitForExitAsync(deadline.Token);
                Require(child.ExitCode == 0, "Child failed");
            }
            await Confirm(false);
            string final = await History();
            Require(final.Contains(ChildMarker) && !final.Contains(PopupMarker), "Child output missing or popup in main");
            report.Add("- PASS: inherited stdout child output in main; no popup marker in history.");
            exit = 0;
        }
        catch (Exception ex)
        {
            report.Add($"- FAIL at {stage}: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Directory.CreateDirectory(output);
            File.WriteAllLines(Path.Combine(output, "report.md"), report);
            File.WriteAllText(Path.Combine(output, "exit-code"), exit.ToString());
        }
        return exit;
    }

    internal static int RunWindows(string output)
    {
        if (!OperatingSystem.IsWindows() ||
            Environment.GetEnvironmentVariable("CSF_SNAPSHOT_SPIKE") != "1")
            return 2;
        if (Console.IsOutputRedirected || Console.IsInputRedirected)
        {
            File.WriteAllText(output, "- FAIL: No independent interactive Windows console.");
            return 2;
        }
        return RunWindowsConsole(output);
    }

    [SupportedOSPlatform("windows")]
    private static int RunWindowsConsole(string output)
    {
        var report = new List<string> { "# Snapshot composition spike — isolated Windows console" };
        int exit = 1;
        string stage = "startup";
        try
        {
            using var driver = new SystemConsoleDriver();
            Require(driver.IsSupported && driver.SupportsPhysicalScreenCapture, "Independent VT buffer/capture unavailable");
            var viewport = driver.GetViewport();
            Require(viewport.Width >= 40 && viewport.Height >= 12, "Console viewport too small");
            report.Add($"- Actual viewport: {viewport.Width}x{viewport.Height}");
            var rect = new Rect(0, 0, viewport.Width, viewport.Height);
            Console.Clear();
            for (int y = 0; y < 10; y++)
                Require(driver.TryWriteAtViewport(viewport, 0, y, $"{FixtureMarker}-{y:D2} color", ConsoleColor.Yellow,
                    ConsoleColor.DarkBlue, TextAttributes.None), "Fixture write failed");
            var baseline = driver.Capture(rect);
            Require(baseline.Cells[0, 0].Character == 'C', "Fixture capture failed");

            for (int i = 0; i < 100; i++)
            {
                stage = $"cycle {i + 1}";
                var snap = driver.Capture(rect);
                Require(Equal(baseline, snap), "Main changed before composition");
                try
                {
                    driver.EnterApplicationScreen();
                    Require(driver.IsApplicationScreenActive, "Driver did not enter alternate");
                    var alt = driver.GetViewport();
                    Require(alt.Width == viewport.Width && alt.Height == viewport.Height, "Geometry changed on entry");
                    Require(!Equal(snap, driver.Capture(rect)), "Physical capture still sees main (or alternate not blank)");
                    for (int y = 0; y < alt.Height; y++)
                    {
                        int x = 0;
                        while (x < alt.Width)
                        {
                            var first = snap.Cells[y, x];
                            int end = x + 1;
                            while (end < alt.Width && snap.Cells[y, end].Foreground == first.Foreground &&
                                snap.Cells[y, end].Background == first.Background &&
                                snap.Cells[y, end].Attributes == first.Attributes) end++;
                            var chars = new char[end - x];
                            for (int n = x; n < end; n++) chars[n - x] = snap.Cells[y, n].Character;
                            Require(driver.TryWriteAtViewport(alt, x, y, chars, first.Foreground, first.Background,
                                first.Attributes), "Alternate frame write failed");
                            x = end;
                        }
                    }
                    Require(driver.Capture(rect).Cells[0, 0].Character == 'C', "Copy absent in alternate");
                    Require(driver.TryWriteAtViewport(alt, 4, 3, PopupMarker, ConsoleColor.White,
                        ConsoleColor.Blue, TextAttributes.None), "Popup write failed");
                    Require(driver.Capture(rect).Cells[3, 4].Character == 'C', "Popup absent");
                    Require(driver.TryWriteAtViewport(alt, 4, 3, "UPDATED", ConsoleColor.White,
                        ConsoleColor.Blue, TextAttributes.None), "Popup update failed");
                    Require(driver.Capture(rect).Cells[3, 4].Character == 'U', "Updated popup absent");
                }
                finally { driver.LeaveApplicationScreen(); }
                Require(Equal(baseline, driver.Capture(rect)), "Main cells changed after close");
            }
            report.Add("- PASS: 100 cycles; actual physical main cells and attributes equal after every close.");
            stage = "child";
            driver.SetCursorPosition(0, 11);
            using (driver.EnterChildProcessConsoleMode())
            {
                using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c echo " + ChildMarker)
                    { UseShellExecute = false }) ?? throw new InvalidOperationException("child start failed");
                if (!child.WaitForExit(5000)) { child.Kill(true); throw new TimeoutException("child timed out"); }
                Require(child.ExitCode == 0, "Child failed");
            }
            var after = driver.Capture(rect);
            Require(Row(after, 11).Contains(ChildMarker), "Child output not found in main");
            report.Add("- PASS: child writes to main.");

            stage = "Windows resize capability";
            Require(Console.LargestWindowWidth >= 120 && Console.LargestWindowHeight >= 40,
                "Host cannot provide 120x40; run on a desktop console with suitable geometry");

            void Resize(int width, int height)
            {
                // Enlarge only if necessary. The resize itself is the same in
                // the control and the alternate-buffer experiment.
                if (Console.BufferWidth < width || Console.BufferHeight < height)
                    Console.SetBufferSize(Math.Max(Console.BufferWidth, width),
                        Math.Max(Console.BufferHeight, height));
                Console.SetWindowSize(width, height);
                var actual = driver.GetViewport();
                Require(actual.Width == width && actual.Height == height, "Unexpected Windows geometry");
            }

            ScreenSnapshot ResizeScenario(bool composed, (int W, int H)[] sizes)
            {
                Resize(120, 40);
                Console.Clear();
                var original = driver.GetViewport();
                var region = new Rect(0, 0, original.Width, original.Height);
                for (int y = 0; y < 12; y++)
                    Require(driver.TryWriteAtViewport(original, 0, y,
                        $"{FixtureMarker}-{y:D2} " + new string((char)('a' + y), 80),
                        ConsoleColor.Yellow, ConsoleColor.DarkBlue, TextAttributes.None), "Resize fixture write failed");
                driver.SetCursorPosition(0, 13);
                var copy = driver.Capture(region);
                try
                {
                    if (composed)
                    {
                        driver.EnterApplicationScreen();
                        var alt = driver.GetViewport();
                        Require(driver.IsApplicationScreenActive && !Equal(copy, driver.Capture(region)),
                            "Alternate not independent");
                        for (int y = 0; y < 12; y++)
                            Require(driver.TryWriteAtViewport(alt, 0, y, Row(copy, y), ConsoleColor.Yellow,
                                ConsoleColor.DarkBlue, TextAttributes.None), "Copy write failed");
                        Require(driver.TryWriteAtViewport(alt, 4, 3, PopupMarker, ConsoleColor.White,
                            ConsoleColor.Blue, TextAttributes.None), "Popup write failed");
                    }
                    foreach (var size in sizes) Resize(size.W, size.H);
                }
                finally { if (composed) driver.LeaveApplicationScreen(); }
                var returned = driver.GetViewport();
                Require(returned.Width == 120 && returned.Height == 40, "Main geometry changed on return");
                return driver.Capture(region);
            }

            foreach (var test in new[]
            {
                (Name: "width 120→80→120", Sizes: new[] { (80, 40), (120, 40) }),
                (Name: "height 40→24→40", Sizes: new[] { (120, 24), (120, 40) }),
                (Name: "mixed resize", Sizes: new[] { (80, 24), (100, 30), (120, 40) })
            })
            {
                stage = test.Name;
                var control = ResizeScenario(false, test.Sizes);
                var composed = ResizeScenario(true, test.Sizes);
                Require(Equal(control, composed), "Main cells differ from resize control");
                for (int i = 0; i < 12; i++)
                    Require(Row(composed, i).Contains($"{FixtureMarker}-{i:D2}"), "Fixture row lost");
                for (int i = 0; i < 40; i++)
                    Require(!Row(composed, i).Contains(PopupMarker), "Popup in main");
                report.Add("- PASS: Windows " + test.Name + "; visible cells equal to control.");
            }
            report.Add("- NOT RUN: Windows native scrollback, Windows Terminal and 3-size matrix. Stage 1 gate remains open.");
            exit = 0;
        }
        catch (Exception ex) { report.Add($"- FAIL at {stage}: {ex.GetType().Name}: {ex.Message}"); }
        finally
        {
            File.WriteAllLines(output, report);
        }
        return exit;
    }

    private static string Row(ScreenSnapshot snapshot, int y) =>
        new(Enumerable.Range(0, snapshot.Cells.GetLength(1)).Select(x => snapshot.Cells[y, x].Character).ToArray());

    private static bool Equal(ScreenSnapshot a, ScreenSnapshot b)
    {
        if (a.Cells.GetLength(0) != b.Cells.GetLength(0) || a.Cells.GetLength(1) != b.Cells.GetLength(1))
            return false;
        for (int y = 0; y < a.Cells.GetLength(0); y++)
            for (int x = 0; x < a.Cells.GetLength(1); x++)
                if (!a.Cells[y, x].Equals(b.Cells[y, x])) return false;
        return true;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
