using CSharpFar.App.History;
using CSharpFar.App.Plugins;
using CSharpFar.App.Settings;
using CSharpFar.App.UserMenu;
using CSharpFar.Console;
using CSharpFar.Core.Services;
using CSharpFar.Core.Models;
using CSharpFar.FileSystem;
using CSharpFar.Platform.Abstractions;

namespace CSharpFar.App.Bootstrap;

public static class ApplicationBootstrap
{
    public static void Run(
        IConsoleDriver driver,
        IPlatformServices platform,
        JsonSettingsStore settingsStore,
        ApplicationRunOptions? runOptions = null)
    {
        runOptions ??= ApplicationRunOptions.Normal;
        var settings = settingsStore.Settings;
        var renderer = new ScreenRenderer(driver);

        if (runOptions.Mode == ApplicationRunMode.Demo)
        {
            RunDemo(renderer, settingsStore.ConfigDirectory, runOptions, settings, platform.TerminalScreenMode, platform.Platform);
            return;
        }

        RunNormalAsync(renderer, platform, settingsStore, runOptions, settings, default)
            .GetAwaiter().GetResult();
    }

    public static async Task RunAsync(
        IConsoleDriver driver,
        IPlatformServices platform,
        JsonSettingsStore settingsStore,
        ApplicationRunOptions? runOptions = null,
        CancellationToken cancellationToken = default)
    {
        runOptions ??= ApplicationRunOptions.Normal;
        var settings = settingsStore.Settings;
        var renderer = new ScreenRenderer(driver);
        if (runOptions.Mode == ApplicationRunMode.Demo)
        {
            RunDemo(renderer, settingsStore.ConfigDirectory, runOptions, settings, platform.TerminalScreenMode, platform.Platform);
            return;
        }

        await RunNormalAsync(renderer, platform, settingsStore, runOptions, settings, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task RunNormalAsync(
        ScreenRenderer renderer,
        IPlatformServices platform,
        JsonSettingsStore settingsStore,
        ApplicationRunOptions runOptions,
        Core.Models.AppSettings settings,
        CancellationToken cancellationToken)
    {
        var fs = new FileSystemService();
        var panelSources = new FilePanelSourceRegistry([new LocalFilePanelSource(fs)]);
        var fileOps = new FileOperationService(panelSources, platform.FileSystemOperations);
        var searchService = new FileSystemSearchService();
        var userMenu = new UserMenuStore(settingsStore.ConfigDirectory);

        using var changeWatcher = new FileSystemChangeWatcher();

        var historyPath = Path.Combine(settingsStore.ConfigDirectory, "history.json");
        var history = new JsonHistoryStore(
            historyPath,
            settings.History.MaxCommandHistoryItems,
            settings.History.MaxDirectoryHistoryItems,
            settings.History.MaxFileHistoryItems);

        try
        {
        var discovery = ExternalPluginLoader.DiscoverForApplication(settingsStore.ConfigDirectory, runOptions.NoExtensions);
        var application = await ApplicationFactory.CreateAsync(
            renderer,
            fs,
            platform.ShellService,
            fileOps,
            history,
            settings,
            userMenu,
            saveSettings: () => settingsStore.Save(),
            volumeService: platform.VolumeService,
            volumeInfoService: platform.VolumeInfoService,
            changeWatcher: changeWatcher,
            locationService: platform.LocationService,
            mountPointService: platform.VolumeMountPointService,
            fileLauncher: platform.FileLauncher,
            searchService: searchService,
            sourceRegistry: panelSources,
            credentialStore: platform.CredentialStore,
            configDirectory: settingsStore.ConfigDirectory,
            terminalScreenMode: platform.TerminalScreenMode,
            runOptions: runOptions,
            processesAndPorts: platform.ProcessesAndPorts,
            fileUsage: platform.FileUsage,
            networkTrafficMonitorFactory: platform.NetworkTrafficMonitorFactory,
            platform: platform.Platform,
            additionalPlugins: discovery.Plugins,
            initialPluginErrors: discovery.Errors,
            cancellationToken: cancellationToken).ConfigureAwait(false);

            application.ConfigureExternalPlugins(discovery.Manager);
            application.Run();

            if (CaptureLastPanelDirectories(
                    settings,
                    application.Session.Panels.Left,
                    application.Session.Panels.Right))
            {
                try { settingsStore.Save(); }
                catch (SettingsPersistenceException error)
                {
                    // The UI has exited; report persistence failure on the
                    // terminal instead of swallowing it or producing a crash.
                    global::System.Console.Error.WriteLine(error.Message);
                }
            }
        }
        finally
        {
            panelSources.DisposeOwnedSources();
        }
    }

    internal static bool CaptureLastPanelDirectories(
        Core.Models.AppSettings settings,
        Core.Models.FilePanelState left,
        Core.Models.FilePanelState right)
    {
        if (!settings.Panels.Options.RememberLastDirectories)
            return false;

        settings.Panels.LastLeftDirectory = left.LastLocalDirectory;
        settings.Panels.LastRightDirectory = right.LastLocalDirectory;
        return true;
    }

    internal static void RunDemo(
        ScreenRenderer renderer,
        string configDirectory,
        ApplicationRunOptions runOptions,
        Core.Models.AppSettings settings,
        ITerminalScreenMode? terminalScreenMode,
        PlatformKind? platform = null)
    {
        if (string.IsNullOrWhiteSpace(runOptions.DemoRootPath))
            throw new InvalidOperationException("Demo mode requires a fixture directory path.");

        var fs = new DemoModeServices.DisabledLocalFileSystemService();
        var demoSource = DemoFilePanelSource.ImportFromDirectory(runOptions.DemoRootPath);
        var panelSources = new FilePanelSourceRegistry([demoSource]);
        var fileOps = new FileOperationService(panelSources, new DemoModeServices.DisabledFileSystemPlatformOperations());
        var history = new Core.History.InMemoryHistoryStore(
            settings.History.MaxCommandHistoryItems,
            settings.History.MaxDirectoryHistoryItems,
            settings.History.MaxFileHistoryItems);

        try
        {
            ApplicationFactory.Create(
                    renderer,
                    fs,
                    new DemoModeServices.DisabledShellService(),
                    fileOps,
                    history,
                    settings,
                    new UserMenuStore(configDirectory),
                    saveSettings: null,
                    volumeService: new DemoModeServices.DemoVolumeService(),
                    volumeInfoService: null,
                    changeWatcher: null,
                    locationService: null,
                    mountPointService: null,
                    fileLauncher: new DemoModeServices.DisabledFileLauncher(),
                    searchService: new DemoModeServices.DisabledSearchService(),
                    sourceRegistry: panelSources,
                    credentialStore: new DemoModeServices.EmptyCredentialStore(),
                    enableBuiltInNetworkModules: false,
                    configDirectory: configDirectory,
                    terminalScreenMode: terminalScreenMode,
                    runOptions: runOptions,
                    processesAndPorts: new DemoModeServices.DemoProcessesAndPortsPlatformService(),
                    fileUsage: new UnsupportedFileUsagePlatformService("File Usage is unavailable in demo sessions."),
                    platform: platform)
                .Run();
        }
        finally
        {
            panelSources.DisposeOwnedSources();
        }
    }
}
