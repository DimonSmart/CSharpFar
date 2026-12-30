using System.Globalization;
using CSharpFar.App.Dialogs;
using CSharpFar.App.Rendering;
using CSharpFar.Console;
using CSharpFar.Console.Input;
using CSharpFar.Console.Models;
using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;
using CSharpFar.Core.Services;
using CSharpFar.Ui;

namespace CSharpFar.App.Editor;

/// <summary>
/// Full-screen text file editor backed by an editor session and document model.
/// </summary>
internal sealed partial class FileEditor
{
    private const int CustomCursorBlinkIntervalMs = 500;

    private readonly ModalDialogHost _modalDialogs;
    private readonly DialogService _dialogs;
    private readonly InteractiveSurfaceHost _surfaces;
    private readonly EditorFrameRenderer _renderer;
    private readonly AppSettings.EditorSettings _settings;
    private readonly EditorFileService _fileService;
    private readonly ITextClipboard _clipboard;
    private readonly EditorFileNameInsertionContext? _fileNameInsertionContext;
    private readonly EditorSyntaxDialog _syntaxDialog;
    private readonly FilePanelSourceRegistry? _sourceRegistry;
    private readonly FormFieldFactory _fields;
    private readonly FileEditorPerformanceOptions? _performanceOptions;
    private EditorSearchOptions? _lastSearch;
    private string _lastReplacement = string.Empty;
    private bool _markMode;
    private bool _persistentSelection;
    private IFilePanelSource? _activeSource;
    private string? _activeSourcePath;
    private Task<EditorFileService.SaveResult>? _pendingProviderSave;
    private bool _closeAfterProviderSave;
    private bool _memoryDocument;
    private string? _acceptedMemoryText;

    internal FileEditor(
        InteractiveSurfaceHost surfaces,
        ModalDialogHost modalDialogs,
        DialogService dialogs,
        CSharpFarPalette? palette,
        AppSettings.EditorSettings? settings,
        ITextClipboard? clipboard,
        FormFieldFactory fields,
        EditorFileNameInsertionContext? fileNameInsertionContext,
        IEditorSyntaxHighlighter? syntaxHighlighter,
        FilePanelSourceRegistry? sourceRegistry = null,
        FileEditorPerformanceOptions? performanceOptions = null)
    {
        _surfaces = surfaces ?? throw new ArgumentNullException(nameof(surfaces));
        _modalDialogs = modalDialogs ?? throw new ArgumentNullException(nameof(modalDialogs));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _settings = settings ?? new AppSettings.EditorSettings();
        _fileService = new EditorFileService(_settings);
        _clipboard = clipboard ?? TextCopyTextClipboard.Instance;
        _fileNameInsertionContext = fileNameInsertionContext;
        _syntaxDialog = new EditorSyntaxDialog(_dialogs, new TextMateEditorSyntaxCatalog(_settings));
        _sourceRegistry = sourceRegistry;
        _fields = fields ?? throw new ArgumentNullException(nameof(fields));
        _performanceOptions = performanceOptions;
        _renderer = new EditorFrameRenderer(
            palette ?? CSharpFarPaletteRegistry.Default,
            _settings,
            syntaxHighlighter ?? new TextMateEditorSyntaxHighlighter(),
            performanceOptions);
    }

    internal string? EditText(string text, string? shellId)
    {
        string name = shellId?.ToLowerInvariant() switch
        {
            "powershell" => "Command.ps1",
            "cmd" => "Command.cmd",
            "bash" or "zsh" or "sh" => "Command.sh",
            _ => "Command.txt",
        };
        var session = EditorFormTextModel.CreateSession(name, text, _settings);
        session.SetSyntaxLanguage("auto");
        _memoryDocument = true;
        _acceptedMemoryText = null;
        try
        {
            session.RaiseOpened();
            RunLoop(session);
            return _acceptedMemoryText;
        }
        finally
        {
            session.RaiseClosed();
            _memoryDocument = false;
            _acceptedMemoryText = null;
        }
    }

    public void Show(string filePath) => Show(filePath, newFileFormat: null);
    public void Show(PanelLocation location) => Show(location, newFileFormat: null);

    public EditorOpenResult ShowWithNewFileFormat(string filePath, EditorDocumentFormat newFileFormat) =>
        Show(filePath, newFileFormat);
    public EditorOpenResult ShowWithNewFileFormat(PanelLocation location, EditorDocumentFormat newFileFormat) =>
        Show(location, newFileFormat);

