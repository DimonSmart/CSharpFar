using CSharpFar.Core.Models;

namespace CSharpFar.Shell;

public static class ShellComposition
{
    public static ShellRegistry CreateRegistry() => CreateRegistryCore(null);

    public static ShellRegistry CreateRegistry(Func<string?> effectivePathProvider) =>
        CreateRegistryCore(effectivePathProvider);

    private static ShellRegistry CreateRegistryCore(Func<string?>? pathProvider)
    {
        ShellProfile Unix(string id, string name) =>
            new(id, [id], new UnixShellCommandLineBuilder(id, "-c", pathProvider))
            {
                DisplayName = name,
                Dialect = ShellDialect.Unix,
                Platforms = [PlatformKind.Linux, PlatformKind.MacOs],
            };

        return new ShellRegistry(
            new ShellProfile("powershell", ["ps", "pwsh", "powershell"],
                pathProvider is null ? new PowerShellCommandLineBuilder() : new PowerShellCommandLineBuilder(null, pathProvider))
            {
                DisplayName = "PowerShell",
                Dialect = ShellDialect.PowerShell,
            },
            new ShellProfile("cmd", ["cmd"], new WindowsShellCommandLineBuilder())
            {
                DisplayName = "Command Prompt (CMD)",
                Dialect = ShellDialect.Cmd,
                Platforms = [PlatformKind.Windows],
            },
            Unix("bash", "Bash"), Unix("zsh", "Zsh"), Unix("sh", "POSIX shell"));
    }
}
