using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using CSharpFar.Console.Input;
using CSharpFar.Console.Models;

namespace CSharpFar.Console.Ansi;

public sealed class AnsiTerminalConsoleDriver : IConsoleDriver, IConsoleFrameWriter, ITerminalScreenMode, IConsoleOutputModeDriver, IConsoleInputDiagnostics, IGuardedTerminalOverlay, IDisposable
{
    private const string ClearScreen = "\x1b[2J";
    private const string CursorHome = "\x1b[H";
    private const string HideCursor = "\x1b[?25l";
    private const string ShowCursor = "\x1b[?25h";
    private const string EnterAltScreen = "\x1b[?1049h";
    private const string LeaveAltScreen = "\x1b[?1049l";
    private const string ResetAttributes = "\x1b[0m";
    private ITerminalInputMode? _diagnosticTerminalMode;
    private readonly Func<ITerminalInputMode> _terminalModeFactory;
    private readonly UnixTerminalInputByteReader _diagnosticInput;
    private readonly AnsiInputParser _inputParser = new();
    private readonly IConsoleInputReader _inputReader;
    private bool _applicationScreenActive;
    private ConsoleColor? _currentForeground;
    private ConsoleColor? _currentBackground;
    private TextAttributes _currentAttributes;
    private readonly AnsiCursorPositionCache _cursorPosition = new();
    private bool? _cursorVisible;
    private bool _disposed;
    private readonly KittyGuardedOverlaySession _kittyOverlay;
    private readonly System.Text.StringBuilder _frameOutput = new();

    public static AnsiTerminalConsoleDriver CreateLinux() => CreateLinux(enhancedKeyboardRequested: true);

    public static AnsiTerminalConsoleDriver CreateMacOs() => CreateMacOs(enhancedKeyboardRequested: true);

    internal static AnsiTerminalConsoleDriver CreateLinux(bool enhancedKeyboardRequested) =>
        new(() => new LinuxTerminalInputMode(), enhancedKeyboardRequested: enhancedKeyboardRequested);

    internal static AnsiTerminalConsoleDriver CreateMacOs(bool enhancedKeyboardRequested) =>
        new(() => new MacOsTerminalInputMode(), enhancedKeyboardRequested: enhancedKeyboardRequested);

    internal AnsiTerminalConsoleDriver(
        Func<ITerminalInputMode> terminalModeFactory,
        IConsoleInputReader? inputReader = null,
        bool enhancedKeyboardRequested = true)
    {
        _terminalModeFactory = terminalModeFactory;
        if (global::System.Console.IsInputRedirected || global::System.Console.IsOutputRedirected)
            throw new InvalidOperationException("Ansi terminal console driver requires attached stdin and stdout terminals.");

        global::System.Console.OutputEncoding = System.Text.Encoding.UTF8;
        // Let .NET capture the original cooked terminal settings before our
        // reader enables raw mode. Process.Start reuses that saved snapshot.
        _ = global::System.Console.TreatControlCAsInput;
        _diagnosticInput = new UnixTerminalInputByteReader();
        _inputReader = inputReader ?? new UnixRawTerminalInputReader(
            new UnixTerminalInputByteReader(),
            GetSize,
            ResetCachedState,
            WriteControl,
            terminalMode: _terminalModeFactory(),
            enhancedKeyboardRequested: enhancedKeyboardRequested);
        _kittyOverlay = new(GetViewport, () => TrySynchronizeOutput(), RestoreKittyOverlay);
    }

    public bool IsSupported => true;

    public bool IsApplicationScreenActive => _applicationScreenActive;

    public ConsoleViewport GetViewport() => new(0, 0, GetBufferWidth(), GetBufferHeight());

    public ConsoleSize GetSize() => GetViewport().Size;

    public bool TryScrollViewportToBottom() => false;

    public bool TryIsViewportAtBottom(out bool isAtBottom)
    {
        isAtBottom = false;
        return false;
    }

    public string InputBackendName => _inputReader.InputBackendName;

    public bool IsMouseTrackingEnabled => _inputReader.MouseTrackingEnabled;

    public bool MouseTrackingEnabled => _inputReader.MouseTrackingEnabled;

    public KeyboardProtocolSnapshot KeyboardProtocol => _inputReader.KeyboardProtocol;

    public ModifierKeyTrackingSnapshot ModifierKeyTracking => _inputReader.ModifierKeyTracking;

    public ConsoleInputEvent ReadInput(bool intercept, CancellationToken cancellationToken = default) =>
        _inputReader.ReadInput(intercept, cancellationToken);

