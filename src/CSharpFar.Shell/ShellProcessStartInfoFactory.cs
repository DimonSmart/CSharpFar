using System.Diagnostics;

namespace CSharpFar.Shell;

internal static class ShellProcessStartInfoFactory
{
    // Keep Kitty Remote Control available to CSharpFar itself, not to its Unix children.
    private static readonly string[] KittyRemoteControlEnvironmentVariables =
    [
        "KITTY_LISTEN_ON",
        "KITTY_WINDOW_ID",
        "KITTY_PUBLIC_KEY",
        "KITTY_RC_PASSWORD",
    ];

    public static ProcessStartInfo Create(string fileName, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
            CreateNoWindow = false,
        };
        ApplyUnixChildEnvironmentBoundary(startInfo.Environment, OperatingSystem.IsWindows());
        return startInfo;
    }

    internal static void ApplyUnixChildEnvironmentBoundary(
        IDictionary<string, string?> environment,
        bool isWindows)
    {
        if (isWindows)
            return;

        foreach (string variable in KittyRemoteControlEnvironmentVariables)
            environment.Remove(variable);
    }

    public static void ApplyPath(ProcessStartInfo startInfo, string? effectivePath)
    {
        if (effectivePath is not null)
            startInfo.Environment["PATH"] = effectivePath;
    }
}
