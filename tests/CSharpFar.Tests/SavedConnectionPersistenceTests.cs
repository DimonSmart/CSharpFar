using CSharpFar.Console;
using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;
using CSharpFar.Module.Abstractions;
using CSharpFar.Tests.Fakes;

namespace CSharpFar.Tests;

public sealed class SavedConnectionPersistenceTests
{
    [Fact]
    public void MetadataFailureDoesNotDeleteReferencedCredential()
    {
        var credentials = new FakeCredentials();
        string[] previous = ["connection with saved password"];

        Assert.Throws<IOException>(() =>
            SavedConnectionPersistence.SaveThenRemoveCredential(previous, Array.Empty<string>(),
                () => previous, _ => throw new IOException("Stale metadata or failed publication."),
                credentials, "secret-id"));

        Assert.Equal(0, credentials.DeleteCalls);
        Assert.Equal("known-password", credentials.TryReadPassword("secret-id"));
    }

    [Fact]
    public void VaultFailureRestoresMetadataWhenUnchanged()
    {
        var credentials = new FakeCredentials { OnDelete = () => throw new IOException("Vault locked.") };
        IReadOnlyList<string> persisted = ["connection with saved password"];
        var previous = persisted;

        IOException error = Assert.Throws<IOException>(() =>
            SavedConnectionPersistence.SaveThenRemoveCredential(previous, Array.Empty<string>(),
                () => persisted, updated => persisted = updated,
                credentials, "secret-id"));

        Assert.Contains("metadata was restored", error.Message);
        Assert.Equal(previous, persisted);
        Assert.Equal("known-password", credentials.TryReadPassword("secret-id"));
    }

    [Fact]
    public void VaultFailureDoesNotRestoreOverConcurrentMetadataEdit()
    {
        IReadOnlyList<string> persisted = ["old connection"];
        var previous = persisted;
        var credentials = new FakeCredentials
        {
            OnDelete = () =>
            {
                persisted = ["new concurrent connection"];
                throw new IOException("Vault locked.");
            },
        };

        IOException error = Assert.Throws<IOException>(() =>
            SavedConnectionPersistence.SaveThenRemoveCredential(previous, Array.Empty<string>(),
                () => persisted, updated => persisted = updated,
                credentials, "secret-id"));

        Assert.Contains("or restore", error.Message);
        Assert.Equal(new[] { "new concurrent connection" }, persisted);
        Assert.Equal("known-password", credentials.TryReadPassword("secret-id"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConnectionManagerPublishesRemovalBeforeVaultCleanup(bool ftp)
    {
        string root = Path.Combine(Path.GetTempPath(), "credential-order-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var config = new ModuleSettingsService(root);
            var credentials = new FakeCredentials();
            var driver = new FakeConsoleDriver(100, 30);
            driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Delete, false, false, false));
            driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Enter, false, false, false));
            driver.EnqueueKey(new ConsoleKeyInfo('\0', ConsoleKey.Escape, false, false, false));
            var host = UiTestHost.Create(driver);
            var fields = new FormFieldFactory(TextFieldHistoryTestProvider.Create());
            var startup = new ModuleStartupInfo
            {
                Settings = config,
                Credentials = credentials,
                Panels = null!, // This connection-manager action does not open or use a panel.
                Ui = new ModuleUiServices
                {
                    Screen = host.Screen, ModalDialogs = host.ModalDialogs,
                    Fields = fields, Dialogs = new DialogService(host.ModalDialogs, fields),
                    Palette = () => new ConsolePalette { Name = "Test" },
                },
            };

            if (ftp)
            {
                var concurrent = new FtpConnectionStore(config.GetSettingsDirectory(FtpModuleIds.ModuleId));
                var original = new FtpConnectionInfo { Id = "old", DisplayName = "old", Host = "test", Username = "user", CredentialId = "secret-id" };
                concurrent.Save([original]);
                credentials.OnDelete = () =>
                {
                    Assert.Empty(concurrent.Load());
                    concurrent.Save([original with { Id = "new-other", CredentialId = null }]);
                };
                var module = new FtpModule();
                module.Initialize(startup);
                Assert.Equal(ModuleActionResultKind.Completed, module.OpenFromMenu(PanelSide.Left).Kind);
                Assert.Equal("new-other", Assert.Single(concurrent.Load()).Id);
            }
            else
            {
                var concurrent = new SftpConnectionStore(config.GetSettingsDirectory(SftpModuleIds.ModuleId));
                var original = new SftpConnectionInfo { Id = "old", DisplayName = "old", Host = "test", Username = "user", CredentialId = "secret-id" };
                concurrent.Save([original]);
                credentials.OnDelete = () =>
                {
                    Assert.Empty(concurrent.Load());
                    concurrent.Save([original with { Id = "new-other", CredentialId = null }]);
                };
                var module = new SftpModule();
                module.Initialize(startup);
                Assert.Equal(ModuleActionResultKind.Completed, module.OpenFromMenu(PanelSide.Left).Kind);
                Assert.Equal("new-other", Assert.Single(concurrent.Load()).Id);
            }

            Assert.Equal(1, credentials.DeleteCalls);
            Assert.Null(credentials.TryReadPassword("secret-id"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class FakeCredentials : ICredentialStore
    {
        private string? _password = "known-password";
        public int DeleteCalls { get; private set; }
        public Action? OnDelete { get; set; }
        public void SavePassword(string credentialId, string password) => _password = password;
        public string? TryReadPassword(string credentialId) => _password;
        public void DeletePassword(string credentialId)
        {
            DeleteCalls++;
            OnDelete?.Invoke();
            _password = null;
        }
    }
}
