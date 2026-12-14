using CSharpFar.App.Rendering;
using CSharpFar.Console;
using CSharpFar.Console.Input;
using CSharpFar.Core.Menu;
using CSharpFar.Ui;

namespace CSharpFar.App;

internal sealed class ApplicationRuntime
{
    private readonly UiCompositionHost _composition;
    private readonly ScreenRenderer _screen;
    private readonly ApplicationUiSurface _applicationSurface;
    private readonly IDisposable _applicationUiLayers;
    private readonly ApplicationRuntimeContext _context;

    internal event Action? ApplicationInputRequested;

    public ApplicationRuntime(
        UiCompositionHost composition,
        ScreenRenderer screen,
        ApplicationUiSurface applicationSurface,
        ApplicationRuntimeContext context)
        : this(composition, screen, applicationSurface, NullDisposable.Instance, context)
    {
    }

    public ApplicationRuntime(
        UiCompositionHost composition,
        ScreenRenderer screen,
        ApplicationUiSurface applicationSurface,
        IDisposable applicationUiLayers,
        ApplicationRuntimeContext context)
    {
        _composition = composition;
        _screen = screen;
        _applicationSurface = applicationSurface;
        _applicationUiLayers = applicationUiLayers;
        _context = context;
    }

    public void Run()
    {
        try
        {
            _context.CaptureUnderlay();
            _context.StartWatchingInitialPanels();
            _composition.Render();

            while (_context.IsRunning())
            {
                ApplicationInputRequested?.Invoke();

                ConsoleInputEvent? evt;
                try
                {
                    evt = _composition.ReadInputUntil(
                        _composition.NextHoverWakeUtc,
                        _context.WaitToken());
                }
                catch (OperationCanceledException)
                {
                    _composition.CancelHoverMarquee();
                    _context.ResetWaitToken();
                    _context.ProcessPendingRefreshes();
                    _context.CleanupUnusedTemporarySources();
                    if (_context.IsRunning() && _context.IsPanelsMode())
                    {
                        _applicationSurface.RequestRender(ApplicationRenderPart.Full);
                        _composition.Render();
                    }
                    continue;
                }

                if (evt is null)
                {
                    if (_composition.HandleHoverWake())
                    {
                        _applicationSurface.RequestRender(ApplicationRenderPart.Full);
                        _composition.Render();
                    }
                    continue;
                }

                _applicationSurface.RefreshHiddenGuardedInput();
                UiInputResult routed = _composition.DispatchInput(evt);
                long renderVersionBeforeHandling = _composition.StableRenderVersion;
                ApplicationRuntimeRenderRequest menuCommandRequest = ApplicationRuntimeRenderRequest.None;
                if (_context.TryTakeMenuCommand(out var menuCommand))
                    menuCommandRequest = _context.ExecuteMenuCommand(menuCommand);

                ApplicationRuntimeRenderRequest applicationRequest = ApplicationRuntimeRenderRequest.None;

                if (_applicationSurface.TryTakeInput(out var applicationInput))
                    applicationRequest = _context.HandleApplicationInput(applicationInput);

                _context.CleanupUnusedTemporarySources();

                bool shouldRender =
                    menuCommandRequest.ShouldRender ||
                    applicationRequest.ShouldRender ||
                    (routed.Invalidate && _composition.StableRenderVersion == renderVersionBeforeHandling);
                if (!_context.IsRunning() || !shouldRender)
                    continue;

                ApplicationRenderPart requestedParts =
                    menuCommandRequest.ShouldRender
                        ? ApplicationRenderPart.Full
                        : applicationRequest.Parts;
                if (requestedParts != ApplicationRenderPart.None)
                    _applicationSurface.RequestRender(requestedParts);
                _composition.Render();
            }

            if (_context.IsPanelsMode() || _screen.SupportsPhysicalScreenCapture)
                _screen.ClearScreen();
        }
        finally
        {
            _context.DisposeRuntimeState();
            _applicationUiLayers.Dispose();
            _context.RestoreTerminal();
            _screen.SetCursorVisible(true);
        }
    }

}

internal sealed class ApplicationRuntimeContext
{
    public required Func<bool> IsRunning { get; init; }
    public required Func<CancellationToken> WaitToken { get; init; }
    public required Action CaptureUnderlay { get; init; }
    public required Action StartWatchingInitialPanels { get; init; }
    public required Action RestoreTerminal { get; init; }
    public required Action ResetWaitToken { get; init; }
    public required Action ProcessPendingRefreshes { get; init; }
    public required Action DisposeRuntimeState { get; init; }
    public Action CleanupUnusedTemporarySources { get; init; } = static () => { };
    public required Func<ApplicationUiInputPacket, ApplicationRuntimeRenderRequest> HandleApplicationInput { get; init; }
    public Func<bool> IsPanelsMode { get; init; } = () => true;
    public TryTakeMenuCommand TryTakeMenuCommand { get; init; } = static (out MenuCommandRequest request) =>
    {
        request = null!;
        return false;
    };

    public Func<MenuCommandRequest, ApplicationRuntimeRenderRequest> ExecuteMenuCommand { get; init; } =
        _ => ApplicationRuntimeRenderRequest.None;
}

internal delegate bool TryTakeMenuCommand(out MenuCommandRequest request);

internal sealed class NullDisposable : IDisposable
{
    public static NullDisposable Instance { get; } = new();

    private NullDisposable()
    {
    }

    public void Dispose()
    {
    }
}

internal readonly record struct ApplicationRuntimeRenderRequest(
    bool ShouldRender,
    ApplicationRenderPart Parts = ApplicationRenderPart.Full,
    bool ResumesHiddenInteraction = false)
{
    public static ApplicationRuntimeRenderRequest None { get; } =
        new(false, ApplicationRenderPart.None);
}
