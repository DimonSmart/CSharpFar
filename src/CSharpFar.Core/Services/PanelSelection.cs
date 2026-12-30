using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;

namespace CSharpFar.Core.Services;

internal static class PanelSelection
{
    internal static bool CanSelect(FilePanelItem item, AppSettings.PanelOptionsSettings options) =>
        !item.IsParentDirectory && (!item.IsDirectory || options.SelectFolders);

    internal static void SelectRange(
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
            RefreshSummary(state);
    }

    internal static void Toggle(FilePanelState state, FilePanelItem? item, AppSettings.PanelOptionsSettings options)
    {
        if (item is null || !CanSelect(item, options))
            return;

        ToggleLocation(state, item.Location);
        RefreshSummary(state);
    }

    internal static void ToggleAll(FilePanelState state, AppSettings.PanelOptionsSettings options)
    {
        var selectable = state.Items.Where(i => CanSelect(i, options)).ToList();
        bool allSelected = selectable.Count > 0 &&
                           selectable.All(i => state.SelectedLocations.Contains(i.Location));

        state.SelectedLocations.Clear();
        if (!allSelected)
            foreach (var item in selectable)
                state.SelectedLocations.Add(item.Location);

        RefreshSummary(state);
    }

    internal static void Invert(FilePanelState state, AppSettings.PanelOptionsSettings options)
    {
        foreach (var item in state.Items.Where(i => CanSelect(i, options)))
            ToggleLocation(state, item.Location);

        RefreshSummary(state);
    }

    private static void ToggleLocation(FilePanelState state, PanelLocation location)
    {
        if (!state.SelectedLocations.Remove(location))
            state.SelectedLocations.Add(location);
    }

    internal static void RefreshSummary(FilePanelState state) =>
        state.Summary = CalculateSummary(state.Items, state.SelectedLocations, previous: state.Summary);

    // Reuse directory totals and volume information on selection-only updates.
    // The builder uses the same calculation with no previous summary.
    internal static PanelSummary CalculateSummary(
        IReadOnlyList<FilePanelItem> items,
        IReadOnlySet<PanelLocation> selectedLocations,
        CancellationToken cancellationToken = default,
        VolumeSpaceInfo? volumeSpace = null,
        bool volumeSpaceUnavailable = false,
        PanelSummary? previous = null)
    {
        int fileCount = 0, directoryCount = 0, selectedCount = 0;
        long totalFileSize = 0, selectedFileSize = 0;

        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.IsParentDirectory)
                continue;

            if (previous is null)
            {
                if (item.IsDirectory)
                    directoryCount++;
                else
                {
                    fileCount++;
                    totalFileSize += item.Size ?? 0;
                }
            }

            if (selectedLocations.Contains(item.Location))
            {
                selectedCount++;
                if (!item.IsDirectory)
                    selectedFileSize += item.Size ?? 0;
            }
        }

        return new PanelSummary
        {
            VisibleItemCount = previous?.VisibleItemCount ?? fileCount + directoryCount,
            FileCount = previous?.FileCount ?? fileCount,
            DirectoryCount = previous?.DirectoryCount ?? directoryCount,
            TotalFileSize = previous?.TotalFileSize ?? totalFileSize,
            SelectedCount = selectedCount,
            SelectedFileSize = selectedFileSize,
            VolumeSpace = previous is null ? volumeSpace : previous.VolumeSpace,
            VolumeSpaceUnavailable = previous?.VolumeSpaceUnavailable ?? volumeSpaceUnavailable,
        };
    }

    internal static void Reset(FilePanelState state, IFilePanelSourceRegistry? registry)
    {
        var sources = new List<IFilePanelSource>();
        if (registry is not null)
        {
            foreach (var id in state.Items.Select(item => item.SourceId).Append(state.SourceId).Distinct())
                if (registry.TryGetSource(id, out var source))
                    sources.Add(source);
        }
        state.SelectedLocations = new HashSet<PanelLocation>(new PanelLocationComparer(sources));
    }

    internal static void RetainVisible(FilePanelState state)
    {
        var visible = state.Items.Where(item => !item.IsParentDirectory)
            .Select(item => item.Location).ToHashSet(state.SelectedLocations.Comparer);
        state.SelectedLocations.IntersectWith(visible);
    }
}