    private EditorOpenResult Show(string filePath, EditorDocumentFormat? newFileFormat)
    {
        _activeSource = null;
        _activeSourcePath = null;
        EditorSession session;
        try
        {
            if (RunLocalOperation("Reading file metadata",
                    ct => _fileService.RequiresSizeWarningAsync(filePath, ct)) &&
                !_dialogs.Confirm("Editor",
                    $"File is larger than the editor warning limit ({_settings.FileSizeLimitBytes / 1024 / 1024} MB).",
                    "Open anyway?"))
                return default;

            session = RunLocalOperation("Opening editor",
                ct => _fileService.LoadAsync(filePath, newFileFormat, ct));
        }
        catch (OperationCanceledException) { return default; }
        catch (Exception ex)
        {
            _dialogs.Message("Editor", ex.Message);
            return default;
        }

        bool existedBefore = session.LocalDestinationVersion is not null;
        try
        {
            session.RaiseOpened();
            RunLoop(session);
        }
        finally
        {
            session.RaiseClosed();
        }
        return new(existedBefore, session.LocalDestinationVersion is not null || session.DestinationVersionInvalid);
    }

    private EditorOpenResult Show(PanelLocation location, EditorDocumentFormat? newFileFormat)
    {
        if (location.SourceId == PanelSourceId.Local)
        {
            return Show(location.SourcePath, newFileFormat);
        }

        if (_sourceRegistry is null ||
            !_sourceRegistry.TryAcquireUsage(location.SourceId, out var source, out var sessionLease))
        {
            _dialogs.Message("Editor", $"Panel source '{location.SourceId}' is not registered.");
            return default;
        }

        using (sessionLease)
        {
            EditorSession? session;
            try
            {
                var warning = RunOpenOperation("Reading file metadata", async ct =>
                {
                    using var lease = _sourceRegistry.AcquireUsage(location.SourceId);
                    return await _fileService.RequiresSizeWarningAsync(source, location.SourcePath, ct).ConfigureAwait(false);
                });
                if (warning && !_dialogs.Confirm("Editor",
                        $"File is larger than the editor warning limit ({_settings.FileSizeLimitBytes / 1024 / 1024} MB).",
                        "Open anyway?"))
                    return default;

                session = RunOpenOperation("Opening editor", async ct =>
                {
                    using var lease = _sourceRegistry.AcquireUsage(location.SourceId);
                    return await _fileService.LoadAsync(source, location.SourcePath, location.SourcePath, newFileFormat, ct).ConfigureAwait(false);
                });
            }
            catch (OperationCanceledException) { return default; }
            catch (Exception ex)
            {
                _dialogs.Message("Editor", ex.Message);
                return default;
            }

            bool existedBefore = session.ProviderDestinationVersion is not null;
            _activeSource = source;
            _activeSourcePath = location.SourcePath;
            try
            {
                session.RaiseOpened();
                RunLoop(session);
            }
            finally
            {
                session.RaiseClosed();
                _activeSource = null;
                _activeSourcePath = null;
            }
            return new(existedBefore, session.ProviderDestinationVersion is not null || session.DestinationVersionInvalid);
        }
    }

    // Keep the modal operation alive for writes until the safe publisher reports
    // its actual outcome; cancelling an open can abandon its result immediately.
    private T RunLocalOperation<T>(string title, Func<CancellationToken, Task<T>> operation, bool writing = false)
    {
        using var activity = new System.Diagnostics.Activity("CSharpFar.Editor.LocalIO").Start();
        activity.SetTag("editor.operation", title);
        if (!writing) return RunOpenOperation(title, operation);

        return _dialogs.Operation<string, T, T>(new OperationDialogDefinition<string, T, T>
        {
            Title = title,
            PreferredWidth = 54,
            PreferredHeight = 8,
            MinWidth = 30,
            MinHeight = 8,
            Operation = operation,
            Synchronize = () => new OperationDialogState<string>(status: "Saving file... (Esc to cancel)"),
            HandleCancel = () => OperationDialogOutcome<T>.RequestCancellation,
            HandleOperationCompleted = value => OperationDialogOutcome<T>.Complete(value),
            Complete = value => value,
        });
    }

