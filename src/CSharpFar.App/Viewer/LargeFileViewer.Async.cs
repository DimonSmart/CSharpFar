namespace CSharpFar.App.Viewer;

internal sealed partial class LargeFileViewer
{
    private ViewerRenderKey? _requestedRenderKey;
    private ViewerPreparedContent? _preparedRenderContent;
    private ViewerRenderKey? _failedRenderKey;
    private string? _renderFailureMessage;

    private ViewerPreparedContent? GetOrRequestRenderContent(
        string sourcePath,
        IFileByteReader reader,
        LargeFileViewerState state,
        int contentHeight,
        int width)
    {
        long length = reader.Length;
        var key = new ViewerRenderKey(
            sourcePath,
            state.LineScanner,
            state.BlockCache,
            state.TopByteOffset,
            state.TopWrappedSegmentIndex,
            state.HorizontalOffset,
            state.ViewMode,
            state.WrapLines,
            state.WordWrap,
            state.PresentationMode,
            state.SearchMatch,
            Math.Max(0, contentHeight),
            Math.Max(0, width),
            length);

        if (_preparedRenderContent is { } prepared && prepared.Key == key)
            return prepared;

        if (_failedRenderKey == key)
            return null;

        if (_requestedRenderKey == key)
            return null;

        _requestedRenderKey = key;
        _preparedRenderContent = null;

        using (key.Cache.EnterCacheOnly())
        {
            Task<ViewerPreparedContent> fast = ViewerContentPreparer.PrepareAsync(key, CancellationToken.None);
            if (fast.IsCompletedSuccessfully)
            {
                _failedRenderKey = null;
                _renderFailureMessage = null;
                _preparedRenderContent = fast.Result;
                return _preparedRenderContent;
            }

            _ = fast.Exception;
        }

        long version = _async.StateVersion;
        _async.StartLatest(
            "render",
            version,
            async cancellationToken =>
            {
                await Task.Yield();
                return await ViewerContentPreparer.PrepareAsync(key, cancellationToken).ConfigureAwait(false);
            },
            prepared =>
            {
                if (prepared.Key != _requestedRenderKey)
                    return;

                _failedRenderKey = null;
                _renderFailureMessage = null;
                _preparedRenderContent = prepared;
            },
            ex =>
            {
                if (_requestedRenderKey != key)
                    return;

                _requestedRenderKey = null;
                _failedRenderKey = key;
                _renderFailureMessage = $" Read error: {ex.Message}";
            });

        return null;
    }

    private string RenderPlaceholder => _renderFailureMessage ?? " Loading...";

    private void InvalidatePreparedRender()
    {
        _requestedRenderKey = null;
        _preparedRenderContent = null;
        _failedRenderKey = null;
        _renderFailureMessage = null;
    }

}
