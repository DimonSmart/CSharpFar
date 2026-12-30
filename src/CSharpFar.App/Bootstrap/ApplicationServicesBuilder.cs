using CSharpFar.App.Settings;
using CSharpFar.App.AutoRefresh;
using CSharpFar.App.CommandLine;
using CSharpFar.App.Commands;
using CSharpFar.App.Diagnostics;
using CSharpFar.App.Dialogs;
using CSharpFar.App.Files;
using CSharpFar.App.FunctionKeys;
using CSharpFar.App.Highlighting;
using CSharpFar.App.Input;
using CSharpFar.App.Menu;
using CSharpFar.App.Modules;
using CSharpFar.App.Panels;
using CSharpFar.App.Plugins;
using CSharpFar.App.Rendering;
using CSharpFar.App.State;
using CSharpFar.App.Updates;
using CSharpFar.App.UserMenu;
using CSharpFar.App.Viewer;
using CSharpFar.Console;
using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Controllers;
using CSharpFar.Core.History;
using CSharpFar.Core.Menu;
using CSharpFar.Core.Models;
using CSharpFar.Core.Services;
using CSharpFar.FileSystem;
using CSharpFar.Module.Abstractions;
using CSharpFar.Module.Archives;
using CSharpFar.Module.Ftp;
using CSharpFar.Module.NetworkTraffic;
using CSharpFar.Module.ProcessesAndPorts;
using CSharpFar.Module.Sftp;
using CSharpFar.NetworkTraffic;
using CSharpFar.Platform.Abstractions;
using CSharpFar.Plugin.Abstractions;
using CSharpFar.Shell;
using CSharpFar.Ui;
using AppSettingsAlias = CSharpFar.Core.Models.AppSettings;

namespace CSharpFar.App.Bootstrap;

internal static class ApplicationServicesBuilder
{
    public static ApplicationServices Create(
        ScreenRenderer screen,
        IFileSystemService fs,
        IShellService shell,
        IFileOperationService fileOps,
        IHistoryStore? history = null,
        AppSettingsAlias? settings = null,
        UserMenuStore? userMenu = null,
        Action? saveSettings = null,
        IVolumeService? volumeService = null,
        IVolumeInfoService? volumeInfoService = null,
        IFileSystemChangeWatcher? changeWatcher = null,
        IFileSystemLocationService? locationService = null,
        IVolumeMountPointService? mountPointService = null,
        IFileLauncher? fileLauncher = null,
        ISearchService? searchService = null,
        FilePanelSourceRegistry? sourceRegistry = null,
        ICredentialStore? credentialStore = null,
        SftpModule? sftpModule = null,
        FtpModule? ftpModule = null,
        bool enableBuiltInNetworkModules = true,
        string? configDirectory = null,
        ITextClipboard? clipboard = null,
        ITerminalScreenMode? terminalScreenMode = null,
        IFileMetadataService? fileMetadata = null,
        Func<IFileAttributesDialog>? fileAttributesDialogFactory = null,
        ApplicationRunOptions? runOptions = null,
        IProcessesAndPortsPlatformService? processesAndPorts = null,
        IFileUsagePlatformService? fileUsage = null,
        IUriLauncher? uriLauncher = null,
        IApplicationUpdateInstaller? applicationUpdateInstaller = null,
        IEnumerable<(PluginDescriptor Descriptor, ICSharpFarPlugin Plugin)>? additionalPlugins = null,
        Func<INetworkTrafficMonitor>? networkTrafficMonitorFactory = null)
    {
        return Prepare(
            screen,
            fs,
            shell,
            fileOps,
            history,
            settings,
            userMenu,
            saveSettings,
            volumeService,
            volumeInfoService,
            changeWatcher,
            locationService,
            mountPointService,
            fileLauncher,
            searchService,
            sourceRegistry,
            credentialStore,
            sftpModule,
            ftpModule,
            enableBuiltInNetworkModules,
            configDirectory,
            clipboard,
            terminalScreenMode,
            fileMetadata,
            fileAttributesDialogFactory,
            runOptions,
            processesAndPorts,
            fileUsage,
            uriLauncher,
            applicationUpdateInstaller,
            additionalPlugins,
            networkTrafficMonitorFactory).BuildSynchronously();
    }

