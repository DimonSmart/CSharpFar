using System.Diagnostics.CodeAnalysis;
using CSharpFar.Console;
using CSharpFar.Console.Input;
using CSharpFar.Console.Models;

namespace CSharpFar.Testing;

/// <summary>
/// In-memory console driver for unit tests.
/// Maintains a character/color buffer that can be inspected after rendering.
/// </summary>
public sealed class FakeConsoleDriver : IConsoleDriver, IConsoleFrameWriter, IConsoleOutputModeDriver, ITerminalScreenMode
{
    public readonly record struct WriteRecord(
        int X,
        int Y,
        string Text,
        ConsoleColor Foreground,
        ConsoleColor Background,
        TextAttributes Attributes);

    public readonly record struct CellWriteRecord(int X, int Y, int Width, int Height);

    private SnapshotCell[,] _buffer;
    private ConsoleSize _size;
    private int _bufferHeight;
    private int _scrollbackBufferHeight;
    private int _viewportLeft;
    private int _viewportTop;
    private readonly Queue<ConsoleInputEvent> _inputQueue = new();
    private readonly List<WriteRecord> _writeRecords = [];
    private readonly List<CellWriteRecord> _cellWriteRecords = [];
    private readonly List<string> _operationLog = [];

    public int CursorX { get; private set; }
    public int CursorY { get; private set; }
    public bool CursorVisible { get; private set; } = true;
    public int WriteAtCallCount { get; private set; }
    public int ClearRegionCallCount { get; private set; }
    public int RestoreCallCount { get; private set; }
    public int SetCursorVisibleCallCount { get; private set; }
    public int SetCursorPositionCallCount { get; private set; }
    public int TrySetCursorPositionInViewportCallCount { get; private set; }
    public Action<FakeConsoleDriver>? BeforeTrySetCursorPositionInViewport { get; set; }
    public Action<FakeConsoleDriver>? BeforeFrameWrite { get; set; }
    public int TryScrollViewportToBottomCallCount { get; private set; }
    public bool RenderingOutputMode { get; private set; }
    public bool ConsoleScrollbackEnabled { get; private set; } = true;
    public int SetConsoleScrollbackEnabledCallCount { get; private set; }
    public bool ChildProcessConsoleMode { get; private set; }
    public int EnterChildProcessConsoleModeCallCount { get; private set; }
    public int RestoreApplicationInputModeCallCount { get; private set; }
    public bool IsSupported { get; set; }
    public bool IsApplicationScreenActive { get; private set; }
    public int EnterApplicationScreenCallCount { get; private set; }
    public int LeaveApplicationScreenCallCount { get; private set; }
    public int RestoreTerminalCallCount { get; private set; }
    public Action<FakeConsoleDriver>? BeforeReadInput { get; set; }
    public Action<FakeConsoleDriver>? BeforeTryReadInput { get; set; }
    public Action<FakeConsoleDriver>? BeforeGetViewport { get; set; }
    public Action<FakeConsoleDriver>? BeforeViewportWrite { get; set; }
    public int? ResizeAfterWriteCount { get; set; }
    public Action<FakeConsoleDriver>? ResizeAfterWrite { get; set; }
    public int PendingInputCount => _inputQueue.Count;
    public ConsoleInputEvent? LastDequeuedInput { get; private set; }
    public IReadOnlyList<WriteRecord> WriteRecords => _writeRecords;
    public IReadOnlyList<CellWriteRecord> CellWriteRecords => _cellWriteRecords;
    public IReadOnlyList<string> OperationLog => _operationLog;
    public event Action<WriteRecord>? Wrote;

    public FakeConsoleDriver(int width = 80, int height = 25)
    {
        _size = new ConsoleSize(width, height);
        _bufferHeight = height;
        _scrollbackBufferHeight = height;
        _buffer = CreateBuffer(width, height);
    }

    private static SnapshotCell[,] CreateBuffer(int width, int height)
    {
        var buf = new SnapshotCell[height, width];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                buf[y, x] = new SnapshotCell { Character = ' ', Foreground = ConsoleColor.Gray, Background = ConsoleColor.Black };
        return buf;
    }

    public ConsoleViewport GetViewport()
    {
        BeforeGetViewport?.Invoke(this);
        return new(_viewportLeft, _viewportTop, _size.Width, _size.Height);
    }

    public ConsoleSize GetSize() => _size;

    public bool TryScrollViewportToBottom()
    {
        TryScrollViewportToBottomCallCount++;
        _operationLog.Add("TryScrollViewportToBottom");
        int targetTop = Math.Max(0, _bufferHeight - _size.Height);
        if (_viewportTop == targetTop)
            return false;

        _viewportTop = targetTop;
        return true;
    }

