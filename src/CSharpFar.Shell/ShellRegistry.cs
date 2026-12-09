using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;

namespace CSharpFar.Shell;

public sealed class ShellRegistry
{
    private readonly Dictionary<string, ShellProfile> _profilesById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ShellProfile> _profilesByAlias = new(StringComparer.OrdinalIgnoreCase);

    public ShellRegistry(params ShellProfile[] profiles)
    {
        foreach (ShellProfile profile in profiles)
            Add(profile);
    }

    public IReadOnlyCollection<ShellProfile> Profiles => _profilesById.Values;

    public bool TryResolveAlias(string alias, out ShellProfile profile) =>
        _profilesByAlias.TryGetValue(alias, out profile!);

    public bool TryGetById(string id, out ShellProfile profile) =>
        _profilesById.TryGetValue(id, out profile!);

    private void Add(ShellProfile profile)
    {
        _profilesById.Add(profile.Id, profile);
        foreach (string alias in profile.Aliases)
            _profilesByAlias.Add(alias, profile);
    }
}

public enum ShellDialect { Unix, Cmd, PowerShell }

public sealed record ShellProfile(string Id, IReadOnlyList<string> Aliases, IShellCommandLineBuilder CommandLineBuilder)
{
    public string DisplayName { get; init; } = Id;
    public ShellDialect Dialect { get; init; } = ShellDialect.PowerShell;
    public IReadOnlyList<PlatformKind> Platforms { get; init; } =
        [PlatformKind.Windows, PlatformKind.Linux, PlatformKind.MacOs];
    public bool Supports(PlatformKind platform) => Platforms.Contains(platform);
}
