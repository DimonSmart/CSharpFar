using CSharpFar.Console;
using CSharpFar.Console.Input;
using CSharpFar.Console.Models;

namespace CSharpFar.Ui;

/// <summary>Text editing model supplied by the host; the form owns layout and focus.</summary>
public interface IMultiLineTextModel
{
    int LineCount { get; }
    int CursorLine { get; }
    int CursorColumn { get; }
    string GetLine(int line);
    bool IsSelected(int line, int column);
    void MoveTo(int line, int column);
    bool HandleKey(ConsoleKeyInfo key, int visibleRows);
}

/// <summary>A scrollable multiline editor row using a host-provided document model.</summary>
public sealed class MultiLineTextRow : FormRow, IFormFocusTarget, IFormCursorProvider
{
    private readonly IMultiLineTextModel _model;
    private readonly int _height;
    private readonly bool _fullScreenEditor;
    private int _visibleRows;
    private Rect _visibleBounds;
    private int _top;
    private int _left;

    internal MultiLineTextRow(IMultiLineTextModel model, int height, bool fullScreenEditor)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _height = Math.Max(1, height);
        _visibleRows = _height;
        _fullScreenEditor = fullScreenEditor;
    }

    internal override FormRowRole Role { get; init; } = FormRowRole.TextInput;
    internal override int Height => _height;
    internal override int DesiredWidth => 40;

    private (int Top, int Left, int Column) View(Rect bounds)
    {
        int line = _model.CursorLine;
        string text = _model.GetLine(line);
        int column = ConsoleTextMetrics.CellOffsetFromUtf16Index(text, _model.CursorColumn);
        int height = Math.Max(1, bounds.Height);
        int top = Math.Clamp(_top, 0, Math.Max(0, _model.LineCount - height));
        if (line < top)
            top = line;
        else if (line >= top + height)
            top = line - height + 1;
        int left = HorizontalTextViewport.CalculateOffset(column, _left,
            ConsoleTextMetrics.GetCellWidth(text), bounds.Width);
        return (top, left, column);
    }

    internal override void Render(FormRowRenderContext context)
    {
        Rect bounds = context.VisibleBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        var (top, left, _) = View(bounds);
        context.PublishOnStable(() =>
        {
            _visibleRows = bounds.Height;
            _visibleBounds = bounds;
            _top = top;
            _left = left;
        });
        CellStyle normal = context.Focused ? DialogStyles.FocusedInput : DialogStyles.Input;
        CellStyle selected = context.Focused ? DialogStyles.Input : DialogStyles.FocusedInput;
        context.Canvas.FillRegion(bounds, normal);
        for (int row = 0; row < bounds.Height && top + row < _model.LineCount; row++)
        {
            string line = _model.GetLine(top + row);
            int cell = 0, index = 0;
            foreach (var rune in line.EnumerateRunes())
            {
                int width = ConsoleTextMetrics.GetCellWidth(rune);
                if (cell >= left && cell + width <= left + bounds.Width)
                {
                    string glyph = rune.Value == '\t' ? " " : RuneDisplay(rune);
                    context.Canvas.Write(bounds.X + cell - left, bounds.Y + row, glyph,
                        _model.IsSelected(top + row, index) ? selected : normal);
                }
                cell += width;
                index += rune.Utf16SequenceLength;
                if (cell >= left + bounds.Width)
                    break;
            }
        }
    }

    private static string RuneDisplay(System.Text.Rune rune) =>
        System.Text.Rune.IsControl(rune) ? " " : rune.ToString();

    bool IFormCursorProvider.TryGetCursor(FormRowRenderContext context, out FormCursorPlacement cursor)
    {
        Rect bounds = context.VisibleBounds;
        var (top, left, column) = View(bounds);
        cursor = new FormCursorPlacement(bounds.X + column - left, bounds.Y + _model.CursorLine - top);
        return context.Focused && bounds.Width > 0 && bounds.Height > 0;
    }

    internal override FormInputResult HandleKey(ConsoleKeyInfo key, FormRowInputContext context)
    {
        if (key.Key == ConsoleKey.Enter && key.Modifiers == ConsoleModifiers.Control)
            return FormInputResult.Submit();
        if (key.Key == ConsoleKey.F4 && key.Modifiers == 0 && _fullScreenEditor)
            return FormInputResult.Auxiliary("edit-script");
        if (key.Key is ConsoleKey.Tab or ConsoleKey.Escape)
            return FormInputResult.NotHandled;
        return _model.HandleKey(key, _visibleRows) ? FormInputResult.ValueChanged : FormInputResult.NotHandled;
    }

    internal override FormInputResult HandleMouse(MouseConsoleInputEvent mouse, FormRowMouseContext context)
    {
        if (mouse.Kind != MouseEventKind.Down || mouse.Button != MouseButton.Left || !_visibleBounds.Contains(mouse.X, mouse.Y))
            return FormInputResult.NotHandled;
        int line = Math.Clamp(_top + mouse.Y - _visibleBounds.Y, 0, _model.LineCount - 1);
        int column = ConsoleTextMetrics.Utf16IndexFromCellOffset(_model.GetLine(line), _left + mouse.X - _visibleBounds.X);
        _model.MoveTo(line, column);
        return FormInputResult.Handled;
    }
}