    public bool TryIsViewportAtBottom(out bool isAtBottom)
    {
        isAtBottom = _size.Height > 0 &&
            _bufferHeight > 0 &&
            _viewportTop + _size.Height >= _bufferHeight;
        return true;
    }

    public void SetViewportOrigin(int left, int top)
    {
        _viewportLeft = left;
        _viewportTop = top;
    }

    public void SetBufferHeight(int height)
    {
        if (height < _size.Height)
            throw new ArgumentOutOfRangeException(nameof(height), "Buffer height cannot be smaller than the viewport height.");

        _bufferHeight = height;
        _scrollbackBufferHeight = Math.Max(_scrollbackBufferHeight, height);
    }

    public void SetSize(int width, int height)
    {
        var oldBuffer = _buffer;
        int oldWidth = _size.Width;
        int oldHeight = _size.Height;

        _size = new ConsoleSize(width, height);
        _bufferHeight = Math.Max(_bufferHeight, height);
        _buffer = CreateBuffer(width, height);

        int copyWidth = Math.Min(oldWidth, width);
        int copyHeight = Math.Min(oldHeight, height);
        for (int y = 0; y < copyHeight; y++)
            for (int x = 0; x < copyWidth; x++)
                _buffer[y, x] = oldBuffer[y, x];
    }

    public void EnqueueKey(ConsoleKeyInfo key) =>
        _inputQueue.Enqueue(new KeyConsoleInputEvent(key));

    public void EnqueueInput(ConsoleInputEvent inputEvent) =>
        _inputQueue.Enqueue(inputEvent);

    // Scripted input normally belongs to the editor after its local I/O dialog.
    // Tests that intentionally interact with that dialog can disable this barrier.
    public bool DeferScriptedEditorInput { get; set; } = true;
    public bool FailOnEmptyScript { get; set; }

    private bool IsEditorIoActive => DeferScriptedEditorInput &&
        System.Diagnostics.Activity.Current?.OperationName == "CSharpFar.Editor.LocalIO";

    public ConsoleInputEvent ReadInput(bool intercept, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsEditorIoActive)
            InvokeBeforeReadInput();
        if (!IsEditorIoActive && _inputQueue.TryDequeue(out var inputEvent))
        {
            LastDequeuedInput = inputEvent;
            return inputEvent;
        }

