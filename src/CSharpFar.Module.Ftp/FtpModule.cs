using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;
using CSharpFar.Module.Abstractions;
using CSharpFar.Plugin.Abstractions;
using CSharpFar.Ui;

namespace CSharpFar.Module.Ftp;

public sealed class FtpModule : ICSharpFarPlugin
{
    public ValueTask InitializeAsync(IPluginHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(host);
        host.RegisterCommand(new PluginCommandDescriptor
        {
            Id = "open-connections",
            Title = "FTP/FTPS connections",
            ExecuteAsync = (context, _) => ValueTask.FromResult(
                ModulePluginBridge.ToCommandResult(OpenFromMenu(context.TargetPanelSide))),
        });
        host.RegisterMenuItem(new PluginMenuItemDescriptor
        {
            Id = FtpModuleIds.MenuActionId.ToString("D"),
            ActionId = FtpModuleIds.MenuActionId,
            Title = "FTP/FTPS...",
            HotKey = 'F',
            CommandId = "open-connections",
        });
        host.RegisterMenuItem(new PluginMenuItemDescriptor
        {
            Id = FtpModuleIds.DiskActionId.ToString("D"),
            ActionId = FtpModuleIds.DiskActionId,
            Title = "FTP/FTPS",
            CommandId = "open-connections",
            Placement = PluginMenuPlacement.Disk,
        });
        host.RegisterCommandPrefix("ftp", "open-connections");
        host.RegisterCommandPrefix("ftps", "open-connections");
        host.RegisterPanelProvider(new ModuleConnectionPanelProvider(
            "connections", "FTP/FTPS", OpenFromMenu));
        return ValueTask.CompletedTask;
    }

    private ModuleStartupInfo? _startupInfo;
    private IFtpConnectionStore? _connectionStore;