    public bool TryReadInput(bool intercept, [NotNullWhen(true)] out ConsoleInputEvent? inputEvent) =>
        _inputReader.TryReadInput(intercept, out inputEvent);

    public ConsoleKeyInfo ReadKey(bool intercept) => _inputReader.ReadKey(intercept);

    public AnsiInputReadResult ReadRawInput()
    {
        EnableRawInputMode();
        return _inputParser.Read(_diagnosticInput);
    }

    public AnsiInputReadResult ReadRawInput(int escapeTimeoutMilliseconds)
    {
        EnableRawInputMode();
        return new AnsiInputParser(escapeTimeoutMilliseconds).Read(_diagnosticInput);
    }

    public bool TryReadRawInput(int timeoutMilliseconds, [NotNullWhen(true)] out AnsiInputReadResult? result)
    {
        EnableRawInputMode();
        if (!_diagnosticInput.WaitForInput(timeoutMilliseconds))
        {
            result = null;
            return false;
        }

        result = _inputParser.Read(_diagnosticInput);
        return true;
    }

    public bool TryReadRawInput(
        int timeoutMilliseconds,
        int escapeTimeoutMilliseconds,
        [NotNullWhen(true)] out AnsiInputReadResult? result)
    {
        EnableRawInputMode();
        if (!_diagnosticInput.WaitForInput(timeoutMilliseconds))
        {
            result = null;
            return false;
        }

        result = new AnsiInputParser(escapeTimeoutMilliseconds).Read(_diagnosticInput);
        return true;
    }

    public void EnableRawInputMode() =>
        _diagnosticTerminalMode ??= _terminalModeFactory();

    public void WriteRawControl(string sequence) =>
        WriteControl(sequence);

    public void WriteAt(
        int x,
        int y,
        ReadOnlySpan<char> text,
        ConsoleColor? foreground = null,
        ConsoleColor? background = null,
        TextAttributes attributes = TextAttributes.None)
    {
        int column = Math.Max(0, x);
        int row = Math.Max(0, y);
        SetCursorPosition(column, row);
        ApplyStyle(foreground ?? ConsoleColor.Gray, background ?? ConsoleColor.Black, attributes);
        global::System.Console.Out.Write(text);
        _cursorPosition.TrackWrite(column, row, text.Length, GetBufferWidth());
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
        WriteAt(viewport.Left + x, viewport.Top + y, text, foreground, background, attributes);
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
        if (width <= 0 || height <= 0 || cells.Length < width * height ||
            viewport != GetViewport() || x < 0 || y < 0 ||
            x + width > viewport.Width || y + height > viewport.Height)
        {
            return false;
        }

        _frameOutput.Clear();
        var output = _frameOutput;
        ConsoleColor? foreground = _currentForeground;
        ConsoleColor? background = _currentBackground;
        TextAttributes attributes = _currentAttributes;

        for (int row = 0; row < height; row++)
        {
            output.Append("\x1b[").Append(viewport.Top + y + row + 1).Append(';').Append(viewport.Left + x + 1).Append('H');
            for (int column = 0; column < width; column++)
            {
                var cell = cells[row * width + column];
                if (foreground != cell.Foreground || background != cell.Background || attributes != cell.Attributes)
                {
                    output.Append(AnsiStyleSequences.BuildSgr(cell.Foreground, cell.Background, cell.Attributes));
                    foreground = cell.Foreground;
                    background = cell.Background;
                    attributes = cell.Attributes;
                }

                output.Append(cell.Character);
            }
        }

        global::System.Console.Out.Write(output);
        global::System.Console.Out.Flush();
        _currentForeground = foreground;
        _currentBackground = background;
        _currentAttributes = attributes;
        _cursorPosition.Reset();
        return GetViewport() == viewport;
    }

    public ConsoleFrameWriteCapabilities Capabilities => ConsoleFrameWriteCapabilities.VirtualTerminalCells;

