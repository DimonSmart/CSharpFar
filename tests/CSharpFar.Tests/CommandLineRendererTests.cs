using CSharpFar.App.Rendering;
using CSharpFar.Console;
using CSharpFar.Core.Models;
using CSharpFar.Tests.Fakes;

namespace CSharpFar.Tests;

public sealed class CommandLineRendererTests
{
    [Fact]
    public void Render_LongCommandAtEnd_ShowsBlankCellAfterLastCharacter()
    {
        var driver = new FakeConsoleDriver(width: 10, height: 1);
        CommandLineRenderer? renderer = null;
        var state = new CommandLineState();
        state.SetText("abcdefghij");

        UiTestRender.Render(new ScreenRenderer(driver), canvas =>
        {
            renderer = new CommandLineRenderer(canvas);
            renderer.Render(0, 10, string.Empty, state);
        });

        Assert.Equal("bcdefghij ", driver.GetRow(0));
        Assert.Equal(9, renderer!.GetCursorX(10, string.Empty, state));
        Assert.Equal('j', driver.GetCell(8, 0).Character);
        Assert.Equal(' ', driver.GetCell(9, 0).Character);
    }

    [Fact]
    public void Render_LongCommandBeforeLastCharacter_KeepsEndVisibleWithinMargin()
    {
        var driver = new FakeConsoleDriver(width: 10, height: 1);
        CommandLineRenderer? renderer = null;
        var state = new CommandLineState();
        state.SetText("abcdefghij");
        state.MoveCursor(-1);

        UiTestRender.Render(new ScreenRenderer(driver), canvas =>
        {
            renderer = new CommandLineRenderer(canvas);
            renderer.Render(0, 10, string.Empty, state);
        });

        Assert.Equal("bcdefghij ", driver.GetRow(0));
        Assert.Equal(8, renderer!.GetCursorX(10, string.Empty, state));
        Assert.Equal('j', driver.GetCell(8, 0).Character);
    }

    [Fact]
    public void Render_LeftFromEnd_MovesCaretBeforeScrolling()
    {
        var driver = new FakeConsoleDriver(width: 10, height: 1);
        var state = new CommandLineState();
        state.SetText("abcdefghijklmnopqrst");
        void Render() => UiTestRender.Render(new ScreenRenderer(driver), canvas =>
            new CommandLineRenderer(canvas).Render(0, 10, string.Empty, state));

        Render();
        string end = driver.GetRow(0);
        state.MoveCursor(-1);
        Render();
        Assert.Equal(end, driver.GetRow(0));
        Assert.Equal(8, CommandLineLayoutCalculator.Calculate(0, 10, string.Empty, state).Cursor!.Value.X);
        for (int i = 0; i < 7; i++)
            state.MoveCursor(-1);
        Render();
        Assert.NotEqual(end, driver.GetRow(0));
        Assert.Equal(2, CommandLineLayoutCalculator.Calculate(0, 10, string.Empty, state).Cursor!.Value.X);
    }

    [Fact]
    public void Layout_WidePromptAndCommand_MapMouseCellsToTextPositions()
    {
        var state = new CommandLineState();
        state.SetText("abc界de");
        var frame = CommandLineLayoutCalculator.Calculate(0, 20, "界", state);

        Assert.Equal(0, frame.TextPositionFromX(3));
        Assert.Equal(1, frame.TextPositionFromX(4));
        Assert.Equal(3, frame.TextPositionFromX(7));
        Assert.Equal(4, frame.TextPositionFromX(8));
    }

    [Fact]
    public void Render_SelectionUsesInvertedCommandLineStyle()
    {
        var driver = new FakeConsoleDriver(width: 40, height: 3);
        var state = new CommandLineState();
        state.SetText("abc");
        state.SelectAll();

        UiTestRender.Render(new ScreenRenderer(driver), canvas =>
        {
            var renderer = new CommandLineRenderer(canvas);
            renderer.Render(1, 40, "C:\\Work", state);
        });

        int promptLength = "C:\\Work>".Length;
        var promptCell = driver.GetCell(0, 1);
        var selectedCell = driver.GetCell(promptLength, 1);

        Assert.Equal('C', promptCell.Character);
        Assert.Equal(ConsoleColor.White, promptCell.Foreground);
        Assert.Equal(ConsoleColor.Black, promptCell.Background);
        Assert.Equal('a', selectedCell.Character);
        Assert.Equal(ConsoleColor.Black, selectedCell.Foreground);
        Assert.Equal(ConsoleColor.White, selectedCell.Background);
    }

    [Fact]
    public void Render_MultilineCommand_DisplaysEachNewlineAsOneCell()
    {
        var driver = new FakeConsoleDriver(width: 20, height: 1);
        var state = new CommandLineState();
        state.SetText("abc\ndef");

        UiTestRender.Render(new ScreenRenderer(driver), canvas =>
            new CommandLineRenderer(canvas).Render(0, 20, string.Empty, state));

        Assert.Equal(">abc↩def", driver.GetRow(0).TrimEnd());
    }
}