    public void Initialize(ModuleStartupInfo startupInfo)
    {
        ArgumentNullException.ThrowIfNull(startupInfo);

        _startupInfo = startupInfo;
        _connectionStore = new FtpConnectionStore(
            startupInfo.Settings.GetSettingsDirectory(FtpModuleIds.ModuleId));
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
        _startupInfo ?? throw new InvalidOperationException("FTP module startup info was not set.");

    private IFtpConnectionStore ConnectionStore =>
        _connectionStore ?? throw new InvalidOperationException("FTP connection store was not initialized.");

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
            var result = new FtpConnectionManagerDialog(StartupInfo.Ui.Dialogs).Show(connections);
            if (result is null)
                return ModuleActionResult.Completed();

            switch (result.Action)
            {
                case FtpConnectionManagerAction.QuickConnect:
                    if (ShowConnectionEditor(null, saveConnectionByDefault: false, allowTemporaryConnection: true) is { } quick)
                    {
                        return OpenConnection(
                            side, quick.Connection, quick.Password,
                            isTemporary: !quick.SaveConnection,
                            onPanelOpened: quick.SaveConnection ? () => SaveConnectionResult(quick) : null);
                    }
                    break;
                case FtpConnectionManagerAction.Create:
                    if (ShowConnectionEditor(null, saveConnectionByDefault: true, allowTemporaryConnection: false) is { } created)
                        SaveConnectionResult(created);
                    break;
                case FtpConnectionManagerAction.Edit:
                    if (result.Connection is not null &&
                        ShowConnectionEditor(result.Connection, saveConnectionByDefault: true, allowTemporaryConnection: false) is { } edited)
                    {
                        SaveConnectionResult(edited);
                    }
                    break;
                case FtpConnectionManagerAction.Delete:
                    if (result.Connection is not null)
                        DeleteConnection(result.Connection);
                    break;
                case FtpConnectionManagerAction.Connect:
                    if (result.Connection is not null)
                        return OpenSavedConnection(side, result.Connection);
                    break;
            }
        }
    }

    private ModuleActionResult OpenSavedConnection(PanelSide side, FtpConnectionInfo connection)
    {
        string? password = connection.CredentialId is not null
            ? CredentialStore.TryReadPassword(connection.CredentialId)
            : null;

        if (password is null || RequiresCertificateFingerprint(connection))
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

    private static ModuleActionResult OpenConnection(
        PanelSide side, FtpConnectionInfo connection, string password,
        bool isTemporary = false, Action? onPanelOpened = null)
    {
        _ = side;
        return ModuleActionResult.OpenedPanel(new FtpFilePanelSource(connection, password, isTemporary: isTemporary, onPanelOpened: onPanelOpened));
    }

    private FtpConnectionDialogResult? ShowConnectionEditor(
        FtpConnectionInfo? connection,
        bool saveConnectionByDefault,
        bool allowTemporaryConnection)
    {
        string? savedPassword = connection?.CredentialId is not null
            ? CredentialStore.TryReadPassword(connection.CredentialId)
            : null;

        return new FtpConnectionDialog(StartupInfo.Ui.Dialogs, StartupInfo.Ui.Fields).Show(
            new FtpConnectionDialogRequest(
                connection,
                savedPassword,
                saveConnectionByDefault,
                allowTemporaryConnection),
            ValidateConnection);
    }

    private FtpConnectionDialogValidationResult ValidateConnection(FtpConnectionDialogResult result)
    {
        try
        {
            return StartupInfo.Ui.Dialogs.Operation<string, FtpConnectionDialogValidationResult, FtpConnectionDialogValidationResult>(
                new OperationDialogDefinition<string, FtpConnectionDialogValidationResult, FtpConnectionDialogValidationResult>
                {
                    Title = "Checking connection", PreferredWidth = 54, PreferredHeight = 8,
                    MinWidth = 30, MinHeight = 8,
                    Operation = token => ValidateConnectionAsync(result, token),
                    Synchronize = () => new OperationDialogState<string>(status: "Checking connection... (Esc to cancel)"),
                    HandleCancel = () => OperationDialogOutcome<FtpConnectionDialogValidationResult>.Complete(FtpConnectionDialogValidationResult.Error("Connection check cancelled.")),
                    HandleOperationCompleted = value => OperationDialogOutcome<FtpConnectionDialogValidationResult>.Complete(value),
                    Complete = value => value,
                });
        }
        catch (OperationCanceledException) { return FtpConnectionDialogValidationResult.Error("Connection check cancelled."); }
    }

    private async Task<FtpConnectionDialogValidationResult> ValidateConnectionAsync(FtpConnectionDialogResult result, CancellationToken token)
    {
        if (result.SavePassword && !result.SaveConnection)
            return FtpConnectionDialogValidationResult.Error("Password can be saved only with a saved connection.");

        try
        {
            FtpFilePanelSource.ValidateActiveModeLocalPortRange(result.Connection);
        }
        catch (ArgumentException ex)
        {
            return FtpConnectionDialogValidationResult.Error(ex.Message);
        }

        if (RequiresCertificateFingerprint(result.Connection))
        {
            string? fingerprint = null;
            using var untrustedProbe = new FtpFilePanelSource(
                result.Connection with { ExpectedTlsCertificateFingerprint = null },
                result.Password,
                acceptCertificate: (_, certificateFingerprint) =>
                {
                    fingerprint = certificateFingerprint;
                    return false;
                });
            try
            {
                _ = await untrustedProbe.GetItemAsync(result.Connection.RemoteRootPath, token).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                return fingerprint is null
                    ? FtpConnectionDialogValidationResult.Error(ex.Message)
                    : FtpConnectionDialogValidationResult.RequireCertificateTrust(fingerprint);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                return FtpConnectionDialogValidationResult.Error(ex.Message);
            }
        }

        try
        {
            using var source = new FtpFilePanelSource(result.Connection, result.Password);
            _ = await source.GetItemAsync(result.Connection.RemoteRootPath, token).ConfigureAwait(false);
            return FtpConnectionDialogValidationResult.Accepted();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return FtpConnectionDialogValidationResult.Error(ex.Message);
        }
    }

    private void SaveConnectionResult(FtpConnectionDialogResult result)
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

    private void SaveConnection(FtpConnectionInfo connection, string? credentialToRemove = null)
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

    private void DeleteConnection(FtpConnectionInfo connection)
    {
        if (!StartupInfo.Ui.Confirm("FTP/FTPS", "Delete saved connection?", connection.DisplayName))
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

        error = "FTP/FTPS connection storage is not configured.";
        return false;
    }

    private static bool RequiresCertificateFingerprint(FtpConnectionInfo connection) =>
        connection.SecurityMode != FtpConnectionSecurityMode.PlainFtp &&
        string.IsNullOrWhiteSpace(connection.ExpectedTlsCertificateFingerprint);
}