    public static Task<ApplicationServices> CreateAsync(
        ScreenRenderer screen,
        IFileSystemService fs,
        IShellService shell,
        IFileOperationService fileOps,
        IHistoryStore? history = null,
        AppSettingsAlias? settings = null,
        UserMenuStore? userMenu = null,
        Action? saveSettings = null,
        IVolumeService? volumeService = null,
        IVolumeInfoService? volumeInfoService = null,
        IFileSystemChangeWatcher? changeWatcher = null,
        IFileSystemLocationService? locationService = null,
        IVolumeMountPointService? mountPointService = null,
        IFileLauncher? fileLauncher = null,
        ISearchService? searchService = null,
        FilePanelSourceRegistry? sourceRegistry = null,
        ICredentialStore? credentialStore = null,
        SftpModule? sftpModule = null,
        FtpModule? ftpModule = null,
        bool enableBuiltInNetworkModules = true,
        string? configDirectory = null,
        ITextClipboard? clipboard = null,
        ITerminalScreenMode? terminalScreenMode = null,
        IFileMetadataService? fileMetadata = null,
        Func<IFileAttributesDialog>? fileAttributesDialogFactory = null,
        ApplicationRunOptions? runOptions = null,
        IProcessesAndPortsPlatformService? processesAndPorts = null,
        IFileUsagePlatformService? fileUsage = null,
        IUriLauncher? uriLauncher = null,
        IApplicationUpdateInstaller? applicationUpdateInstaller = null,
        IEnumerable<(PluginDescriptor Descriptor, ICSharpFarPlugin Plugin)>? additionalPlugins = null,
        Func<INetworkTrafficMonitor>? networkTrafficMonitorFactory = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? initialPluginErrors = null)
    {
        return Prepare(
            screen,
            fs,
            shell,
            fileOps,
            history,
            settings,
            userMenu,
            saveSettings,
            volumeService,
            volumeInfoService,
            changeWatcher,
            locationService,
            mountPointService,
            fileLauncher,
            searchService,
            sourceRegistry,
            credentialStore,
            sftpModule,
            ftpModule,
            enableBuiltInNetworkModules,
            configDirectory,
            clipboard,
            terminalScreenMode,
            fileMetadata,
            fileAttributesDialogFactory,
            runOptions,
            processesAndPorts,
            fileUsage,
            uriLauncher,
            applicationUpdateInstaller,
            additionalPlugins,
            networkTrafficMonitorFactory,
            initialPluginErrors).BuildAsynchronously(cancellationToken);
    }