    private T RunOpenOperation<T>(string title, Func<CancellationToken, Task<T>> operation) =>
        _dialogs.Operation<string, T, T>(new OperationDialogDefinition<string, T, T>
        {
            Title = title,
            PreferredWidth = 54,
            PreferredHeight = 8,
            MinWidth = 30,
            MinHeight = 8,
            Operation = operation,
            Synchronize = () => new OperationDialogState<string>(status: title + "... (Esc to cancel)"),
            HandleCancel = () => throw new OperationCanceledException(),
            HandleOperationCompleted = value => OperationDialogOutcome<T>.Complete(value),
            Complete = value => value,
        });

    private void RunLoop(EditorSession session)
    {
        _pendingProviderSave = null;
        _closeAfterProviderSave = false;
        var layer = new FileEditorLayer(this, session);
        _surfaces.RunTimed(
            layer,
            (packet, input) =>
            {
                bool cursorPhaseChanged = layer.RestoreVisibleCursorPhase();
                ModalDialogLoopResult<bool> result =
                    _pendingProviderSave is not null
                        ? ModalDialogLoopResult<bool>.ContinueNoChange
                        : HandleSurfaceInput(session, input, packet.Frame);
                if (result.Invalidate)
                    layer.RequestAfterSemanticChange();
                else if (cursorPhaseChanged && !result.IsCompleted)
                    return ModalDialogLoopResult<bool>.ContinueChanged;
                return result;
            },
            getNextWakeUtc: () =>
            {
                DateTimeOffset? scheduled = layer.GetNextWakeUtc();
                if (_pendingProviderSave is null)
                    return scheduled;

                var poll = DateTimeOffset.UtcNow.AddMilliseconds(80);
                return scheduled is { } next && next < poll ? next : poll;
            },
            handleWake: _ =>
            {
                if (_pendingProviderSave is { IsCompleted: true } completed)
                {
                    _pendingProviderSave = null;
                    bool close = _closeAfterProviderSave;
                    _closeAfterProviderSave = false;
                    if (completed.IsFaulted || completed.IsCanceled)
                    {
                        string message = completed.Exception?.GetBaseException().Message ??
                            "The file save was cancelled.";
                        _dialogs.Message("Save Error", message);
                    }
                    else
                    {
                        EditorFileService.ApplySaveResult(session, completed.GetAwaiter().GetResult());
                        if (session.LastSaveWarning is { } warning)
                            _dialogs.Message("Save Warning", warning);
                        if (close)
                            return InteractiveSurfaceWakeResult<bool>.Complete(true);
                    }
                    layer.RequestAfterSemanticChange();
                    return InteractiveSurfaceWakeResult<bool>.Changed;
                }

                var wake = layer.HandleWake();
                return wake.Invalidate
                    ? InteractiveSurfaceWakeResult<bool>.Changed
                    : InteractiveSurfaceWakeResult<bool>.NoChange;
            });
    }

