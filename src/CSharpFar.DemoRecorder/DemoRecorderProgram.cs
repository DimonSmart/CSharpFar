using System.Text.Json;
using CSharpFar.App.Bootstrap;
using CSharpFar.Console;
using CSharpFar.Core.Models;

namespace CSharpFar.DemoRecorder;

internal static class DemoRecorderProgram
{
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        try
        {
            RecorderArguments options = RecorderArguments.Parse(args);
            string scenarioPath = Path.GetFullPath(options.ScenarioPath);
            string fixturePath = Path.GetFullPath(options.FixturePath);
            string outputDirectory = Path.GetFullPath(options.OutputDirectory);
            if (IsSameOrWithin(outputDirectory, fixturePath) || IsSameOrWithin(fixturePath, outputDirectory))
                throw new InvalidOperationException("The recording output and input fixture must be separate directories.");
            Directory.CreateDirectory(outputDirectory);

            var scenario = DemoScenario.Load(scenarioPath);
            DirectoryFingerprint baseline = DirectoryFingerprint.Capture(fixturePath);

            string framesDirectory = Path.Combine(outputDirectory, "frames");
            if (Directory.Exists(framesDirectory))
                Directory.Delete(framesDirectory, recursive: true);
            Directory.CreateDirectory(framesDirectory);

            string screenshotPath = Path.Combine(outputDirectory, scenario.ScreenshotFileName);
            string gifPath = Path.Combine(outputDirectory, scenario.GifFileName);
            string mp4Path = Path.Combine(outputDirectory, scenario.Mp4FileName);
            DeleteIfExists(screenshotPath);
            DeleteIfExists(gifPath);
            DeleteIfExists(mp4Path);

            using var driver = new RecordingConsoleDriver(scenario.ViewportWidth, scenario.ViewportHeight)
            {
                IsSupported = true,
            };
            var renderer = new ScreenRenderer(driver);

            string tempRoot = Path.Combine(Path.GetTempPath(), "CSharpFar.DemoRecorder", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            try
            {
                using var rasterizer = new SnapshotRasterizer(scenario.Render);
                var recorder = new DemoRecordingSession(
                    driver,
                    rasterizer,
                    new FrameSequenceWriter(framesDirectory),
                    scenario,
                    outputDirectory,
                    screenshotPath);

                driver.BeforeReadInput = _ => recorder.OnApplicationReady();
                var settings = new AppSettings();
                settings.Panels.LeftStartDirectory = "/";
                settings.Panels.RightStartDirectory = "/";
                ApplicationBootstrap.RunDemo(renderer, tempRoot,
                    new ApplicationRunOptions(ApplicationRunMode.Demo, fixturePath),
                    settings, driver);
                recorder.EnsureCompleted();

                DirectoryFingerprint after = DirectoryFingerprint.Capture(fixturePath);
                baseline.AssertEqual(after, fixturePath);

                await FfmpegArtifactBuilder.BuildAsync(
                    framesDirectory,
                    gifPath,
                    mp4Path,
                    scenario.FramesPerSecond,
                    cancellationToken);

                if (!File.Exists(screenshotPath))
                    throw new InvalidOperationException($"Recorder did not produce screenshot: {screenshotPath}");

                global::System.Console.WriteLine($"Scenario: {scenario.Name}");
                global::System.Console.WriteLine($"Screenshot: {screenshotPath}");
                global::System.Console.WriteLine($"GIF: {gifPath}");
                global::System.Console.WriteLine($"MP4: {mp4Path}");
                return 0;
            }
            finally
            {
                TryDeleteDirectory(tempRoot);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or JsonException)
        {
            global::System.Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static bool IsSameOrWithin(string path, string root)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) &&
            relative != ".." &&
            !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }
}

internal sealed record RecorderArguments(string FixturePath, string ScenarioPath, string OutputDirectory)
{
    public static RecorderArguments Parse(string[] args)
    {
        string fixture = Path.Combine("docs", "demo", "filesystem");
        string scenario = Path.Combine("scripts", "demo", "readme-demo.json");
        string output = Path.Combine("artifacts", "demo");

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--fixture":
                    fixture = NextValue(args, ref i, arg);
                    break;
                case "--scenario":
                    scenario = NextValue(args, ref i, arg);
                    break;
                case "--output":
                    output = NextValue(args, ref i, arg);
                    break;
                default:
                    throw new InvalidOperationException($"Unknown argument: {arg}");
            }
        }

        return new RecorderArguments(fixture, scenario, output);
    }

    private static string NextValue(string[] args, ref int index, string option)
    {
        if (index + 1 >= args.Length)
            throw new InvalidOperationException($"Missing value for {option}.");

        index++;
        return args[index];
    }
}