        if (FailOnEmptyScript && !IsEditorIoActive)
            throw new InvalidOperationException("Scripted input exhausted. Screen:\n" + string.Join(Environment.NewLine, Enumerable.Range(0, _size.Height).Select(GetRow)));
        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.WaitHandle.WaitOne();
            cancellationToken.ThrowIfCancellationRequested();
        }

        throw new InvalidOperationException("No input events queued in FakeConsoleDriver.");
    }

    public bool TryReadInput(bool intercept, [NotNullWhen(true)] out ConsoleInputEvent? inputEvent)
    {
        if (IsEditorIoActive)
        {
            inputEvent = null;
            return false;
        }
        InvokeBeforeTryReadInput();
        bool dequeued = _inputQueue.TryDequeue(out inputEvent);
        if (dequeued)
            LastDequeuedInput = inputEvent;

        return dequeued;
    }

    public ConsoleKeyInfo ReadKey(bool intercept)
    {
        if (!_inputQueue.TryDequeue(out var inputEvent))
            throw new InvalidOperationException("No input events queued in FakeConsoleDriver.");

        LastDequeuedInput = inputEvent;
        return inputEvent is KeyConsoleInputEvent keyEvent
            ? keyEvent.Key
            : throw new InvalidOperationException("Next queued input event is not a key.");
    }

    public void WriteAt(
        int x,
        int y,
        ReadOnlySpan<char> text,
        ConsoleColor? foreground = null,
        ConsoleColor? background = null,
        TextAttributes attributes = TextAttributes.None)
    {
        if (text.IsEmpty || x < 0 || y < 0 || y >= _size.Height)
            return;

        var fg = foreground ?? ConsoleColor.Gray;
        var bg = background ?? ConsoleColor.Black;
        WriteAtCallCount++;
        _operationLog.Add("WriteAt");
        var record = new WriteRecord(x, y, text.ToString(), fg, bg, attributes);
        _writeRecords.Add(record);
        Wrote?.Invoke(record);

        for (int i = 0; i < text.Length; i++)
        {
            int col = x + i;
            if (col >= _size.Width) break;
            _buffer[y, col] = new SnapshotCell { Character = text[i], Foreground = fg, Background = bg, Attributes = attributes };
        }
    }

    public bool TryWriteAtViewport(
        ConsoleViewport viewport,
        int x,
        int y,
        ReadOnlySpan<char> text,
        ConsoleColor? foreground = null,
        ConsoleColor? background = null,
        TextAttributes attributes = TextAttributes.None)
    {
        if (viewport != GetViewport())
            return false;

        BeforeViewportWrite?.Invoke(this);
        if (viewport != GetViewport())
            return false;

        WriteAt(x, y, text, foreground, background, attributes);
        if (ResizeAfterWriteCount is int count && WriteAtCallCount >= count)
        {
            ResizeAfterWriteCount = null;
            ResizeAfterWrite?.Invoke(this);
        }
        return true;
    }

    public bool TryWriteCellsAtViewport(
        ConsoleViewport viewport,
        int x,
        int y,
        int width,
        int height,
        ReadOnlySpan<ConsoleOutputCell> cells)
    {
        if (viewport != GetViewport() || width <= 0 || height <= 0 ||
            x < 0 || y < 0 || x + width > viewport.Width || y + height > viewport.Height ||
            cells.Length < width * height)
        {
            return false;
        }

        BeforeFrameWrite?.Invoke(this);
        if (viewport != GetViewport())
            return false;

        WriteAtCallCount++;
        _operationLog.Add("WriteCells");
        _cellWriteRecords.Add(new CellWriteRecord(x, y, width, height));
        for (int row = 0; row < height; row++)
        {
            for (int column = 0; column < width; column++)
            {
                var cell = cells[row * width + column];
                _buffer[y + row, x + column] = new SnapshotCell
                {
                    Character = cell.Character,
                    Foreground = cell.Foreground,
                    Background = cell.Background,
                    Attributes = cell.Attributes,
                };
            }
        }

        return true;
    }

    public ConsoleFrameWriteCapabilities Capabilities { get; set; }

    public bool TryWriteDirtyCellsAtViewport(
        ConsoleViewport viewport,
        ReadOnlySpan<ConsoleOutputRun> runs,
        ReadOnlySpan<ConsoleOutputCell> cells)
    {
        if (viewport != GetViewport())
            return false;

        BeforeFrameWrite?.Invoke(this);
        if (viewport != GetViewport())
            return false;

        WriteAtCallCount++;
        _operationLog.Add("WriteDirtyCells");
        foreach (var run in runs)
        {
            if (run.X < 0 || run.Y < 0 || run.X + run.Length > viewport.Width || run.Y >= viewport.Height ||
                run.Offset < 0 || run.Length < 0 || run.Offset + run.Length > cells.Length)
            {
                return false;
            }

            for (int i = 0; i < run.Length; i++)
            {
                var cell = cells[run.Offset + i];
                _buffer[run.Y, run.X + i] = new SnapshotCell
                {
                    Character = cell.Character,
                    Foreground = cell.Foreground,
                    Background = cell.Background,
                    Attributes = cell.Attributes,
                };
            }
        }

        return true;
    }

    public void ClearRegion(Rect region)
    {
        ClearRegionCallCount++;
        for (int y = Math.Max(0, region.Y); y < Math.Min(_size.Height, region.Bottom); y++)
            for (int x = Math.Max(0, region.X); x < Math.Min(_size.Width, region.Right); x++)
                _buffer[y, x] = new SnapshotCell { Character = ' ', Foreground = ConsoleColor.Gray, Background = ConsoleColor.Black };
    }

    public void SetCursorPosition(int x, int y)
    {
        SetCursorPositionCallCount++;
        CursorX = x;
        CursorY = y;
    }
    public bool TrySetCursorPositionInViewport(ConsoleViewport viewport, int x, int y)
    {
        TrySetCursorPositionInViewportCallCount++;
        if (viewport != GetViewport())
            return false;

        BeforeTrySetCursorPositionInViewport?.Invoke(this);
        if (viewport != GetViewport())
            return false;

        if (x < 0 || y < 0 || x >= viewport.Width || y >= viewport.Height)
            return false;

        CursorX = viewport.Left + x;
        CursorY = viewport.Top + y;
        return true;
    }
    public void SetCursorVisible(bool visible) { CursorVisible = visible; SetCursorVisibleCallCount++; }
    public void SetRenderingOutputMode(bool enabled) { RenderingOutputMode = enabled; }
    public void SetConsoleScrollbackEnabled(bool enabled)
    {
        SetConsoleScrollbackEnabledCallCount++;
        if (enabled)
        {
            ConsoleScrollbackEnabled = true;
            _bufferHeight = Math.Max(_bufferHeight, _scrollbackBufferHeight);
            TryScrollViewportToBottom();
            return;
        }

        ConsoleScrollbackEnabled = false;
        _viewportLeft = 0;
        _viewportTop = 0;
        _bufferHeight = _size.Height;
    }

    public void EnterApplicationScreen()
    {
        if (!IsSupported || IsApplicationScreenActive)
            return;

        IsApplicationScreenActive = true;
        EnterApplicationScreenCallCount++;
        _operationLog.Add("EnterApplicationScreen");
    }

    public void LeaveApplicationScreen()
    {
        if (!IsSupported || !IsApplicationScreenActive)
            return;

        IsApplicationScreenActive = false;
        LeaveApplicationScreenCallCount++;
        _operationLog.Add("LeaveApplicationScreen");
    }

    public void EnsureApplicationScreen() => EnterApplicationScreen();

    public void EnsureMainScreen() => LeaveApplicationScreen();

    public void RestoreTerminal()
    {
        if (!IsSupported)
            return;

        IsApplicationScreenActive = false;
        RestoreTerminalCallCount++;
    }
    public void RestoreApplicationInputMode()
    {
        RestoreApplicationInputModeCallCount++;
        ChildProcessConsoleMode = false;
    }

    public IDisposable EnterChildProcessConsoleMode()
    {
        EnterChildProcessConsoleModeCallCount++;
        ChildProcessConsoleMode = true;
        return new ChildProcessConsoleModeScope(this);
    }

    public bool SupportsPhysicalScreenCapture { get; set; } = true;

    public ScreenSnapshot Capture(Rect region)
    {
        _operationLog.Add("Capture");
        var cells = new SnapshotCell[region.Height, region.Width];
        for (int row = 0; row < region.Height; row++)
            for (int col = 0; col < region.Width; col++)
            {
                int ry = region.Y + row;
                int rx = region.X + col;
                if (ry >= 0 && ry < _size.Height && rx >= 0 && rx < _size.Width)
                    cells[row, col] = _buffer[ry, rx];
            }
        return new ScreenSnapshot(GetViewport(), region, cells);
    }

    public void Restore(ScreenSnapshot snapshot)
    {
        RestoreCallCount++;
        for (int row = 0; row < snapshot.Region.Height; row++)
            for (int col = 0; col < snapshot.Region.Width; col++)
            {
                int dy = snapshot.Region.Y + row;
                int dx = snapshot.Region.X + col;
                if (dy >= 0 && dy < _size.Height && dx >= 0 && dx < _size.Width)
                    _buffer[dy, dx] = snapshot.Cells[row, col];
            }
    }

    // --- Inspection helpers ---

    public SnapshotCell GetCell(int x, int y) => _buffer[y, x];

    public string GetRow(int y) =>
        new(Enumerable.Range(0, _size.Width).Select(x => _buffer[y, x].Character).ToArray());

    public string GetRegionText(Rect region)
    {
        var sb = new System.Text.StringBuilder();
        for (int row = region.Y; row < region.Bottom; row++)
        {
            for (int col = region.X; col < region.Right; col++)
                sb.Append(_buffer[row, col].Character);
            if (row < region.Bottom - 1)
                sb.AppendLine();
        }
        return sb.ToString();
    }

    public void ClearRecordedOperations()
    {
        WriteAtCallCount = 0;
        ClearRegionCallCount = 0;
        RestoreCallCount = 0;
        SetCursorVisibleCallCount = 0;
        SetCursorPositionCallCount = 0;
        TrySetCursorPositionInViewportCallCount = 0;
        TryScrollViewportToBottomCallCount = 0;
        SetConsoleScrollbackEnabledCallCount = 0;
        _writeRecords.Clear();
        _cellWriteRecords.Clear();
        _operationLog.Clear();
    }

    private void InvokeBeforeReadInput()
    {
        var callback = BeforeReadInput;
        if (callback is null)
            return;

        BeforeReadInput = null;
        callback(this);
    }

    private void InvokeBeforeTryReadInput()
    {
        var callback = BeforeTryReadInput;
        if (callback is null)
            return;

        BeforeTryReadInput = null;
        callback(this);
    }

    private sealed class ChildProcessConsoleModeScope : IDisposable
    {
        private readonly FakeConsoleDriver _owner;
        private bool _disposed;

        public ChildProcessConsoleModeScope(FakeConsoleDriver owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _owner.RestoreApplicationInputMode();
            _disposed = true;
        }
    }
}