    private static PreparedApplicationServices Prepare(
        ScreenRenderer screen,
        IFileSystemService fs,
        IShellService shell,
        IFileOperationService fileOps,
        IHistoryStore? history = null,
        AppSettingsAlias? settings = null,
        UserMenuStore? userMenu = null,
        Action? saveSettings = null,
        IVolumeService? volumeService = null,
        IVolumeInfoService? volumeInfoService = null,
        IFileSystemChangeWatcher? changeWatcher = null,
        IFileSystemLocationService? locationService = null,
        IVolumeMountPointService? mountPointService = null,
        IFileLauncher? fileLauncher = null,
        ISearchService? searchService = null,
        FilePanelSourceRegistry? sourceRegistry = null,
        ICredentialStore? credentialStore = null,
        SftpModule? sftpModule = null,
        FtpModule? ftpModule = null,
        bool enableBuiltInNetworkModules = true,
        string? configDirectory = null,
        ITextClipboard? clipboard = null,
        ITerminalScreenMode? terminalScreenMode = null,
        IFileMetadataService? fileMetadata = null,
        Func<IFileAttributesDialog>? fileAttributesDialogFactory = null,
        ApplicationRunOptions? runOptions = null,
        IProcessesAndPortsPlatformService? processesAndPorts = null,
        IFileUsagePlatformService? fileUsage = null,
        IUriLauncher? uriLauncher = null,
        IApplicationUpdateInstaller? applicationUpdateInstaller = null,
        IEnumerable<(PluginDescriptor Descriptor, ICSharpFarPlugin Plugin)>? additionalPlugins = null,
        Func<INetworkTrafficMonitor>? networkTrafficMonitorFactory = null,
        IReadOnlyList<string>? initialPluginErrors = null)
    {
        var effectiveRunOptions = runOptions ?? ApplicationRunOptions.Normal;
        IDiagnosticLog diagnosticLog = effectiveRunOptions.DiagnosticsEnabled
            ? new InMemoryDiagnosticLog()
            : DisabledDiagnosticLog.Instance;
        if (diagnosticLog.IsEnabled)
        {
            diagnosticLog.Write(
                DiagnosticCategory.Application,
                $"Diagnostics enabled. Mode={effectiveRunOptions.Mode}.");
        }

        var updateCheckService = new UpdateCheckService(diagnostics: diagnosticLog);
        IApplicationUpdateInstaller effectiveApplicationUpdateInstaller =
            applicationUpdateInstaller ??
            new MacOsHomebrewUpdateInstaller(new SystemProcessExecutor(), diagnosticLog);

        var core = CoreServicesFactory.Create(
            fs,
            history,
            settings,
            userMenu,
            volumeInfoService,
            mountPointService,
            fileLauncher,
            searchService,
            sourceRegistry,
            configDirectory,
            clipboard,
            effectiveRunOptions);
        var effectiveSettings = core.Settings;
        var effectiveSourceRegistry = core.SourceRegistry;
        var controller = core.PanelController;
        var effectiveHistory = core.History;
        var functionKeyBindingProvider = core.FunctionKeyBindingProvider;
        var session = core.Session;
        var effectiveConfigDirectory = core.ConfigDirectory;
        var fieldHistoryStore = new History.JsonSingleLineTextHistoryStore(effectiveConfigDirectory);
        var fieldHistoryRegistry = new SingleLineTextHistoryRegistry(fieldHistoryStore);
        var formFields = new FormFieldFactory(fieldHistoryRegistry);
        var effectiveSearchService = core.SearchService;
        var effectiveFileLauncher = core.FileLauncher;
        var effectiveUriLauncher = uriLauncher ?? new SystemUriLauncher();
        var effectiveClipboard = core.Clipboard;
        var effectiveUserMenu = core.UserMenu;
        var effectiveFileMetadata = fileMetadata ?? new FileMetadataService();
        var menuProvider = core.MenuProvider;
        var panelQuickSearch = new PanelQuickSearchController(
            controller,
            () => session.Panels.ActiveSide,
            () => session.App.WorkspaceMode == ApplicationWorkspaceMode.Panels,
            side => side == PanelSide.Left ? session.Panels.Left : session.Panels.Right,
            side => PanelWorkspaceController.CalculateVisibleRows(screen,
                side == PanelSide.Left ? session.Panels.LeftViewMode : session.Panels.RightViewMode,
                effectiveSettings.Panels.Options));
        var panelWorkspace = new PanelWorkspaceController(
            screen,
            session,
            panelQuickSearch,
            () => effectiveSettings.Panels.Options);
        var callbacks = new ApplicationServiceCallbacks();
        var commandNavigation = CommandServicesFactory.CreateNavigation(effectiveHistory, session);
        var commandCompletionController = commandNavigation.CommandCompletionController;
        var commandHistoryNavigator = commandNavigation.CommandHistoryNavigator;
        var commandLineInput = new CommandLineInputController(
            session.CommandLine,
            effectiveClipboard,
            commandHistoryNavigator,
            commandCompletionController,
            () => session.Ui.LastRenderViewport?.Size ?? screen.GetSize());
        var keyboardInputContext = new KeyboardInputContext
        {
            PanelController = controller,
            CommandLine = session.CommandLine.State,
            CopyCommandLineSelection = commandLineInput.CopySelection,
            PasteTextIntoCommandLine = _ => commandLineInput.Paste(),
            OnCommandLineTextEdited = commandLineInput.TextEdited,
            BrowseCommandHistory = commandLineInput.BrowseHistory,
            HideCommandCompletion = commandLineInput.HideCompletion,
            ResetCommandHistoryNavigation = commandLineInput.ResetHistory,
            SetActiveSide = panelWorkspace.SetActiveSide,
            LeftPanel = () => session.Panels.Left,
            RightPanel = () => session.Panels.Right,
            PanelOptions = () => effectiveSettings.Panels.Options,
            QuickView = () => session.App.QuickView,
            SetQuickView = quickView =>
            {
                if (quickView) session.App.FileUsage = false;
                session.App.QuickView = quickView;
            },
            SetRunning = running => session.App.Running = running,
        };
        var shortcutTextProvider = new CommandShortcutTextProvider(
            new DefaultKeyboardShortcutBindingProvider().GetBindings(),
            functionKeyBindingProvider.GetBindings());
        var menuLayoutService = new MenuLayoutService(shortcutTextProvider);
        var highlightState = new FileHighlightState(FileHighlightServiceFactory.Create(effectiveSettings));
        var pendingMenuCommands = new PendingMenuCommandQueue();
        var autoRefresh = new PanelAutoRefreshService(
            changeWatcher,
            controller,
            locationService,
            () => effectiveSettings.Panels.Options,
            panelWorkspace.GetPanelState,
            panelWorkspace.VisibleRows,
            (state, rows) => callbacks.SafeRefresh(state, rows));
        var pluginUiActions = new PluginUiActionQueue(autoRefresh.WakeInputLoop,
            error => diagnosticLog.WriteException(DiagnosticCategory.Plugin, error, "UI action"));
        var panelLoading = new PanelLoadingCoordinator(controller, effectiveSourceRegistry, pluginUiActions.Post,
            error => diagnosticLog.WriteException(DiagnosticCategory.Application, error, "Panel loading"));
        keyboardInputContext.CancelPanelLoad = side => panelLoading.Cancel(
            side == PanelSide.Left ? session.Panels.Left : session.Panels.Right);
        var directorySizes = new PanelDirectorySizeCoordinator(
            effectiveSourceRegistry,
            session.Panels.Left,
            session.Panels.Right,
            autoRefresh.WakeInputLoop);
        var panelSort = new PanelSortServiceFacade(
            controller,
            () => effectiveSettings.Panels.Options,
            panelQuickSearch.CloseForState);
        var panelNavigation = new PanelNavigationService(
            controller,
            effectiveHistory,
            () => effectiveSettings.Panels.Options,
            panelWorkspace.VisibleRows,
            panelQuickSearch.CloseForPanel,
            autoRefresh.StartWatching,
            effectiveSourceRegistry)
        {
            Loading = panelLoading,
            ResolveSide = state => ReferenceEquals(state, session.Panels.Left) ? PanelSide.Left : PanelSide.Right,
        };
        var keyboardInputRouter = new KeyboardInputRouter(keyboardInputContext);
        var mouseInputContext = new MouseInputContext
        {
            PanelController = controller,
            CommandLine = session.CommandLine.State,
            PasteTextIntoCommandLine = commandLineInput.Paste,
            ResetCommandHistoryNavigation = commandLineInput.ResetHistory,
            Ui = session.Ui,
            Mouse = session.Mouse,
            PanelOptions = () => effectiveSettings.Panels.Options,
            SetActiveSide = panelWorkspace.SetActiveSide,
            GetPanelState = panelWorkspace.GetPanelState,
        };
        var commandLineInputHandler = new ApplicationCommandLineInputHandler(mouseInputContext);
        var panelInputHandler = new ApplicationPanelInputHandler(mouseInputContext);
        var panelScrollbarInputHandler = new ApplicationPanelScrollbarInputHandler(mouseInputContext);
        var functionKeyBarInputHandler = new ApplicationFunctionKeyBarInputHandler(mouseInputContext);
        var directoryShortcutBarInputHandler = new ApplicationDirectoryShortcutBarInputHandler(mouseInputContext);
        var applicationInputDispatcher = new ApplicationInputDispatcher(
            keyboardInputRouter,
            commandLineInputHandler,
            panelInputHandler,
            panelScrollbarInputHandler,
            functionKeyBarInputHandler,
            directoryShortcutBarInputHandler,
            new ApplicationQuickViewInputHandler(mouseInputContext));
        var quickViewContent = new QuickViewContentLoader(effectiveSourceRegistry, pluginUiActions.Post);
        var rendering = RenderingServicesFactory.Create(
            screen,
            terminalScreenMode,
            session,
            controller,
            panelQuickSearch,
            panelWorkspace,
            autoRefresh,
            directorySizes,
            functionKeyBindingProvider,
            menuLayoutService,
            callbacks,
            effectiveSettings,
            highlightState,
            fileUsage ?? new UnsupportedFileUsagePlatformService(), quickViewContent);
        var terminalSurface = rendering.TerminalSurface;
        var commandLineRenderer = rendering.CommandLineRenderer;
        var renderCoordinator = rendering.RenderCoordinator;
        var composition = rendering.Composition;
        var applicationSurface = rendering.ApplicationSurface;
        var modalDialogs = rendering.ModalDialogs;
        var interactiveSurfaces = new InteractiveSurfaceHost(composition);
        var commandCompletionLayer = new CommandCompletionLayer(
            rendering.RenderContext,
            commandCompletionController,
            commandLineInput.HideCompletion,
            commandLineInput.ResetHistory);
        var panelQuickSearchLayer = new PanelQuickSearchLayer(
            rendering.RenderContext,
            commandLineInput.HideCompletion,
            commandLineInput.ResetHistory);
        var topMenu = new TopMenu(
            () => session.App.WorkspaceMode == ApplicationWorkspaceMode.Panels,
            () => rendering.RenderContext.BuildMenuDefinition(),
            () => MenuRenderOptionsFactory.Create(session.App.Palette),
            () => session.Panels.ActiveSide == PanelSide.Left ? "Left" : "Right",
            current => current switch
            {
                "Left" => "Right",
                "Right" => "Left",
                _ => session.Panels.ActiveSide == PanelSide.Left ? "Right" : "Left",
            },
            panelQuickSearch.Close,
            pendingMenuCommands.Enqueue,
            menuLayoutService);
        var applicationUiLayers = new ApplicationUiLayerScope(
            composition,
            commandCompletionLayer,
            panelQuickSearchLayer,
            topMenu);
        var quickViewDirectorySize = rendering.QuickViewDirectorySize;
        var fileUsagePanel = rendering.FileUsagePanel;
        ApplicationAuxiliaryInputBindings.Bind(
            keyboardInputContext,
            mouseInputContext,
            session,
            controller,
            effectiveSettings,
            autoRefresh,
            panelWorkspace,
            quickViewDirectorySize,
            fileUsagePanel,
            modalDialogs, panelNavigation);
        var dialogs = new DialogService(modalDialogs, formFields);
        Action? reportSettingsSave = SettingsSaveWithNotification(saveSettings, dialogs.Message);
        var searchResults = new PanelSearchResultsService(
            dialogs,
            controller,
            effectiveHistory,
            () => effectiveSettings.Panels.Options,
            panelWorkspace.PanelSideForState,
            panelWorkspace.VisibleRows,
            panelQuickSearch.CloseForState,
            panelQuickSearch.CloseForPanel,
            autoRefresh.StartWatching)
        {
            Navigation = panelNavigation,
        };
        var panelRefresh = new PanelRefreshService(
            controller,
            () => effectiveSettings.Panels.Options,
            panelWorkspace.VisibleRows,
            panelQuickSearch.CloseForState,
            state => panelNavigation.EnsureNestedRootParent(state, panelWorkspace.PanelSideForState(state)))
        {
            Loading = panelLoading,
            ResolveSide = panelWorkspace.PanelSideForState,
        };
        panelSort.Refresh = panelRefresh.SafeRefresh;
        callbacks.SafeRefresh = panelRefresh.SafeRefresh;
        panelRefresh.RefreshRequested = state =>
        {
            if (session.App.FileUsage && ReferenceEquals(state, panelWorkspace.ActiveState))
                fileUsagePanel.Refresh();
        };
        var panelFileViewer = new PanelFileViewerService(
            interactiveSurfaces,
            modalDialogs,
            dialogs,
            () => session.App.Palette,
            effectiveSourceRegistry,
            effectiveHistory,
            effectiveClipboard,
            formFields,
            effectiveSettings,
            controller,
            panelWorkspace.PanelSideForState,
            panelWorkspace.VisibleRows,
            panelRefresh.SafeRefresh,
            effectiveFileLauncher,
            effectiveUriLauncher);
        var externalConsoleCommandRunner = new ExternalConsoleCommandRunner(
            screen, terminalSurface, commandLineRenderer, session.App, session.CommandLine.State,
            () => panelRefresh.RefreshPanels(session.Panels.Left, session.Panels.Right));
        var panelFileOpener = new PanelFileOpener(
            effectiveFileLauncher,
            dialogs,
            () => session.App.Palette,
            panelFileViewer.ViewPanelFile,
            externalConsoleCommandRunner.Execute);
        var moduleUiServices = new ModuleUiServices
        {
            Screen = screen,
            ModalDialogs = modalDialogs,
            Palette = () => session.App.Palette.Ui,
            Fields = formFields,
            Dialogs = dialogs,
        };
        var moduleStartup = new ModuleStartupInfo
        {
            Ui = moduleUiServices,
            Settings = new ModuleSettingsService(effectiveConfigDirectory),
            Credentials = credentialStore,
            Panels = new ApplicationModulePanelHost(panelWorkspace,
                (side, panel) => callbacks.OpenModulePanel(side, panel),
                () => panelRefresh.RefreshPanels(session.Panels.Left, session.Panels.Right)),
        };

        var pluginApplication = new ApplicationPluginContext(
            effectiveRunOptions.Mode == ApplicationRunMode.Demo ? PluginRunMode.Demo : PluginRunMode.Normal,
            () => session.Panels.ActiveSide,
            () => session.Panels.ActiveSide == PanelSide.Left
                ? session.Panels.Left.CurrentDirectory : session.Panels.Right.CurrentDirectory);
        var pluginUi = new ApplicationPluginUi(moduleUiServices);
        var pluginRuntime = new NativePluginRuntime(
            pluginApplication,
            _ => new ApplicationPluginSettings(effectiveConfigDirectory),
            _ => pluginUi,
            descriptor => new ApplicationPluginCredentials(credentialStore, descriptor.Id),
            error => diagnosticLog.WriteException(DiagnosticCategory.Plugin, error, "Plugin provider cleanup"),
            (descriptor, error) => diagnosticLog.WriteException(
                DiagnosticCategory.Plugin, error, $"Plugin '{descriptor.Id}' initialization"),
            (descriptor, handlerId, error) => diagnosticLog.WriteException(
                DiagnosticCategory.Plugin, error, $"File opener '{descriptor.Id}/{handlerId}' CanOpen"));

        var pluginComposition = BuiltInPluginCompositionFactory.Create(
            enableBuiltInNetworkModules,
            moduleStartup,
            moduleUiServices,
            sftpModule,
            ftpModule,
            processesAndPorts,
            networkTrafficMonitorFactory);

        void ReleaseFailedPreparation()
        {
            applicationUiLayers.Dispose();
            directorySizes.Dispose();
            quickViewDirectorySize.Dispose();
            quickViewContent.Dispose();
            fileUsagePanel.Dispose();
        }

        try
        {
            if (additionalPlugins is not null)
                pluginComposition.AddRange(additionalPlugins);
        }
        catch
        {
            pluginRuntime.Abort();
            ReleaseFailedPreparation();
            throw;
        }

        // The final assembly closes over shared services, so both factories reuse
        // exactly the same preparation and finalization pipeline.
        var pluginFailures = new List<string>();
        if (initialPluginErrors is not null)
        {
            foreach (string error in initialPluginErrors)
            {
                string message = DiagnosticSanitizer.SanitizeText(error);
                pluginFailures.Add(message);
                if (diagnosticLog.IsEnabled)
                    diagnosticLog.Write(DiagnosticCategory.Plugin, message);
            }
        }
        ApplicationServices Finish()
        {
            var moduleCatalog = new NativeModuleCatalog(pluginRuntime);
            var modulePanelOpener = new ModulePanelOpener(
                moduleCatalog,
                effectiveSourceRegistry,
                controller,
                screen,
                dialogs,
                () => session.App.Palette,
                () => effectiveSettings.Panels.Options,
                side => side == PanelSide.Left ? session.Panels.Left : session.Panels.Right,
                panelWorkspace.SetActiveSide,
                quickView =>
                {
                    if (session.App.FileUsage)
                    {
                        session.App.FileUsage = false;
                        fileUsagePanel.Update(false, PanelSourceId.Local, null);
                    }
                    session.App.QuickView = quickView;
                },
                pluginUiActions.Post,
                error => diagnosticLog.WriteException(
                    DiagnosticCategory.Plugin, error, "Rejected plugin panel source cleanup"),
                navigation: panelNavigation,
                drainUiActions: pluginUiActions.Drain,
                reportOperationError: error => diagnosticLog.WriteException(
                    DiagnosticCategory.Plugin, error, "Plugin operation"));
            var workspaceModeController = new ApplicationWorkspaceModeController(
                screen,
                session,
                panelQuickSearch,
                commandCompletionController,
                commandHistoryNavigator,
                topMenu.Close,
                terminalSurface,
                composition);
            var commandServices = CommandServicesFactory.Create(
                screen,
                interactiveSurfaces,
                modalDialogs,
                dialogs,
                shell,
                fileOps,
                effectiveUriLauncher,
                effectiveSearchService,
                effectiveHistory,
                formFields,
                effectiveUserMenu,
                effectiveClipboard,
                effectiveSourceRegistry,
                effectiveSettings,
                session,
                menuProvider,
                controller,
                autoRefresh,
                directorySizes,
                panelRefresh,
                panelSort,
                panelNavigation,
                searchResults,
                panelQuickSearch,
                panelWorkspace,
                workspaceModeController,
                panelFileViewer,
                panelFileOpener,
                moduleCatalog,
                modulePanelOpener,
                terminalSurface,
                commandLineRenderer,
                commandCompletionController,
                commandHistoryNavigator,
                topMenu,
                reportSettingsSave,
                volumeService,
                effectiveFileMetadata,
                fileAttributesDialogFactory ?? (() => new FileAttributesDialog(
                    dialogs,
                    formFields,
                    canOpenSystemProperties: System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
                        System.Runtime.InteropServices.OSPlatform.Windows))),
                highlightState,
                diagnosticLog,
                updateCheckService,
                effectiveApplicationUpdateInstaller,
                externalConsoleCommandRunner);
            callbacks.OpenModulePanel = modulePanelOpener.OpenPanel;
            callbacks.CanExecuteFunctionKeyCommand = commandId => commandServices.CommandRegistry.CanExecute(commandId);
            var runtime = ApplicationRuntimeBuilder.Create(
                composition,
                screen,
                applicationSurface,
                applicationUiLayers,
                pendingMenuCommands,
                session,
                callbacks,
                autoRefresh,
                quickViewDirectorySize,
                fileUsagePanel,
                directorySizes,
                pluginUiActions,
                modulePanelOpener.CleanupUnusedTemporarySources,
                () => { quickViewContent.Dispose(); panelLoading.Dispose(); });

            rendering.RenderContext.BuildMenuDefinition = commandServices.BuildMenuDefinition;
            return new ApplicationServices
            {
                Screen = screen,
                PanelController = controller,
                CommandLineInput = commandLineInput,
                CommandCompletionController = commandCompletionController,
                CommandLineCommandExecutor = commandServices.CommandLineCommandExecutor,
                ExternalConsoleCommandRunner = commandServices.ExternalConsoleCommandRunner,
                PanelTargetResolver = commandServices.TargetResolver,
                ExternalPlugins = commandServices.ExternalPlugins,
                DiagnosticLog = diagnosticLog,
                History = effectiveHistory,
                UserMenu = effectiveUserMenu,
                DrainUiActions = pluginUiActions.Drain,
                Settings = effectiveSettings,
                Session = session,
                MenuProvider = menuProvider,
                Callbacks = callbacks,
                AutoRefresh = autoRefresh,
                PanelSort = panelSort,
                PanelNavigation = panelNavigation,
                SearchResults = searchResults,
                PanelRefresh = panelRefresh,
                PanelQuickSearch = panelQuickSearch,
                FileUsagePanel = fileUsagePanel,
                PanelWorkspace = panelWorkspace,
                WorkspaceModeController = workspaceModeController,
                PanelFileViewer = panelFileViewer,
                PanelFileOpener = panelFileOpener,
                ModuleCatalog = moduleCatalog,
                ModulePanelOpener = modulePanelOpener,
                CommandRegistry = commandServices.CommandRegistry,
                RenderContext = rendering.RenderContext,
                RenderCoordinator = renderCoordinator,
                CommandCompletionLayer = commandCompletionLayer,
                PanelQuickSearchLayer = panelQuickSearchLayer,
                TopMenu = topMenu,
                ApplicationSurface = applicationSurface,
                Composition = composition,
                ModalDialogs = modalDialogs,
                TerminalSurface = terminalSurface,
                Runtime = runtime,
                KeyboardInputContext = keyboardInputContext,
                KeyboardInputRouter = keyboardInputRouter,
                ApplicationInputDispatcher = applicationInputDispatcher,
                MouseInputContext = mouseInputContext,
                SaveSettings = reportSettingsSave,
                PluginRuntime = pluginRuntime,
                PluginUi = pluginUi,
                StartupPluginErrors = pluginFailures.ToArray(),
            };
        }

        return new PreparedApplicationServices(
            pluginRuntime, pluginComposition, pluginFailures, diagnosticLog, Finish, ReleaseFailedPreparation);
    }

    internal static Action? SettingsSaveWithNotification(Action? save, Action<string, string> showMessage)
    {
        if (save is null) return null;
        return () =>
        {
            try { save(); }
            catch (SettingsPersistenceException error)
            {
                showMessage("Settings", "Changes are active in this session but were not saved. " + error.Message);
            }
        };
    }
}
