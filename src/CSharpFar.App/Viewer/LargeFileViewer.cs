using System.Globalization;
using CSharpFar.App.Rendering;
using CSharpFar.Console;
using CSharpFar.Console.Input;
using CSharpFar.Console.Models;
using CSharpFar.Core.Text;
using CSharpFar.Ui;

namespace CSharpFar.App.Viewer;

internal sealed partial class LargeFileViewer
{
    private const int LivePollMs = 250;
    private const int FastHorizontalTextScrollCells = 20;
    private const int FastPageMultiplier = 5;
    private const int MaxWrappedLayoutCacheEntries = 256;

    private static readonly UiTargetScope Targets = new("viewer");

    private readonly ModalDialogHost _modalDialogs;
    private readonly DialogService _dialogs;
    private readonly CSharpFarPalette _palette;
    private readonly ViewerRenderer _renderer;
    private readonly InteractiveSurfaceHost _surfaces;
    private readonly FormFieldFactory _fields;
    private readonly ILocalFileMonitorFactory _localFileMonitorFactory;
    private readonly ILocalFileByteReaderFactory _localFileByteReaderFactory;
    private readonly ViewerLayoutCache<WrappedLayoutCacheKey, WrappedLineLayout> _wrappedLayoutCache =
        new(MaxWrappedLayoutCacheEntries);
    private readonly ViewerAsyncCoordinator _async = new();
    private LargeFileViewerState? _layoutCacheState;
    private LineScanner? _layoutCacheScanner;
    private MaximumViewportCacheEntry? _maximumViewportCache;
    private string? _initialLoadError;

    public LargeFileViewer(
        InteractiveSurfaceHost surfaces,
        ModalDialogHost modalDialogs,
        DialogService dialogs,
        FormFieldFactory fields,
        CSharpFarPalette? palette = null,
        ILocalFileMonitorFactory? localFileMonitorFactory = null,
        ILocalFileByteReaderFactory? localFileByteReaderFactory = null)
    {
        _surfaces = surfaces ?? throw new ArgumentNullException(nameof(surfaces));
        _modalDialogs = modalDialogs;
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _palette = palette ?? CSharpFarPaletteRegistry.Default;
        _renderer = new ViewerRenderer(_palette);
        _fields = fields ?? throw new ArgumentNullException(nameof(fields));
        _localFileMonitorFactory = localFileMonitorFactory ?? LocalFileMonitorFactory.Instance;
        _localFileByteReaderFactory = localFileByteReaderFactory ?? LocalFileByteReaderFactory.Instance;
    }

    public void Show(string filePath) => Show(filePath, null);

    internal void Show(string filePath, LargeFileViewerOptions? options)
    {
        options ??= new LargeFileViewerOptions();
        _initialLoadError = null;
        LocalViewerSession? session = null;

        try
        {
            _async.BeginSession();
            session = OpenViewerFile(filePath);

            while (true)
            {
                var reader = session.Reader;
                var state = session.State;
                StartInitialContentLoad(filePath, reader, state, session);
                var layer = new LargeFileViewerLayer(this, filePath, reader, state);
                var action = _surfaces.RunTimed(
                    layer,
                    (routed, input) => HandleViewerInput(
                        filePath,
                        hasPhysicalSourcePath: true,
                        reader,
                        state,
                        options,
                        routed.Frame,
                        input,
                        session),
                    getNextWakeUtc: () => GetNextViewerWakeUtc(state),
                    handleWake: frame => HandleLocalWake(filePath, session, frame));
                if (action == ViewerLoopAction.Close)
                {
                    ShowInitialLoadErrorIfAny();
                    return;
                }

                if (!TryMoveToSibling(options, action == ViewerLoopAction.NextFile ? 1 : -1, out string nextPath))
                {
                    ShowUnsupported(action == ViewerLoopAction.NextFile ? "Next file" : "Previous file");
                    continue;
                }

                var presentationMode = state.PresentationMode;
                _async.BeginSession();
                session.Dispose();
                session = null;

                filePath = nextPath;
                session = OpenViewerFile(filePath);
                session.State.PresentationMode = presentationMode;
                options.CurrentFileChanged?.Invoke(filePath);
            }
        }
        catch (Exception ex)
        {
            _dialogs.Message("Viewer", ex.Message);
        }
        finally
        {
            _async.Dispose();
            session?.Dispose();
        }
    }

    internal void ShowVirtual(string filePath, IFileByteReader reader, LargeFileViewerOptions? options)
    {
        options ??= new LargeFileViewerOptions();

        try
        {
            _async.BeginSession();
            var cache = new BlockCache(reader);
            LineScanner scanner = LineScanner.CreateLoading(cache, reader);
            var state = new LargeFileViewerState(cache, scanner, contentReady: false);
            StartInitialContentLoad(filePath, reader, state, localSession: null);

            var layer = new LargeFileViewerLayer(this, filePath, reader, state);
            var action = _surfaces.RunTimed(
                layer,
                (routed, input) => HandleViewerInput(
                    filePath,
                    hasPhysicalSourcePath: false,
                    reader,
                    state,
                    options,
                    routed.Frame,
                    input,
                    localSession: null),
                getNextWakeUtc: () => GetNextViewerWakeUtc(state),
                handleWake: _ => HandleVirtualWake());

            if (action == ViewerLoopAction.Close)
                ShowInitialLoadErrorIfAny();
        }
        catch (Exception ex)
        {
            _dialogs.Message("Viewer", ex.Message);
        }
        finally
        {
            _async.Dispose();
        }
    }

