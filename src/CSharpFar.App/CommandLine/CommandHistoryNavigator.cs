using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;

namespace CSharpFar.App.CommandLine;

internal sealed class CommandHistoryNavigator
{
    private readonly IHistoryStore _history;
    private int? _navigationIndex;
    private CommandHistoryItem? _recalled;
    private string? _recalledDisplay;
    private IReadOnlyList<CommandHistoryItem>? _snapshot;

    public CommandHistoryNavigator(IHistoryStore history)
    {
        _history = history;
    }

    public bool Browse(CommandLineState commandLine, int direction, CommandHistoryNavigationStart start)
    {
        var history = _snapshot ??= _history.GetCommandHistory();
        if (history.Count == 0)
            return true;

        if (_navigationIndex is null)
        {
            _navigationIndex = start == CommandHistoryNavigationStart.Newest
                ? history.Count - 1
                : 0;
        }
        else
        {
            _navigationIndex = Math.Clamp(
                _navigationIndex.Value + direction,
                0,
                history.Count - 1);
        }

        Recall(commandLine, history[_navigationIndex.Value]);
        return true;
    }

    public void Recall(CommandLineState commandLine, CommandHistoryItem item)
    {
        commandLine.SetText(item.Command);
        _recalled = item;
        _recalledDisplay = commandLine.Text;
    }

    public CommandHistoryItem? TakeOriginal(string displayedCommand)
    {
        var result = string.Equals(displayedCommand, _recalledDisplay, StringComparison.Ordinal) ? _recalled : null;
        _recalled = null;
        _recalledDisplay = null;
        return result;
    }

    public void Reset()
    {
        _navigationIndex = null;
        _snapshot = null;
    }
}
