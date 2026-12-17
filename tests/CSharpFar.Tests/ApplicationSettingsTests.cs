using System.Reflection;
using CSharpFar.App;
using CSharpFar.App.Files;
using CSharpFar.App.Rendering;
using CSharpFar.App.Settings;
using CSharpFar.Console;
using CSharpFar.Console.Models;
using CSharpFar.Core.Abstractions;
using CSharpFar.Core.History;
using CSharpFar.Core.Models;
using CSharpFar.Tests.Fakes;

namespace CSharpFar.Tests;

public sealed class ApplicationSettingsTests : IDisposable
{
    private readonly string _tempDir;

    public ApplicationSettingsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"CSharpFarAppSettingsTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void Constructor_AppliesDefaultSortModeFromSettings()
    {
        var app = CreateApp("Size",
            new FilePanelItem { Name = "large.txt", FullPath = Path.Combine(_tempDir, "large.txt"), IsDirectory = false, Size = 100 },
            new FilePanelItem { Name = "small.txt", FullPath = Path.Combine(_tempDir, "small.txt"), IsDirectory = false, Size = 1 });

        var left = GetLeftPanel(app);

        Assert.Equal(SortMode.Size, left.SortMode);
        Assert.Equal("small.txt", left.Items[1].Name);
        Assert.Equal("large.txt", left.Items[2].Name);
    }

    [Fact]
    public void Constructor_UsesNameSortWhenDefaultSortModeIsInvalid()
    {
        var app = CreateApp("not-a-sort-mode",
            new FilePanelItem { Name = "b.txt", FullPath = Path.Combine(_tempDir, "b.txt"), IsDirectory = false },
            new FilePanelItem { Name = "a.txt", FullPath = Path.Combine(_tempDir, "a.txt"), IsDirectory = false });

        var left = GetLeftPanel(app);

        Assert.Equal(SortMode.Name, left.SortMode);
        Assert.Equal("a.txt", left.Items[1].Name);
        Assert.Equal("b.txt", left.Items[2].Name);
    }

