using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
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
        bool securityFailure = false;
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
                string error = await stderr;
                Require(process.ExitCode == 0, "Kitty test control failed: " + args[0] +
                    (error.Length == 0 ? "" : " (" + error.Trim().Replace('\n', ' ') + ")"));
                return await stdout;
            }

            async Task<string> History() => await Remote("get-text", "--match", "id:" + id,
                "--extent", "all", "--ansi", "--add-wrap-markers");

            async Task<string> MainHistoryWhileAlternate() => await Remote("get-text", "--match", "id:" + id,
                "--extent", "alternate_scrollback", "--ansi", "--add-wrap-markers");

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
                    string prefix = $"{FixtureMarker}-{y:D2} ";
                    string content = y switch
                    {
                        0 => "\x1b[31mred \x1b[32mgreen \x1b[34mblue \x1b[36mcyan",
                        1 => "256 orange + truecolor foreground",
                        2 => "bold italic underline reverse",
                        3 => "Кириллица CJK 界 combining e\u0301 emoji 😀 🇪🇸 👩🏽",
                        4 => "pseudographics ┌─┬─┐ │ └─┴─┘",
                        5 => "OSC 8 hyperlink visible label",
                        6 => "trailing spaces:     ",
                        7 => new string((char)('a' + y), Math.Max(80, width - 8)),
                        8 => "empty line follows",
                        _ => $"fixture row {y:D2}"
                    };
                    string sgr = y switch
                    {
                        0 => "\x1b[31m",
                        1 => "\x1b[38;5;202m",
                        2 => "\x1b[1;3;4;7m",
                        _ => "\x1b[38;2;80;150;220m"
                    };
                    if (y == 6)
                        driver.WriteRawControl(sgr + prefix + content + "\x1b[0m\r\n");
                    else
                        driver.WriteRawControl(sgr + prefix + content +
                            "\x1b[48;2;15;40;90m END\x1b[0m\r\n");
                    if (y == 5)
                        driver.WriteRawControl("\x1b]8;;https://example.test\x1b\\hyperlink\x1b]8;;\x1b\\\r\n");
                    if (y == 8)
                        driver.WriteRawControl("\r\n");
                }
                driver.WriteRawControl("prompt> synthetic-command\x1b[1;1H");
                Barrier();
            }

            string Popup(int i) => $"\x1b[4;5H\x1b[44;97m{PopupMarker} {i:D3}\x1b[0m\x1b[1;1H";

            async Task VerifyFreshSnapshot(KittyTextSnapshot snapshot)
            {
                var state = await client.GetViewportStateAsync(capture: true);
                var viewport = driver.GetViewport();
                Require(state.IsAtBottom && state.Screen is not null &&
                    state.Identity.Columns == snapshot.Columns && state.Identity.Rows == snapshot.Rows &&
                    viewport.Width == snapshot.Columns && viewport.Height == snapshot.Rows,
                    "Snapshot geometry or viewport state changed before display");
                var current = KittyTextSnapshot.Parse(state.Screen!, viewport.Width, viewport.Height);
                Require(snapshot.SamePhysicalContent(current), "Main screen changed between capture and display");
            }

            async Task EnterAlternate(KittyTextSnapshot snapshot)
            {
                await VerifyFreshSnapshot(snapshot);
                driver.EnterApplicationScreen();
                await Confirm(true);
                var viewport = driver.GetViewport();
                Require(viewport.Width == snapshot.Columns && viewport.Height == snapshot.Rows,
                    "Geometry changed while entering alternate buffer");
            }

            void DrawSnapshot(KittyTextSnapshot snapshot) =>
                driver.WriteRawControl(snapshot.BuildAlternateVisualFrame());

            async Task Open(KittyTextSnapshot snapshot)
            {
                await EnterAlternate(snapshot);
                DrawSnapshot(snapshot);
            }

            async Task Close()
            {
                driver.LeaveApplicationScreen();
                await Confirm(false);
            }

            Process StartAlternateExitProcess(bool hold)
            {
                var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
                start.ArgumentList.Add(typeof(SnapshotCompositionSpike).Assembly.Location);
                start.ArgumentList.Add("snapshot-spike-exit-alt");
                if (hold) start.ArgumentList.Add("hold");
                return Process.Start(start) ?? throw new InvalidOperationException("Alternate-exit child start failed");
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
            stage = "capture failure and parser safeguards";
            bool unsafeControlRejected = false;
            try
            {
                _ = KittyTextSnapshot.Parse("\x1b]52;c;Zm9v\a\x1b[?25h\x1b[1;1H", cols, rows);
            }
            catch (NotSupportedException) { unsafeControlRejected = true; }
            Require(unsafeControlRejected, "OSC 52 from a snapshot was not rejected by the parser");

            string absentSocket = Path.Combine(Path.GetTempPath(), "csf-absent-" + Guid.NewGuid().ToString("N") + ".sock");
            var absentProbe = await KittyRemoteClient.ProbeAsync(true, true, id.ToString(), "unix:" + absentSocket, cols, rows);
            Require(absentProbe.Client is null, "Missing Remote Control socket was accepted");

            string stalledPath = Path.Combine(Path.GetTempPath(), "csf-stall-" + Guid.NewGuid().ToString("N") + ".sock");
            using (var stalledServer = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                stalledServer.Bind(new UnixDomainSocketEndPoint(stalledPath));
                stalledServer.Listen(1);
                var accepted = stalledServer.AcceptAsync();
                bool timedOut = false;
                var stalledClient = new KittyRemoteClient(stalledPath, id, TimeSpan.FromMilliseconds(150));
                try { _ = await stalledClient.GetViewportStateAsync(capture: true); }
                catch (OperationCanceledException) { timedOut = true; }
                using var stalledPeer = await accepted.WaitAsync(TimeSpan.FromSeconds(2));
                Require(timedOut, "Stalled Remote Control request did not time out");
            }
            File.Delete(stalledPath);
            bool parseFailureReported = absentProbe.Status is KittyCaptureStatus.Faulted or KittyCaptureStatus.Unavailable;
            Require(parseFailureReported, "Remote Control error was not converted to a safe unavailable status");
            report.Add("- PASS: missing Remote Control socket and stalled response both failed closed; malformed OSC 52 was rejected before visual serialization.");

            stage = "stable fixture";
            Fixture(cols, rows);
            var baseline = await Capture();
            string baselineText = await client.GetTextAsync();
            string history = await History();
            Require(history.Contains(FixtureMarker + "-00") && history.Contains(FixtureMarker + "-11") &&
                history.Contains("history-000"), "Fixture/scrollback missing before test");

            if (cols == 120 && rows == 40)
            {
                stage = "missing read-only helper";
                string? kittyConfig = Environment.GetEnvironmentVariable("KITTY_CONFIG_DIRECTORY");
                string helper = kittyConfig is null ? "" : Path.Combine(kittyConfig, "csharpfar_viewport.py");
                if (helper.Length != 0 && File.Exists(helper))
                {
                    string hiddenHelper = helper + ".disabled";
                    File.Move(helper, hiddenHelper);
                    bool refused = false;
                    try
                    {
                        try { _ = await client.GetViewportStateAsync(capture: true); }
                        catch (IOException) { refused = true; }
                    }
                    finally { File.Move(hiddenHelper, helper); }
                    Require(refused, "Capture continued when the read-only helper was missing");
                    report.Add("- PASS: missing read-only helper caused capture to fail closed without switching buffers.");
                }

                stage = "unsupported content safe refusal";
                foreach (var unsupported in new[]
                {
                    (Name: "tab", Text: "tab-before\t-tab-after"),
                    (Name: "ZWJ emoji", Text: "composite 👩‍💻")
                })
                {
                    driver.WriteRawControl("\x1b[0m\x1b[2J\x1b[3J\x1b[H" + unsupported.Text + "\r\n");
                    Barrier();
                    string observed = await client.GetTextAsync();
                    var refusal = await KittyRemoteClient.ProbeAsync(true, true, id.ToString(),
                        Environment.GetEnvironmentVariable("KITTY_LISTEN_ON"), cols, rows);
                    if (refusal.Client is not null)
                        report.Add($"- PASS: {unsupported.Name} was normalized by Kitty and accepted as ordinary visible cells.");
                    else
                        report.Add($"- PASS: {unsupported.Name} was refused before opening an alternate composition ({refusal.Status}); Kitty capture contained {observed.Length} characters.");
                    Require(!(await client.GetWindowIdentityAsync()).AlternateScreen,
                        unsupported.Name + " refusal switched terminal buffers");
                    Fixture(cols, rows);
                }
            }
            var captureTimes = new List<double>();
            var prepareTimes = new List<double>();
            var switchTimes = new List<double>();
            var initialDrawTimes = new List<double>();
            var updates = new List<double>();
            var closeTimes = new List<double>();
            int captures = 0, switches = 0, closes = 0;

            async Task<bool> TryScreenshot(string name)
            {
                if (!OperatingSystem.IsMacOS() || cols != 120 || rows != 40)
                    return false;
                try
                {
                    string path = Path.Combine(output, name + ".png");
                    _ = await Remote("screenshot", "--match", "id:" + id, path);
                    return File.Exists(path);
                }
                catch { return false; }
            }

            double P50(List<double> values)
            {
                var sorted = values.Order().ToArray();
                int middle = sorted.Length / 2;
                return sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
            }

            string Metric(string name, List<double> values)
            {
                var sorted = values.Order().ToArray();
                int p95 = Math.Clamp((int)Math.Ceiling(sorted.Length * 0.95) - 1, 0, sorted.Length - 1);
                return $"- {name}: p50 {P50(values):F2} ms, p95 {sorted[p95]:F2} ms, max {sorted[^1]:F2} ms.";
            }

            bool mainScreenshot = await TryScreenshot("main-before");
            bool alternateScreenshot = false;
            bool returnedScreenshot = false;
            if (cols == 120 && rows == 40)
                File.WriteAllText(Path.Combine(output, "main-before.ansi.txt"), baselineText);
            for (int i = 0; i < 100; i++)
            {
                stage = $"cycle {i + 1}";
                var watch = Stopwatch.StartNew();
                var snap = await Capture();
                captureTimes.Add(watch.Elapsed.TotalMilliseconds);
                captures++;
                Require(baseline.SamePhysicalContent(snap), "Main changed before popup");
                watch.Restart();
                string frame = snap.BuildAlternateVisualFrame();
                prepareTimes.Add(watch.Elapsed.TotalMilliseconds);
                try
                {
                    watch.Restart();
                    await VerifyFreshSnapshot(snap);
                    driver.EnterApplicationScreen();
                    await Confirm(true);
                    Require(driver.GetViewport().Width == snap.Columns && driver.GetViewport().Height == snap.Rows,
                        "Geometry changed while entering alternate buffer");
                    switchTimes.Add(watch.Elapsed.TotalMilliseconds);

                    watch.Restart();
                    driver.WriteRawControl(frame);
                    Barrier();
                    initialDrawTimes.Add(watch.Elapsed.TotalMilliseconds);
                    if (i == 0)
                    {
                        var altCopy = KittyTextSnapshot.Parse(await client.GetTextAsync(), cols, rows);
                        Require(snap.SameVisualCells(altCopy), "Alternate visual copy differs in text, physical cells, or SGR");
                        if (cols == 120 && rows == 40)
                            File.WriteAllText(Path.Combine(output, "alternate-copy.ansi.txt"), await client.GetTextAsync());
                    }
                    driver.WriteRawControl(Popup(i));
                    Barrier();
                    switches++;
                    if (i == 0)
                    {
                        string shown = await client.GetTextAsync();
                        Require(shown.Contains(PopupMarker) && shown.Contains(FixtureMarker),
                            "Alternate screen lacks copy or popup");
                        Require(!shown.Contains("https://example.test", StringComparison.Ordinal),
                            "Captured OSC 8 target leaked into alternate display");
                        if (cols == 120 && rows == 40)
                        {
                            File.WriteAllText(Path.Combine(output, "alternate-with-popup.ansi.txt"), shown);
                            alternateScreenshot = await TryScreenshot("alternate-with-popup");
                        }
                    }

                    watch.Restart();
                    driver.WriteRawControl(Popup(i + 100));
                    Barrier();
                    updates.Add(watch.Elapsed.TotalMilliseconds);
                }
                finally
                {
                    watch.Restart();
                    await Close();
                    closeTimes.Add(watch.Elapsed.TotalMilliseconds);
                    closes++;
                }
                Require(baselineText == await client.GetTextAsync(), "Main screen differs after popup");
                if (i == 0 && cols == 120 && rows == 40)
                {
                    File.WriteAllText(Path.Combine(output, "main-after-close.ansi.txt"), await client.GetTextAsync());
                    returnedScreenshot = await TryScreenshot("main-after-close");
                }
            }
            Require(history == await History(), "Main scrollback differs after 100 cycles");
            Require(captures == 100 && switches == 100 && closes == 100 && updates.Count == 100,
                "Unexpected capture/switch counts during popup updates");
            report.Add($"- PASS: {cols}x{rows}, 100 cycles; exact main screen and history equality; {captures} captures, {switches} initial switches, {updates.Count} in-buffer updates, {closes} returns.");
            report.Add(Metric("Snapshot capture and parse", captureTimes));
            report.Add(Metric("Visual copy preparation", prepareTimes));
            report.Add(Metric("Alternate-buffer switch and confirmation", switchTimes));
            report.Add(Metric("Initial visual copy draw", initialDrawTimes));
            report.Add(Metric("Open-popup update", updates));
            report.Add(Metric("Return to main buffer", closeTimes));
            if (mainScreenshot && alternateScreenshot && returnedScreenshot)
                report.Add("- PASS: Kitty window screenshots and ANSI text snapshots saved for main, alternate-with-popup, and returned states.");
            else if (OperatingSystem.IsMacOS() && cols == 120 && rows == 40)
                report.Add("- NOT TESTED: one or more native Kitty screenshots were unavailable; ANSI physical-cell snapshots were saved instead.");

            stage = "scrollback";
            await client.ScrollToTopForTestAsync();
            var scrolled = await client.GetViewportStateAsync(capture: true);
            Require(!scrolled.IsAtBottom && scrolled.ScrolledBy > 0 && scrolled.Screen is null, "Scrolled capture not refused");
            await Task.Delay(1000);
            var stillScrolled = await client.GetViewportStateAsync(capture: true);
            Require(stillScrolled.ScrolledBy == scrolled.ScrolledBy && stillScrolled.Screen is null,
                "Background activity unexpectedly returned the viewport to the history bottom");
            await client.ScrollToBottomAsync();
            Require(history == await History(), "Scroll operation changed history");
            report.Add("- PASS: detached viewport capture refused; scroll position stayed detached for 1 second; returning to bottom preserved history.");

            stage = "scroll attempt during alternate composition";
            var scrollSnapshot = await Capture();
            string scrollScreen = await client.GetTextAsync();
            string scrollHistory = await History();
            try
            {
                await Open(scrollSnapshot);
                await client.ScrollToTopForTestAsync();
                var alternateScroll = await client.GetViewportStateAsync(capture: true);
                Require(alternateScroll.Identity.AlternateScreen && alternateScroll.Screen is null,
                    "Capture was offered while Kitty's alternate buffer was active");
                await client.ScrollToBottomAsync();
            }
            finally { await Close(); }
            Require(scrollScreen == await client.GetTextAsync() && scrollHistory == await History(),
                "Scroll attempt during alternate composition changed the original screen or history");
            report.Add("- PASS: Kitty scroll-window command during alternate composition could not produce a capturable main viewport; close restored original history.");

            // Compare against a separately reset main-only fixture with identical
            // resize operations. Test at 120x40 once; the stable matrix covers all sizes.
            if (cols == 120 && rows == 40)
            {
                void ResizeFixture()
                {
                    driver.WriteRawControl("\x1b[0m\x1b[2J\x1b[3J\x1b[H");
                    for (int y = 0; y < 80; y++) driver.WriteRawControl($"resize-history-{y:D3}\r\n");
                    for (int y = 0; y < 12; y++)
                        driver.WriteRawControl($"\x1b[38;5;202m{FixtureMarker}-{y:D2} " +
                            new string((char)('A' + y), 105) + "\x1b[0m\r\n");
                    driver.WriteRawControl("resize-prompt\x1b[1;1H");
                    Barrier();
                }

                async Task<(string Screen, string History)> ResizeScenario(bool composed, (int W, int H)[] sizes, bool rapid)
                {
                    await Resize(120, 40);
                    ResizeFixture();
                    var snapshot = await Capture();
                    try
                    {
                        if (composed)
                        {
                            await Open(snapshot);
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
                    (Name: "width 120→200→120", Sizes: new[] { (200, 40), (120, 40) }, Rapid: false),
                    (Name: "height 40→24→40", Sizes: new[] { (120, 24), (120, 40) }, Rapid: false),
                    (Name: "simultaneous width and height resize", Sizes: new[] { (80, 24), (120, 40) }, Rapid: false),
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

                stage = "resize during popup updates";
                async Task<(string Screen, string History)> ResizeWhileUpdating(bool composed)
                {
                    await Resize(120, 40);
                    ResizeFixture();
                    var snapshot = await Capture();
                    try
                    {
                        if (composed)
                        {
                            await Open(snapshot);
                            driver.WriteRawControl(Popup(0));
                            Barrier();
                            var updatesTask = Task.Run(async () =>
                            {
                                for (int i = 1; i <= 30; i++)
                                {
                                    driver.WriteRawControl(Popup(i));
                                    Barrier();
                                }
                            });
                            await Resize(80, 40, wait: false);
                            await Task.WhenAll(updatesTask, WaitSize(80, 40));
                            await Resize(120, 40);
                        }
                        else
                        {
                            await Resize(80, 40);
                            await Resize(120, 40);
                        }
                    }
                    finally { if (composed) await Close(); }
                    return (await client.GetTextAsync(), await History());
                }
                var updateControl = await ResizeWhileUpdating(false);
                var updateComposed = await ResizeWhileUpdating(true);
                Require(updateControl == updateComposed, "Main screen/history differs from resize-during-update control");
                Require(!updateComposed.History.Contains(PopupMarker), "Popup leaked during resize update");
                report.Add("- PASS: resize while the popup updated 30 times; main and history equal the matching resize control.");

                stage = "changed geometry before display";
                await Resize(120, 40);
                ResizeFixture();
                var staleCapture = await Capture();
                await Resize(100, 30);
                bool refused = false;
                try { await Open(staleCapture); }
                catch (InvalidOperationException) { refused = true; }
                Require(refused && !(await client.GetWindowIdentityAsync()).AlternateScreen,
                    "Stale snapshot was not refused before buffer switch");
                await Resize(120, 40);
                report.Add("- PASS: geometry change between capture and display refused before entering the alternate buffer.");

                stage = "render failure after buffer switch";
                ResizeFixture();
                var errorSnapshot = await Capture();
                string errorScreen = await client.GetTextAsync();
                string errorHistory = await History();
                bool injected = false;
                try
                {
                    await EnterAlternate(errorSnapshot);
                    throw new InvalidOperationException("synthetic draw failure");
                }
                catch (InvalidOperationException ex) when (ex.Message == "synthetic draw failure")
                {
                    injected = true;
                }
                finally { await Close(); }
                Require(injected && errorScreen == await client.GetTextAsync() && errorHistory == await History(),
                    "Post-switch rendering error failed to return to the original screen");
                report.Add("- PASS: injected post-switch draw failure returned to the original buffer without changing it.");
            }

            stage = "child";
            var childSnapshot = await Capture();
            try
            {
                await Open(childSnapshot);
                driver.WriteRawControl(Popup(1));
                Barrier();
            }
            finally { await Close(); }
            using (driver.EnterChildProcessConsoleMode())
            {
                var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add("printf '\\r\\n" + ChildMarker + " stdout\\r\\n'; i=0; while [ $i -lt 200 ]; do printf 'large-output-%03d\\r\\n' $i; i=$((i+1)); done; printf '\\r\\n" + ChildMarker + " stderr\\r\\n' >&2");
                start.Environment.Remove("KITTY_LISTEN_ON");
                start.Environment.Remove("KITTY_WINDOW_ID");
                using var child = Process.Start(start) ?? throw new InvalidOperationException("child start failed");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await child.WaitForExitAsync(deadline.Token);
                Require(child.ExitCode == 0, "Child failed");
            }
            await Confirm(false);
            string final = await History();
            Require(final.Contains(ChildMarker + " stdout") && final.Contains(ChildMarker + " stderr") &&
                final.Contains("large-output-199") && !final.Contains(PopupMarker),
                "Child stdout/stderr/large output missing or popup in main");
            report.Add("- PASS: external process started after return to main; stdout, 200-line output and stderr stayed in main without popup content.");

            stage = "child process Remote Control inheritance";
            // Deliberately bypass ShellProcessStartInfoFactory to retain a raw
            // inherited-environment negative control for the Kitty socket.
            using (driver.EnterChildProcessConsoleMode())
            {
                var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add("if [ -n \"$KITTY_LISTEN_ON\" ] && [ -n \"$KITTY_WINDOW_ID\" ] && kitten @ --to \"$KITTY_LISTEN_ON\" get-text --match \"id:$KITTY_WINDOW_ID\" >/dev/null 2>&1; then printf '\\r\\nCSF_CHILD_REMOTE_ACCESS_CONFIRMED\\r\\n'; else printf '\\r\\nCSF_CHILD_REMOTE_ACCESS_DENIED\\r\\n'; fi");
                using var child = Process.Start(start) ?? throw new InvalidOperationException("Remote Control inheritance child failed to start");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await child.WaitForExitAsync(deadline.Token);
                Require(child.ExitCode == 0, "Remote Control inheritance child failed");
            }
            string childAccessHistory = await History();
            bool childCouldUseSocket = childAccessHistory.Contains("CSF_CHILD_REMOTE_ACCESS_CONFIRMED", StringComparison.Ordinal);
            Require(childCouldUseSocket || childAccessHistory.Contains("CSF_CHILD_REMOTE_ACCESS_DENIED", StringComparison.Ordinal),
                "Child Remote Control inheritance outcome missing");
            if (childCouldUseSocket)
            {
                report.Add("- FAIL (security negative control): an unfiltered raw child inherited Kitty socket/window variables and successfully read the synthetic parent screen through the broad socket-only endpoint.");
                securityFailure = true;
            }
            else
            {
                report.Add("- PASS: external child did not inherit usable Kitty Remote Control access.");
            }

            stage = "long paste to interactive child";
            string pasted = "synthetic-command " + new string('p', 320) + " end-of-paste";
            using (driver.EnterChildProcessConsoleMode())
            {
                var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add("IFS= read -r line && printf '\\r\\nCSF_CHILD_INPUT:%s\\r\\n' \"$line\"");
                start.Environment.Remove("KITTY_LISTEN_ON");
                start.Environment.Remove("KITTY_WINDOW_ID");
                using var child = Process.Start(start) ?? throw new InvalidOperationException("interactive child start failed");
                await Task.Delay(150);
                await Remote("send-text", "--match", "id:" + id, pasted + "\\r");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await child.WaitForExitAsync(deadline.Token);
                Require(child.ExitCode == 0, "Long-paste child failed");
            }
            string pasteHistory = await History();
            if (cols == 120 && rows == 40)
                File.WriteAllText(Path.Combine(output, "interactive-child.ansi.txt"), pasteHistory);
            string pasteWithoutPhysicalRowBreaks = Regex.Replace(pasteHistory, @"\x1b\[[0-9;:]*m", "")
                .Replace("\r", "", StringComparison.Ordinal)
                .Replace("\n", "", StringComparison.Ordinal);
            bool inputObserved = pasteWithoutPhysicalRowBreaks.Contains("CSF_CHILD_INPUT:" + pasted, StringComparison.Ordinal);
            Require(inputObserved && !pasteHistory.Contains(PopupMarker),
                $"Long pasted input or Enter was not delivered/serialized intact (input observed: {inputObserved})");
            report.Add($"- PASS: {pasted.Length}-character synthetic paste plus Enter reached an interactive child after returning to the main buffer.");

            stage = "first input key after buffer switch";
            var keyRead = Task.Run(() => driver.ReadKey(intercept: true));
            await Task.Delay(100);
            await Remote("send-text", "--match", "id:" + id, "x");
            var key = await keyRead.WaitAsync(TimeSpan.FromSeconds(5));
            Require(key.KeyChar == 'x', "First input key after buffer switch was lost or changed");
            report.Add("- PASS: first synthetic user key after composition close was preserved.");

            stage = "orderly alternate-buffer process exit";
            string beforeExitScreen = await client.GetTextAsync();
            string beforeExitHistory = await History();
            using (var exiting = StartAlternateExitProcess(hold: false))
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await exiting.WaitForExitAsync(deadline.Token);
                Require(exiting.ExitCode == 0, "Orderly exit child failed");
            }
            await Confirm(false);
            Require(beforeExitScreen == await client.GetTextAsync() && beforeExitHistory == await History(),
                "Orderly process exit while alternate screen was active changed the main buffer");
            report.Add("- PASS: orderly process disposal while alternate buffer was active returned to the unchanged main buffer.");

            stage = "forced process termination in alternate buffer";
            string beforeKillScreen = await client.GetTextAsync();
            string beforeKillHistory = await History();
            using (var killed = StartAlternateExitProcess(hold: true))
            {
                var deadline = Stopwatch.StartNew();
                while (deadline.Elapsed < TimeSpan.FromSeconds(5))
                {
                    if ((await client.GetWindowIdentityAsync()).AlternateScreen &&
                        (await client.GetTextAsync()).Contains("CSF_KILL_READY")) break;
                    await Task.Delay(30);
                }
                Require((await client.GetWindowIdentityAsync()).AlternateScreen,
                    "Forced-exit child did not enter the alternate buffer");
                killed.Kill(entireProcessTree: true);
                await killed.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Require((await client.GetWindowIdentityAsync()).AlternateScreen,
                    "Kitty did not retain the alternate buffer after force termination");
                string mainDuringKill = await Remote("get-text", "--match", "id:" + id, "--extent", "alternate", "--ansi", "--add-wrap-markers");
                mainDuringKill += "\x1b[?25h\x1b[1;1H\x1b[1 q"; // Cursor is queried after return; this view is for cells only.
                var beforeKillCells = KittyTextSnapshot.Parse(beforeKillScreen, cols, rows);
                var retainedMainCells = KittyTextSnapshot.Parse(mainDuringKill, cols, rows);
                Require(beforeKillCells.SameVisualCells(retainedMainCells) && !mainDuringKill.Contains(PopupMarker),
                    "Forced termination changed or contaminated the retained main screen");
                string hiddenHistory = await MainHistoryWhileAlternate();
                bool hiddenHistoryReadable = hiddenHistory.Contains(FixtureMarker + "-00") && hiddenHistory.Contains("large-output-199");
                driver.RestoreTerminal();
                await Task.Delay(150);
                Require(!(await client.GetWindowIdentityAsync()).AlternateScreen,
                    "Explicit owner cleanup did not leave the alternate buffer after force termination");
                Require(beforeKillScreen == await client.GetTextAsync() && beforeKillHistory == await History(),
                    "Main buffer did not return intact after forced child cleanup");
                if (!hiddenHistoryReadable)
                    report.Add("- NOTE: Kitty `get-text --extent alternate_scrollback` did not expose the main scrollback while alternate mode was active; it was compared byte-for-byte immediately after return.");
            }
            report.Add("- PASS: forced termination left Kitty in alternate mode; explicit owner cleanup returned to the unchanged main screen and history.");
            exit = securityFailure ? 1 : 0;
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

    internal static int RunAlternateExitProbe(bool hold)
    {
        if (Environment.GetEnvironmentVariable("CSF_KITTY_SYNTHETIC") != "1" ||
            Console.IsOutputRedirected || Console.IsInputRedirected)
            return 2;
        using var driver = OperatingSystem.IsMacOS()
            ? AnsiTerminalConsoleDriver.CreateMacOs(false)
            : AnsiTerminalConsoleDriver.CreateLinux(false);
        driver.EnterApplicationScreen();
        driver.WriteRawControl("\x1b[?25l\x1b[1;1HCSF_KILL_READY\x1b[0m\x1b[?25h");
        driver.TrySynchronizeOutput(timeoutMilliseconds: 1000);
        if (hold)
            Thread.Sleep(Timeout.Infinite);
        return 0;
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
