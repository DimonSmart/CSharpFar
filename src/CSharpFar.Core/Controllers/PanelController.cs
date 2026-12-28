using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;

using CSharpFar.Core.Services;

namespace CSharpFar.Core.Controllers;

public sealed class PanelController
{
    private readonly IPanelViewBuilder _viewBuilder;
    private readonly IPanelPathSemantics _pathSemantics;
    private readonly ILocalPathNormalizer _localPathNormalizer;
    private readonly IFilePanelSourceRegistry? _sources;
    private readonly PanelSortService _sortService = new();

    public PanelController(
        IPanelViewBuilder viewBuilder,
        IPanelPathSemantics? pathSemantics = null,
        ILocalPathNormalizer? localPathNormalizer = null,
        IFilePanelSourceRegistry? sources = null)
    {
        _viewBuilder = viewBuilder;
        _pathSemantics = pathSemantics ?? PanelPathSemantics.Current;
        _localPathNormalizer = localPathNormalizer ?? LocalPathNormalizer.Current;
        _sources = sources;
    }

    public void LoadDirectory(
        FilePanelState state,
        string path,
        AppSettings.PanelOptionsSettings? options = null)
    {
        LoadLocation(state, PanelLocation.Local(path), options);
    }

    public bool TryLoadDirectory(
        FilePanelState state,
        string path,
        AppSettings.PanelOptionsSettings? options = null)
    {
        return TryLoadLocation(state, PanelLocation.Local(path), options);
    }

    public void LoadLocation(
        FilePanelState state,
        PanelLocation location,
        AppSettings.PanelOptionsSettings? options = null)
    {
        location = NormalizeLocation(location);
        options ??= new AppSettings.PanelOptionsSettings();
        var view = BuildView(state, location, options, s_emptySet);
        ApplyLoadedLocation(state, location, view);
    }

    public bool TryLoadLocation(
        FilePanelState state,
        PanelLocation location,
        AppSettings.PanelOptionsSettings? options = null,
        bool preserveOnError = false)
    {
        if (!TryNormalizeLocation(location, out var normalizedLocation))
            return false;

        location = normalizedLocation;
        options ??= new AppSettings.PanelOptionsSettings();

        try
        {
            var view = BuildView(state, location, options, s_emptySet);
            ApplyLoadedLocation(state, location, view);
            return true;
        }
        catch (PanelSourceUnavailableException)
        {
            return false;
        }
        catch (Exception ex) when (IsPanelLoadException(ex))
        {
            if (!preserveOnError) ApplyLoadError(state, location, ex);
            return false;
        }
    }

    public void SetAutoRefreshState(
        FilePanelState state,
        PanelAutoRefreshState? autoRefreshState)
    {
        state.AutoRefreshState = autoRefreshState;
    }

    public void SetSourceDisplay(
        FilePanelState state,
        string? title,
        bool showCurrentItemFullPath,
        string? basePath = null)
    {
        if (state.ContentKind != PanelContentKind.Source)
            throw new InvalidOperationException("Source display metadata requires a source panel.");

        state.DisplayTitle = title;
        state.DisplayTitleBasePath = title is null ? null : basePath ?? state.SourcePath;
        state.ShowCurrentItemFullPath = showCurrentItemFullPath;
    }

    public void RefreshSelectionSummary(FilePanelState state) =>
        RefreshSelectedSummary(state);

