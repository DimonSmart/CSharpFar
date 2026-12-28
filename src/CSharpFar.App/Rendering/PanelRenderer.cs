using CSharpFar.App.Panels;
using CSharpFar.Console;
using CSharpFar.Console.Models;
using CSharpFar.Core.Highlighting;
using CSharpFar.Core.Models;
using AppSettings = CSharpFar.Core.Models.AppSettings;

namespace CSharpFar.App.Rendering;

internal sealed class PanelRenderer
{
    private readonly IUiCanvas _screen;
    private readonly CSharpFarPalette _palette;
    private readonly IFileHighlightService? _highlight;
    private readonly AppSettings.PanelOptionsSettings? _options;
    private readonly Func<HoverMarqueeRegistration, string>? _renderHoverMarquee;
    private readonly Func<PanelSide, FilePanelState, FilePanelItem, PanelDirectorySizePresentation?>? _directorySize;

    public PanelRenderer(
        IUiCanvas screen,
        CSharpFarPalette? palette = null,
        IFileHighlightService? highlight = null,
        AppSettings.PanelOptionsSettings? options = null,
        Func<HoverMarqueeRegistration, string>? renderHoverMarquee = null,
        Func<PanelSide, FilePanelState, FilePanelItem, PanelDirectorySizePresentation?>? directorySize = null)
    {
        _screen = screen;
        _palette = palette ?? CSharpFarPaletteRegistry.Default;
        _highlight = highlight;
        _options = options;
        _renderHoverMarquee = renderHoverMarquee;
        _directorySize = directorySize;
    }

    public static int VisibleRows(Rect bounds, AppSettings.PanelOptionsSettings? options = null) =>
        Math.Max(0, bounds.Height - 2 - PanelStatusRenderer.GetStatusRowCount(options));

    public ApplicationPanelFrame Render(
        Rect bounds,
        FilePanelState state,
        bool isActive,
        PanelSide side,
        PanelViewMode mode = PanelViewMode.Full)
    {
        if (mode == PanelViewMode.BriefTwoColumns)
        {
            return new BriefTwoColumnsPanelRenderer(
                    _screen,
                    _palette,
                    _highlight,
                    _options,
                    item => _directorySize?.Invoke(side, state, item),
                    _renderHoverMarquee)
                .Render(bounds, state, isActive, side);
        }

        return RenderFull(bounds, state, isActive, side);
    }

    public void Render(
        Rect bounds,
        FilePanelState state,
        bool isActive,
        PanelViewMode mode = PanelViewMode.Full) =>
        _ = Render(bounds, state, isActive, PanelSide.Left, mode);