    public bool TryWriteDirtyCellsAtViewport(
        ConsoleViewport viewport,
        ReadOnlySpan<ConsoleOutputRun> runs,
        ReadOnlySpan<ConsoleOutputCell> cells)
    {
        if (viewport != GetViewport())
            return false;

        _frameOutput.Clear();
        var output = _frameOutput;
        ConsoleColor? foreground = _currentForeground;
        ConsoleColor? background = _currentBackground;
        TextAttributes attributes = _currentAttributes;

        foreach (var run in runs)
        {
            if (run.X < 0 || run.Y < 0 || run.X + run.Length > viewport.Width || run.Y >= viewport.Height ||
                run.Offset < 0 || run.Length < 0 || run.Offset + run.Length > cells.Length)
            {
                return false;
            }

            output.Append("\x1b[").Append(viewport.Top + run.Y + 1).Append(';').Append(viewport.Left + run.X + 1).Append('H');
            for (int i = 0; i < run.Length; i++)
            {
                var cell = cells[run.Offset + i];
                if (foreground != cell.Foreground || background != cell.Background || attributes != cell.Attributes)
                {
                    output.Append(AnsiStyleSequences.BuildSgr(cell.Foreground, cell.Background, cell.Attributes));
                    foreground = cell.Foreground;
                    background = cell.Background;
                    attributes = cell.Attributes;
                }

                output.Append(cell.Character);
            }
        }

        global::System.Console.Out.Write(output);
        global::System.Console.Out.Flush();
        _currentForeground = foreground;
        _currentBackground = background;
        _currentAttributes = attributes;
        _cursorPosition.Reset();
        return GetViewport() == viewport;
    }

    public void ClearRegion(Rect region)
    {
        string blank = new(' ', Math.Max(0, region.Width));
        for (int y = region.Y; y < region.Bottom; y++)
            WriteAt(region.X, y, blank);
    }

    public void SetCursorPosition(int x, int y)
    {
        int column = Math.Max(0, x);
        int row = Math.Max(0, y);
        if (_cursorPosition.IsAt(column, row))
            return;

        WriteControl($"\x1b[{row + 1};{column + 1}H");
        _cursorPosition.Set(column, row);
    }

    public bool TrySetCursorPositionInViewport(ConsoleViewport viewport, int x, int y)
    {
        SetCursorPosition(viewport.Left + x, viewport.Top + y);
        return true;
    }

    public void SetCursorVisible(bool visible)
    {
        if (!visible)
        {
            WriteControl(HideCursor);
            _cursorVisible = false;
            return;
        }

        if (_cursorVisible == visible)
            return;

        WriteControl(ShowCursor);
        _cursorVisible = visible;
    }

    internal bool TrySynchronizeOutput(CancellationToken cancellationToken = default, int timeoutMilliseconds = 100) =>
        _inputReader is UnixRawTerminalInputReader raw && raw.TrySynchronizeOutput(cancellationToken, timeoutMilliseconds);

    void IGuardedTerminalOverlay.Configure(bool enabled) => _kittyOverlay.Configure(enabled,
        Environment.GetEnvironmentVariable("KITTY_WINDOW_ID"), Environment.GetEnvironmentVariable("KITTY_LISTEN_ON"));
    bool IGuardedTerminalOverlay.Enabled => _kittyOverlay.Enabled;
    string IGuardedTerminalOverlay.Status => _kittyOverlay.Status;
    bool? IGuardedTerminalOverlay.GetViewportAtBottom() => _kittyOverlay.GetViewportAtBottom();
    bool IGuardedTerminalOverlay.TryScrollToBottom() => _kittyOverlay.TryScrollToBottom();
    bool IGuardedTerminalOverlay.TryPrepare(ConsoleViewport viewport, Rect popup, Rect commandLine) =>
        _kittyOverlay.TryPrepare(viewport, popup, commandLine);
    bool IGuardedTerminalOverlay.TryCommit() => _kittyOverlay.TryCommit();
    bool IGuardedTerminalOverlay.TryRemove() => _kittyOverlay.TryRemove();
    void IGuardedTerminalOverlay.Invalidate() => _kittyOverlay.Invalidate();

    private void RestoreKittyOverlay(string sequence)
    {
        WriteControl(sequence);
        ResetCachedState();
        _cursorVisible = null;
    }

    public bool SupportsPhysicalScreenCapture => false;

    public ScreenSnapshot Capture(Rect region) =>
        new(GetViewport(), region, new SnapshotCell[Math.Max(0, region.Height), Math.Max(0, region.Width)]);

    public void Restore(ScreenSnapshot snapshot)
    {
    }

    public void Clear() => WriteControl(ClearScreen + CursorHome);

    public void Write(string text)
    {
        global::System.Console.Out.Write(text);
        _cursorPosition.Reset();
    }

    public int GetBufferWidth() => Math.Max(1, global::System.Console.WindowWidth);

    public int GetBufferHeight() => Math.Max(1, global::System.Console.WindowHeight);

    public void EnterAlternateScreen() => EnterApplicationScreen();

    public void LeaveAlternateScreen() => LeaveApplicationScreen();

    public void EnterApplicationScreen()
    {
        if (_applicationScreenActive)
        {
            SetMouseTrackingEnabled(enabled: true);
            return;
        }

        _kittyOverlay.TryRemove();
        _kittyOverlay.Invalidate();
        SetMouseTrackingEnabled(enabled: false);
        PrepareKeyboardScreenChange();
        WriteControl(EnterAltScreen + ClearScreen + CursorHome);
        ResetCachedState();
        _applicationScreenActive = true;
        CompleteKeyboardScreenChange(alternate: true);
        SetMouseTrackingEnabled(enabled: true);
    }

