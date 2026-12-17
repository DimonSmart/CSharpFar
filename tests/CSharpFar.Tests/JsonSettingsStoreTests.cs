using CSharpFar.App.Settings;
using CSharpFar.Core.Models;

namespace CSharpFar.Tests;

/// <summary>
/// Verifies Stage 15: JsonSettingsStore creates, loads, and saves settings.json;
/// supports portable mode.
/// </summary>
public class JsonSettingsStoreTests : IDisposable
{
    private readonly string _tempDir;

    public JsonSettingsStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"CSharpFarSetTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void CreatesDefaultSettingsWhenFileDoesNotExist()
    {
        string configDir = Path.Combine(_tempDir, "config1");
        var store = new JsonSettingsStore(configDir);

        Assert.True(File.Exists(Path.Combine(configDir, "settings.json")));
        Assert.True(store.Settings.Application.ConfirmExit);
        Assert.True(store.Settings.Ui.ConfirmDelete);
        Assert.Equal("cmd.exe", store.Settings.Shell.Executable);
        Assert.True(store.Settings.FileOperations.ShowTotalProgress);
        Assert.Equal("Default", store.Settings.FileOperations.SecurityMode);
        Assert.Equal(1000, store.Settings.History.MaxCommandHistoryItems);
        Assert.Equal("Normalize", store.Settings.Compare.TextLineEndings);
        Assert.Equal("Normalize", store.Settings.Compare.TextWhitespace);
        Assert.Equal("Ignore", store.Settings.Compare.TextBom);
    }

    [Fact]
    public void LoadsExistingSettings()
    {
        string configDir = Path.Combine(_tempDir, "config2");
        Directory.CreateDirectory(configDir);

        string json = """
            {
              "ui": { "confirmDelete": false },
              "shell": { "executable": "powershell.exe", "argumentsFormat": "-Command {0}" },
              "panels": { "options": { "showHiddenAndSystemFiles": false } },
              "fileOperations": { "useRecycleBinForDelete": false, "conflictDecision": "OnlyNewer" },
              "history": { "maxCommandHistoryItems": 50, "maxDirectoryHistoryItems": 25, "maxFileHistoryItems": 10 }
            }
            """;
        File.WriteAllText(Path.Combine(configDir, "settings.json"), json);

        var store = new JsonSettingsStore(configDir);

        Assert.True(store.Settings.Application.ConfirmExit);
        Assert.False(store.Settings.Application.GlobalMenuFirst);
        Assert.False(store.Settings.Ui.ConfirmDelete);
        Assert.False(store.Settings.Panels.Options.ShowHiddenAndSystemFiles);
        Assert.False(store.Settings.FileOperations.UseRecycleBinForDelete);
        Assert.Equal("OnlyNewer", store.Settings.FileOperations.ConflictDecision);
        Assert.Equal("powershell.exe", store.Settings.Shell.Executable);
        Assert.Equal(50, store.Settings.History.MaxCommandHistoryItems);
        Assert.Equal(10, store.Settings.History.MaxFileHistoryItems);
    }

    [Fact]
    public void SaveAndReload_PreservesModifiedValues()
    {
        string configDir = Path.Combine(_tempDir, "config3");
        var store = new JsonSettingsStore(configDir);

        store.Settings.Application.ConfirmExit = false;
        store.Settings.Application.GlobalMenuFirst = true;
        store.Settings.Panels.Options.ShowHiddenAndSystemFiles = false;
        store.Settings.Panels.LeftStartDirectory = @"C:\Projects";
        store.Settings.FileOperations.PreserveAttributes = false;
        store.Save();

        var store2 = new JsonSettingsStore(configDir);
        Assert.False(store2.Settings.Application.ConfirmExit);
        Assert.True(store2.Settings.Application.GlobalMenuFirst);
        Assert.False(store2.Settings.Panels.Options.ShowHiddenAndSystemFiles);
        Assert.Equal(@"C:\Projects", store2.Settings.Panels.LeftStartDirectory);
        Assert.False(store2.Settings.FileOperations.PreserveAttributes);
    }

    [Fact]
    public void SaveAndReload_PreservesDirectoryShortcuts()
    {
        string configDir = Path.Combine(_tempDir, "directory-shortcuts");
        var store = new JsonSettingsStore(configDir);
        store.Settings.DirectoryShortcuts.Items.Add(new AppSettings.DirectoryShortcutItem
        {
            Number = 4,
            Name = "Work",
            Path = @"C:\Work",
        });

        store.Save();

        var store2 = new JsonSettingsStore(configDir);
        var item = Assert.Single(store2.Settings.DirectoryShortcuts.Items);
        Assert.Equal(4, item.Number);
        Assert.Equal("Work", item.Name);
        Assert.Equal(@"C:\Work", item.Path);
    }

    [Fact]
    public void LegacyCompareSettingsWithoutTextPropertiesUseDefaults()
    {
        string configDir = Path.Combine(_tempDir, "legacy-compare");
        Directory.CreateDirectory(configDir);
        File.WriteAllText(
            Path.Combine(configDir, "settings.json"),
            """
            { "compare": { "method": "Text" } }
            """);

        var store = new JsonSettingsStore(configDir);

        Assert.Equal("Text", store.Settings.Compare.Method);
        Assert.Equal("Normalize", store.Settings.Compare.TextLineEndings);
        Assert.Equal("Normalize", store.Settings.Compare.TextWhitespace);
        Assert.Equal("Ignore", store.Settings.Compare.TextBom);
    }

