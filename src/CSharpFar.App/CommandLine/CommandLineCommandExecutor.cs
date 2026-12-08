using CSharpFar.App.Modules;
using CSharpFar.Core.Abstractions;
using CSharpFar.Core.History;
using CSharpFar.Core.Models;
using CSharpFar.Shell;

namespace CSharpFar.App.CommandLine;

internal sealed class CommandLineCommandExecutor
{
    private readonly CommandLineState _commandLine;
    private readonly CommandHistoryNavigator _historyNavigator;
    private readonly IHistoryStore _history;
    private readonly ModulePanelOpener _modulePanelOpener;
    private readonly ChangeDirectoryCommandExecutor _changeDirectoryCommandExecutor;
    private readonly EnvironmentVariableCommandExecutor _environmentVariableCommandExecutor;
    private readonly IShellService _shell;
    private readonly ShellInvocationParser _invocationParser;
    private readonly ExternalConsoleCommandRunner _externalCommandRunner;
    private readonly Func<FilePanelState> _activeState;
    private readonly Func<PanelSide> _activeSide;
    private readonly Action _closePanelQuickSearch;
    private readonly Action<bool> _hideCommandCompletion;

    public CommandLineCommandExecutor(
        CommandLineState commandLine,
        CommandHistoryNavigator historyNavigator,
        IHistoryStore history,
        ModulePanelOpener modulePanelOpener,
        ChangeDirectoryCommandExecutor changeDirectoryCommandExecutor,
        EnvironmentVariableCommandExecutor environmentVariableCommandExecutor,
        ShellInvocationParser invocationParser,
        IShellService shell,
        ExternalConsoleCommandRunner externalCommandRunner,
        Func<FilePanelState> activeState,
        Func<PanelSide> activeSide,
        Action closePanelQuickSearch,
        Action<bool> hideCommandCompletion)
    {
        _commandLine = commandLine;
        _historyNavigator = historyNavigator;
        _history = history;
        _modulePanelOpener = modulePanelOpener;
        _changeDirectoryCommandExecutor = changeDirectoryCommandExecutor;
        _environmentVariableCommandExecutor = environmentVariableCommandExecutor;
        _invocationParser = invocationParser;
        _shell = shell;
        _externalCommandRunner = externalCommandRunner;
        _activeState = activeState;
        _activeSide = activeSide;
        _closePanelQuickSearch = closePanelQuickSearch;
        _hideCommandCompletion = hideCommandCompletion;
    }

    public ShellProfile? ResolveShell(string command, string? shellId, out string script)
    {
        return _invocationParser.ResolveProfile(command, shellId, out script);
    }

    public void Execute(string command)
    {
        CommandHistoryItem? recalled = _historyNavigator.TakeOriginal(command);
        if (recalled is null)
        {
            Execute(command, null);
            return;
        }

        string original = recalled.Command;
        if (recalled.ShellId is { } shellId && original.StartsWith(shellId + ":", StringComparison.Ordinal))
            Execute(original, new ShellInvocation(shellId, original[(shellId.Length + 1)..]));
        else
            Execute(original, null);
    }

    public void Execute(string command, ShellInvocation? selectedInvocation)
    {
        bool multiline = command.IndexOfAny('\r', '\n') >= 0;
        if (selectedInvocation is null && !multiline)
            command = command.TrimStart(' ');
        string workDir = _activeState().CurrentDirectory;
        _closePanelQuickSearch();
        _commandLine.Clear();
        _hideCommandCompletion(false);
        _historyNavigator.Reset();
        string historyCommand = selectedInvocation is null ? command :
            selectedInvocation.ShellId + ":" + selectedInvocation.Command;
        AddCommandHistory(historyCommand, workDir, selectedInvocation?.ShellId);

        if (selectedInvocation is not null)
        {
            ExecuteExternal(workDir, historyCommand, () => _shell.Execute(selectedInvocation, workDir));
            return;
        }
        if (_invocationParser.TryParse(command.TrimStart(' '), out ShellInvocation invocation))
        {
            ExecuteExternal(workDir, command, () => _shell.Execute(invocation, workDir));
            return;
        }
        if (multiline)
        {
            ExecuteExternal(workDir, command, () => _shell.Execute(command, workDir));
            return;
        }

        if (_modulePanelOpener.TryOpenFromCommandLine(command, _activeSide()))
            return;

        if (_changeDirectoryCommandExecutor.TryExecute(command))
            return;

        if (_environmentVariableCommandExecutor.TryExecute(command))
            return;

        ExecuteExternal(workDir, command, () => _shell.Execute(command, workDir));
    }

    private void ExecuteExternal(string workDir, string display, Action execute)
    {
        _externalCommandRunner.Execute(workDir, display, () =>
        {
            try { execute(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception or ArgumentException)
            {
                global::System.Console.Error.WriteLine(ex.Message);
            }
        });
    }

    private void AddCommandHistory(string command, string workingDirectory, string? shellId)
    {
        _history.AddCommand(new CommandHistoryItem
        {
            Command = command,
            ShellId = shellId,
            WorkingDirectory = workingDirectory,
        });
    }
}
