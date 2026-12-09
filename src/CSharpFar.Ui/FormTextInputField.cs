using CSharpFar.Console.Input;
using CSharpFar.Console.Models;

namespace CSharpFar.Ui;

/// <summary>Shared interaction mechanics for a single-line form text field.</summary>
internal sealed class FormTextInputField
{
    private readonly CommandLineState _buffer;
    private readonly SingleLineTextHistoryState? _history;
    private readonly bool _maskInput;
    private bool _enabled = true;
    private bool _previouslyFocused;
    private string? _committedDisplayText;
    private int _committedOffset;

    public FormTextInputField(CommandLineState buffer, SingleLineTextHistoryState? history, bool maskInput = false)
    {
        _buffer = buffer;
        _history = history;
        _maskInput = maskInput;
    }

    public CommandLineState Buffer => _buffer;
    public SingleLineTextHistoryState? History => _history;
    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value)
                _history?.Close();
        }
    }
    public string? DisabledReason { get; set; }

    public void Render(FormRowRenderContext context, Rect bounds)
    {
        bool focused = Enabled && context.Focused;
        if (focused && !_previouslyFocused && _history is { IsDropdownOpen: false })
            _history.History.Refresh();
        _previouslyFocused = focused;
        string displayText = SingleLineTextInput.GetDisplayText(_buffer, _maskInput);
        SingleLineTextInput.Render(context.Canvas, bounds.X, bounds.Y, bounds.Width, _buffer,
            focused ? DialogStyles.FocusedInput : DisabledFormControlPresentation.Style(Enabled, DialogStyles.Input),
            DisabledFormControlPresentation.Style(Enabled, DialogStyles.Input), Enabled ? _history : null, maskInput: _maskInput, renderDropdown: false,
            commitOffset: offset => context.PublishOnStable(() =>
            {
                _buffer.HorizontalOffset = offset;
                _committedOffset = offset;
                _committedDisplayText = displayText;
            }));
    }

    public bool TryGetCursor(FormRowRenderContext context, Rect bounds, out FormCursorPlacement cursor)
    {
        int textWidth = _history is null ? bounds.Width : Math.Max(0, bounds.Width - 1);
        cursor = new FormCursorPlacement(Math.Min(bounds.X + textWidth - 1, SingleLineTextInput.GetCursorX(bounds.X, textWidth, _buffer, _maskInput)), bounds.Y);
        return Enabled && context.Focused && textWidth > 0;
    }

    public FormInputResult HandleKey(ConsoleKeyInfo key, FormRowInputContext context)
    {
        if (!Enabled)
            return FormInputResult.NotHandled;
        if (_maskInput && (key.Key is ConsoleKey.C or ConsoleKey.X) &&
            key.Modifiers == ConsoleModifiers.Control)
            return FormInputResult.Handled;
        string? error = null;
        string before = _buffer.Text;
        TextInputKeyResult result = SingleLineTextInput.HandleKey(_buffer, key, ref error, _history, int.MaxValue);
        return result switch
        {
            TextInputKeyResult.TextChanged when _buffer.Text != before => FormInputResult.ValueChanged,
            TextInputKeyResult.TextChanged or TextInputKeyResult.Handled => FormInputResult.Handled,
            TextInputKeyResult.AcceptCurrentText => FormInputResult.OverlayChanged,
            _ => FormInputResult.NotHandled,
        };
    }

    public FormInputResult HandleMouse(MouseConsoleInputEvent mouse, FormRowMouseContext context, Rect bounds)
    {
        if (!Enabled)
            return FormInputResult.NotHandled;
        if (mouse is not { Button: MouseButton.Left, Kind: MouseEventKind.Down } || !bounds.Contains(mouse.X, mouse.Y))
            return FormInputResult.NotHandled;

        string displayText = _committedDisplayText ?? SingleLineTextInput.GetDisplayText(_buffer, _maskInput);
        int offset = _committedDisplayText is null ? _buffer.HorizontalOffset : _committedOffset;
        int target = ConsoleTextMetrics.Utf16IndexFromCellOffset(displayText, offset + mouse.X - bounds.X);
        _buffer.MoveCursor(target - _buffer.CursorPosition);
        return FormInputResult.Handled;
    }

    public bool IsHistoryArrow(MouseConsoleInputEvent mouse, Rect bounds) =>
        Enabled && _history is not null && SingleLineTextInput.IsHistoryArrowHit(bounds.X, bounds.Width, bounds.Y, mouse.X, mouse.Y);

    public FormCompositeFrame BuildCompositeFrame(Rect bounds, ConsoleViewport viewport, UiTargetId rowTarget)
    {
        SingleLineTextHistoryFrame? frame = !Enabled || _history is null
            ? null
            : SingleLineTextInput.CalculateHistoryDropdownFrame(bounds.X, bounds.Y, bounds.Width, viewport.Height, _history);
        if (frame is not { } value)
            return FormCompositeFrame.Closed();

        var children = new List<FormCompositeTarget>
        {
            new(FormTargetIds.ForHistoryDropdown(rowTarget), value.PopupBounds, Kind: FormTargetKind.HistoryDropdown),
        };
        if (value.ScrollbarBounds is Rect scrollbar)
            children.Add(new FormCompositeTarget(FormTargetIds.ForHistoryScrollbar(rowTarget), scrollbar, Kind: FormTargetKind.HistoryScrollbar, CapturesMouse: true));
        return FormCompositeFrame.Open(new TextHistoryCompositeSnapshot(value), children);
    }

    public void RenderCompositeOverlay(FormRowRenderContext context, FormCompositeFrame frame)
    {
        if (_history is not null && frame.State is TextHistoryCompositeSnapshot { Frame: var historyFrame })
            SingleLineTextInput.RenderHistoryDropdown(context.Canvas, _history, historyFrame);
    }

    public FormInputResult HandleCompositeMouse(
        MouseConsoleInputEvent mouse,
        FormRowMouseContext context,
        Rect bounds,
        FormCompositeFrame frame,
        UiTargetId? childTargetId)
    {
        if (!Enabled)
            return FormInputResult.NotHandled;
        string before = _buffer.Text;
        if (_history is not null && frame.State is TextHistoryCompositeSnapshot { Frame: var historyFrame })
        {
            if (_history.MatchSetVersion != historyFrame.MatchSetVersion || _history.Matches.Count != historyFrame.Snapshot.ItemCount)
                return FormInputResult.NotHandled;
            bool handled = childTargetId switch
            {
                { } target when frame.Overlay?.ChildTargets.FirstOrDefault(child => child.Id == target)?.Kind == FormTargetKind.HistoryScrollbar => SingleLineTextInput.TryHandleHistoryScrollbarMouse(_history, mouse, historyFrame),
                { } target when frame.Overlay?.ChildTargets.FirstOrDefault(child => child.Id == target)?.Kind == FormTargetKind.HistoryDropdown => SingleLineTextInput.TryHandleHistoryPopupContentMouse(_history, _buffer, mouse, historyFrame),
                _ => false,
            };
            if (handled)
                return _buffer.Text != before ? FormInputResult.ValueChanged : FormInputResult.Handled;
        }

        return HandleMouse(mouse, context, bounds);
    }
}
