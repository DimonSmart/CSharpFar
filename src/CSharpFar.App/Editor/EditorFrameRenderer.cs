using System.Text;
using CSharpFar.App.Rendering;
using CSharpFar.Console;
using CSharpFar.Console.Input;
using CSharpFar.Console.Models;
using CSharpFar.Core.Models;
using CSharpFar.Ui;

namespace CSharpFar.App.Editor;

/// <summary>Builds and draws editor frames without owning the editor session or input loop.</summary>
internal sealed class EditorFrameRenderer(
    CSharpFarPalette palette,
    AppSettings.EditorSettings settings,
    IEditorSyntaxHighlighter syntaxHighlighter,
    FileEditorPerformanceOptions? performanceOptions)
{
    private readonly CSharpFarPalette _palette = palette;
    private readonly AppSettings.EditorSettings _settings = settings;
    private readonly IEditorSyntaxHighlighter _syntaxHighlighter = syntaxHighlighter;
    private readonly FileEditorPerformanceOptions? _performanceOptions = performanceOptions;
    private readonly FunctionKeyBarController<ConsoleKeyInfo> _functionKeyBar = new();

    internal FileEditorFrame RenderFullFrame(
        EditorSession session,
        ConsoleModifiers functionKeyModifiers,
        UiRenderContext context,
        bool customCursorVisible)
    {
        long totalStart = _performanceOptions is null ? 0 : EditorPerformanceMetrics.Timestamp();
        long viewportStart = _performanceOptions is null ? 0 : EditorPerformanceMetrics.Timestamp();
        bool hasHeaderRow = context.Size.Height > 0;
        bool hasFunctionKeyBarRow = context.Size.Height > 1;
        bool hasStatusRow = context.Size.Height > 3;
        int reservedRows =
            (hasHeaderRow ? 1 : 0) +
            (hasStatusRow ? 1 : 0) +
            (hasFunctionKeyBarRow ? 1 : 0);
        int contentHeight = Math.Max(0, context.Size.Height - reservedRows);
        int contentWidth = Math.Max(0, context.Size.Width - 1);
        EditorViewport viewport = CalculateEffectiveViewport(session, contentHeight, contentWidth);
        TimeSpan viewportElapsed = _performanceOptions is null ? default : EditorPerformanceMetrics.Elapsed(viewportStart);
        Rect headerBounds = hasHeaderRow && context.Size.Width > 0
            ? new Rect(0, 0, context.Size.Width, 1)
            : new Rect(0, 0, 0, 0);
        Rect contentBounds = contentHeight > 0 && contentWidth > 0
            ? new Rect(0, 1, contentWidth, contentHeight)
            : new Rect(0, 0, 0, 0);
        Rect statusBounds = hasStatusRow && context.Size.Width > 0
            ? new Rect(0, context.Size.Height - 2, context.Size.Width, 1)
            : new Rect(0, 0, 0, 0);
        Rect functionKeyBarBounds = hasFunctionKeyBarRow && context.Size.Width > 0
            ? new Rect(0, context.Size.Height - 1, context.Size.Width, 1)
            : new Rect(0, 0, 0, 0);
        long syntaxStart = _performanceOptions is null ? 0 : EditorPerformanceMetrics.Timestamp();
        EditorSyntaxHighlightResult syntaxResult = ResolveSyntaxHighlighting(session, contentHeight, viewport.TopLine);
        TimeSpan syntaxElapsed = _performanceOptions is null ? default : EditorPerformanceMetrics.Elapsed(syntaxStart);
        IReadOnlyList<FunctionKeyBarAction<ConsoleKeyInfo>> functionKeyActions =
            CreateEditorFunctionKeyBarActions(functionKeyModifiers);
        Rect? scrollbarBounds = contentHeight > 0 && context.Size.Width > 1
            ? new Rect(context.Size.Width - 1, 1, 1, contentHeight)
            : null;
        ScrollState? scrollState = scrollbarBounds is not null
            ? new ScrollState
            {
                TotalItems = session.Document.Buffer.LineCount,
                ViewportItems = contentHeight,
                FirstVisibleIndex = viewport.TopLine,
            }
            : null;
        UiCursorPlacement cursor = BuildCursorPlacement(session, contentHeight, context.Size, viewport);
        bool usesCustomCursor = UsesCustomCursor(session);
        EditorRenderFingerprint fingerprint = CreateRenderFingerprint(
            session,
            context.Viewport,
            context.Size,
            contentHeight,
            contentWidth);
        var frame = new FileEditorFrame(
            session,
            context.Viewport,
            context.Size,
            headerBounds,
            contentBounds,
            statusBounds,
            functionKeyBarBounds,
            contentHeight,
            contentWidth,
            viewport.TopLine,
            viewport.LeftColumn,
            Math.Min(session.Document.Buffer.LineCount, viewport.TopLine + contentHeight),
            scrollbarBounds,
            scrollState,
            VerticalScrollbarFrame: null,
            functionKeyActions,
            cursor,
            usesCustomCursor,
            customCursorVisible,
            syntaxResult.Diagnostics,
            syntaxResult,
            fingerprint,
            EditorRenderPart.Full);

        long drawStart = _performanceOptions is null ? 0 : EditorPerformanceMetrics.Timestamp();
        long linesBefore = _performanceOptions?.Metrics.DrawTextLine.Ticks ?? 0;
        Draw(context.Canvas, frame);
        if (_performanceOptions is not null)
        {
            _performanceOptions.Metrics.AddFrame(new EditorPerformanceFrameMeasurement(
                true,
                EditorPerformanceMetrics.Elapsed(totalStart),
                viewportElapsed,
                syntaxElapsed,
                EditorPerformanceMetrics.Elapsed(drawStart),
                TimeSpan.FromTicks(_performanceOptions.Metrics.DrawTextLine.Ticks - linesBefore)));
        }
        return frame;
    }

    internal FileEditorFrame RenderPartialFrame(
        FileEditorFrame committedFrame,
        EditorSession session,
        ConsoleModifiers functionKeyModifiers,
        UiRenderContext context,
        bool customCursorVisible,
        EditorRenderPart parts)
    {
        long totalStart = _performanceOptions is null ? 0 : EditorPerformanceMetrics.Timestamp();
        EditorRenderFingerprint fingerprint = CreateRenderFingerprint(
            session,
            context.Viewport,
            context.Size,
            committedFrame.ContentHeight,
            committedFrame.ContentWidth);
        IReadOnlyList<FunctionKeyBarAction<ConsoleKeyInfo>> actions =
            parts.HasFlag(EditorRenderPart.FunctionKeyBar)
                ? CreateEditorFunctionKeyBarActions(functionKeyModifiers)
                : committedFrame.FunctionKeyActions;
        UiCursorPlacement cursor =
            parts.HasFlag(EditorRenderPart.Cursor)
                ? BuildCursorPlacement(
                    session,
                    committedFrame.ContentHeight,
                    committedFrame.Size,
                    new EditorViewport
                    {
                        TopLine = fingerprint.TopLine,
                        LeftColumn = fingerprint.LeftColumn,
                    })
                : committedFrame.CursorPlacement;
        var frame = committedFrame with
        {
            Session = session,
            FunctionKeyActions = actions,
            CursorPlacement = cursor,
            UsesCustomCursor = fingerprint.UsesCustomCursor,
            CustomCursorVisible = customCursorVisible,
            Fingerprint = fingerprint,
            RenderedParts = parts,
        };

        if (parts.HasFlag(EditorRenderPart.CursorVisual))
            DrawCursorVisual(context.Canvas, frame);
        if (parts.HasFlag(EditorRenderPart.Status) &&
            frame.StatusBarBounds.Width > 0 &&
            frame.StatusBarBounds.Height > 0)
        {
            DrawStatus(context.Canvas, session, frame.StatusBarBounds.Y, frame.Size);
        }
        if (parts.HasFlag(EditorRenderPart.FunctionKeyBar))
            DrawKeyBar(context.Canvas, frame.FunctionKeyBarBounds, actions);

        if (_performanceOptions is not null)
            _performanceOptions.Metrics.AddFrame(new EditorPerformanceFrameMeasurement(
                false, EditorPerformanceMetrics.Elapsed(totalStart), default, default, default, default));
        return frame;
    }

    internal EditorRenderPart ClassifyRenderChange(
        FileEditorFrame committedFrame,
        EditorSession session)
    {
        long started = _performanceOptions is null ? 0 : EditorPerformanceMetrics.Timestamp();
        try
        {
            EditorRenderFingerprint current = CreateRenderFingerprint(
                session,
                committedFrame.Viewport,
                committedFrame.Size,
                committedFrame.ContentHeight,
                committedFrame.ContentWidth);
            EditorRenderFingerprint previous = committedFrame.Fingerprint;
            if (previous.UsesCustomCursor ||
                current.UsesCustomCursor ||
                !SameExceptCursor(previous, current))
            {
                return EditorRenderPart.Full;
            }

            return previous.Cursor != current.Cursor
                ? EditorRenderPart.Cursor | EditorRenderPart.Status
                : EditorRenderPart.None;
        }
        finally
        {
            if (_performanceOptions is not null)
                _performanceOptions.Metrics.AddRenderClassification(EditorPerformanceMetrics.Elapsed(started));
        }
    }

    internal bool CanRenderPartial(
        FileEditorFrame committedFrame,
        EditorSession session,
        UiRenderContext context,
        EditorRenderPart parts)
    {
        if (parts.HasFlag(EditorRenderPart.Full))
            return false;

        const EditorRenderPart supported =
            EditorRenderPart.Cursor |
            EditorRenderPart.Status |
            EditorRenderPart.FunctionKeyBar |
            EditorRenderPart.CursorVisual;
        if ((parts & ~supported) != 0)
            return false;

        EditorRenderFingerprint current = CreateRenderFingerprint(
            session,
            context.Viewport,
            context.Size,
            committedFrame.ContentHeight,
            committedFrame.ContentWidth);
        EditorRenderFingerprint previous = committedFrame.Fingerprint;
        bool cursorChanged = previous.Cursor != current.Cursor;
        bool cursorUpdate = parts.HasFlag(EditorRenderPart.Cursor);
        if (cursorChanged != cursorUpdate)
            return false;
        if (cursorUpdate)
        {
            if (previous.UsesCustomCursor ||
                current.UsesCustomCursor ||
                !parts.HasFlag(EditorRenderPart.Status))
            {
                return false;
            }

            return SameExceptCursor(previous, current);
        }

        if (previous != current)
            return false;

        return !parts.HasFlag(EditorRenderPart.CursorVisual) ||
            current.UsesCustomCursor;
    }

    private EditorRenderFingerprint CreateRenderFingerprint(
        EditorSession session,
        ConsoleViewport viewport,
        ConsoleSize size,
        int contentHeight,
        int contentWidth)
    {
        EditorViewport effectiveViewport =
            CalculateEffectiveViewport(session, contentHeight, contentWidth);
        EditorDocumentFormat format = session.Document.Format;
        return new EditorRenderFingerprint(
            session.Document.Revision,
            session.Document.CleanRevision,
            session.Cursor,
            session.Selection,
            effectiveViewport.TopLine,
            effectiveViewport.LeftColumn,
            session.SyntaxHighlightingEnabled,
            session.SyntaxLanguage,
            session.SyntaxTheme,
            viewport,
            size,
            UsesCustomCursor(session),
            format.Encoding.CodePage,
            format.EmitByteOrderMark,
            format.LineEnding,
            session.UndoHistory.CanUndo,
            session.UndoHistory.CanRedo,
            EditorSettingsResolver.ResolveTabSize(_settings),
            _settings.ExpandTabs);
    }

    private static bool SameExceptCursor(
        EditorRenderFingerprint previous,
        EditorRenderFingerprint current) =>
        previous with { Cursor = current.Cursor } == current;

    private void Draw(IUiCanvas canvas, FileEditorFrame frame)
    {
        if (frame.HeaderBounds.Width > 0 && frame.HeaderBounds.Height > 0)
            DrawHeader(canvas, frame.Session, frame.Size);
        if (frame.ContentBounds.Width > 0 && frame.ContentBounds.Height > 0)
            DrawContent(canvas, frame);
        if (frame.StatusBarBounds.Width > 0 && frame.StatusBarBounds.Height > 0)
            DrawStatus(canvas, frame.Session, frame.StatusBarBounds.Y, frame.Size);
        DrawKeyBar(canvas, frame.FunctionKeyBarBounds, frame.FunctionKeyActions);
    }

    private void DrawHeader(IUiCanvas canvas, EditorSession session, ConsoleSize size)
    {
        string dirty = session.Document.IsDirty ? "*" : " ";
        string readOnly = session.ReadOnly ? " RO" : string.Empty;
        string left = $"{dirty} {session.FilePath}{readOnly}";
        string right = $" {session.Document.Format.EncodingDisplayName} {session.Document.Format.BomDisplayName} {session.Document.Format.LineEndingDisplayName} ";
        int rightWidth = ConsoleTextMetrics.GetCellWidth(right);
        int leftWidth = Math.Max(0, size.Width - rightWidth);
        string fittedRight = ConsoleTextMetrics.TruncateToCells(right, Math.Max(0, size.Width - leftWidth));
        canvas.Write(0, 0, Fit(left, leftWidth) + fittedRight, CSharpFarPaletteStyles.PathHeaderActive(_palette));
    }

    private EditorSyntaxHighlightResult ResolveSyntaxHighlighting(EditorSession session, int contentHeight, int topLine)
    {
        try
        {
            var result = _syntaxHighlighter.Highlight(new EditorSyntaxHighlightRequest
            {
                FilePath = session.FilePath,
                Buffer = session.Document.Buffer,
                DocumentRevision = session.Document.Revision,
                FirstLineIndex = topLine,
                LineCount = contentHeight,
                Settings = _settings,
                Cache = session.SyntaxHighlightCache,
                Palette = _palette,
                BaseStyle = EditorTextStyle(),
                IsEnabledForSession = session.SyntaxHighlightingEnabled,
                SessionLanguage = session.SyntaxLanguage,
                SessionTheme = session.SyntaxTheme,
            });
            return result;
        }
        catch (Exception ex)
        {
            var result = EditorSyntaxHighlightResult.Disabled($"Syn:error {ex.Message}");
            return result;
        }
    }

    private void DrawContent(IUiCanvas canvas, FileEditorFrame frame)
    {
        EditorSession session = frame.Session;
        int textWidth = frame.ContentBounds.Width;
        var syntaxSpansByLine = frame.SyntaxResult.Spans
            .OrderBy(span => span.LineIndex)
            .ThenBy(span => span.StartColumn)
            .GroupBy(span => span.LineIndex)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<EditorColorSpan>)group.ToArray());

        for (int row = 0; row < frame.ContentHeight; row++)
        {
            int lineIndex = frame.TopLine + row;
            if (lineIndex < session.Document.Buffer.LineCount)
            {
                syntaxSpansByLine.TryGetValue(lineIndex, out var lineSpans);
                DrawTextLine(canvas, frame, lineIndex, frame.ContentBounds.Y + row, textWidth, lineSpans ?? []);
            }
            else
            {
                canvas.Write(frame.ContentBounds.X, frame.ContentBounds.Y + row, new string(' ', textWidth), EditorTextStyle());
            }
        }

        if (frame.ScrollBarBounds is { } bounds)
        {
            canvas.FillRegion(bounds, EditorTextStyle());

            if (frame.VerticalScrollState is { } scrollState)
            {
                new ScrollBarRenderer().RenderVerticalScrollbar(
                    canvas,
                    bounds,
                    scrollState,
                    new ScrollBarOptions { Enabled = true, DrawWhenNotScrollable = false },
                    CSharpFarPaletteStyles.DialogBorder(_palette));
            }
        }
    }

    private void DrawCursorVisual(IUiCanvas canvas, FileEditorFrame frame)
    {
        if (frame.ContentBounds.Width <= 0 || frame.ContentBounds.Height <= 0)
            return;

        int lineIndex = frame.Fingerprint.Cursor.Line;
        int row = lineIndex - frame.TopLine;
        if (row < 0 || row >= frame.ContentHeight)
            return;

        IReadOnlyList<EditorColorSpan> spans = frame.SyntaxResult.Spans
            .Where(span => span.LineIndex == lineIndex)
            .ToArray();
        DrawTextLine(
            canvas,
            frame,
            lineIndex,
            frame.ContentBounds.Y + row,
            frame.ContentBounds.Width,
            spans);
    }

    private void DrawStatus(IUiCanvas canvas, EditorSession session, int y, ConsoleSize size)
    {
        string status = FormatStatus(
            session.Cursor.Line + 1,
            CursorColumnStatus(session),
            CurrentCharacterStatus(session),
            session.UndoHistory.CanUndo,
            session.UndoHistory.CanRedo,
            session.SyntaxDiagnostics.StatusText);
        canvas.Write(0, y, Fit(status, size.Width), CSharpFarPaletteStyles.CommandLine(_palette));
    }

    private static string FormatStatus(
        int line,
        int column,
        string character,
        bool canUndo,
        bool canRedo,
        string syntax)
    {
        const int lineFieldWidth = 13;
        const int columnFieldWidth = 14;
        const int characterFieldWidth = 16;

        string lineField = $"Ln {line}".PadRight(lineFieldWidth);
        string columnField = $"Col {column}".PadRight(columnFieldWidth);
        string characterField = character.PadRight(characterFieldWidth);
        string undoField = $"Undo:{(canUndo ? "Y" : "N")}";
        string redoField = $"Redo:{(canRedo ? "Y" : "N")}";
        return $" {lineField} {columnField} {characterField} {undoField} {redoField} {syntax}";
    }

    private void DrawKeyBar(
        IUiCanvas canvas,
        Rect bounds,
        IReadOnlyList<FunctionKeyBarAction<ConsoleKeyInfo>> actions)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        _functionKeyBar.Render(canvas, bounds.Y, bounds.Width, actions);
    }

    internal bool TryGetFunctionKeyAction(
        MouseConsoleInputEvent mouse,
        FileEditorFrame frame,
        out ConsoleKeyInfo key)
    {
        Rect bounds = frame.FunctionKeyBarBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            key = default;
            return false;
        }

        return _functionKeyBar.TryGetAction(
            mouse,
            bounds.Y,
            bounds.Width,
            frame.FunctionKeyActions,
            out key);
    }

    private static IReadOnlyList<FunctionKeyBarAction<ConsoleKeyInfo>> CreateEditorFunctionKeyBarActions(
        ConsoleModifiers modifiers) =>
        EditorCommandBindings.ForModifiers(modifiers)
            .Select(binding => new FunctionKeyBarAction<ConsoleKeyInfo>(
                binding.KeyNumber,
                binding.Label,
                ToConsoleKeyInfo(binding)))
            .ToArray();

    private static ConsoleKeyInfo ToConsoleKeyInfo(EditorCommandBinding binding) =>
        new(
            '\0',
            binding.Key,
            shift: (binding.Modifiers & ConsoleModifiers.Shift) != 0,
            alt: (binding.Modifiers & ConsoleModifiers.Alt) != 0,
            control: (binding.Modifiers & ConsoleModifiers.Control) != 0);

    private void DrawTextLine(
        IUiCanvas canvas,
        FileEditorFrame frame,
        int lineIndex,
        int screenY,
        int width,
        IReadOnlyList<EditorColorSpan> syntaxSpans)
    {
        long started = _performanceOptions is null ? 0 : EditorPerformanceMetrics.Timestamp();
        try
        {
            EditorSession session = frame.Session;
            string line = session.Document.Buffer.GetLine(lineIndex);
            EditorVisualLineRenderer.Render(
                canvas,
                frame.ContentBounds.X,
                screenY,
                width,
                line,
                lineIndex,
                frame.LeftColumn,
                EditorSettingsResolver.ResolveTabSize(_settings),
                syntaxSpans,
                session.Selection,
                session.Cursor.Line,
                session.Cursor.Column,
                frame.CustomCursorVisible,
                EditorTextStyle(),
                EditorSelectionStyle());
        }
        finally
        {
            if (_performanceOptions is not null)
                _performanceOptions.Metrics.AddDrawTextLine(EditorPerformanceMetrics.Elapsed(started));
        }
    }


    private CellStyle EditorSelectionStyle() =>
        new(_palette.CommandLineBg, _palette.CommandLineFg);

    private CellStyle EditorTextStyle() =>
        new(_palette.CommandLineFg, _palette.PanelBackground);

    private UiCursorPlacement BuildCursorPlacement(
        EditorSession session,
        int contentHeight,
        ConsoleSize size,
        EditorViewport viewport)
    {
        string line = session.Document.Buffer.GetLine(session.Cursor.Line);
        if (session.Cursor.Column < line.Length &&
            EditorUnicode.DisplayCellWidthAt(line, session.Cursor.Column) > 1)
        {
            return new UiCursorPlacement(0, 0, Visible: false);
        }

        int screenRow = 1 + (session.Cursor.Line - viewport.TopLine);
        int screenCol = VisualColumn(line, session.Cursor.Column) - viewport.LeftColumn;
        bool visible = screenRow >= 1 && screenRow <= contentHeight && screenCol >= 0 && screenCol < size.Width - 1;
        return new UiCursorPlacement(Math.Max(0, screenCol), Math.Max(0, screenRow), visible);
    }

    private static bool UsesCustomCursor(EditorSession session)
    {
        string line = session.Document.Buffer.GetLine(session.Cursor.Line);
        return session.Cursor.Column < line.Length &&
            EditorUnicode.DisplayCellWidthAt(line, session.Cursor.Column) > 1;
    }

    private EditorViewport CalculateEffectiveViewport(EditorSession session, int contentHeight, int contentWidth)
    {
        int topLine = session.Viewport.TopLine;
        if (contentHeight <= 0)
        {
            topLine = session.Cursor.Line;
        }
        else if (session.Cursor.Line < topLine)
        {
            topLine = session.Cursor.Line;
        }
        else if (session.Cursor.Line >= topLine + contentHeight)
        {
            topLine = session.Cursor.Line - contentHeight + 1;
        }

        string line = session.Document.Buffer.GetLine(session.Cursor.Line);
        int visualColumn = VisualColumn(line, session.Cursor.Column);
        int leftColumn = contentWidth <= 0 ? visualColumn :
            HorizontalTextViewport.CalculateOffset(visualColumn, session.Viewport.LeftColumn,
                MeasureHorizontalExtent(line, session.Cursor.Column, visualColumn, contentWidth), contentWidth);

        return new EditorViewport { TopLine = topLine, LeftColumn = leftColumn };
    }

    // Only the text within a viewport of the caret can affect the end clamp.
    // Avoid measuring the entire tail of very long document lines on every key.
    private int MeasureHorizontalExtent(string line, int logicalColumn, int visualColumn, int viewportWidth)
    {
        if (logicalColumn >= line.Length)
            return visualColumn;

        int tabSize = EditorSettingsResolver.ResolveTabSize(_settings);
        int visual = visualColumn;
        for (int index = EditorUnicode.NormalizeScalarBoundary(line, logicalColumn);
             index < line.Length && visual - visualColumn < viewportWidth;
             index = EditorUnicode.NextScalarColumn(line, index))
        {
            visual += line[index] == '\t'
                ? tabSize - visual % tabSize
                : EditorUnicode.DisplayCellWidthAt(line, index);
        }
        return visual;
    }

    private int VisualColumn(string line, int logicalColumn)
    {
        int tabSize = EditorSettingsResolver.ResolveTabSize(_settings);
        int visual = 0;
        int end = Math.Min(EditorUnicode.NormalizeScalarBoundary(line, logicalColumn), line.Length);
        for (int index = 0; index < end;)
        {
            visual += line[index] == '\t'
                ? tabSize - visual % tabSize
                : EditorUnicode.DisplayCellWidthAt(line, index);
            index = EditorUnicode.NextScalarColumn(line, index);
        }

        return visual + Math.Max(0, logicalColumn - line.Length);
    }

    private int LogicalColumnFromVisualColumn(string line, int targetVisualColumn)
    {
        int tabSize = EditorSettingsResolver.ResolveTabSize(_settings);
        int visual = 0;
        for (int logical = 0; logical < line.Length;)
        {
            int width = line[logical] == '\t'
                ? tabSize - visual % tabSize
                : EditorUnicode.DisplayCellWidthAt(line, logical);
            if (targetVisualColumn < visual + width)
                return logical;

            visual += width;
            logical = EditorUnicode.NextScalarColumn(line, logical);
        }

        return line.Length + Math.Max(0, targetVisualColumn - visual);
    }

    private static string CurrentCharacterStatus(EditorSession session)
    {
        string line = session.Document.Buffer.GetLine(session.Cursor.Line);
        if (session.Cursor.Column < line.Length)
        {
            if (EditorUnicode.TryGetScalarAt(line, session.Cursor.Column, out Rune scalar))
                return $"U+{scalar.Value:X4}/{scalar.Value}";

            char currentChar = line[session.Cursor.Column];
            return $"U+{(int)currentChar:X4}/{(int)currentChar}";
        }

        string? lineEnding = session.Document.Buffer.GetLineEnding(session.Cursor.Line);
        if (lineEnding is not null)
            return LineEndingStatus(lineEnding);

        return "EOF";
    }

    private static int CursorColumnStatus(EditorSession session)
    {
        string line = session.Document.Buffer.GetLine(session.Cursor.Line);
        int realColumn = Math.Min(session.Cursor.Column, line.Length);
        int virtualColumn = Math.Max(0, session.Cursor.Column - line.Length);
        return EditorUnicode.ScalarColumnFromUtf16Column(line, realColumn) + virtualColumn + 1;
    }

    private static string LineEndingStatus(string lineEnding) =>
        lineEnding switch
        {
            "\r\n" => "CRLF",
            "\n" => "LF",
            "\r" => "CR",
            _ => "EOL",
        };

    private static string Fit(string text, int width) =>
        ConsoleTextMetrics.FitToCells(text, width);

    internal bool TryGetTextMousePosition(
        MouseConsoleInputEvent mouse,
        FileEditorFrame frame,
        bool clampToContent,
        out EditorPosition position)
    {
        position = default;

        Rect content = frame.ContentBounds;
        if (content.Width <= 0 || content.Height <= 0)
            return false;

        int textX = mouse.X;
        int textY = mouse.Y;
        if (clampToContent)
        {
            textX = Math.Clamp(textX, content.X, content.X + content.Width - 1);
            textY = Math.Clamp(textY, content.Y, content.Y + content.Height - 1);
        }
        else if (!content.Contains(textX, textY))
        {
            return false;
        }

        int lineIndex = Math.Clamp(
            frame.TopLine + textY - content.Y,
            0,
            frame.Session.Document.Buffer.LineCount - 1);
        string line = frame.Session.Document.Buffer.GetLine(lineIndex);
        int visualColumn = frame.LeftColumn + textX - content.X;
        position = new EditorPosition(lineIndex, LogicalColumnFromVisualColumn(line, visualColumn));
        return true;
    }
}
