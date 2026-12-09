using CSharpFar.Console.Models;
using CSharpFar.Ui;

namespace CSharpFar.App.Rendering;

internal static class CommandLineLayoutCalculator
{
    public static ApplicationCommandLineFrame Calculate(
        int row,
        int width,
        string currentDirectory,
        CommandLineState state)
    {
        int safeWidth = Math.Max(0, width);
        int promptLength = currentDirectory.Length + 1;
        SingleLineTextEditState presentation = CommandLinePresentationState.Create(currentDirectory, state);
        int displayOffset = SingleLineTextInput.CalculateOffset(presentation, safeWidth);
        int cursorX = safeWidth > 0
            ? SingleLineTextInput.GetCursorX(0, safeWidth, presentation)
            : -1;
        UiCursorPlacement? cursor = cursorX >= 0 && cursorX < safeWidth
            ? new UiCursorPlacement(cursorX, row)
            : null;

        return new ApplicationCommandLineFrame(
            new Rect(0, row, safeWidth, safeWidth > 0 ? 1 : 0),
            promptLength,
            displayOffset,
            state.Text.Length,
            cursor) { DisplayText = presentation.Text };
    }
}
