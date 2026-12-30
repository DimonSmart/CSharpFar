using CSharpFar.App.Rendering;
using CSharpFar.App.State;
using CSharpFar.Console.Models;
using CSharpFar.Core.Abstractions;

namespace CSharpFar.App.CommandLine;

/// <summary>
/// Coordinates clipboard, history and completion for the shared command line.
/// Keyboard and pointer handlers use the same operations in either workspace mode.
/// </summary>
internal sealed class CommandLineInputController(
    CommandLineSessionState commandLine,
    ITextClipboard clipboard,
    CommandHistoryNavigator history,
    CommandCompletionController completion,
    Func<ConsoleSize> viewportSize)
{
    public bool CopySelection()
    {
        string? selectedText = commandLine.State.SelectedText;
        return !string.IsNullOrEmpty(selectedText) && clipboard.TrySetText(selectedText);
    }

    public bool Paste()
    {
        if (!clipboard.TryGetText(out string text) || string.IsNullOrEmpty(text))
            return true;

        commandLine.State.InsertText(text);
        TextEdited();
        return true;
    }

    public void TextEdited()
    {
        ResetHistory();
        commandLine.Completion.TemporarilyHidden = false;
        completion.Refresh(commandLine.State, CommandCompletionLayout.VisibleRows(viewportSize()) > 0);
    }

    public bool BrowseHistory(int direction, CommandHistoryNavigationStart start)
    {
        history.Browse(commandLine.State, direction, start);
        HideCompletion(temporarily: false);
        return true;
    }

    public void HideCompletion(bool temporarily) => completion.Hide(temporarily);

    public void ResetHistory() => history.Reset();
}