    private LocalViewerSession OpenViewerFile(string filePath)
    {
        ILocalFileByteReader reader = _localFileByteReaderFactory.Create(filePath);
        try
        {
            var cache = new BlockCache(reader);
            LineScanner scanner = LineScanner.CreateLoading(cache, reader);
            var state = new LargeFileViewerState(cache, scanner, contentReady: false);
            return new LocalViewerSession(
                filePath,
                reader,
                state,
                new LocalFileMonitoringSession(
                    filePath,
                    new LocalFileSnapshot(false, 0, DateTime.MinValue),
                    _localFileMonitorFactory));
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private InteractiveSurfaceWakeResult<ViewerLoopAction> HandleVirtualWake()
    {
        bool changed = _async.DrainUiCompletions();
        if (_initialLoadError is not null)
            return InteractiveSurfaceWakeResult<ViewerLoopAction>.Complete(
                ViewerLoopAction.Close,
                invalidate: changed);

        return changed
            ? InteractiveSurfaceWakeResult<ViewerLoopAction>.Changed
            : InteractiveSurfaceWakeResult<ViewerLoopAction>.NoChange;
    }

    private void ShowInitialLoadErrorIfAny()
    {
        if (_initialLoadError is not { } error)
            return;

        _initialLoadError = null;
        _dialogs.Message("Viewer", error);
    }

    private DateTimeOffset? GetNextViewerWakeUtc(LargeFileViewerState state)
    {
        DateTimeOffset? next = state.LiveMode == ViewerLiveMode.Off
            ? null
            : DateTimeOffset.UtcNow.AddMilliseconds(LivePollMs);
        if (_async.HasPending)
        {
            DateTimeOffset asyncWake = DateTimeOffset.UtcNow.AddMilliseconds(25);
            if (next is null || asyncWake < next.Value)
                next = asyncWake;
        }

        return next;
    }

    private InteractiveSurfaceWakeResult<ViewerLoopAction> HandleLocalWake(
        string filePath,
        LocalViewerSession session,
        LargeFileViewerFrame frame)
    {
        bool changed = _async.DrainUiCompletions();
        if (session.InitialLoadFailed)
            return InteractiveSurfaceWakeResult<ViewerLoopAction>.Complete(
                ViewerLoopAction.Close,
                invalidate: changed);

        session.DetectNotifications();
        if (session.PendingRefresh)
            TryRefreshLocalFile(session, filePath, frame.ContentHeight, frame.Size.Width);
        else
            RequestLocalMonitorPoll(session, filePath, frame.ContentHeight, frame.Size.Width);
        return changed
            ? InteractiveSurfaceWakeResult<ViewerLoopAction>.Changed
            : InteractiveSurfaceWakeResult<ViewerLoopAction>.NoChange;
    }

    private bool TryRefreshLocalFile(
        LocalViewerSession session,
        string filePath,
        int contentHeight,
        int width) =>
        RequestLocalRefresh(session, filePath, contentHeight, width);

    private ModalDialogLoopResult<ViewerLoopAction> HandleViewerInput(
        string filePath,
        bool hasPhysicalSourcePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        LargeFileViewerOptions options,
        LargeFileViewerFrame frame,
        ViewerInput input,
        LocalViewerSession? localSession)
    {
        if (localSession is null ||
            state.LiveMode != ViewerLiveMode.Off ||
            !ShouldPreserveOffStateOnTransient(input))
        {
            return HandleViewerInputCore(
                filePath,
                hasPhysicalSourcePath,
                reader,
                state,
                options,
                frame,
                input,
                localSession);
        }

        int failureVersion = localSession.Reader.TransientFailureVersion;
        ViewerInteractionCheckpoint checkpoint = ViewerInteractionCheckpoint.Capture(state);
        var result = HandleViewerInputCore(
            filePath,
            hasPhysicalSourcePath,
            reader,
            state,
            options,
            frame,
            input,
            localSession);

        if (localSession.Reader.TransientFailureVersion == failureVersion)
            return result;

        SetLiveMode(localSession, state, checkpoint.LiveMode);
        checkpoint.Restore(state);
        return ModalDialogLoopResult<ViewerLoopAction>.ContinueNoChange;
    }

    private static bool ShouldPreserveOffStateOnTransient(ViewerInput input)
    {
        if (input.ScrollLines is not null)
            return true;

        return input.Key?.Key is
            ConsoleKey.UpArrow or
            ConsoleKey.DownArrow or
            ConsoleKey.PageUp or
            ConsoleKey.PageDown or
            ConsoleKey.Home or
            ConsoleKey.End or
            ConsoleKey.F2 or
            ConsoleKey.F4 or
            ConsoleKey.F5 or
            ConsoleKey.H or
            ConsoleKey.G;
    }

    private ModalDialogLoopResult<ViewerLoopAction> HandleViewerInputCore(
        string filePath,
        bool hasPhysicalSourcePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        LargeFileViewerOptions options,
        LargeFileViewerFrame frame,
        ViewerInput input,
        LocalViewerSession? localSession)
    {
        var size = frame.Size;
        int contentHeight = frame.ContentHeight;
        var view = frame.View;

        if (input.ScrollLines is { } lines)
        {
            ApplyScrollLines(filePath, reader, state, view, lines, contentHeight, size.Width, localSession);
            return ModalDialogLoopResult<ViewerLoopAction>.ContinueChanged;
        }

        if (input.LinkTarget is { } linkTarget)
        {
            OpenMarkdownLink(
                linkTarget,
                hasPhysicalSourcePath ? filePath : null,
                options);
            return ModalDialogLoopResult<ViewerLoopAction>.ContinueNoChange;
        }

        if (input.Key is not { } key || key.Key == ConsoleKey.NoName)
            return ModalDialogLoopResult<ViewerLoopAction>.ContinueNoChange;

        bool shift = (key.Modifiers & ConsoleModifiers.Shift) != 0;
        bool alt = (key.Modifiers & ConsoleModifiers.Alt) != 0;
        bool control = (key.Modifiers & ConsoleModifiers.Control) != 0;

        if (TryHandleUnsupportedNumberedBookmark(key, control, shift, alt))
            return ModalDialogLoopResult<ViewerLoopAction>.ContinueNoChange;

        if (!state.IsContentReady &&
            (key.Key == ConsoleKey.F7 ||
             key.Key == ConsoleKey.F8 ||
             key.Key == ConsoleKey.G))
        {
            return ModalDialogLoopResult<ViewerLoopAction>.ContinueNoChange;
        }

        if (key.Key == ConsoleKey.Escape && _async.CancelLatest("search"))
        {
            InvalidatePreparedRender();
            return ModalDialogLoopResult<ViewerLoopAction>.ContinueChanged;
        }

        switch (key.Key)
        {
            case ConsoleKey.UpArrow:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.Up));
                break;

            case ConsoleKey.DownArrow:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.Down));
                break;