    [Fact]
    public void Run_CtrlSControlCharacter_OpensSettingsDialog()
    {
        var driver = new FakeConsoleDriver();
        int saveCount = 0;

        driver.EnqueueKey(new ConsoleKeyInfo('\u0013', ConsoleKey.NoName, shift: false, alt: false, control: true));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));

        var app = CreateApp(
            "Name",
            driver,
            saveSettings: () => saveCount++);

        app.Run();

        Assert.Equal(1, saveCount);
    }

    [Fact]
    public void Run_SettingsSave_NormalizesAndPersistsSyntaxTheme()
    {
        var driver = new FakeConsoleDriver();
        var settings = new AppSettings();
        settings.Application.ConfirmExit = false;
        settings.Editor.SyntaxTheme = "DarkPlus";
        int saveCount = 0;

        driver.EnqueueKey(new ConsoleKeyInfo('\u0013', ConsoleKey.NoName, shift: false, alt: false, control: true));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));

        var app = CreateApp(
            "Name",
            driver,
            settings,
            saveSettings: () => saveCount++);

        app.Run();

        Assert.Equal("Dark+", settings.Editor.SyntaxTheme);
        Assert.Equal(1, saveCount);
    }

    [Fact]
    public void Run_SettingsCancel_DoesNotNormalizeOrPersistSyntaxTheme()
    {
        var driver = new FakeConsoleDriver();
        var settings = new AppSettings();
        settings.Application.ConfirmExit = false;
        settings.Editor.SyntaxTheme = "DarkPlus";
        int saveCount = 0;

        driver.EnqueueKey(new ConsoleKeyInfo('\u0013', ConsoleKey.NoName, shift: false, alt: false, control: true));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Escape, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));

        var app = CreateApp(
            "Name",
            driver,
            settings,
            saveSettings: () => saveCount++);

        app.Run();

        Assert.Equal("DarkPlus", settings.Editor.SyntaxTheme);
        Assert.Equal(0, saveCount);
    }

    [Fact]
    public void Run_F9_OpensTopMenuInsteadOfSettingsDialog()
    {
        var driver = new FakeConsoleDriver();
        int saveCount = 0;

        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F9, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Escape, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));

        var app = CreateApp(
            "Name",
            driver,
            saveSettings: () => saveCount++);

        app.Run();

        Assert.Equal(0, saveCount);
    }

    [Fact]
    public void Run_F10WithUnexpectedPrintableChar_StillQuits()
    {
        var driver = new FakeConsoleDriver();
        driver.EnqueueKey(new ConsoleKeyInfo('D', ConsoleKey.F10, shift: false, alt: false, control: false));

        var app = CreateApp("Name", driver);

        app.Run();

        Assert.Equal(string.Empty, app.Session.CommandLine.State.Text);
    }

    [Fact]
    public void Run_DownArrowWithUnexpectedPrintableChar_DoesNotType()
    {
        var driver = new FakeConsoleDriver();
        driver.EnqueueKey(new ConsoleKeyInfo('B', ConsoleKey.DownArrow, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));

        var app = CreateApp("Name", driver);

        app.Run();

        Assert.Equal(string.Empty, app.Session.CommandLine.State.Text);
    }

    [Fact]
    public void Run_SettingsSave_AppliesConfirmExit()
    {
        var driver = new FakeConsoleDriver();
        var settings = new AppSettings();
        int saveCount = 0;

        driver.EnqueueKey(new ConsoleKeyInfo('\u0013', ConsoleKey.NoName, shift: false, alt: false, control: true));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.RightArrow, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Spacebar, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));

        var app = CreateApp("Name", driver, settings, saveSettings: () => saveCount++);

        app.Run();

        Assert.False(settings.Application.ConfirmExit);
        Assert.Equal(1, saveCount);
        Assert.Equal(0, driver.PendingInputCount);
    }

    [Theory]
    [InlineData(false, ConsoleKey.F10, true)]
    [InlineData(true, ConsoleKey.F10, false)]
    [InlineData(false, ConsoleKey.Escape, false)]
    public void Run_SettingsGlobalMenuFirst_OnlyAppliesOnSave(bool initialValue, ConsoleKey closeKey, bool expectedValue)
    {
        var driver = new FakeConsoleDriver();
        var settings = new AppSettings();
        settings.Application.ConfirmExit = false;
        settings.Application.GlobalMenuFirst = initialValue;
        int saveCount = 0;

        driver.EnqueueKey(new ConsoleKeyInfo('\u0013', ConsoleKey.NoName, shift: false, alt: false, control: true));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.RightArrow, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Tab, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Spacebar, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', closeKey, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));

        var app = CreateApp("Name", driver, settings, saveSettings: () => saveCount++);
        app.Run();

        Assert.Equal(expectedValue, settings.Application.GlobalMenuFirst);
        Assert.Equal(closeKey == ConsoleKey.F10 ? 1 : 0, saveCount);
        Assert.Equal(0, driver.PendingInputCount);
    }

    [Fact]
    public void Run_SettingsCancel_DoesNotApplyConfirmExit()
    {
        var driver = new FakeConsoleDriver();
        var settings = new AppSettings();
        int saveCount = 0;

        driver.EnqueueKey(new ConsoleKeyInfo('\u0013', ConsoleKey.NoName, shift: false, alt: false, control: true));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.RightArrow, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Spacebar, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Escape, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('E', ConsoleKey.E, shift: false, alt: false, control: false));

        var app = CreateApp("Name", driver, settings, saveSettings: () => saveCount++);

        app.Run();

        Assert.True(settings.Application.ConfirmExit);
        Assert.Equal(0, saveCount);
        Assert.Equal(0, driver.PendingInputCount);
    }

    [Fact]
    public void Run_QuitConfirmation_EnterUsesSafeCancelDefault()
    {
        var driver = new FakeConsoleDriver();
        var settings = new AppSettings();

        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Enter, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('E', ConsoleKey.E, shift: false, alt: false, control: false));

        var app = CreateApp("Name", driver, settings);

        app.Run();

        Assert.Equal(0, driver.PendingInputCount);
    }

    [Fact]
    public void Run_QuitConfirmation_EscapeCancels()
    {
        var driver = new FakeConsoleDriver();
        var settings = new AppSettings();

        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Escape, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('E', ConsoleKey.E, shift: false, alt: false, control: false));

        var app = CreateApp("Name", driver, settings);

        app.Run();

        Assert.Equal(0, driver.PendingInputCount);
    }

    [Fact]
    public void Run_QuitConfirmation_ExitHotKeyQuits()
    {
        var driver = new FakeConsoleDriver();
        var settings = new AppSettings();

        driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.F10, shift: false, alt: false, control: false));
        driver.EnqueueKey(new ConsoleKeyInfo('E', ConsoleKey.E, shift: false, alt: false, control: false));

        var app = CreateApp("Name", driver, settings);

        app.Run();

        Assert.Equal(0, driver.PendingInputCount);
    }

    [Fact]
    public void RenderClock_UsesActivePathColors()
    {
        var driver = new FakeConsoleDriver(width: 20, height: 5);
        var renderer = new ClockRenderer(
            () => CSharpFarPaletteRegistry.Default,
            () => new DateTime(2026, 7, 27, 9, 7, 0));
        ApplicationClockFrame? frame = null;

        UiTestRender.Render(new ScreenRenderer(driver), canvas =>
            frame = renderer.Render(canvas, new ConsoleSize(20, 5)));

        Assert.Equal(new ApplicationClockFrame(new Rect(15, 0, 5, 1), "09:07"), frame);
        for (int x = 0; x < 20; x++)
        {
            var cell = driver.GetCell(x, 0);
            if (cell.Character == ' ')
                continue;

            Assert.Equal(CSharpFarPaletteRegistry.Default.PanelPathActiveFg, cell.Foreground);
            Assert.Equal(CSharpFarPaletteRegistry.Default.PanelPathActiveBg, cell.Background);
        }
    }

    [Fact]
    public void Render_UsesSeparatePanelFrames()
    {
        var driver = new FakeConsoleDriver(width: 80, height: 12);
        var app = CreateApp("Name", driver);

        var method = typeof(Application).GetMethod(
            "Render",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Application.Render method not found.");
        method.Invoke(app, []);

        Assert.Equal('╗', driver.GetCell(39, 0).Character);
        Assert.Equal('╢', driver.GetCell(39, 6).Character);
        Assert.Equal('╝', driver.GetCell(39, 9).Character);

        Assert.Equal('╔', driver.GetCell(40, 0).Character);
        Assert.Equal('╟', driver.GetCell(40, 6).Character);
        Assert.Equal('╚', driver.GetCell(40, 9).Character);
    }

    [Theory]
    [InlineData("Append")]
    [InlineData("AppendAll")]
    public void FileOperationOptionsFactory_MapsOldAppendConflictDecisionToAsk(string conflictDecision)
    {
        var settings = new AppSettings();
        settings.FileOperations.ConflictDecision = conflictDecision;

        FileOperationOptions options = FileOperationOptionsFactory.Create(settings);

        Assert.Equal(CopyMode.Normal, options.CopyMode);
        Assert.Equal(ConflictDecisionMode.Ask, options.DefaultConflictDecision);
    }

    [Fact]
    public void FileOperationOptionsFactory_MapsOldResumeWithTailValidationToReliableCopyMode()
    {
        var settings = new AppSettings();
        settings.FileOperations.ConflictDecision = "ResumeWithTailValidation";

        FileOperationOptions options = FileOperationOptionsFactory.Create(settings);

        Assert.Equal(CopyMode.Reliable, options.CopyMode);
        Assert.Equal(ConflictDecisionMode.Ask, options.DefaultConflictDecision);
    }

    [Fact]
    public void FileOperationOptionsFactory_ParsesCopyMode()
    {
        var settings = new AppSettings();
        settings.FileOperations.CopyMode = "FastSalvage";

        FileOperationOptions options = FileOperationOptionsFactory.Create(settings);

        Assert.Equal(CopyMode.FastSalvage, options.CopyMode);
    }

    [Fact]
    public void FileOperationOptionsFactory_InvalidCopyModeFallsBackToNormal()
    {
        var settings = new AppSettings();
        settings.FileOperations.CopyMode = "invalid";

        FileOperationOptions options = FileOperationOptionsFactory.Create(settings);

        Assert.Equal(CopyMode.Normal, options.CopyMode);
    }

    [Theory]
    [InlineData("Default", FileSecurityMode.Default)]
    [InlineData("CopyAccessControl", FileSecurityMode.CopyAccessControl)]
    [InlineData("Inherit", FileSecurityMode.Default)]
    [InlineData("invalid", FileSecurityMode.Default)]
    public void FileOperationOptionsFactory_ParsesSecurityModeOrFallsBackToDefault(
        string securityMode,
        FileSecurityMode expected)
    {
        var settings = new AppSettings();
        settings.FileOperations.SecurityMode = securityMode;

        FileOperationOptions options = FileOperationOptionsFactory.Create(settings);

        Assert.Equal(expected, options.SecurityMode);
    }

    [Fact]
    public void FileOperationOptionsFactory_LoadsPersistedInheritSecurityModeAsDefault()
    {
        string configDirectory = Path.Combine(_tempDir, "legacy-security-mode");
        Directory.CreateDirectory(configDirectory);
        File.WriteAllText(
            Path.Combine(configDirectory, "settings.json"),
            """
            { "fileOperations": { "securityMode": "Inherit" } }
            """);

        var store = new JsonSettingsStore(configDirectory);

        Assert.Equal(FileSecurityMode.Default, FileOperationOptionsFactory.Create(store.Settings).SecurityMode);
    }

    private Application CreateApp(string sortMode, params FilePanelItem[] items)
    {
        return CreateApp(sortMode, new FakeConsoleDriver(), saveSettings: null, items);
    }

    private Application CreateApp(
        string sortMode,
        FakeConsoleDriver driver,
        Action? saveSettings = null,
        params FilePanelItem[] items)
    {
        var settings = new AppSettings();
        settings.Application.ConfirmExit = false;
        return CreateApp(sortMode, driver, settings, saveSettings, items);
    }

    private Application CreateApp(
        string sortMode,
        FakeConsoleDriver driver,
        AppSettings settings,
        Action? saveSettings = null,
        params FilePanelItem[] items)
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(_tempDir, items);

        settings.Panels.LeftStartDirectory = _tempDir;
        settings.Panels.RightStartDirectory = _tempDir;
        settings.Panels.DefaultSortMode = sortMode;

        return new Application(
            new ScreenRenderer(driver),
            fs,
            new NoOpShellService(),
            new NoOpFileOperationService(),
            new InMemoryHistoryStore(),
            settings,
            saveSettings: saveSettings);
    }

    private static FilePanelState GetLeftPanel(Application app)
    {
        return app.Session.Panels.Left;
    }
}