    private ModalDialogLoopResult<bool> HandleSurfaceInput(
        EditorSession session,
        FileEditorInput input,
        FileEditorFrame frame)
    {
        long started = _performanceOptions is null ? 0 : EditorPerformanceMetrics.Timestamp();
        try
        {
            switch (input.Kind)
            {
                case FileEditorInputKind.None:
                case FileEditorInputKind.ModifierChanged:
                    return ModalDialogLoopResult<bool>.ContinueNoChange;
                case FileEditorInputKind.MouseWheel:
                    if (input.ScrollLines < 0)
                        session.MoveUp(-input.ScrollLines);
                    else if (input.ScrollLines > 0)
                        session.MoveDown(input.ScrollLines);
                    return ModalDialogLoopResult<bool>.ContinueChanged;
                case FileEditorInputKind.ScrollbarToLine:
                    MoveViewportTo(session, input.TopLine, frame.ContentHeight);
                    return ModalDialogLoopResult<bool>.ContinueChanged;
                case FileEditorInputKind.TextMouseDown:
                    if (input.Position is { } downPosition)
                        session.MoveTo(downPosition);
                    _markMode = false;
                    _persistentSelection = false;
                    return ModalDialogLoopResult<bool>.ContinueChanged;
                case FileEditorInputKind.TextMouseDoubleClick:
                    if (input.Position is { } doubleClickPosition)
                        session.SelectWordAt(doubleClickPosition);
                    _markMode = false;
                    _persistentSelection = false;
                    return ModalDialogLoopResult<bool>.ContinueChanged;
                case FileEditorInputKind.TextMouseDrag:
                    if (input.Anchor is { } dragAnchor && input.Position is { } dragPosition)
                        session.SelectRange(dragAnchor, dragPosition);
                    _markMode = false;
                    _persistentSelection = false;
                    return ModalDialogLoopResult<bool>.ContinueChanged;
                case FileEditorInputKind.TextMouseUp:
                    if (input.Anchor is { } upAnchor && input.Position is { } upPosition)
                        session.SelectRange(upAnchor, upPosition);
                    _markMode = false;
                    _persistentSelection = false;
                    return ModalDialogLoopResult<bool>.ContinueChanged;
                case FileEditorInputKind.Keyboard:
                    if (input.Key is not { } key)
                        return ModalDialogLoopResult<bool>.ContinueNoChange;

                    session.RaiseInput(key);
                    if (_memoryDocument && key.Key == ConsoleKey.Enter && key.Modifiers == ConsoleModifiers.Control)
                    {
                        SaveFile(session);
                        return ModalDialogLoopResult<bool>.Complete(true);
                    }
                    bool acceptsText =
                        (key.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt)) == 0;
                    if (acceptsText && input.Text is { Length: > 0 } associatedText)
                    {
                        session.InsertText(associatedText);
                        _persistentSelection = false;
                        return ModalDialogLoopResult<bool>.ContinueChanged;
                    }

                    bool printable = (key.KeyChar >= ' ' || key.KeyChar == '\t') && acceptsText;
                    if (printable)
                    {
                        string text = key.KeyChar == '\t' && _settings.ExpandTabs
                            ? new string(' ', EditorSettingsResolver.ResolveTabSize(_settings))
                            : key.KeyChar.ToString();
                        session.InsertText(text);
                        _persistentSelection = false;
                        return ModalDialogLoopResult<bool>.ContinueChanged;
                    }

                    if (HandleKey(session, key, frame.ContentHeight))
                        return ModalDialogLoopResult<bool>.ContinueChanged;

                    if (key.Key is ConsoleKey.Escape or ConsoleKey.F10 && TryExit(session))
                        return ModalDialogLoopResult<bool>.Complete(true);

                    return ModalDialogLoopResult<bool>.ContinueNoChange;
                default:
                    throw new ArgumentOutOfRangeException(nameof(input));
            }
        }
        finally
        {
            if (_performanceOptions is not null)
                _performanceOptions.Metrics.AddInput(EditorPerformanceMetrics.Elapsed(started));
        }
    }

    private bool HandleKey(EditorSession session, ConsoleKeyInfo key, int contentHeight)
    {
        bool shift = (key.Modifiers & ConsoleModifiers.Shift) != 0;
        bool control = (key.Modifiers & ConsoleModifiers.Control) != 0;
        bool alt = (key.Modifiers & ConsoleModifiers.Alt) != 0;
        bool extendSelection = shift || _markMode;
        bool preserveSelection = _persistentSelection && !extendSelection;

        if (TryHandleNumberedBookmarkKey(session, key, control, shift, alt))
            return true;

        switch (key.Key)
        {
            case ConsoleKey.Backspace when control:
                session.DeleteWordLeft();
                return true;
            case ConsoleKey.Delete when control:
                session.DeleteWordRight();
                return true;
            case ConsoleKey.Delete when shift:
                if (CopySelectionToClipboard(session))
                    session.CutSelection();
                _markMode = false;
                _persistentSelection = false;
                return true;
            case ConsoleKey.Insert when control:
                CopySelectionToClipboard(session);
                return true;
            case ConsoleKey.Insert when shift:
                PasteClipboardText(session);
                return true;
            case ConsoleKey.Backspace:
                session.DeleteBack();
                return true;
            case ConsoleKey.Delete:
                session.DeleteForward();
                return true;
            case ConsoleKey.Enter when control && shift:
                InsertPassivePanelFileName(session);
                return true;
            case ConsoleKey.Enter when shift:
                InsertActivePanelFileName(session);
                return true;
            case ConsoleKey.Enter:
                session.BreakLine();
                return true;
            case ConsoleKey.LeftArrow when control:
                session.MoveWordLeft(extendSelection, preserveSelection);
                return true;
            case ConsoleKey.RightArrow when control:
                session.MoveWordRight(extendSelection, preserveSelection);
                return true;
            case ConsoleKey.UpArrow when control:
                ScrollViewport(session, -1, contentHeight);
                return true;
            case ConsoleKey.DownArrow when control:
                ScrollViewport(session, 1, contentHeight);
                return true;
            case ConsoleKey.LeftArrow:
                session.MoveLeft(extendSelection, preserveSelection);
                return true;
            case ConsoleKey.RightArrow:
                session.MoveRight(extendSelection, preserveSelection);
                return true;
            case ConsoleKey.UpArrow:
                session.MoveUp(extendSelection: extendSelection, preserveSelection: preserveSelection);
                return true;
            case ConsoleKey.DownArrow:
                session.MoveDown(extendSelection: extendSelection, preserveSelection: preserveSelection);
                return true;
            case ConsoleKey.PageUp:
                session.MoveUp(contentHeight, extendSelection, preserveSelection);
                return true;
            case ConsoleKey.PageDown:
                session.MoveDown(contentHeight, extendSelection, preserveSelection);
                return true;
            case ConsoleKey.Home when control:
                session.MoveToDocumentStart(extendSelection, preserveSelection);
                return true;
            case ConsoleKey.Home:
                session.MoveToLineStart(extendSelection, preserveSelection);
                return true;
            case ConsoleKey.End when control:
                session.MoveToDocumentEnd(extendSelection, preserveSelection);
                return true;
            case ConsoleKey.End:
                session.MoveToLineEnd(extendSelection, preserveSelection);
                return true;
            case ConsoleKey.Z when control && shift:
                session.Redo();
                return true;
            case ConsoleKey.Z when control:
                session.Undo();
                return true;
            case ConsoleKey.Y when control:
                session.DeleteCurrentLine();
                return true;
            case ConsoleKey.A when control:
                session.SelectAll();
                _markMode = false;
                _persistentSelection = false;
                return true;
            case ConsoleKey.U when control:
                session.ClearSelection();
                _markMode = false;
                _persistentSelection = false;
                return true;
            case ConsoleKey.C when control:
                CopySelectionToClipboard(session);
                return true;
            case ConsoleKey.X when control:
                if (CopySelectionToClipboard(session))
                    session.CutSelection();
                _persistentSelection = false;
                return true;
            case ConsoleKey.V when control:
                PasteClipboardText(session);
                _persistentSelection = false;
                return true;
            case ConsoleKey.F when control:
                session.InsertText(session.FilePath, "Insert edited file path");
                return true;
            case ConsoleKey.K when control:
                session.DeleteToLineEnd();
                return true;
            case ConsoleKey.T when control:
                session.DeleteWordRight();
                return true;
            case ConsoleKey.D when control:
                session.DeleteSelection();
                _markMode = false;
                _persistentSelection = false;
                return true;
            case ConsoleKey.P when control:
                if (!session.CopySelectionToCursor())
                    _dialogs.Message("Editor", "Select text to copy block.");
                _markMode = false;
                _persistentSelection = false;
                return true;
            case ConsoleKey.M when control:
                if (!session.MoveSelectionToCursor())
                    _dialogs.Message("Editor", "Select text outside the cursor to move block.");
                _markMode = false;
                _persistentSelection = false;
                return true;
            case ConsoleKey.B when control:
                session.ToggleBookmark();
                return true;
            case ConsoleKey.N when control:
                session.MoveToNextBookmark();
                return true;
            case ConsoleKey.D when alt:
                session.DeleteToLineEnd();
                return true;
            case ConsoleKey.H when alt:
                session.ToggleSyntaxHighlighting();
                return true;
            case ConsoleKey.L when alt:
                ShowSyntaxLanguageDialog(session);
                return true;
            case ConsoleKey.T when alt:
                ShowSyntaxThemeDialog(session);
                return true;
            case ConsoleKey.U when alt:
                session.ShiftSelectedLinesLeftOrCurrentLine();
                return true;
            case ConsoleKey.I when alt:
                session.ShiftSelectedLinesRightOrCurrentLine();
                return true;
            case ConsoleKey.F2 when shift:
                ShowFormatDialog(session);
                return true;
            case ConsoleKey.F2:
                SaveFile(session);
                return true;
            case ConsoleKey.F3:
                ToggleMarkMode(session, EditorSelectionMode.Linear);
                return true;
            case ConsoleKey.F4:
                ToggleMarkMode(session, EditorSelectionMode.Rectangular);
                return true;
            case ConsoleKey.F5:
                CopySelectionToClipboard(session);
                _markMode = false;
                return true;
            case ConsoleKey.F6:
                if (CopySelectionToClipboard(session))
                    session.CutSelection();
                _markMode = false;
                _persistentSelection = false;
                return true;
            case ConsoleKey.F7 when control:
                ShowReplaceDialog(session);
                return true;
            case ConsoleKey.F7 when shift:
                RepeatFind(session, searchBackward: false);
                return true;
            case ConsoleKey.F7 when alt:
                RepeatFind(session, searchBackward: true);
                return true;
            case ConsoleKey.F7:
                ShowFindDialog(session);
                return true;
            case ConsoleKey.F8 when alt && !shift && !control:
                ShowGoToLineDialog(session);
                return true;
            case ConsoleKey.F8 when !alt && !shift && !control:
                session.DeleteSelectionOrCurrentLine();
                return true;
        }

        return false;
    }

    private bool CopySelectionToClipboard(EditorSession session)
    {
        string selectedText = session.CopySelection();
        return selectedText.Length > 0 &&
            _clipboard.TrySetText(ClipboardTextForOperatingSystem(selectedText));
    }

    private void PasteClipboardText(EditorSession session)
    {
        if (_clipboard.TryGetText(out string clipboardText) && clipboardText.Length > 0)
            session.PasteText(clipboardText);
    }

    private bool TryHandleNumberedBookmarkKey(
        EditorSession session,
        ConsoleKeyInfo key,
        bool control,
        bool shift,
        bool alt)
    {
        if (!control || alt || !TryGetNumberKey(key.Key, out int slot))
            return false;

        if (shift)
        {
            session.SetNumberedBookmark(slot);
            return true;
        }

        session.MoveToNumberedBookmark(slot);
        return true;
    }

    private static bool TryGetNumberKey(ConsoleKey key, out int number)
    {
        number = key switch
        {
            ConsoleKey.D0 or ConsoleKey.NumPad0 => 0,
            ConsoleKey.D1 or ConsoleKey.NumPad1 => 1,
            ConsoleKey.D2 or ConsoleKey.NumPad2 => 2,
            ConsoleKey.D3 or ConsoleKey.NumPad3 => 3,
            ConsoleKey.D4 or ConsoleKey.NumPad4 => 4,
            ConsoleKey.D5 or ConsoleKey.NumPad5 => 5,
            ConsoleKey.D6 or ConsoleKey.NumPad6 => 6,
            ConsoleKey.D7 or ConsoleKey.NumPad7 => 7,
            ConsoleKey.D8 or ConsoleKey.NumPad8 => 8,
            ConsoleKey.D9 or ConsoleKey.NumPad9 => 9,
            _ => -1,
        };
        return number >= 0;
    }

    private void InsertActivePanelFileName(EditorSession session)
    {
        string text = _fileNameInsertionContext?.ActivePanelItemName
            ?? Path.GetFileName(session.FilePath);
        session.InsertText(text, "Insert active panel file name");
    }

    private void InsertPassivePanelFileName(EditorSession session)
    {
        string text = _fileNameInsertionContext?.PassivePanelItemName
            ?? Path.GetFileName(session.FilePath);
        session.InsertText(text, "Insert passive panel file name");
    }

    private static void ScrollViewport(EditorSession session, int delta, int contentHeight)
    {
        if (contentHeight <= 0)
            return;

        int maxTopLine = Math.Max(0, session.Document.Buffer.LineCount - contentHeight);
        MoveViewportTo(session, Math.Clamp(session.Viewport.TopLine + delta, 0, maxTopLine), contentHeight);
    }

    private static void MoveViewportTo(EditorSession session, int topLine, int contentHeight)
    {
        if (contentHeight <= 0)
            return;

        int maxTopLine = Math.Max(0, session.Document.Buffer.LineCount - contentHeight);
        topLine = Math.Clamp(topLine, 0, maxTopLine);
        session.Viewport.TopLine = topLine;
        if (session.Cursor.Line < topLine)
            session.MoveTo(new EditorPosition(topLine, session.Cursor.Column));
        else if (session.Cursor.Line >= topLine + contentHeight)
            session.MoveTo(new EditorPosition(topLine + contentHeight - 1, session.Cursor.Column));
    }

    private static string ClipboardTextForOperatingSystem(string text) =>
        OperatingSystem.IsWindows()
            ? text.ReplaceLineEndings("\r\n")
            : text;

    private void ToggleMarkMode(EditorSession session, EditorSelectionMode mode)
    {
        bool wasMarkingSameMode = _markMode && session.Selection?.Mode == mode;
        _markMode = !wasMarkingSameMode;
        if (_markMode)
        {
            _persistentSelection = false;
            session.SetSelectionMode(mode);
        }
        else
        {
            _persistentSelection = session.Selection is { IsEmpty: false };
        }
    }

    private bool TryExit(EditorSession session)
    {
        if (!session.Document.IsDirty)
            return true;

        var choice = new SaveChangesDialog(_dialogs).Show(Path.GetFileName(session.FilePath));
        if (choice == SaveChangesChoice.Save)
        {
            bool savedSynchronously = SaveFile(session);
            if (_pendingProviderSave is not null)
                _closeAfterProviderSave = true;
            return savedSynchronously;
        }
        return choice == SaveChangesChoice.Discard;
    }

    private bool SaveFile(EditorSession session)
    {
        if (_memoryDocument)
        {
            _acceptedMemoryText = session.Document.Buffer.GetText(session.Document.Format);
            session.Document.MarkClean();
            session.RaiseSaved();
            return true;
        }
        try
        {
            if (_activeSource is not null && _activeSourcePath is not null)
            {
                _pendingProviderSave = _fileService.WriteAsync(session, _activeSource, _activeSourcePath);
                return false;
            }
            else
            {
                // Capture the document on its owning thread, then publish off-thread.
                using var cancellation = new CancellationTokenSource();
                Task<EditorFileService.SaveResult> pending = _fileService.WriteAsync(session, cancellation.Token);
                var result = RunLocalOperation("Saving file", async ct =>
                {
                    using var registration = ct.Register(() => _ = cancellation.CancelAsync());
                    return await pending.ConfigureAwait(false);
                }, writing: true);
                EditorFileService.ApplySaveResult(session, result);
            }
            if (session.LastSaveWarning is { } warning)
                _dialogs.Message("Save Warning", warning);
            return true;
        }
        catch (Exception ex)
        {
            _dialogs.Message("Save Error", ex.Message);
            return false;
        }
    }

    private void ShowFormatDialog(EditorSession session)
    {
        var selected = new EditorFormatDialog(_dialogs).Show(session.Document.Format);
        if (selected is not null)
            session.Document.SetFormat(selected);
    }

    private void ShowGoToLineDialog(EditorSession session)
    {
        int lineCount = session.Document.Buffer.LineCount;
        string? input = _dialogs.Input(new SingleLineInputDialogOptions
        {
            Title = "Go to line",
            Prompt = $"Line number (1–{lineCount}):",
            CancelOnF10 = true,
            Validate = text => int.TryParse(
                text, NumberStyles.None, CultureInfo.InvariantCulture, out int lineNumber) &&
                lineNumber > 0
                    ? null
                    : "Enter a positive line number.",
        });
        if (input is null)
            return;

        int requestedLine = int.Parse(input, NumberStyles.None, CultureInfo.InvariantCulture);
        session.MoveTo(new EditorPosition(Math.Min(requestedLine, lineCount) - 1, 0));
        _markMode = false;
        _persistentSelection = false;
    }

    private void ShowFindDialog(EditorSession session)
    {
        var result = new EditorFindDialog(_dialogs).Show(_lastSearch);
        if (result is null)
            return;

        _lastSearch = result;
        FindAndSelect(session, result);
    }

    private void RepeatFind(EditorSession session, bool searchBackward)
    {
        if (_lastSearch is null)
        {
            ShowFindDialog(session);
            return;
        }

        FindAndSelect(session, _lastSearch with { SearchBackward = searchBackward });
    }

    private void FindAndSelect(EditorSession session, EditorSearchOptions request)
    {
        MoveToFindStart(session, request.SearchBackward);

        EditorSearchMatch? match;
        try
        {
            match = session.Find(request);
        }
        catch (ArgumentException ex)
        {
            _dialogs.Message("Find", ex.Message);
            return;
        }

        if (match is null)
        {
            _dialogs.Message("Find", "Text not found.");
            return;
        }

        session.SelectRange(match.Value.Start, match.Value.End);
    }

    private void MoveToFindStart(EditorSession session, bool searchBackward)
    {
        if (session.Selection is { IsEmpty: false, Mode: EditorSelectionMode.Linear } selection)
        {
            var (start, end) = selection.OrderedRange;
            session.MoveTo(searchBackward ? start : end);
            return;
        }

        if (!searchBackward && _settings.F7StartsAtNextCharacter)
            session.MoveRight();
    }

    private void ShowReplaceDialog(EditorSession session)
    {
        if (session.ReadOnly)
        {
            _dialogs.Message("Replace", "Editor is read-only.");
            return;
        }

        EditorSearchMatch? currentMatch = null;
        long? previewRevision = null;
        bool replaceSessionStarted = false;

        void ClearCurrentMatch()
        {
            currentMatch = null;
            previewRevision = null;
        }

        void InvalidatePreview()
        {
            ClearCurrentMatch();
            replaceSessionStarted = false;
        }

        EditorReplaceCommandResult FindFromCurrentPosition(EditorSearchOptions search)
        {
            try
            {
                currentMatch = session.FindNoWrap(search);
            }
            catch (ArgumentException ex)
            {
                InvalidatePreview();
                session.ClearSelection();
                return EditorReplaceCommandResult.Failure(ex.Message);
            }

            if (currentMatch is null)
            {
                ClearCurrentMatch();
                session.ClearSelection();
                return replaceSessionStarted
                    ? EditorReplaceCommandResult.Completed("No more matches.")
                    : EditorReplaceCommandResult.Failure("Text not found.");
            }

            replaceSessionStarted = true;
            session.SelectRange(currentMatch.Value.Start, currentMatch.Value.End);
            previewRevision = session.Document.Revision;
            return EditorReplaceCommandResult.Success();
        }

        EditorReplaceCommandResult FindPreview(EditorSearchOptions search)
        {
            _lastSearch = search;
            MoveToFindStart(session, search.SearchBackward);
            return FindFromCurrentPosition(search);
        }

        EditorReplaceCommandResult ReplacePreview(EditorSearchOptions search, string replacement)
        {
            _lastReplacement = replacement;

            if (currentMatch is null || previewRevision != session.Document.Revision)
            {
                InvalidatePreview();
                session.ClearSelection();
                return EditorReplaceCommandResult.Failure("Document changed. Find again.");
            }

            try
            {
                if (!session.ReplaceMatch(currentMatch.Value, replacement, search.SearchBackward))
                {
                    InvalidatePreview();
                    return EditorReplaceCommandResult.Failure("Replace failed.");
                }
            }
            catch (ArgumentException ex)
            {
                InvalidatePreview();
                session.ClearSelection();
                return EditorReplaceCommandResult.Failure(ex.Message);
            }

            ClearCurrentMatch();
            return FindFromCurrentPosition(search);
        }

        EditorReplaceCommandResult ReplaceAll(EditorSearchOptions search, string replacement)
        {
            _lastSearch = search;
            _lastReplacement = replacement;
            InvalidatePreview();

            try
            {
                return session.ReplaceAll(search, replacement) > 0
                    ? EditorReplaceCommandResult.Completed()
                    : EditorReplaceCommandResult.Failure("Text not found.");
            }
            catch (ArgumentException ex)
            {
                return EditorReplaceCommandResult.Failure(ex.Message);
            }
        }

        new EditorReplaceDialog(_dialogs, _fields).Show(
            _lastSearch,
            _lastReplacement,
            FindPreview,
            ReplacePreview,
            ReplaceAll,
            InvalidatePreview);
    }

    private void ShowSyntaxLanguageDialog(EditorSession session)
    {
        string? language = _syntaxDialog.ShowLanguage(session.SyntaxLanguage);
        if (language is not null)
            session.SetSyntaxLanguage(language);
    }

    private void ShowSyntaxThemeDialog(EditorSession session)
    {
        string? theme = _syntaxDialog.ShowTheme(session.SyntaxTheme);
        if (theme is not null)
            session.SetSyntaxTheme(theme);
    }


}

internal readonly record struct EditorOpenResult(bool ExistedBefore, bool ExistsAfter);