    public void ReplaceContent(
        FilePanelState state,
        PanelContent content,
        int visibleRows,
        bool preserveCurrentItem = false,
        AppSettings.PanelOptionsSettings? options = null)
    {
        int previousCursorIndex = state.CursorIndex;
        int previousScrollOffset = state.ScrollOffset;
        var previousItem = preserveCurrentItem ? CurrentItem(state) : null;
        options ??= new AppSettings.PanelOptionsSettings();
        var sortedItems = _sortService.Sort(
            content.Items,
            state.SortMode,
            state.SortDescending,
            new PanelSortOptions
            {
                SortFoldersByExtension = options.SortFoldersByExtension,
                KeepParentDirectoryFirst = false,
                DirectoriesFirst = true,
            });

        state.ContentRevision++;
        state.CurrentLocation = NormalizeLocation(content.Location);
        state.Items.Clear();
        state.Items.AddRange(sortedItems);
        ResetSelection(state);
        state.CursorIndex = preserveCurrentItem ? previousCursorIndex : 0;
        state.ScrollOffset = preserveCurrentItem ? previousScrollOffset : 0;
        state.ProviderCapabilities = content.Capabilities;
        state.ContentKind = PanelContentKind.Virtual;
        state.DisplayTitle = content.Title;
        state.DisplayTitleBasePath = null;
        state.ShowCurrentItemFullPath = content.ShowCurrentItemFullPath;
        state.AutoRefreshState = null;
        state.LoadError = null;
        state.Summary = null;

        if (preserveCurrentItem)
        {
            RestoreCursorAfterItemsChanged(
                state,
                visibleRows,
                previousCursorIndex,
                previousItem?.Location);
        }
        else
            NormalizeCursor(state, visibleRows);
        RefreshSelectedSummary(state);
    }

    internal void ApplyLoadedLocation(
        FilePanelState state,
        PanelLocation location,
        PanelView view)
    {
        state.ContentRevision++;
        bool sameSource = state.ContentKind == PanelContentKind.Source && state.SourceId == location.SourceId;
        state.CurrentLocation = location;
        state.LastSuccessfulLoadLocation = location;
        state.Items.Clear();
        state.Items.AddRange(view.Items);
        state.Summary = view.Summary;
        state.AutoRefreshState = view.AutoRefreshState;
        state.ProviderCapabilities = view.ProviderCapabilities;
        state.ContentKind = PanelContentKind.Source;
        state.LoadError = null;
        if (!sameSource)
        {
            state.DisplayTitle = null;
            state.DisplayTitleBasePath = null;
            state.ShowCurrentItemFullPath = false;
        }
        state.SearchRequest = null;
        state.SearchWasCancelled = false;
        ResetSelection(state);
        state.CursorIndex = 0;
        state.ScrollOffset = 0;
    }

    internal Task<PanelView> PrepareViewAsync(PanelViewRequest request, CancellationToken cancellationToken) =>
        _viewBuilder.BuildAsync(request, cancellationToken);

    private PanelView BuildView(
        FilePanelState state,
        PanelLocation location,
        AppSettings.PanelOptionsSettings options,
        IReadOnlySet<PanelLocation> selectedLocations)
    {
        return _viewBuilder.Build(new PanelViewRequest
        {
            DirectoryPath = location.SourcePath,
            Location = location,
            Options = options,
            SortMode = state.SortMode,
            SortDescending = state.SortDescending,
            SelectedLocations = selectedLocations,
        });
    }

    public void GoToParent(
        FilePanelState state,
        int visibleRows,
        AppSettings.PanelOptionsSettings? options = null)
    {
        if (state.SourceId != PanelSourceId.Local)
        {
            var parent = state.Items.FirstOrDefault(i => i.IsParentDirectory);
            if (parent is null || state.SelectedLocations.Comparer.Equals(parent.Location, state.CurrentLocation))
                return;

            PanelLocation child = state.CurrentLocation;
            LoadLocation(state, parent.Location, options);
            SetCursorByLocation(state, child, visibleRows);
            return;
        }

        string? parentPath = _pathSemantics.GetParentPath(state.SourcePath);
        if (parentPath is null) return;

        PanelLocation childLocal = state.CurrentLocation;
        LoadDirectory(state, parentPath, options);
        SetCursorByLocation(state, childLocal, visibleRows);
    }

