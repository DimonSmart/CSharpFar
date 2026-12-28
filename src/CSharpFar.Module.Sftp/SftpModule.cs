using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;
using CSharpFar.Module.Abstractions;
using CSharpFar.Plugin.Abstractions;
using CSharpFar.Ui;

namespace CSharpFar.Module.Sftp;

public sealed class SftpModule : ICSharpFarPlugin
{
    public ValueTask InitializeAsync(IPluginHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(host);
        host.RegisterCommand(new PluginCommandDescriptor
        {
            Id = "open-connections",
            Title = "SFTP connections",
            ExecuteAsync = (context, _) => ValueTask.FromResult(
                ModulePluginBridge.ToCommandResult(OpenFromMenu(context.TargetPanelSide))),
        });
        host.RegisterMenuItem(new PluginMenuItemDescriptor
        {
            Id = SftpModuleIds.MenuActionId.ToString("D"),
            ActionId = SftpModuleIds.MenuActionId,
            Title = "SFTP...",
            HotKey = 'S',
            CommandId = "open-connections",
        });
        host.RegisterMenuItem(new PluginMenuItemDescriptor
        {
            Id = SftpModuleIds.DiskActionId.ToString("D"),
            ActionId = SftpModuleIds.DiskActionId,
            Title = "SFTP",
            CommandId = "open-connections",
            Placement = PluginMenuPlacement.Disk,
        });
        host.RegisterCommandPrefix("sftp", "open-connections");
        host.RegisterPanelProvider(new ModuleConnectionPanelProvider(
            "connections", "SFTP", OpenFromMenu));
        return ValueTask.CompletedTask;
    }

    private ModuleStartupInfo? _startupInfo;
    private ISftpConnectionStore? _connectionStore;

    public void Initialize(ModuleStartupInfo startupInfo)
    {
        ArgumentNullException.ThrowIfNull(startupInfo);

        _startupInfo = startupInfo;
        _connectionStore = new SftpConnectionStore(
            startupInfo.Settings.GetSettingsDirectory(SftpModuleIds.ModuleId));
    }

    public ModuleActionResult OpenFromMenu(PanelSide panelSide) =>
        OpenConnectionManager(panelSide);

    public ModuleActionResult OpenFromDiskMenu(PanelSide panelSide) =>
        OpenConnectionManager(panelSide);

    public ModuleActionResult OpenFromCommandLine(PanelSide panelSide, string commandLine)
    {
        _ = commandLine;
        return OpenConnectionManager(panelSide);
    }

    private ModuleStartupInfo StartupInfo =>
        _startupInfo ?? throw new InvalidOperationException("SFTP module startup info was not set.");

    private ISftpConnectionStore ConnectionStore =>
        _connectionStore ?? throw new InvalidOperationException("SFTP connection store was not initialized.");

    private ICredentialStore CredentialStore =>
        StartupInfo.Credentials ?? throw new InvalidOperationException("Credential storage is not configured.");

    private ModuleActionResult OpenConnectionManager(PanelSide side)
    {
        try { return OpenConnectionManagerCore(side); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Credential-vault or metadata failures must be visible to the
            // user rather than silently reading or persisting a plaintext secret.
            return ModuleActionResult.Failed(error.Message);
        }
    }

    private ModuleActionResult OpenConnectionManagerCore(PanelSide side)
    {
        if (!EnsureStorage(out string? storageError))
            return ModuleActionResult.Failed(storageError);

        while (true)
        {
            var connections = ConnectionStore.Load();
            var result = new SftpConnectionManagerDialog(StartupInfo.Ui.Dialogs).Show(connections);
            if (result is null)
                return ModuleActionResult.Completed();

            switch (result.Action)
            {
                case SftpConnectionManagerAction.QuickConnect:
                    if (ShowConnectionEditor(null, saveConnectionByDefault: false, allowTemporaryConnection: true) is { } quick)
                    {
                        return OpenConnection(
                            side, quick.Connection, quick.Password,
                            isTemporary: !quick.SaveConnection,
                            onPanelOpened: quick.SaveConnection ? () => SaveConnectionResult(quick) : null);
                    }
                    break;
                case SftpConnectionManagerAction.Create:
                    if (ShowConnectionEditor(null, saveConnectionByDefault: true, allowTemporaryConnection: false) is { } created)
                        SaveConnectionResult(created);
                    break;
                case SftpConnectionManagerAction.Edit:
                    if (result.Connection is not null &&
                        ShowConnectionEditor(result.Connection, saveConnectionByDefault: true, allowTemporaryConnection: false) is { } edited)
                    {
                        SaveConnectionResult(edited);
                    }
                    break;
                case SftpConnectionManagerAction.Delete:
                    if (result.Connection is not null)
                        DeleteConnection(result.Connection);
                    break;
                case SftpConnectionManagerAction.Connect:
                    if (result.Connection is not null)
                        return OpenSavedConnection(side, result.Connection);
                    break;
            }
        }
    }

    private ModuleActionResult OpenSavedConnection(PanelSide side, SftpConnectionInfo connection)
    {
        string? password = connection.CredentialId is not null
            ? CredentialStore.TryReadPassword(connection.CredentialId)
            : null;

        if (password is null || string.IsNullOrWhiteSpace(connection.ExpectedHostKeyFingerprint))
        {
            var result = ShowConnectionEditor(
                connection,
                saveConnectionByDefault: true,
                allowTemporaryConnection: false);
            if (result is null)
                return ModuleActionResult.Completed();

            var openResult = OpenConnection(side, result.Connection, result.Password);
            if (openResult.Kind == ModuleActionResultKind.OpenedPanel)
                SaveConnectionResult(result);
            return openResult;
        }

        return OpenConnection(side, connection, password);
    }