    private ApplicationPanelFrame RenderFull(Rect bounds, FilePanelState state, bool isActive, PanelSide side)
    {
        var p = _palette;

        var border = new CellStyle(p.PanelBorderActiveFg, p.PanelBackground);
        var fill = new CellStyle(p.NormalFileFg, p.PanelBackground);
        var fileStyle = fill;
        var dirStyle = new CellStyle(p.DirectoryFg, p.PanelBackground);
        var cursor = new CellStyle(p.CursorActiveFg, p.CursorActiveBg);
        var footer = new CellStyle(p.FooterActiveFg, p.PanelBackground);
        var selStyle = new CellStyle(p.PanelSelectedFg, p.PanelSelectedBg);

        _screen.FillRegion(bounds, fill);
        _screen.DrawDoubleBox(bounds, border);

        bool showSortLetter = _options == null || _options.ShowSortModeLetter;
        if (showSortLetter && bounds.Width > 2)
            _screen.WriteChar(bounds.X + 1, bounds.Y, SortModeIndicator.For(state), border);

        PanelTitleRenderer.Render(_screen, bounds, state, isActive, p);

        Func<FilePanelItem, PanelDirectorySizePresentation?> directoryResolver =
            item => _directorySize?.Invoke(side, state, item);

        if (state.LoadError is not null)
        {
            PanelErrorRenderer.Render(_screen, bounds, state, PanelViewMode.Full, p, _options);
            new PanelStatusRenderer(_screen).Render(bounds, state, footer, border, _options, directoryResolver);
            return BuildErrorFrame(bounds, state, side, PanelViewMode.Full);
        }

        int innerWidth = bounds.Width - 2;
        int listTop = bounds.Y + 1;
        int visRows = VisibleRows(bounds, _options);
        int listWidth = Math.Max(0, innerWidth);
        int sizeCol = Math.Min(8, listWidth / 3);
        int nameCol = Math.Max(0, listWidth - sizeCol - (sizeCol > 0 ? 1 : 0));

        var hits = new List<ApplicationPanelItemHit>();
        for (int row = 0; row < visRows; row++)
        {
            int itemIdx = state.ScrollOffset + row;
            int y = listTop + row;

            if (itemIdx >= state.Items.Count)
            {
                _screen.Write(bounds.X + 1, y, new string(' ', listWidth), fill);
                continue;
            }

            var item = state.Items[itemIdx];
            hits.Add(new ApplicationPanelItemHit(
                new Rect(bounds.X + 1, y, listWidth, 1),
                itemIdx,
                item.Location));
            bool isCursor = isActive && itemIdx == state.CursorIndex;
            bool isSelected = !item.IsParentDirectory &&
                              state.SelectedLocations.Contains(item.Location);

            CellStyle style = isCursor ? cursor
                            : isSelected ? selStyle
                            : item.IsDirectory ? dirStyle
                            : fileStyle;

            var rowState = isCursor && isSelected ? FileRowState.SelectedCursor
                         : isCursor ? FileRowState.Cursor
                         : isSelected ? FileRowState.Selected
                         : FileRowState.Normal;

            string namePart;
            if (_renderHoverMarquee is null || nameCol <= 0)
            {
                namePart = FormatName(item, nameCol);
            }
            else
            {
                var hover = new HoverMarqueeRegistration(
                    new ApplicationPanelMarqueeIdentity(side, item.Location, ApplicationPanelMarqueeField.FullName),
                    item.Name,
                    new Rect(bounds.X + 1, y, nameCol, 1),
                    nameCol);
                namePart = PadToCells(_renderHoverMarquee(hover), nameCol);
            }

            PanelDirectorySizePresentation? directoryPresentation = item.IsDirectory
                ? directoryResolver(item)
                : null;
            string sizePart = sizeCol > 0
                ? " " + FormatSizePart(item, sizeCol, directoryPresentation)
                : string.Empty;

            CellStyle nameStyle = ApplyHighlight(style, item, rowState);

            bool compactParentCursor = isCursor && item.IsParentDirectory;
            WriteNameCell(_screen, bounds.X + 1, y, namePart, nameStyle, dirStyle, compactParentCursor);
            if (sizePart.Length > 0)
                _screen.Write(bounds.X + 1 + nameCol, y, sizePart, compactParentCursor ? dirStyle : style);
        }

        ApplicationScrollBarFrame? scrollBar = null;
        if (visRows > 0 && state.Items.Count > visRows)
        {
            var scrollbarBounds = new Rect(bounds.Right - 1, listTop, 1, visRows);
            new ScrollBarRenderer().RenderVerticalScrollbar(
                _screen,
                scrollbarBounds,
                new ScrollState
                {
                    TotalItems = state.Items.Count,
                    ViewportItems = visRows,
                    FirstVisibleIndex = state.ScrollOffset,
                },
                new ScrollBarOptions
                {
                    Enabled = true,
                    DrawWhenNotScrollable = false,
                },
                border);
            scrollBar = new ApplicationScrollBarFrame(
                scrollbarBounds,
                state.Items.Count,
                visRows,
                state.ScrollOffset);
        }

        new PanelStatusRenderer(_screen).Render(bounds, state, footer, border, _options, directoryResolver);
        return new ApplicationPanelFrame(side, bounds, visRows, hits, null, scrollBar, visRows, 1);
    }

