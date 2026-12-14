using CSharpFar.App.Highlighting;
using CSharpFar.App.AutoRefresh;
using CSharpFar.App.FunctionKeys;
using CSharpFar.App.Input;
using CSharpFar.App.Menu;
using CSharpFar.App.Panels;
using CSharpFar.App.Rendering;
using CSharpFar.App.State;
using CSharpFar.App.Viewer;
using CSharpFar.Console;
using CSharpFar.Console.Models;
using CSharpFar.Core.Controllers;
using CSharpFar.Core.Highlighting;
using CSharpFar.Core.Menu;
using CSharpFar.Platform.Abstractions;
using CSharpFar.Ui;
using AppSettingsAlias = CSharpFar.Core.Models.AppSettings;

namespace CSharpFar.App.Bootstrap;

internal static class RenderingServicesFactory
{
    public static RenderingServices Create(
        ScreenRenderer screen,
        ITerminalScreenMode? terminalScreenMode,
        ApplicationSession session,
        PanelController controller,
        PanelQuickSearchController panelQuickSearch,
        PanelWorkspaceController panelWorkspace,
        PanelAutoRefreshService autoRefresh,
        PanelDirectorySizeCoordinator directorySizes,
        DefaultFunctionKeyBindingProvider functionKeyBindingProvider,
        MenuLayoutService menuLayoutService,
        ApplicationServiceCallbacks callbacks,
        AppSettingsAlias settings,
        FileHighlightState highlightState,
        IFileUsagePlatformService fileUsage, QuickViewContentLoader quickViewContent)
    {
        var panelWorkspaceRenderer = new ApplicationPanelWorkspaceRenderer(
            () => session.App.Palette,
            controller,
            () => highlightState.Current,
            () => settings.Panels.Options,
            directorySizes, quickViewContent);
        var clockRenderer = new ClockRenderer(() => session.App.Palette);
        var functionKeyBarRenderer = new ApplicationFunctionKeyBarRenderer(
            functionKeyBindingProvider.GetBindings(),
            commandId => callbacks.CanExecuteFunctionKeyCommand(commandId),
            binding => binding.CommandId == FunctionKeyCommandIds.View &&
                controller.CurrentItem(panelWorkspace.ActiveState) is { IsDirectory: true }
                    ? "DirSz"
                    : binding.Label);
        var commandLineRenderer = new ApplicationCommandLineRenderer(
            () => session.App.Palette);
        if (terminalScreenMode is IGuardedTerminalOverlay guardedOverlay)
            guardedOverlay.Configure(settings.Application.KittyScreenCaptureEnabled);
        var shellUnderlay = new ShellUnderlayService(screen);
        var terminalSurface = new TerminalSurfaceController(
            screen,
            terminalScreenMode,
            shellUnderlay,
            session.Ui,
            () => session.App.WorkspaceMode);
        var quickViewDirectorySize = new QuickViewDirectorySizeController(autoRefresh.WakeInputLoop);
        var fileUsagePanel = new FileUsagePanelController(fileUsage, autoRefresh.WakeInputLoop);
        var renderContext = new ApplicationRenderContext
        {
            TerminalSurface = terminalSurface,
            PanelController = controller,
            App = session.App,
            Ui = session.Ui,
            PanelQuickSearch = panelQuickSearch,
            CommandLine = session.CommandLine.State,
            CommandCompletion = session.CommandLine.Completion,
            LeftPanel = () => session.Panels.Left,
            RightPanel = () => session.Panels.Right,
            ActiveSide = () => panelWorkspace.ActiveSide,
            ActiveState = () => panelWorkspace.ActiveState,
            LeftViewMode = () => session.Panels.LeftViewMode,
            RightViewMode = () => session.Panels.RightViewMode,
            FunctionKeyLayer = () => session.FunctionKeyLayer,
            DirectoryShortcuts = () => settings.DirectoryShortcuts,
            QuickViewDirectorySize = quickViewDirectorySize,
            FileUsagePanel = fileUsagePanel,
            BuildMenuDefinition = () => new MenuBarDefinition { Items = [] },
        };
        var renderCoordinator = new ApplicationRenderCoordinator(
            renderContext,
            panelWorkspaceRenderer,
            clockRenderer,
            functionKeyBarRenderer,
            commandLineRenderer);
        var composition = new UiCompositionHost(screen);
        var applicationSurface = new ApplicationUiSurface(screen, renderContext, renderCoordinator);
        composition.SetRootSurface(applicationSurface);
        var modalDialogs = new ModalDialogHost(composition);

        return new RenderingServices(
            commandLineRenderer,
            terminalSurface,
            quickViewDirectorySize,
            fileUsagePanel,
            renderContext,
            renderCoordinator,
            applicationSurface,
            composition,
            modalDialogs);
    }
}

internal sealed record RenderingServices(
    ApplicationCommandLineRenderer CommandLineRenderer,
    TerminalSurfaceController TerminalSurface,
    QuickViewDirectorySizeController QuickViewDirectorySize,
    FileUsagePanelController FileUsagePanel,
    ApplicationRenderContext RenderContext,
    ApplicationRenderCoordinator RenderCoordinator,
    ApplicationUiSurface ApplicationSurface,
    UiCompositionHost Composition,
    ModalDialogHost ModalDialogs);