    public bool TryGoToParent(
        FilePanelState state,
        int visibleRows,
        AppSettings.PanelOptionsSettings? options = null)
    {
        if (state.SourceId != PanelSourceId.Local)
        {
            var parent = state.Items.FirstOrDefault(i => i.IsParentDirectory);
            if (parent is null || state.SelectedLocations.Comparer.Equals(parent.Location, state.CurrentLocation))
                return true;

            PanelLocation child = state.CurrentLocation;
            if (!TryLoadLocation(state, parent.Location, options))
                return false;

            SetCursorByLocation(state, child, visibleRows);
            return true;
        }

        string? parentPath = _pathSemantics.GetParentPath(state.SourcePath);
        if (parentPath is null)
            return true;

        PanelLocation childLocal = state.CurrentLocation;
        if (!TryLoadDirectory(state, parentPath, options))
            return false;

        SetCursorByLocation(state, childLocal, visibleRows);

        return true;
    }

    public void MoveCursor(FilePanelState state, int delta, int visibleRows)
    {
        if (state.Items.Count == 0) return;
        state.CursorIndex = Math.Clamp(state.CursorIndex + delta, 0, state.Items.Count - 1);
        EnsureVisible(state, visibleRows);
    }

    public void NormalizeCursor(FilePanelState state, int visibleRows)
    {
        if (state.Items.Count == 0)
        {
            state.CursorIndex = 0;
            state.ScrollOffset = 0;
            return;
        }

        state.CursorIndex = Math.Clamp(state.CursorIndex, 0, state.Items.Count - 1);

        if (visibleRows <= 0)
        {
            state.ScrollOffset = Math.Clamp(
                state.ScrollOffset,
                0,
                Math.Max(0, state.Items.Count - 1));
            return;
        }

        state.ScrollOffset = Math.Clamp(
            state.ScrollOffset,
            0,
            Math.Max(0, state.Items.Count - visibleRows));

        EnsureVisible(state, visibleRows);
    }

    /// <summary>Sets cursor to a specific index and scrolls it into view.</summary>
    public void SetCursorTo(FilePanelState state, int index, int visibleRows)
    {
        if (state.Items.Count == 0) return;
        state.CursorIndex = Math.Clamp(index, 0, state.Items.Count - 1);
        EnsureVisible(state, visibleRows);
    }

    /// <summary>Scrolls the view without moving the cursor (cursor stays in the new viewport).</summary>
    public void ScrollView(FilePanelState state, int delta, int visibleRows)
    {
        if (state.Items.Count == 0) return;
        state.ScrollOffset = Math.Clamp(
            state.ScrollOffset + delta,
            0,
            Math.Max(0, state.Items.Count - visibleRows));
        // Keep cursor visible in the new viewport
        state.CursorIndex = Math.Clamp(
            state.CursorIndex,
            state.ScrollOffset,
            Math.Max(state.ScrollOffset, state.ScrollOffset + visibleRows - 1));
        state.CursorIndex = Math.Clamp(state.CursorIndex, 0, state.Items.Count - 1);
    }

    public void MoveToFirst(FilePanelState state)
    {
        state.CursorIndex = 0;
        state.ScrollOffset = 0;
    }

    public void MoveToLast(FilePanelState state, int visibleRows)
    {
        state.CursorIndex = Math.Max(0, state.Items.Count - 1);
        EnsureVisible(state, visibleRows);
    }

    public void MoveCursorByColumn(
        FilePanelState state,
        int direction,
        int rowsPerColumn,
        int columnCount,
        int visibleRows)
    {
        if (state.Items.Count == 0 || direction == 0) return;

        if (rowsPerColumn <= 0 || columnCount <= 1)
        {
            if (direction < 0) MoveToFirst(state);
            else MoveToLast(state, visibleRows);
            return;
        }

        NormalizeCursor(state, visibleRows);

        int delta = Math.Sign(direction) * rowsPerColumn;
        int targetIndex = Math.Clamp(state.CursorIndex + delta, 0, state.Items.Count - 1);

        if (targetIndex < state.ScrollOffset || targetIndex >= state.ScrollOffset + visibleRows)
        {
            // Slide by a whole column rather than just enough to expose the target.
            state.ScrollOffset = Math.Clamp(
                state.ScrollOffset + delta,
                0,
                Math.Max(0, state.Items.Count - visibleRows));
        }

        state.CursorIndex = targetIndex;
        EnsureVisible(state, visibleRows);
    }