            case ConsoleKey.LeftArrow when control && shift:
                _async.InvalidateState();
                state.HorizontalOffset = 0;
                InvalidatePreparedRender();
                break;

            case ConsoleKey.RightArrow when control && shift:
                _async.InvalidateState();
                MoveHorizontalToCurrentLineEnd(state, view, size.Width);
                InvalidatePreparedRender();
                break;

            case ConsoleKey.LeftArrow when control:
                _async.InvalidateState();
                MoveHorizontal(state, -(state.IsHexMode ? 1 : FastHorizontalTextScrollCells));
                InvalidatePreparedRender();
                break;

            case ConsoleKey.RightArrow when control:
                _async.InvalidateState();
                MoveHorizontal(state, state.IsHexMode ? 1 : FastHorizontalTextScrollCells);
                InvalidatePreparedRender();
                break;

            case ConsoleKey.LeftArrow when shift:
            case ConsoleKey.RightArrow when shift:
                ShowUnsupported("Viewer text selection");
                break;

            case ConsoleKey.LeftArrow:
                _async.InvalidateState();
                MoveHorizontal(state, -1);
                InvalidatePreparedRender();
                break;

            case ConsoleKey.RightArrow:
                _async.InvalidateState();
                MoveHorizontal(state, 1);
                InvalidatePreparedRender();
                break;

