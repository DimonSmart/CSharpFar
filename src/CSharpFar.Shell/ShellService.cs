using System.Diagnostics;
using CSharpFar.Core.Abstractions;

namespace CSharpFar.Shell;

public sealed class ShellService : IShellService
{
    private readonly IShellCommandLineBuilder _commandLineBuilder;
    private readonly ShellRegistry _registry;

    public ShellService()
        : this(new WindowsShellCommandLineBuilder("cmd.exe"), ShellComposition.CreateRegistry())
    {
    }

    public ShellService(IShellCommandLineBuilder commandLineBuilder)
        : this(commandLineBuilder, new ShellRegistry())
    {
    }

    public ShellService(IShellCommandLineBuilder commandLineBuilder, ShellRegistry registry)
    {
        _commandLineBuilder = commandLineBuilder;
        _registry = registry;
    }

    public ShellService(string shellExecutable, string shellArgsFormat)
        : this(CreateCompatibilityBuilder(shellExecutable, shellArgsFormat))
    {
    }

    public void Execute(string command, string workingDirectory)
    {
        Execute(_commandLineBuilder, command, workingDirectory);
    }

    public void Execute(ShellInvocation invocation, string workingDirectory)
    {
        if (!_registry.TryGetById(invocation.ShellId, out ShellProfile profile))
            throw new InvalidOperationException($"Shell '{invocation.ShellId}' is not registered.");
        var platform = OperatingSystem.IsWindows() ? CSharpFar.Core.Models.PlatformKind.Windows :
            OperatingSystem.IsMacOS() ? CSharpFar.Core.Models.PlatformKind.MacOs : CSharpFar.Core.Models.PlatformKind.Linux;
        if (!profile.Supports(platform))
            throw new InvalidOperationException($"Shell '{profile.DisplayName}' is not supported on this platform.");
        Execute(profile.CommandLineBuilder, invocation.Command, workingDirectory);
    }

    private static void Execute(IShellCommandLineBuilder builder, string command, string workingDirectory)
    {
        if (builder is WindowsShellCommandLineBuilder windows && command.IndexOfAny('\r', '\n') >= 0)
        {
            using var batch = TemporaryCmdScript.Create(command);
            Run(windows.CreateBatchStartInfo(batch.Path, workingDirectory));
            return;
        }
        Run(builder.CreateStartInfo(command, workingDirectory));
    }

    private static void Run(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start shell process.");
        process.WaitForExit();
        if (process.ExitCode != 0)
            Console.Error.WriteLine($"Shell exited with code {process.ExitCode}.");
    }

    private static IShellCommandLineBuilder CreateCompatibilityBuilder(
        string shellExecutable,
        string shellArgsFormat)
    {
        // An option prefix may include -l/-i before -c. Keep .exe and /c
        // configurations routed to the original Windows builder.
        bool looksUnix = shellExecutable.StartsWith("/", StringComparison.Ordinal) ||
            (!shellExecutable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
             shellArgsFormat?.TrimStart().StartsWith("-", StringComparison.Ordinal) == true);
        if (looksUnix)
            return new UnixShellCommandLineBuilder(shellExecutable, shellArgsFormat);

        return new WindowsShellCommandLineBuilder(shellExecutable);
    }
}
