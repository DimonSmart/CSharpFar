using CSharpFar.App.CommandLine;
using CSharpFar.App.State;
using CSharpFar.Console.Models;
using CSharpFar.Core.Abstractions;
using CSharpFar.Core.History;
using CSharpFar.Core.Models;

namespace CSharpFar.Tests;

public sealed class CommandLineInputControllerTests
{
    [Fact]
    public void PasteReplacesSelectionAndRestartsCompletionAfterHistoryNavigation()
    {
        var state = NewState();
        var history = new InMemoryHistoryStore();
        history.AddCommand(new() { Command = "git status", WorkingDirectory = "." });
        history.AddCommand(new() { Command = "git log", WorkingDirectory = "." });
        var clipboard = new Clipboard { Text = "git" };
        var controller = Create(state, history, clipboard, () => new ConsoleSize(80, 25));

        Assert.True(controller.BrowseHistory(-1, CommandHistoryNavigationStart.Newest));
        Assert.Equal("git log", state.State.Text);
        Assert.False(state.Completion.Visible);
        state.State.SelectAll();
        state.Completion.TemporarilyHidden = true;

        Assert.True(controller.Paste());
        Assert.Equal("git", state.State.Text);
        Assert.False(state.Completion.TemporarilyHidden);
        Assert.True(state.Completion.Visible);
        Assert.Contains("git status", state.Completion.Items);
        Assert.Contains("git log", state.Completion.Items);

        Assert.True(controller.BrowseHistory(-1, CommandHistoryNavigationStart.Newest));
        Assert.Equal("git log", state.State.Text);
        Assert.False(state.Completion.Visible);
    }

    [Fact]
    public void CopyPreservesClipboardFailureAndEmptyPasteDoesNotChangeState()
    {
        var state = NewState();
        var clipboard = new Clipboard { FailSet = true };
        var controller = Create(state, new InMemoryHistoryStore(), clipboard, () => new ConsoleSize(80, 25));
        state.State.SetText("keep");
        state.State.SelectAll();

        Assert.False(controller.CopySelection());
        Assert.True(state.State.HasSelection);
        Assert.True(controller.Paste());
        Assert.Equal("keep", state.State.Text);
        Assert.True(state.State.HasSelection);

        clipboard.FailSet = false;
        Assert.True(controller.CopySelection());
        Assert.Equal("keep", clipboard.Text);
    }

    [Fact]
    public void CompletionUsesCurrentViewportAndDoesNotMutateTextWhenHidden()
    {
        var state = NewState();
        var history = new InMemoryHistoryStore();
        history.AddCommand(new() { Command = "git status", WorkingDirectory = "." });
        var size = new ConsoleSize(80, 1);
        var controller = Create(state, history, new Clipboard(), () => size);
        state.State.SetText("git");

        controller.TextEdited();
        Assert.False(state.Completion.Visible);
        size = new ConsoleSize(80, 25);
        controller.TextEdited();
        Assert.True(state.Completion.Visible);
        Assert.Equal("git", state.State.Text);
    }

    private static CommandLineSessionState NewState() =>
        new() { State = new CommandLineState(), Completion = new CommandCompletionState() };

    private static CommandLineInputController Create(CommandLineSessionState state, IHistoryStore history,
        ITextClipboard clipboard, Func<ConsoleSize> viewportSize) =>
        new(state, clipboard, new CommandHistoryNavigator(history),
            new CommandCompletionController(history, state.Completion), viewportSize);

    private sealed class Clipboard : ITextClipboard
    {
        public string? Text { get; set; }
        public bool FailSet { get; set; }

        public bool TryGetText(out string text)
        {
            text = Text ?? string.Empty;
            return Text is not null;
        }

        public bool TrySetText(string text)
        {
            if (FailSet)
                return false;
            Text = text;
            return true;
        }
    }
}
