using CSharpFar.Console;
using CSharpFar.Console.Input;
using CSharpFar.Console.Models;
using CSharpFar.Ui;

namespace CSharpFar.Ui;

public sealed class FormRenderContext
{
    private readonly UiRenderContext _renderContext;

    public FormRenderContext(
        UiRenderContext renderContext,
        Rect bodyBounds,
        CellStyle? scrollbarStyle = null,
        Rect? footerBounds = null)
    {
        ArgumentNullException.ThrowIfNull(renderContext);

        _renderContext = renderContext;
        BodyBounds = bodyBounds;
        ScrollbarStyle = scrollbarStyle ?? DialogStyles.Border;
        FooterBounds = footerBounds;
    }

    public IUiCanvas Canvas => _renderContext.Canvas;
    public ConsoleViewport Viewport => _renderContext.Viewport;
    public Rect BodyBounds { get; }
    public CellStyle ScrollbarStyle { get; }
    public Rect? FooterBounds { get; }
    internal string RenderHoverMarquee(HoverMarqueeRegistration registration) =>
        _renderContext.RenderHoverMarquee(registration);

    public void PublishOnStable(Action commit) => _renderContext.PublishOnStable(commit);
    public void PublishOnStable<T>(T value, Action<T> commit) => _renderContext.PublishOnStable(value, commit);
}

internal sealed class FormRowRenderContext
{
    private readonly Func<HoverMarqueeRegistration, string>? _renderHoverMarquee;
    private readonly Action<Action>? _publishOnStable;
    public FormRowRenderContext(
        IUiCanvas screen,
        Rect bounds,
        bool focused,
        FormRowLayout? layout = null,
        Func<HoverMarqueeRegistration, string>? renderHoverMarquee = null,
        Rect? visibleBounds = null,
        Action<Action>? publishOnStable = null)
    {
        Canvas = screen;
        Bounds = bounds;
        VisibleBounds = visibleBounds ?? bounds;
        Focused = focused;
        Layout = layout ?? new FormRowLayout(bounds, null, bounds);
        _renderHoverMarquee = renderHoverMarquee;
        _publishOnStable = publishOnStable;
    }

    public IUiCanvas Canvas { get; }
    public Rect Bounds { get; }
    public Rect VisibleBounds { get; }
    public bool Focused { get; }
    public FormRowLayout Layout { get; }

    public void PublishOnStable(Action commit)
    {
        if (_publishOnStable is null)
            commit();
        else
            _publishOnStable(commit);
    }

    public string RenderHoverMarquee(HoverMarqueeRegistration registration) =>
        _renderHoverMarquee?.Invoke(registration) ??
        ScrollableFormDialog.Fit(registration.Text, registration.VisibleCellWidth);
}

internal readonly record struct FormRowInputContext(bool Focused);

internal readonly record struct FormRowMouseContext(bool Focused, FormRowLayout Layout)
{
    public Rect Bounds => Layout.RowBounds;
}