            case ConsoleKey.PageUp when alt:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.FastPageUp));
                break;

            case ConsoleKey.PageDown when alt:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.FastPageDown));
                break;

            case ConsoleKey.PageUp:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.PageUp));
                break;

            case ConsoleKey.PageDown:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.PageDown));
                break;

            case ConsoleKey.Home:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.Home));
                break;

            case ConsoleKey.End:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.End));
                break;

            case ConsoleKey.F1:
                new HelpViewer(_surfaces, _palette).Show();
                break;

            case ConsoleKey.F2 when shift && !alt && !control:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.ToggleWordWrap));
                break;

            case ConsoleKey.F2 when !shift && !alt && !control:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.ToggleWrap));
                break;

            case ConsoleKey.F3 when !shift && !alt && !control:
            case ConsoleKey.NumPad5 when !shift && !alt && !control:
                return ModalDialogLoopResult<ViewerLoopAction>.Complete(ViewerLoopAction.Close);

            case ConsoleKey.F4 when !shift && !alt && !control:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.ToggleViewMode));
                break;

            case ConsoleKey.F5 when alt:
                ShowUnsupported("Print");
                break;

            case ConsoleKey.F5 when !shift && !alt && !control:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.TogglePresentation));
                break;

            case ConsoleKey.F6 when !shift && !alt && !control:
                EditCurrentFile(filePath, reader, state, options, localSession, contentHeight, size.Width);
                break;

            case ConsoleKey.F7 when control:
                ShowUnsupported("Viewer grep filter");
                break;

            case ConsoleKey.F7 when alt:
                RepeatSearch(filePath, reader, state, searchBackward: true, size.Width);
                break;

            case ConsoleKey.F7 when shift && !alt:
                RepeatSearch(filePath, reader, state, searchBackward: false, size.Width);
                break;

            case ConsoleKey.F7 when !shift && !alt && !control:
                ShowFindDialog(filePath, reader, state, size.Width);
                break;

            case ConsoleKey.F8 when alt:
                JumpToPosition(filePath, reader, state, contentHeight, size.Width, localSession);
                break;

            case ConsoleKey.F8 when control:
                ShowUnsupported("Ctrl+F8");
                break;

            case ConsoleKey.F8 when shift:
                ChangeEncoding(filePath, reader, state, contentHeight, size);
                break;

            case ConsoleKey.F8 when !shift && !alt && !control:
                CycleCommonEncoding(filePath, reader, state, contentHeight, size.Width);
                break;

            case ConsoleKey.F9:
                ShowUnsupported("Viewer settings");
                break;

            case ConsoleKey.F10 when control:
                ShowUnsupported("Show current file in panel");
                break;

            case ConsoleKey.F10 when !shift && !alt && !control:
            case ConsoleKey.Escape:
                return ModalDialogLoopResult<ViewerLoopAction>.Complete(ViewerLoopAction.Close);

            case ConsoleKey.F11 when alt:
                ShowUnsupported("Viewer history");
                break;

            case ConsoleKey.F11:
                ShowUnsupported("Plugin menu");
                break;

            case ConsoleKey.F when !shift && !alt && !control:
                if (localSession is null)
                {
                    _dialogs.Message("Viewer", "Live refresh is not supported for this source.");
                    break;
                }

                ViewerLiveMode nextLiveMode = state.LiveMode switch
                {
                    ViewerLiveMode.Off => ViewerLiveMode.Watch,
                    ViewerLiveMode.Watch => ViewerLiveMode.Tail,
                    _ => ViewerLiveMode.Off,
                };
                SetLiveMode(localSession, state, nextLiveMode);
                if (state.LiveMode != ViewerLiveMode.Off)
                {
                    localSession.DetectNotifications();
                    TryRefreshLocalFile(localSession, filePath, contentHeight, size.Width);
                    if (state.LiveMode == ViewerLiveMode.Tail &&
                        !_async.IsChannelPending("refresh") &&
                        !localSession.PendingRefresh)
                    {
                        QueueNavigation(
                            filePath, reader, state, contentHeight, size.Width, localSession,
                            new ViewerNavigationRequest(ViewerNavigationKind.End));
                    }
                }
                break;

            case ConsoleKey.G when !shift && !alt && !control:
                JumpToPosition(filePath, reader, state, contentHeight, size.Width, localSession);
                break;

            case ConsoleKey.H when !shift && !alt && !control:
                QueueNavigation(
                    filePath, reader, state, contentHeight, size.Width, localSession,
                    new ViewerNavigationRequest(ViewerNavigationKind.ToggleViewMode));
                break;

            case ConsoleKey.Spacebar when !shift && !alt && !control:
                RepeatSearch(filePath, reader, state, searchBackward: false, size.Width);
                break;

            case ConsoleKey.U when control:
                _async.InvalidateState();
                state.SearchMatch = null;
                InvalidatePreparedRender();
                break;

            case ConsoleKey.C when control:
            case ConsoleKey.Insert when control:
                CopySearchMatch(state, options);
                break;

            case ConsoleKey.O when control:
                ShowUnsupported("Show work screen");
                break;

            case ConsoleKey.B when control:
                ShowUnsupported(shift ? "Status line toggle" : "Function key bar toggle");
                break;

            case ConsoleKey.S when control:
                ShowUnsupported("Scrollbar toggle");
                break;

            case ConsoleKey.Z when control:
            case ConsoleKey.Backspace when alt:
                ShowUnsupported("Undo viewer position");
                break;

            case ConsoleKey.Add when !shift && !alt && !control:
            case ConsoleKey.OemPlus when !shift && !alt && !control:
                return ModalDialogLoopResult<ViewerLoopAction>.Complete(ViewerLoopAction.NextFile);

            case ConsoleKey.Subtract when !shift && !alt && !control:
            case ConsoleKey.OemMinus when !shift && !alt && !control:
                return ModalDialogLoopResult<ViewerLoopAction>.Complete(ViewerLoopAction.PreviousFile);
        }

        return ModalDialogLoopResult<ViewerLoopAction>.ContinueChanged;
    }

    private bool TryHandleUnsupportedNumberedBookmark(
        ConsoleKeyInfo key,
        bool control,
        bool shift,
        bool alt)
    {
        _ = shift;
        if (!control || alt || !TryGetNumberKey(key.Key, out _))
            return false;

        ShowUnsupported("Viewer bookmarks");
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

    private void ApplyScrollLines(
        string sourcePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        LargeFileRenderView view,
        int lines,
        int contentHeight,
        int width,
        LocalViewerSession? localSession)
    {
        _ = view;
        ViewerNavigationKind kind = lines < 0
            ? ViewerNavigationKind.Up
            : ViewerNavigationKind.Down;
        for (int i = 0; i < Math.Abs(lines); i++)
        {
            QueueNavigation(
                sourcePath,
                reader,
                state,
                contentHeight,
                width,
                localSession,
                new ViewerNavigationRequest(kind));
        }
    }

    private LargeFileRenderView Draw(
        IUiCanvas canvas,
        string filePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        int contentHeight,
        ConsoleSize size)
    {
        if (state.LastViewportWidth != size.Width || state.LastContentHeight != contentHeight)
        {
            state.LastViewportWidth = size.Width;
            state.LastContentHeight = contentHeight;
            InvalidatePreparedRender();
        }

        long length = reader.Length;
        var prepared = state.IsContentReady
            ? GetOrRequestRenderContent(filePath, reader, state, contentHeight, size.Width)
            : null;
        return _renderer.Draw(
            canvas, filePath, length, state, contentHeight, size, prepared,
            state.IsContentReady ? RenderPlaceholder : " Loading...");
    }

    private void ShowFindDialog(string filePath, IFileByteReader reader, LargeFileViewerState state, int width)
    {
        var selected = new ViewerFindDialog(_dialogs).Show(state.LastSearch, state.IsHexMode);
        if (selected is null)
            return;

        var request = ViewerSearchRequest.FromDialog(selected);
        FindAndApply(filePath, reader, state, request, searchBackward: false, width);
    }

    private void RepeatSearch(
        string filePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        bool searchBackward,
        int width)
    {
        if (state.LastSearch is null)
        {
            ShowFindDialog(filePath, reader, state, width);
            return;
        }

        FindAndApply(filePath, reader, state, state.LastSearch, searchBackward, width);
    }

    private void FindAndApply(
        string filePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        ViewerSearchRequest request,
        bool searchBackward,
        int width)
    {
        StartSearch(filePath, reader, state, request, searchBackward, width);
    }

    private void CopySearchMatch(LargeFileViewerState state, LargeFileViewerOptions options)
    {
        if (state.SearchMatch is null)
        {
            _dialogs.Message("Viewer", "No active search match.");
            return;
        }

        if (options.Clipboard is null)
        {
            ShowUnsupported("Clipboard copy");
            return;
        }

        if (!options.Clipboard.TrySetText(state.SearchMatch.MatchedText))
            _dialogs.Message("Viewer", "Could not copy text to clipboard.");
    }

    private void EditCurrentFile(
        string filePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        LargeFileViewerOptions options,
        LocalViewerSession? localSession,
        int contentHeight,
        int width)
    {
        if (options.EditCurrentFile is not null)
        {
            options.EditCurrentFile();
        }
        else if (options.EditFile is not null)
        {
            options.EditFile(filePath);
        }
        else
        {
            ShowUnsupported("Edit from viewer");
            return;
        }

        if (localSession is not null)
        {
            localSession.MarkDirty();
            localSession.DetectNotifications();
            TryRefreshLocalFile(localSession, filePath, contentHeight, width);
            return;
        }

        RequestScannerReload(filePath, reader, state, contentHeight, width);
    }



    private void ChangeEncoding(
        string filePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        int contentHeight,
        ConsoleSize size)
    {
        var items = TextEncodingCatalog.CreateViewerCatalog(state.LineScanner.Detection);
        LineScanner originalScanner = state.LineScanner;
        long originalTopByteOffset = state.TopByteOffset;
        int originalWrappedSegment = state.TopWrappedSegmentIndex;
        long anchorByteOffset = state.TopByteOffset;
        var originalSelection = state.EncodingSelection;
        var originalViewMode = state.ViewMode;
        int originalHorizontalOffset = state.HorizontalOffset;
        var originalLiveMode = state.LiveMode;

        var result = _dialogs.Select(new SelectionDialogOptions<TextEncodingCatalogItem>
        {
            Title = "Encoding",
            Items = items,
            ItemText = static item => item.Label,
            DoubleBorder = true,
            MaxWidth = 44,
            MaxVisibleRows = items.Count,
            SelectedIndex = FindEncodingSelection(items, state.EncodingSelection),
            SelectionChanged = (item, _) =>
            {
                if (TryApplyEncodingChangeFromCache(
                        filePath,
                        reader,
                        state,
                        item.Selection,
                        anchorByteOffset,
                        originalViewMode,
                        contentHeight,
                        size.Width))
                {
                    _surfaces.RequestRedraw();
                }
            },
        });
        TextEncodingCatalogItem? selected = result.IsConfirmed ? result.SelectedItem : null;

        if (selected is null)
        {
            state.ResetScanner(originalScanner, originalSelection);
            state.ViewMode = originalViewMode;
            state.TopByteOffset = originalTopByteOffset;
            state.TopWrappedSegmentIndex = originalWrappedSegment;
            state.HorizontalOffset = originalHorizontalOffset;
            state.LiveMode = originalLiveMode;
            InvalidatePreparedRender();
            return;
        }

        if (state.EncodingSelection != selected.Selection)
        {
            ApplyEncodingChangeWithDialog(
                filePath,
                reader,
                state,
                selected.Selection,
                anchorByteOffset,
                originalViewMode,
                contentHeight,
                size.Width);
        }

        state.LiveMode = originalLiveMode;
        InvalidatePreparedRender();
    }

    private static int FindEncodingSelection(
        IReadOnlyList<TextEncodingCatalogItem> items,
        TextEncodingSelection selection)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Selection == selection)
                return i;
        }

        return 0;
    }

    private void CycleCommonEncoding(
        string sourcePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        int contentHeight,
        int width)
    {
        int[] commonCodePages = [65001, 866, 1251];
        int currentCodePage = state.EncodingSelection.Kind == TextEncodingSelectionKind.Explicit
            ? state.EncodingSelection.CodePage ?? -1
            : -1;
        int currentIndex = Array.IndexOf(commonCodePages, currentCodePage);
        int nextIndex = currentIndex < 0 ? 0 : (currentIndex + 1) % commonCodePages.Length;
        RequestEncodingChange(
            sourcePath,
            reader,
            state,
            TextEncodingSelection.Explicit(commonCodePages[nextIndex]),
            state.TopByteOffset,
            state.ViewMode,
            contentHeight,
            width);
    }



    private bool TryMoveToSibling(
        LargeFileViewerOptions options,
        int direction,
        out string filePath)
    {
        filePath = string.Empty;
        if (!options.HasSiblingFiles)
            return false;

        int? selectedIndex = _dialogs.Operation<string, int?, int?>(
            new OperationDialogDefinition<string, int?, int?>
            {
                Title = direction > 0 ? "Next file" : "Previous file",
                PreferredWidth = 48,
                PreferredHeight = 8,
                MinWidth = 30,
                MinHeight = 8,
                Operation = async cancellationToken =>
                {
                    await Task.Yield();
                    int index = options.CurrentFileIndex + direction;
                    while (index >= 0 && index < options.FilePaths.Count)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (File.Exists(options.FilePaths[index]))
                            return index;

                        index += direction;
                    }

                    return null;
                },
                Synchronize = () => new OperationDialogState<string>(
                    status: "Checking sibling files... (Esc to cancel)"),
                HandleCancel = () => OperationDialogOutcome<int?>.Complete(null),
                HandleOperationCompleted = index => OperationDialogOutcome<int?>.Complete(index),
                Complete = index => index,
            });

        if (selectedIndex is not { } index)
            return false;

        options.CurrentFileIndex = index;
        filePath = options.FilePaths[index];
        return true;
    }

    private void OpenMarkdownLink(
        string target,
        string? sourceFilePath,
        LargeFileViewerOptions options)
    {
        MarkdownLinkTarget resolved = MarkdownLinkTargetResolver.Resolve(target, sourceFilePath);
        try
        {
            switch (resolved.Kind)
            {
                case MarkdownLinkTargetKind.ExternalUri when
                    resolved.Uri is not null &&
                    options.UriLauncher is not null:
                    options.UriLauncher.Open(resolved.Uri);
                    break;

                case MarkdownLinkTargetKind.RelativeFile when
                    resolved.FilePath is not null &&
                    options.FileLauncher is not null:
                    string workingDirectory = Path.GetDirectoryName(resolved.FilePath) ?? string.Empty;
                    options.FileLauncher.OpenFile(resolved.FilePath, workingDirectory);
                    break;
            }
        }
        catch (Exception ex)
        {
            _dialogs.Message("Viewer", ex.Message);
        }
    }

    private void ShowUnsupported(string command) =>
        _dialogs.Message("Viewer", $"{command} is not supported yet.");

    private static string? ValidateJump(string text, bool binary)
    {
        if (text.EndsWith('%'))
        {
            return int.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out int percent) &&
                   percent is >= 0 and <= 100
                ? null
                : "Enter a percent from 0% to 100%.";
        }

        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) &&
               (binary ? value >= 0 : value > 0)
            ? null
            : binary
                ? "Enter a non-negative byte offset."
                : "Enter a positive line number.";
    }



    internal static bool TryGetLinkTarget(
        MouseConsoleInputEvent mouse,
        IReadOnlyList<ViewerLinkHit> linkHits,
        out string target)
    {
        target = string.Empty;
        if (mouse.Button != MouseButton.Left ||
            mouse.Kind != MouseEventKind.Up ||
            mouse.Modifiers is not (MouseKeyModifiers.None or MouseKeyModifiers.Control))
        {
            return false;
        }

        foreach (ViewerLinkHit hit in linkHits)
        {
            Rect bounds = hit.Bounds;
            if (mouse.X < bounds.X ||
                mouse.X >= bounds.X + bounds.Width ||
                mouse.Y < bounds.Y ||
                mouse.Y >= bounds.Y + bounds.Height)
            {
                continue;
            }

            target = hit.Target;
            return true;
        }

        return false;
    }

    private sealed class LargeFileViewerLayer : InteractiveSurfaceLayer<LargeFileViewerFrame, ViewerInput>
    {
        internal static readonly UiTargetId Keyboard = Targets.Child("keyboard");
        internal static readonly UiTargetId Content = Targets.Child("content");
        internal static UiTargetId FunctionKeys => ViewerRenderer.FunctionKeysController.InteractionTarget;

        private readonly LargeFileViewer _viewer;
        private readonly string _filePath;
        private readonly IFileByteReader _reader;
        private readonly LargeFileViewerState _state;

        public LargeFileViewerLayer(
            LargeFileViewer viewer,
            string filePath,
            IFileByteReader reader,
            LargeFileViewerState state)
            : base(
                (_, _) => throw new InvalidOperationException("LargeFileViewerLayer uses overridden rendering."),
                _ => UiInteractionFrame.Empty,
                (_, _, _) => new InteractiveSurfaceRouteResult<ViewerInput>(ViewerInput.None))
        {
            _viewer = viewer;
            _filePath = filePath;
            _reader = reader;
            _state = state;
        }

        protected override LargeFileViewerFrame RenderFrameCore(UiRenderContext context)
        {
            int contentHeight = Math.Max(0, context.Size.Height - 2);
            LargeFileRenderView view = _viewer.Draw(context.Canvas, _filePath, _reader, _state, contentHeight, context.Size);
            var functionKeyActions = ViewerRenderer.ViewerFunctionKeyBarActions(_state);
            Rect functionKeyBarBounds = context.Size.Height > 0
                ? new Rect(0, context.Size.Height - 1, context.Size.Width, 1)
                : new Rect(0, 0, 0, 0);
            IReadOnlyList<FunctionKeyBarActionHit<ConsoleKeyInfo>> functionKeyActionHits =
                ViewerRenderer.FunctionKeysController.BuildActionHits(
                    functionKeyBarBounds.Y,
                    functionKeyBarBounds.Width,
                    functionKeyActions);

            return new LargeFileViewerFrame(
                context.Viewport,
                context.Size,
                context.Size.Height > 0 ? new Rect(0, 0, context.Size.Width, 1) : new Rect(0, 0, 0, 0),
                contentHeight > 0 ? new Rect(0, 1, context.Size.Width, contentHeight) : new Rect(0, 0, 0, 0),
                functionKeyBarBounds,
                contentHeight,
                view,
                functionKeyActions,
                functionKeyActionHits);
        }

        protected override UiInteractionFrame BuildInteractionFrameCore(LargeFileViewerFrame frame)
        {
            var builder = new UiInteractionFrameBuilder()
                .AddFocusEntry(Keyboard, 0, cursor: new UiCursorPlacement(0, 0, false))
                .SetDefaultFocusTarget(Keyboard)
                .SetKeyboardTarget(Keyboard);
            if (frame.ContentBounds.Width > 0 && frame.ContentBounds.Height > 0)
                builder.AddHitRegion(Content, frame.ContentBounds);

            builder.AddFragment(ViewerRenderer.FunctionKeysController.BuildInteractionFragment(frame.FunctionKeyActionHits));
            return builder.Build();
        }

        protected override InteractiveSurfaceRouteResult<ViewerInput> RouteSemanticInput(
            ConsoleInputEvent input,
            LargeFileViewerFrame frame,
            UiInputRouteContext context)
        {
            if (input is KeyConsoleInputEvent key &&
                context is { RouteKind: UiInputRouteKind.KeyboardTarget, Target: not null } &&
                context.Target == Keyboard)
            {
                if (key.ExtendedModifiers != TerminalExtendedModifiers.None)
                    return new InteractiveSurfaceRouteResult<ViewerInput>(
                        key.Key.Key == ConsoleKey.C && key.TryGetMacTextEditingShortcut(out var shortcut)
                            ? ViewerInput.FromKey(shortcut)
                            : ViewerInput.None);

                return new InteractiveSurfaceRouteResult<ViewerInput>(ViewerInput.FromKey(key.Key));
            }

            if (input is not MouseConsoleInputEvent mouse)
                return new InteractiveSurfaceRouteResult<ViewerInput>(ViewerInput.None);

            if (context.Target == Content && mouse.Kind == MouseEventKind.Wheel)
            {
                const int wheelLines = 3;
                return mouse.Button switch
                {
                    MouseButton.WheelUp => new InteractiveSurfaceRouteResult<ViewerInput>(ViewerInput.FromScroll(-wheelLines)),
                    MouseButton.WheelDown => new InteractiveSurfaceRouteResult<ViewerInput>(ViewerInput.FromScroll(wheelLines)),
                    _ => new InteractiveSurfaceRouteResult<ViewerInput>(ViewerInput.None),
                };
            }

            if (context.Target == Content &&
                TryGetLinkTarget(mouse, frame.View.LinkHits, out string linkTarget))
            {
                return new InteractiveSurfaceRouteResult<ViewerInput>(ViewerInput.FromLink(linkTarget));
            }

            if (ViewerRenderer.FunctionKeysController.TryGetAction(
                    mouse,
                    context,
                    frame.FunctionKeyBarBounds.Y,
                    frame.FunctionKeyBarBounds.Width,
                    frame.FunctionKeyActions,
                    out ConsoleKeyInfo functionKey))
            {
                return new InteractiveSurfaceRouteResult<ViewerInput>(ViewerInput.FromKey(functionKey));
            }

            return new InteractiveSurfaceRouteResult<ViewerInput>(ViewerInput.None);
        }
    }

    private sealed class LocalViewerSession : IDisposable
    {
        private readonly LocalFileMonitoringSession _monitoring;

        public LocalViewerSession(
            string filePath,
            ILocalFileByteReader reader,
            LargeFileViewerState state,
            LocalFileMonitoringSession monitoring)
        {
            FilePath = filePath;
            Reader = reader;
            State = state;
            _monitoring = monitoring;
        }

        public string FilePath { get; }
        public ILocalFileByteReader Reader { get; }
        public LargeFileViewerState State { get; }
        public bool PendingRefresh => _monitoring.PendingRefresh;
        public bool InitialLoadFailed { get; private set; }

        public void MarkInitialLoadFailed() => InitialLoadFailed = true;

        public void StartMonitoring() => _monitoring.Activate();

        public void StopMonitoring() => _monitoring.Deactivate();

        public void MarkDirty() => _monitoring.MarkDirty();

        public void DetectNotifications() => _monitoring.DetectNotifications();

        public void ObservePolledSnapshot(LocalFileSnapshot snapshot) =>
            _monitoring.ObservePolledSnapshot(snapshot);

        public void DetectChanges() => _monitoring.DetectChanges();

        public long BeginRefresh() => _monitoring.BeginRefresh();

        public void Commit(LocalFileSnapshot snapshot, long refreshVersion) =>
            _monitoring.Commit(snapshot, refreshVersion);

        public void Dispose()
        {
            _monitoring.Dispose();
            Reader.Dispose();
        }
    }

    private readonly record struct ViewerInteractionCheckpoint(
        long TopByteOffset,
        int TopWrappedSegmentIndex,
        int HorizontalOffset,
        ViewerLiveMode LiveMode,
        bool WrapLines,
        bool WordWrap,
        LargeFileViewMode ViewMode,
        ViewerPresentationMode PresentationMode,
        ViewerSearchMatch? SearchMatch)
    {
        public static ViewerInteractionCheckpoint Capture(LargeFileViewerState state) =>
            new(
                state.TopByteOffset,
                state.TopWrappedSegmentIndex,
                state.HorizontalOffset,
                state.LiveMode,
                state.WrapLines,
                state.WordWrap,
                state.ViewMode,
                state.PresentationMode,
                state.SearchMatch);

        public void Restore(LargeFileViewerState state)
        {
            state.TopByteOffset = TopByteOffset;
            state.TopWrappedSegmentIndex = TopWrappedSegmentIndex;
            state.HorizontalOffset = HorizontalOffset;
            state.LiveMode = LiveMode;
            state.WrapLines = WrapLines;
            state.WordWrap = WordWrap;
            state.ViewMode = ViewMode;
            state.PresentationMode = PresentationMode;
            state.SearchMatch = SearchMatch;
        }
    }

    private sealed record WrappedLayoutCacheKey(
        LineScanner Scanner,
        string SourcePath,
        long StartOffset,
        long NextOffset,
        int Width,
        bool WordWrap,
        ViewerPresentationMode PresentationMode,
        int SearchCharacterIndex,
        int SearchCharacterLength);

    private sealed record MaximumViewportCacheKey(
        LineScanner Scanner,
        string SourcePath,
        long SourceLength,
        int ContentHeight,
        int Width,
        LargeFileViewMode ViewMode,
        bool WrapLines,
        bool WordWrap,
        ViewerPresentationMode PresentationMode,
        long SearchLineStartOffset,
        int SearchCharacterIndex,
        int SearchCharacterLength);

    private sealed record MaximumViewportCacheEntry(
        MaximumViewportCacheKey Key,
        ViewerViewportPosition Position);

    private readonly record struct ViewerViewportPosition(
        long ByteOffset,
        int WrappedSegmentIndex);

    private sealed record LargeFileViewerFrame(
        ConsoleViewport Viewport,
        ConsoleSize Size,
        Rect HeaderBounds,
        Rect ContentBounds,
        Rect FunctionKeyBarBounds,
        int ContentHeight,
        LargeFileRenderView View,
        IReadOnlyList<FunctionKeyBarAction<ConsoleKeyInfo>> FunctionKeyActions,
        IReadOnlyList<FunctionKeyBarActionHit<ConsoleKeyInfo>> FunctionKeyActionHits);

    private readonly record struct ViewerInput(ConsoleKeyInfo? Key, int? ScrollLines, string? LinkTarget)
    {
        public static ViewerInput None => new(null, null, null);

        public static ViewerInput FromKey(ConsoleKeyInfo key) => new(key, null, null);

        public static ViewerInput FromScroll(int lines) => new(null, lines, null);

        public static ViewerInput FromLink(string target) => new(null, null, target);
    }

    private enum ViewerLoopAction
    {
        Close,
        NextFile,
        PreviousFile,
    }
}
