using CSharpFar.Console;
using CSharpFar.Console.Input;
using CSharpFar.Console.Models;
using CSharpFar.Core.Models;
using CSharpFar.Ui;

namespace CSharpFar.App.Editor;

internal sealed record FileEditorFrame(
    EditorSession Session,
    ConsoleViewport Viewport,
    ConsoleSize Size,
    Rect HeaderBounds,
    Rect ContentBounds,
    Rect StatusBarBounds,
    Rect FunctionKeyBarBounds,
    int ContentHeight,
    int ContentWidth,
    int TopLine,
    int LeftColumn,
    int FirstLineAfterVisibleRange,
    Rect? ScrollBarBounds,
    ScrollState? VerticalScrollState,
    VerticalScrollbarFrame? VerticalScrollbarFrame,
    IReadOnlyList<FunctionKeyBarAction<ConsoleKeyInfo>> FunctionKeyActions,
    UiCursorPlacement CursorPlacement,
    bool UsesCustomCursor,
    bool CustomCursorVisible,
    EditorSyntaxDiagnostics SyntaxDiagnostics,
    EditorSyntaxHighlightResult SyntaxResult,
    EditorRenderFingerprint Fingerprint,
    EditorRenderPart RenderedParts);

internal sealed record EditorRenderFingerprint(
    long DocumentRevision,
    long CleanRevision,
    EditorPosition Cursor,
    EditorSelection? Selection,
    int TopLine,
    int LeftColumn,
    bool SyntaxHighlightingEnabled,
    string SyntaxLanguage,
    string SyntaxTheme,
    ConsoleViewport Viewport,
    ConsoleSize Size,
    bool UsesCustomCursor,
    int FormatCodePage,
    bool EmitByteOrderMark,
    EditorLineEnding LineEnding,
    bool CanUndo,
    bool CanRedo,
    int TabSize,
    bool ExpandTabs);

[Flags]
internal enum EditorRenderPart
{
    None = 0,
    Cursor = 1 << 0,
    Status = 1 << 1,
    FunctionKeyBar = 1 << 2,
    CursorVisual = 1 << 3,
    Full = 1 << 30,
}