    public void RefreshDirectory(
        FilePanelState state,
        int visibleRows,
        AppSettings.PanelOptionsSettings? options = null)
    {
        options ??= new AppSettings.PanelOptionsSettings();
        var view = _viewBuilder.Build(new PanelViewRequest
        {
            DirectoryPath = state.SourcePath,
            Location = state.CurrentLocation,
            Options = options,
            SortMode = state.SortMode,
            SortDescending = state.SortDescending,
            SelectedLocations = state.SelectedLocations,
        });
        ApplyRefreshedView(state, view, visibleRows);
    }

    internal void ApplyRefreshedView(FilePanelState state, PanelView view, int visibleRows)
    {
        int previousCursorIndex = state.CursorIndex;
        PanelLocation? previousLocation = CurrentItem(state)?.Location;
        state.ContentRevision++;
        state.LastSuccessfulLoadLocation = state.CurrentLocation;
        state.Items.Clear();
        state.Items.AddRange(view.Items);
        state.Summary = view.Summary;
        state.AutoRefreshState = view.AutoRefreshState;
        state.ProviderCapabilities = view.ProviderCapabilities;
        state.LoadError = null;

        RetainVisibleSelection(state);
        RefreshSelectedSummary(state);

        RestoreCursorAfterItemsChanged(
            state,
            visibleRows,
            previousCursorIndex,
            previousLocation);
    }

    public bool TryRefreshDirectory(
        FilePanelState state,
        int visibleRows,
        AppSettings.PanelOptionsSettings? options = null)
    {
        try
        {
            RefreshDirectory(state, visibleRows, options);
            return true;
        }
        catch (Exception ex) when (IsPanelLoadException(ex))
        {
            ApplyLoadError(state, state.CurrentLocation, ex);
            return false;
        }
    }

    public PanelLocation? GetParentLocation(PanelLocation location)
    {
        if (_sources is not null && _sources.TryGetSource(location.SourceId, out var source))
        {
            string? parent = source.GetParentPath(location.SourcePath);
            return parent is null ? null : new PanelLocation(location.SourceId, parent);
        }

        if (location.SourceId != PanelSourceId.Local)
            return null;
        string? localParent = _pathSemantics.GetParentPath(location.SourcePath);
        return localParent is null ? null : PanelLocation.Local(localParent);
    }

    public bool SetCursorByLocation(FilePanelState state, PanelLocation location, int visibleRows)
    {
        int index = state.Items.FindIndex(item => !item.IsParentDirectory &&
            state.SelectedLocations.Comparer.Equals(item.Location, location));
        if (index < 0) return false;
        SetCursorTo(state, index, visibleRows);
        return true;
    }

    public void SetCursorByName(FilePanelState state, string name, int visibleRows)
    {
        int idx = state.Items.FindIndex(
            i => (_sources is not null && _sources.TryGetSource(i.SourceId, out var source)
                ? source.PathComparer : i.SourceId == PanelSourceId.Local ? LocalFileSystemPathComparer.Current : StringComparer.Ordinal).Equals(i.Name, name));
        if (idx >= 0) { state.CursorIndex = idx; EnsureVisible(state, visibleRows); }
    }

    public static bool TryFindFirstQuickSearchMatch(
        FilePanelState state,
        string searchText,
        out int itemIndex)
    {
        itemIndex = -1;
        if (string.IsNullOrEmpty(searchText))
            return false;

        for (int i = 0; i < state.Items.Count; i++)
        {
            var item = state.Items[i];
            if (item.IsParentDirectory)
                continue;

            if (item.Name.StartsWith(searchText, StringComparison.OrdinalIgnoreCase))
            {
                itemIndex = i;
                return true;
            }
        }

        return false;
    }

