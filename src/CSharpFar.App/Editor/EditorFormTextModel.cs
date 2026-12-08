using System.Text;
using CSharpFar.Core.Models;
using CSharpFar.Ui;

namespace CSharpFar.App.Editor;

/// <summary>Adapts the built-in editor's document, Unicode navigation, selection and undo history to a form.</summary>
internal sealed class EditorFormTextModel : IMultiLineTextModel
{
    private readonly ITextClipboard _clipboard;
    private readonly EditorSession _session;

    public EditorFormTextModel(string text, ITextClipboard? clipboard = null)
    {
        _clipboard = clipboard ?? TextCopyTextClipboard.Instance;
        _session = CreateSession("Command", text, new AppSettings.EditorSettings());
        _session.MoveToDocumentEnd();
    }

    internal static EditorSession CreateSession(string name, string text, AppSettings.EditorSettings settings) =>
        new(name, new EditorDocument(EditorTextBuffer.FromText(text),
            new EditorDocumentFormat(Encoding.UTF8, false, EditorLineEnding.Mixed, "UTF-8")),
            settings, readOnly: false);

    public string Text => _session.Document.Buffer.GetText(_session.Document.Format);
    public int LineCount => _session.Document.Buffer.LineCount;
    public int CursorLine => _session.Cursor.Line;
    public int CursorColumn => _session.Cursor.Column;
    public string GetLine(int line) => _session.Document.Buffer.GetLine(line);

    public void ReplaceText(string text)
    {
        if (text == Text) return;
        _session.SelectAll();
        if (text.Length == 0)
            _session.DeleteSelection();
        else
            _session.InsertText(text, "Replace command");
    }

    public bool IsSelected(int line, int column)
    {
        if (_session.Selection is not { IsEmpty: false } selection)
            return false;
        var (start, end) = selection.OrderedRange;
        var position = new EditorPosition(line, column);
        return EditorTextBuffer.Compare(position, start) >= 0 && EditorTextBuffer.Compare(position, end) < 0;
    }

    public void MoveTo(int line, int column) => _session.MoveTo(new EditorPosition(line, column));

    public bool HandleKey(ConsoleKeyInfo key, int visibleRows)
    {
        bool shift = (key.Modifiers & ConsoleModifiers.Shift) != 0;
        bool control = (key.Modifiers & ConsoleModifiers.Control) != 0;
        if ((key.Modifiers & ConsoleModifiers.Alt) != 0) return false;

        if (control)
        {
            switch (key.Key)
            {
                case ConsoleKey.A: _session.SelectAll(); return true;
                case ConsoleKey.C:
                    string copy = _session.CopySelection();
                    if (copy.Length > 0) _clipboard.TrySetText(copy);
                    return true;
                case ConsoleKey.X:
                    string cut = _session.CopySelection();
                    if (cut.Length > 0 && _clipboard.TrySetText(cut)) _session.CutSelection();
                    return true;
                case ConsoleKey.V:
                    if (_clipboard.TryGetText(out string paste)) _session.PasteText(paste);
                    return true;
                case ConsoleKey.Z when shift: _session.Redo(); return true;
                case ConsoleKey.Z: _session.Undo(); return true;
                case ConsoleKey.Y: _session.Redo(); return true;
                case ConsoleKey.Home: _session.MoveToDocumentStart(shift); return true;
                case ConsoleKey.End: _session.MoveToDocumentEnd(shift); return true;
                case ConsoleKey.LeftArrow: _session.MoveWordLeft(shift); return true;
                case ConsoleKey.RightArrow: _session.MoveWordRight(shift); return true;
                case ConsoleKey.Backspace: _session.DeleteWordLeft(); return true;
                case ConsoleKey.Delete: _session.DeleteWordRight(); return true;
            }
        }

        switch (key.Key)
        {
            case ConsoleKey.LeftArrow: _session.MoveLeft(shift); return true;
            case ConsoleKey.RightArrow:
                if (CursorColumn < GetLine(CursorLine).Length)
                    _session.MoveRight(shift);
                else if (CursorLine + 1 < LineCount)
                    _session.MoveTo(new EditorPosition(CursorLine + 1, 0), shift);
                return true;
            case ConsoleKey.UpArrow: MoveVertical(-1, shift); return true;
            case ConsoleKey.DownArrow: MoveVertical(1, shift); return true;
            case ConsoleKey.PageUp: MoveVertical(-Math.Max(1, visibleRows), shift); return true;
            case ConsoleKey.PageDown: MoveVertical(Math.Max(1, visibleRows), shift); return true;
            case ConsoleKey.Home: _session.MoveToLineStart(shift); return true;
            case ConsoleKey.End: _session.MoveToLineEnd(shift); return true;
            case ConsoleKey.Backspace: _session.DeleteBack(); return true;
            case ConsoleKey.Delete: _session.DeleteForward(); return true;
            case ConsoleKey.Enter when !control:
                _session.InsertText(GetLineEnding());
                return true;
        }

        if (!control && key.KeyChar >= ' ')
        {
            _session.InsertText(key.KeyChar.ToString());
            return true;
        }
        return false;
    }

    private void MoveVertical(int delta, bool select)
    {
        int line = Math.Clamp(CursorLine + delta, 0, LineCount - 1);
        _session.MoveTo(new EditorPosition(line, Math.Min(CursorColumn, GetLine(line).Length)), select);
    }

    private string GetLineEnding() =>
        _session.Document.Buffer.GetLineEnding(CursorLine) ??
        (CursorLine > 0 ? _session.Document.Buffer.GetLineEnding(CursorLine - 1) : null) ?? "\n";
}