    private ApplicationPanelFrame BuildErrorFrame(
        Rect bounds,
        FilePanelState state,
        PanelSide side,
        PanelViewMode mode)
    {
        Rect? retry = PanelErrorRenderer.TryGetRetryBounds(bounds, state, mode, _options, out var retryBounds)
            ? retryBounds
            : null;
        int visibleRows = mode == PanelViewMode.BriefTwoColumns
            ? BriefTwoColumnsPanelRenderer.VisibleRows(bounds, _options)
            : VisibleRows(bounds, _options);
        return new ApplicationPanelFrame(side, bounds, visibleRows, [], retry, null, visibleRows, 1);
    }

    private CellStyle ApplyHighlight(CellStyle baseStyle, FilePanelItem item, FileRowState rowState)
    {
        if (_highlight == null) return baseStyle;
        var result = _highlight.GetHighlight(item, rowState);
        if (result.ColorOverride == null) return baseStyle;

        int fg = result.ColorOverride.Foreground ?? (int)baseStyle.Foreground;
        int bg = result.ColorOverride.Background ?? (int)baseStyle.Background;
        return new CellStyle((ConsoleColor)fg, (ConsoleColor)bg);
    }

    internal static void WriteNameCell(
        IUiCanvas screen, int x, int y, string name, CellStyle nameStyle,
        CellStyle directoryStyle, bool compactParentCursor)
    {
        if (!compactParentCursor)
        {
            screen.Write(x, y, name, nameStyle);
            return;
        }

        // ".." is navigation, not a selectable file-system object. Keep its
        // cursor visible on the label, but never color the row's blank padding
        // like the selected items around it (cursor and selection may share colors).
        int labelLength = name.AsSpan().TrimEnd().Length;
        if (labelLength > 0)
            screen.Write(x, y, name.AsSpan(0, labelLength), nameStyle);
        if (labelLength < name.Length)
            screen.Write(x + labelLength, y, name.AsSpan(labelLength), directoryStyle);
    }

    private static string FormatName(FilePanelItem item, int nameWidth)
    {
        if (nameWidth <= 0) return string.Empty;
        return item.Name.Length <= nameWidth
            ? item.Name.PadRight(nameWidth)
            : item.Name[..Math.Max(0, nameWidth - 1)] + "~";
    }

    internal static string FormatSizePart(
        FilePanelItem item,
        int sizeWidth,
        PanelDirectorySizePresentation? directoryPresentation = null)
    {
        if (item.IsParentDirectory)
            return new string(' ', sizeWidth);

        string text;
        if (item.IsDirectory)
        {
            text = directoryPresentation switch
            {
                { DisplaySize: null, IsInProgress: true } => "…",
                { DisplaySize: { } size, IsInProgress: true } => FormatSize(size) + "…",
                { DisplaySize: { } size } => FormatSize(size),
                _ => "<DIR>",
            };
        }
        else
        {
            text = FormatSize(item.Size ?? 0);
        }

        if (text.Length > sizeWidth)
            text = text[^sizeWidth..];
        return text.PadLeft(sizeWidth);
    }

    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1_000L => bytes.ToString(),
        < 1_000_000L => $"{bytes / 1_000}K",
        < 1_000_000_000L => $"{bytes / 1_000_000}M",
        _ => $"{bytes / 1_000_000_000}G",
    };

    private static string PadToCells(string text, int width) =>
        text + new string(' ', Math.Max(0, width - ConsoleTextMetrics.GetCellWidth(text)));
}

internal enum ApplicationPanelMarqueeField
{
    FullName,
    BriefLeftName,
    BriefRightName,
}

internal sealed record ApplicationPanelMarqueeIdentity(
    PanelSide Side,
    PanelLocation Location,
    ApplicationPanelMarqueeField Field);