    public FilePanelItem? CurrentItem(FilePanelState state) =>
        state.CursorIndex >= 0 && state.CursorIndex < state.Items.Count
            ? state.Items[state.CursorIndex]
            : null;

    /// <summary>Adds selectable items in an inclusive range without moving the cursor.</summary>
    public void SelectRange(
        FilePanelState state,
        int anchorIndex,
        int targetIndex,
        AppSettings.PanelOptionsSettings? options = null)
    {
        if (anchorIndex < 0 || anchorIndex >= state.Items.Count ||
            targetIndex < 0 || targetIndex >= state.Items.Count)
            return;

        options ??= new AppSettings.PanelOptionsSettings();
        bool changed = false;
        int first = Math.Min(anchorIndex, targetIndex);
        int last = Math.Max(anchorIndex, targetIndex);

        for (int i = first; i <= last; i++)
        {
            FilePanelItem item = state.Items[i];
            if (!CanSelect(item, options))
                continue;

            changed |= state.SelectedLocations.Add(item.Location);
        }

        if (changed)
            RefreshSelectedSummary(state);
    }

    public void ToggleSelection(
        FilePanelState state,
        int visibleRows,
        AppSettings.PanelOptionsSettings? options = null)
    {
        options ??= new AppSettings.PanelOptionsSettings();
        var item = CurrentItem(state);
        if (item is not null && CanSelect(item, options))
        {
            if (!state.SelectedLocations.Remove(item.Location))
                state.SelectedLocations.Add(item.Location);
            RefreshSelectedSummary(state);
        }
        MoveCursor(state, +1, visibleRows);
    }

    public void ToggleCurrentSelection(
        FilePanelState state,
        AppSettings.PanelOptionsSettings? options = null)
    {
        options ??= new AppSettings.PanelOptionsSettings();
        var item = CurrentItem(state);
        if (item is null || !CanSelect(item, options))
            return;

        if (!state.SelectedLocations.Remove(item.Location))
            state.SelectedLocations.Add(item.Location);

        RefreshSelectedSummary(state);
    }

    public void ToggleSelectAll(
        FilePanelState state,
        AppSettings.PanelOptionsSettings? options = null) =>
        ToggleSelectAll(state, options, visibleRows: 0);

    public void ToggleSelectAll(
        FilePanelState state,
        AppSettings.PanelOptionsSettings? options,
        int visibleRows)
    {
        options ??= new AppSettings.PanelOptionsSettings();
        var selectable = state.Items.Where(i => CanSelect(i, options)).ToList();
        bool allSelected = selectable.Count > 0 &&
                           selectable.All(i => state.SelectedLocations.Contains(i.Location));

        state.SelectedLocations.Clear();
        if (!allSelected)
            foreach (var item in selectable)
            {
                state.SelectedLocations.Add(item.Location);
            }

        RefreshSelectedSummary(state);
        MoveParentCursorAfterBulkSelection(state, visibleRows);
    }

    public void InvertSelection(
        FilePanelState state,
        AppSettings.PanelOptionsSettings? options = null) =>
        InvertSelection(state, options, visibleRows: 0);

    public void InvertSelection(
        FilePanelState state,
        AppSettings.PanelOptionsSettings? options,
        int visibleRows)
    {
        options ??= new AppSettings.PanelOptionsSettings();
        foreach (var item in state.Items.Where(i => CanSelect(i, options)))
        {
            if (!state.SelectedLocations.Remove(item.Location))
                state.SelectedLocations.Add(item.Location);
        }

        RefreshSelectedSummary(state);
        MoveParentCursorAfterBulkSelection(state, visibleRows);
    }

    private void MoveParentCursorAfterBulkSelection(FilePanelState state, int visibleRows)
    {
        if (state.SelectedLocations.Count == 0 || CurrentItem(state)?.IsParentDirectory != true)
            return;

        // A bulk selection must not visually highlight the parent navigation row.
        // Leave an ordinary, full-width cursor on the first real row instead.
        int firstItemIndex = state.Items.FindIndex(item => !item.IsParentDirectory);
        if (firstItemIndex >= 0)
            SetCursorTo(state, firstItemIndex, visibleRows);
    }

