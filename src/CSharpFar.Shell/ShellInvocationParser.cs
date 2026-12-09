using CSharpFar.Core.Abstractions;

namespace CSharpFar.Shell;

public sealed class ShellInvocationParser
{
    private readonly ShellRegistry _registry;

    public ShellInvocationParser(ShellRegistry registry) => _registry = registry;

    public ShellProfile? ResolveProfile(string command, string? shellId)
    {
        return ResolveProfile(command, shellId, out _);
    }

    public ShellProfile? ResolveProfile(string command, string? shellId, out string script)
    {
        script = command;
        if (shellId is not null)
        {
            if (!_registry.TryGetById(shellId, out ShellProfile selected))
                throw new ArgumentException($"Shell '{shellId}' is not registered.");
            return selected;
        }
        if (!TryParse(command.TrimStart(' '), out var invocation) ||
            !_registry.TryGetById(invocation.ShellId, out var profile))
            return null;
        script = invocation.Command;
        return profile;
    }

    public bool TryParse(string command, out ShellInvocation invocation)
    {
        int separator = command.IndexOf(':');
        if (separator <= 0 || !_registry.TryResolveAlias(command[..separator], out ShellProfile profile))
        {
            invocation = default!;
            return false;
        }

        int commandStart = separator + 1;
        while (commandStart < command.Length && command[commandStart] is ' ' or '\t') commandStart++;
        invocation = new ShellInvocation(profile.Id, command[commandStart..]);
        return true;
    }
}