    public void LeaveApplicationScreen()
    {
        SetMouseTrackingEnabled(enabled: false);
        if (!_applicationScreenActive)
            return;

        PrepareKeyboardScreenChange();
        WriteControl(ResetAttributes + ShowCursor + LeaveAltScreen);
        ResetCachedState();
        _cursorVisible = true;
        _applicationScreenActive = false;
        CompleteKeyboardScreenChange(alternate: false);
    }

    public void EnsureApplicationScreen() => EnterApplicationScreen();

    public void EnsureMainScreen() => LeaveApplicationScreen();

    public void SetRenderingOutputMode(bool enabled)
    {
    }

    public void SetConsoleScrollbackEnabled(bool enabled)
    {
    }

    public void RestoreApplicationInputMode()
    {
        _inputReader.RestoreInputMode();
        SetMouseTrackingEnabled(_applicationScreenActive);
        _diagnosticTerminalMode?.EnableRawMode();
    }

    public IDisposable EnterChildProcessConsoleMode()
    {
        _kittyOverlay.TryRemove();
        _kittyOverlay.Invalidate();
        // Install protection before cooked mode can deliver SIGINT to the
        // foreground process group. The child still receives its own signal.
        var scope = new ChildProcessConsoleModeScope(this);
        try
        {
            _diagnosticTerminalMode?.RestoreOriginalMode();
            _inputReader.SuspendInputMode();
            WriteControl(ResetAttributes + ShowCursor);
            _cursorVisible = true;
            EnsureMainScreen();
            Flush();
            return scope;
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    public void RestoreTerminal()
    {
        _kittyOverlay.TryRemove();
        _kittyOverlay.Invalidate();
        try
        {
            _diagnosticTerminalMode?.RestoreOriginalMode();
        }
        finally
        {
            try
            {
                _inputReader.SuspendInputMode();
            }
            finally
            {
                WriteControl(LeaveAltScreen + ShowCursor + ResetAttributes);
                ResetCachedState();
                _cursorVisible = true;
                _applicationScreenActive = false;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        try
        {
            RestoreTerminal();
        }
        finally
        {
            try
            {
                _diagnosticTerminalMode?.Dispose();
            }
            finally
            {
                _inputReader.Dispose();
                _disposed = true;
            }
        }
    }

    private void SetMouseTrackingEnabled(bool enabled)
    {
        if (_inputReader is IMouseTrackingControl mouseTracking)
            mouseTracking.SetMouseTrackingEnabled(enabled);
    }

    private void PrepareKeyboardScreenChange()
    {
        if (_inputReader is IKeyboardProtocolControl keyboard)
            keyboard.PrepareForScreenChange();
    }

    private void CompleteKeyboardScreenChange(bool alternate)
    {
        if (_inputReader is IKeyboardProtocolControl keyboard)
            keyboard.CompleteScreenChange(alternate);
    }

    private static void WriteControl(string sequence)
    {
        global::System.Console.Out.Write(sequence);
        global::System.Console.Out.Flush();
    }

    private static void Flush() => global::System.Console.Out.Flush();

    private void ApplyStyle(ConsoleColor foreground, ConsoleColor background, TextAttributes attributes)
    {
        if (_currentForeground == foreground &&
            _currentBackground == background &&
            _currentAttributes == attributes)
        {
            return;
        }

        WriteControl(AnsiStyleSequences.BuildSgr(foreground, background, attributes));
        _currentForeground = foreground;
        _currentBackground = background;
        _currentAttributes = attributes;
    }

    private void ResetCachedState()
    {
        _currentForeground = null;
        _currentBackground = null;
        _currentAttributes = TextAttributes.None;
        _cursorPosition.Reset();
    }

    private sealed class ChildProcessConsoleModeScope : IDisposable
    {
        private readonly AnsiTerminalConsoleDriver _owner;
        private readonly PosixSignalRegistration _interrupt;
        private bool _disposed;

        public ChildProcessConsoleModeScope(AnsiTerminalConsoleDriver owner)
        {
            _owner = owner;
            // Avoid initializing System.Console's input handling: it can
            // reconfigure the terminal independently of our raw-mode reader.
            _interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => context.Cancel = true);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            try
            {
                _owner.RestoreApplicationInputMode();
            }
            finally
            {
                _interrupt.Dispose();
                _disposed = true;
            }
        }
    }

}