    public void SetSortMode(
        FilePanelState state,
        SortMode mode,
        int visibleRows,
        AppSettings.PanelOptionsSettings? options = null)
    {
        if (state.SortMode == mode)
            state.SortDescending = !state.SortDescending;
        else
        {
            state.SortMode = mode;
            state.SortDescending = false;
        }

        int previousCursorIndex = state.CursorIndex;
        var previousItem = CurrentItem(state);
        PanelLocation? previousLocation = previousItem?.Location;

        options ??= new AppSettings.PanelOptionsSettings();
        var view = _viewBuilder.Build(new PanelViewRequest
        {
            DirectoryPath = state.SourcePath,
            Location = state.CurrentLocation,
            Options = options,
            SortMode = state.SortMode,
            SortDescending = state.SortDescending,
            SelectedLocations = state.SelectedLocations,
        });
        state.ContentRevision++;
        state.Items.Clear();
        state.Items.AddRange(view.Items);
        state.Summary = view.Summary;
        state.ProviderCapabilities = view.ProviderCapabilities;
        state.LoadError = null;
        RetainVisibleSelection(state);
        RefreshSelectedSummary(state);

        RestoreCursorAfterItemsChanged(
            state,
            visibleRows,
            previousCursorIndex,
            previousLocation);
    }

    public void SortVirtualContent(
        FilePanelState state,
        int visibleRows,
        AppSettings.PanelOptionsSettings? options = null)
    {
        int previousCursorIndex = state.CursorIndex;
        var previousItem = CurrentItem(state);
        options ??= new AppSettings.PanelOptionsSettings();
        var sortedItems = _sortService.Sort(
            state.Items,
            state.SortMode,
            state.SortDescending,
            new PanelSortOptions
            {
                SortFoldersByExtension = options.SortFoldersByExtension,
                KeepParentDirectoryFirst = false,
                DirectoriesFirst = true,
            });

        state.Items.Clear();
        state.Items.AddRange(sortedItems);
        RestoreCursorAfterItemsChanged(
            state,
            visibleRows,
            previousCursorIndex,
            previousItem?.Location);
    }

    public static bool CanSelect(FilePanelItem item, AppSettings.PanelOptionsSettings options)
    {
        if (item.IsParentDirectory) return false;
        if (item.IsDirectory && !options.SelectFolders) return false;
        return true;
    }

    private static void EnsureVisible(FilePanelState state, int visibleRows)
    {
        if (visibleRows <= 0) return;
        if (state.CursorIndex < state.ScrollOffset)
            state.ScrollOffset = state.CursorIndex;
        else if (state.CursorIndex >= state.ScrollOffset + visibleRows)
            state.ScrollOffset = state.CursorIndex - visibleRows + 1;
        state.ScrollOffset = Math.Max(0, state.ScrollOffset);
    }

    private void RestoreCursorAfterItemsChanged(
        FilePanelState state,
        int visibleRows,
        int previousCursorIndex,
        PanelLocation? previousLocation)
    {
        int index = -1;

        if (previousLocation is not null)
        {
            index = state.Items.FindIndex(
                i => state.SelectedLocations.Comparer.Equals(i.Location, previousLocation.Value));
        }

        state.CursorIndex = index >= 0
            ? index
            : previousCursorIndex;

        NormalizeCursor(state, visibleRows);
    }