    private ModuleActionResult OpenConnection(
        PanelSide side, SftpConnectionInfo connection, string password,
        bool isTemporary = false, Action? onPanelOpened = null)
    {
        _ = side;
        return ModuleActionResult.OpenedPanel(new SftpFilePanelSource(connection, password, isTemporary: isTemporary, onPanelOpened: onPanelOpened));
    }

    private SftpConnectionDialogResult? ShowConnectionEditor(
        SftpConnectionInfo? connection,
        bool saveConnectionByDefault,
        bool allowTemporaryConnection)
    {
        string? savedPassword = connection?.CredentialId is not null
            ? CredentialStore.TryReadPassword(connection.CredentialId)
            : null;

        return new SftpConnectionDialog(StartupInfo.Ui.Dialogs, StartupInfo.Ui.Fields).Show(
            new SftpConnectionDialogRequest(
                connection,
                savedPassword,
                saveConnectionByDefault,
                allowTemporaryConnection),
            ValidateConnection);
    }

    private SftpConnectionDialogValidationResult ValidateConnection(SftpConnectionDialogResult result)
    {
        try
        {
            return StartupInfo.Ui.Dialogs.Operation<string, SftpConnectionDialogValidationResult, SftpConnectionDialogValidationResult>(
                new OperationDialogDefinition<string, SftpConnectionDialogValidationResult, SftpConnectionDialogValidationResult>
                {
                    Title = "Checking connection", PreferredWidth = 54, PreferredHeight = 8,
                    MinWidth = 30, MinHeight = 8,
                    Operation = token => ValidateConnectionAsync(result, token),
                    Synchronize = () => new OperationDialogState<string>(status: "Checking connection... (Esc to cancel)"),
                    HandleCancel = () => OperationDialogOutcome<SftpConnectionDialogValidationResult>.Complete(SftpConnectionDialogValidationResult.Error("Connection check cancelled.")),
                    HandleOperationCompleted = value => OperationDialogOutcome<SftpConnectionDialogValidationResult>.Complete(value),
                    Complete = value => value,
                });
        }
        catch (OperationCanceledException) { return SftpConnectionDialogValidationResult.Error("Connection check cancelled."); }
    }

    private async Task<SftpConnectionDialogValidationResult> ValidateConnectionAsync(SftpConnectionDialogResult result, CancellationToken token)
    {
        if (result.SavePassword && !result.SaveConnection)
            return SftpConnectionDialogValidationResult.Error("Password can be saved only with a saved connection.");

        if (string.IsNullOrWhiteSpace(result.Connection.ExpectedHostKeyFingerprint))
        {
            string? fingerprint = null;
            using var untrustedProbe = new SftpFilePanelSource(
                result.Connection with { ExpectedHostKeyFingerprint = null },
                result.Password,
                acceptHostKey: (_, hostKeyFingerprint) =>
                {
                    fingerprint = hostKeyFingerprint;
                    return false;
                });
            try
            {
                _ = await untrustedProbe.GetItemAsync(result.Connection.RemoteRootPath, token).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                return fingerprint is null
                    ? SftpConnectionDialogValidationResult.Error(ex.Message)
                    : SftpConnectionDialogValidationResult.RequireHostKeyTrust(fingerprint);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException)
            {
                return SftpConnectionDialogValidationResult.Error(ex.Message);
            }
        }

        try
        {
            using var source = new SftpFilePanelSource(result.Connection, result.Password);
            _ = await source.GetItemAsync(result.Connection.RemoteRootPath, token).ConfigureAwait(false);
            return SftpConnectionDialogValidationResult.Accepted();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return SftpConnectionDialogValidationResult.Error(ex.Message);
        }
    }

    private void SaveConnectionResult(SftpConnectionDialogResult result)
    {
        if (!result.SaveConnection)
            return;

        if (result.SavePassword && result.Connection.CredentialId is not null)
        {
            CredentialStore.SavePassword(result.Connection.CredentialId, result.Password);
            SaveConnection(result.Connection);
        }
        else
        {
            SaveConnection(result.Connection, result.PreviousCredentialId);
        }
    }

    private void SaveConnection(SftpConnectionInfo connection, string? credentialToRemove = null)
    {
        var previous = ConnectionStore.Load().ToArray();
        var connections = previous.ToList();
        int index = connections.FindIndex(c => string.Equals(c.Id, connection.Id, StringComparison.Ordinal));
        if (index >= 0)
            connections[index] = connection;
        else
            connections.Add(connection);

        SavedConnectionPersistence.SaveThenRemoveCredential(previous, connections,
            ConnectionStore.Load, ConnectionStore.Save, CredentialStore, credentialToRemove);
    }

    private void DeleteConnection(SftpConnectionInfo connection)
    {
        if (!StartupInfo.Ui.Confirm("SFTP", "Delete saved connection?", connection.DisplayName))
            return;

        var previous = ConnectionStore.Load().ToArray();
        var connections = previous
            .Where(item => !string.Equals(item.Id, connection.Id, StringComparison.Ordinal))
            .ToArray();
        SavedConnectionPersistence.SaveThenRemoveCredential(previous, connections,
            ConnectionStore.Load, ConnectionStore.Save, CredentialStore, connection.CredentialId);
    }

    private bool EnsureStorage(out string error)
    {
        if (_connectionStore is not null && StartupInfo.Credentials is not null)
        {
            error = string.Empty;
            return true;
        }

        error = "SFTP connection storage is not configured.";
        return false;
    }
}
