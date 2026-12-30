namespace CSharpFar.App.Viewer;

internal sealed partial class LargeFileViewer
{
    private void StartSearch(
        string filePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        ViewerSearchRequest request,
        bool searchBackward,
        int width)
    {
        if (!state.IsContentReady)
        {
            _pendingInitialSearch = new PendingInitialSearch(request, searchBackward, width);
            return;
        }

        _pendingNavigation.Clear();
        _navigationRequestVersion++;
        InvalidatePreparedRender();
        long stateVersion = _async.InvalidateState();

        LargeFileViewerState fastSnapshot = state.CreateWorkingCopy();
        using (fastSnapshot.BlockCache.EnterCacheOnly())
        {
            Task<ViewerSearchOutcome> fast = FindSearchOutcomeAsync(
                filePath,
                reader,
                fastSnapshot,
                request,
                searchBackward,
                width,
                CancellationToken.None);
            if (fast.IsCompletedSuccessfully)
            {
                ApplySearchOutcome(state, request, width, fast.Result);
                return;
            }

            _ = fast.Exception;
        }

        LargeFileViewerState snapshot = state.CreateWorkingCopy();
        _async.StartLatest(
            "search",
            stateVersion,
            async cancellationToken =>
            {
                await Task.Yield();
                return await FindSearchOutcomeAsync(
                        filePath,
                        reader,
                        snapshot,
                        request,
                        searchBackward,
                        width,
                        cancellationToken)
                    .ConfigureAwait(false);
            },
            outcome => ApplySearchOutcome(state, request, width, outcome),
            ex =>
            {
                if (ex is ArgumentException)
                    _dialogs.Message("Find", ex.Message);
                else
                    _dialogs.Message("Viewer", ex.Message);
            });
    }

    private void ApplySearchOutcome(
        LargeFileViewerState state,
        ViewerSearchRequest request,
        int width,
        ViewerSearchOutcome outcome)
    {
        if (outcome.Match is null)
        {
            _dialogs.Message("Find", "Text not found.");
            return;
        }

        ViewerSearchMatch match = outcome.Match;
        state.LastSearch = request;
        state.SearchMatch = match;
        state.TopByteOffset = match.TopByteOffset;
        state.TopWrappedSegmentIndex = 0;
        if (state.LiveMode == ViewerLiveMode.Tail)
            state.LiveMode = ViewerLiveMode.Watch;

        if (match.IsHex)
        {
            state.ViewMode = LargeFileViewMode.Hex;
        }
        else if (!state.WrapLines && outcome.MatchCell is { } matchCell)
        {
            int rightEdge = state.HorizontalOffset + Math.Max(1, width);
            if (matchCell < state.HorizontalOffset || matchCell >= rightEdge)
                state.HorizontalOffset = Math.Max(0, matchCell - 4);
        }

        InvalidatePreparedRender();
    }

    private async Task<ViewerSearchOutcome> FindSearchOutcomeAsync(
        string filePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        ViewerSearchRequest request,
        bool searchBackward,
        int width,
        CancellationToken cancellationToken)
    {
        ViewerSearchMatch? match = await ViewerSearchEngine
            .FindAsync(reader, state, request, searchBackward, cancellationToken)
            .ConfigureAwait(false);
        if (match is null || match.IsHex || state.WrapLines)
            return new ViewerSearchOutcome(match, null);

        int captureCharacters = Math.Min(
            1_000_000,
            match.CharacterIndex + match.CharacterLength + 32);
        ScannedLines scanned = await state.LineScanner
            .ReadLinesAsync(
                match.LineStartOffset,
                1,
                Math.Max(256, captureCharacters * 4),
                cancellationToken)
            .ConfigureAwait(false);
        if (scanned.Lines.Count == 0)
            return new ViewerSearchOutcome(match, match.CharacterIndex);

        var presentation = new ViewerPresentationSession();
        IReadOnlyList<PresentedLine> presented = await presentation
            .PresentAsync(
                state.PresentationMode,
                filePath,
                state.LineScanner,
                scanned.Lines,
                width,
                cancellationToken)
            .ConfigureAwait(false);

        PresentedLine line = ViewerTextLayout.ResolvePresentationForSearch(presented[0], match);
        int matchCell = match.CharacterIndex;
        if (line.TryMapSourceRange(
                match.CharacterIndex,
                match.CharacterLength,
                out int presentedMatchStart,
                out _))
        {
            matchCell = new ViewerTextLayout(line.Text)
                .CellOffsetFromSourceIndex(presentedMatchStart);
        }

        return new ViewerSearchOutcome(match, matchCell);
    }

    private sealed record ViewerSearchOutcome(
        ViewerSearchMatch? Match,
        int? MatchCell);
}