    private static void RefreshSelectedSummary(FilePanelState state)
    {
        int selectedCount = 0;
        long selectedFileSize = 0;

        foreach (var item in state.Items)
        {
            if (item.IsParentDirectory)
                continue;
            if (!state.SelectedLocations.Contains(item.Location))
                continue;

            selectedCount++;
            if (!item.IsDirectory)
                selectedFileSize += item.Size ?? 0;
        }

        var summary = state.Summary;
        if (summary is null)
        {
            long totalFileSize = 0;
            int fileCount = 0;
            int directoryCount = 0;

            foreach (var item in state.Items)
            {
                if (item.IsParentDirectory)
                    continue;
                if (item.IsDirectory)
                    directoryCount++;
                else
                {
                    fileCount++;
                    totalFileSize += item.Size ?? 0;
                }
            }

            state.Summary = new PanelSummary
            {
                VisibleItemCount = fileCount + directoryCount,
                FileCount = fileCount,
                DirectoryCount = directoryCount,
                TotalFileSize = totalFileSize,
                SelectedCount = selectedCount,
                SelectedFileSize = selectedFileSize,
            };
            return;
        }

        state.Summary = new PanelSummary
        {
            VisibleItemCount = summary.VisibleItemCount,
            FileCount = summary.FileCount,
            DirectoryCount = summary.DirectoryCount,
            TotalFileSize = summary.TotalFileSize,
            SelectedCount = selectedCount,
            SelectedFileSize = selectedFileSize,
            VolumeSpace = summary.VolumeSpace,
            VolumeSpaceUnavailable = summary.VolumeSpaceUnavailable,
        };
    }

    private PanelLocation NormalizeLocation(PanelLocation location) =>
        location.SourceId == PanelSourceId.Local
            ? PanelLocation.Local(_localPathNormalizer.Normalize(location.SourcePath))
            : location;

    internal bool TryNormalizeLocation(
        PanelLocation location,
        out PanelLocation normalizedLocation)
    {
        if (location.SourceId != PanelSourceId.Local)
        {
            normalizedLocation = location;
            return true;
        }

        if (!_localPathNormalizer.TryNormalize(
            location.SourcePath,
            basePath: null,
            out string normalizedPath))
        {
            normalizedLocation = default;
            return false;
        }

        normalizedLocation = PanelLocation.Local(normalizedPath);
        return true;
    }

    internal static void ApplyLoadError(
        FilePanelState state,
        PanelLocation location,
        Exception exception)
    {
        state.ContentRevision++;
        bool sameSource = state.ContentKind == PanelContentKind.Source && state.SourceId == location.SourceId;
        state.CurrentLocation = location;
        state.Items.Clear();
        state.SelectedLocations.Clear();
        state.Summary = new PanelSummary();
        state.AutoRefreshState = null;
        state.ProviderCapabilities = PanelProviderCapabilities.Refresh;
        state.ContentKind = PanelContentKind.Source;
        state.LoadError = new PanelLoadError
        {
            Message = string.IsNullOrWhiteSpace(exception.Message)
                ? "Cannot read panel source."
                : exception.Message,
            RetryLocation = location,
        };
        if (!sameSource)
        {
            state.DisplayTitle = null;
            state.DisplayTitleBasePath = null;
            state.ShowCurrentItemFullPath = false;
        }
        state.SearchRequest = null;
        state.SearchWasCancelled = false;
        state.CursorIndex = 0;
        state.ScrollOffset = 0;
    }

    private static bool IsPanelLoadException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException;

    private void ResetSelection(FilePanelState state)
    {
        var sources = new List<IFilePanelSource>();
        if (_sources is not null)
        {
            foreach (var id in state.Items.Select(item => item.SourceId).Append(state.SourceId).Distinct())
                if (_sources.TryGetSource(id, out var source))
                    sources.Add(source);
        }
        state.SelectedLocations = new HashSet<PanelLocation>(new PanelLocationComparer(sources));
    }

    private static void RetainVisibleSelection(FilePanelState state)
    {
        var visible = state.Items.Where(item => !item.IsParentDirectory)
            .Select(item => item.Location).ToHashSet(state.SelectedLocations.Comparer);
        state.SelectedLocations.IntersectWith(visible);
    }

    private static readonly IReadOnlySet<PanelLocation> s_emptySet = new HashSet<PanelLocation>();
}