    [Fact]
    public void SaveAndReload_PreservesTextComparisonSettings()
    {
        string configDir = Path.Combine(_tempDir, "compare-text");
        var store = new JsonSettingsStore(configDir);
        store.Settings.Compare.Method = "Text";
        store.Settings.Compare.TextLineEndings = "Exact";
        store.Settings.Compare.TextWhitespace = "IgnoreAll";
        store.Settings.Compare.TextBom = "Exact";
        store.Save();

        var reloaded = new JsonSettingsStore(configDir);

        Assert.Equal("Text", reloaded.Settings.Compare.Method);
        Assert.Equal("Exact", reloaded.Settings.Compare.TextLineEndings);
        Assert.Equal("IgnoreAll", reloaded.Settings.Compare.TextWhitespace);
        Assert.Equal("Exact", reloaded.Settings.Compare.TextBom);
    }

    [Fact]
    public void MacOsPathMode_DefaultsForLegacyJsonAndRoundTripsOptOut()
    {
        string configDir = Path.Combine(_tempDir, "macos-path");
        Directory.CreateDirectory(configDir);
        File.WriteAllText(Path.Combine(configDir, "settings.json"),
            """{"shell":{"executable":"/bin/zsh","argumentsFormat":"-lc"},"ui":{"palette":"Custom"}}""");

        var store = new JsonSettingsStore(configDir);
        Assert.Equal("auto", store.Settings.Shell.MacOsPathMode);
        Assert.Equal(1, store.Settings.Shell.MacOsPathMigrationVersion);
        Assert.Equal("-lc", store.Settings.Shell.ArgumentsFormat);
        store.Settings.Shell.MacOsPathMode = "inherited";
        store.Save();

        var reloaded = new JsonSettingsStore(configDir);
        Assert.Equal("inherited", reloaded.Settings.Shell.MacOsPathMode);
        Assert.Equal("-lc", reloaded.Settings.Shell.ArgumentsFormat);
        Assert.Equal("Custom", reloaded.Settings.Ui.Palette);
    }

    [Fact]
    public void LegacySavedAppendStandardMigratesOnlyOnceAndExplicitOptOutPersists()
    {
        string configDir = Path.Combine(_tempDir, "legacy-append");
        Directory.CreateDirectory(configDir);
        string file = Path.Combine(configDir, "settings.json");
        File.WriteAllText(file, """{"shell":{"macOsPathMode":"appendStandard"}}""");

        var initial = new JsonSettingsStore(configDir);
        Assert.Equal("auto", initial.Settings.Shell.MacOsPathMode);
        string migratedJson = File.ReadAllText(file);
        Assert.Contains("\"macOsPathMigrationVersion\"", migratedJson);
        _ = new JsonSettingsStore(configDir);
        Assert.Equal(migratedJson, File.ReadAllText(file));

        initial.Settings.Shell.MacOsPathMode = "appendStandard";
        initial.Save();
        var optedOut = new JsonSettingsStore(configDir);
        Assert.Equal("appendStandard", optedOut.Settings.Shell.MacOsPathMode);
        Assert.Equal(1, optedOut.Settings.Shell.MacOsPathMigrationVersion);
    }

    [Fact]
    public void LegacyInheritedModeRemainsInherited()
    {
        string configDir = Path.Combine(_tempDir, "legacy-inherited");
        Directory.CreateDirectory(configDir);
        File.WriteAllText(Path.Combine(configDir, "settings.json"),
            """{"shell":{"macOsPathMode":"inherited"}}""");
        Assert.Equal("inherited", new JsonSettingsStore(configDir).Settings.Shell.MacOsPathMode);
    }

    [Fact]
    public void NonPortableModeUsesAppDataDirectory()
    {
        string exeDir = Path.Combine(_tempDir, "exedir");
        Directory.CreateDirectory(exeDir);
        // No CSharpFar.portable file

        string result = JsonSettingsStore.ResolveConfigDirectory(exeDir);

        string expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "CSharpFar");
        Assert.Equal(expected, result);
    }

    [Fact]
    public void PortableModeUsesExeDirectory()
    {
        string exeDir = Path.Combine(_tempDir, "exedir2");
        Directory.CreateDirectory(exeDir);
        File.WriteAllText(Path.Combine(exeDir, "CSharpFar.portable"), "");

        string result = JsonSettingsStore.ResolveConfigDirectory(exeDir);

        Assert.Equal(Path.Combine(exeDir, "CSharpFar.config"), result);
    }

    [Fact]
    public void CorruptJsonThrows()
    {
        string configDir = Path.Combine(_tempDir, "config4");
        Directory.CreateDirectory(configDir);
        string filePath = Path.Combine(configDir, "settings.json");
        File.WriteAllText(filePath, "{ not valid json !!!}}}");

        var ex = Assert.Throws<InvalidDataException>(() => new JsonSettingsStore(configDir));

        Assert.Contains(filePath, ex.Message, StringComparison.Ordinal);
    }
}
