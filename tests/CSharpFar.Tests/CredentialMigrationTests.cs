using CSharpFar.Core.Abstractions;
using CSharpFar.FileSystem;
using CSharpFar.Platform.Linux;
using CSharpFar.Platform.MacOs;

namespace CSharpFar.Tests;

public sealed class CredentialMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CSharpFar-vault-test-" + Guid.NewGuid().ToString("N"));
    private const string Id = "old-unprefixed-sftp-id";
    private const string Password = "password \u00e9\nsecond line\0end";

    public CredentialMigrationTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string LegacyFile(string id = Id) => Path.Combine(_root, "credentials", id + ".txt");

    private void CreateLegacy(string password = Password)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LegacyFile())!);
        File.WriteAllText(LegacyFile(), password);
    }

    [Fact]
    public void LegacyMigrationDoesNotRemovePlaintextUntilVaultReadbackMatches()
    {
        CreateLegacy();
        var vault = new TestVault
        {
            BeforeRead = () => Assert.True(File.Exists(LegacyFile())),
        };
        var store = new MigratingCredentialStore(vault, new FileCredentialStore(_root));

        Assert.Equal(Password, store.TryReadPassword(Id));
        Assert.Equal(Password, vault.Stored);
        Assert.Equal(1, vault.Saves);
        Assert.False(File.Exists(LegacyFile()));
        vault.BeforeRead = null;
        Assert.Equal(Password, store.TryReadPassword(Id));
    }

    [Theory]
    [InlineData("read unavailable")]
    [InlineData("save unavailable")]
    [InlineData("unverified save")]
    public void FailedMigrationRetainsLegacyAndNeverReturnsItAsFallback(string failure)
    {
        CreateLegacy();
        var vault = new TestVault { Failure = failure };
        var store = new MigratingCredentialStore(vault, new FileCredentialStore(_root));

        Assert.Throws<IOException>(() => store.TryReadPassword(Id));

        Assert.Equal(Password, File.ReadAllText(LegacyFile()));
    }

    [Fact]
    public void ExistingDifferentVaultValueDoesNotSilentlyDiscardLegacy()
    {
        CreateLegacy();
        var vault = new TestVault { Stored = "new secure value" };
        var store = new MigratingCredentialStore(vault, new FileCredentialStore(_root));

        Assert.Throws<IOException>(() => store.TryReadPassword(Id));
        Assert.Equal(Password, File.ReadAllText(LegacyFile()));
        Assert.Equal(0, vault.Saves);

        // Explicitly re-saving is a user decision; it publishes and verifies
        // the desired secure value before removing the older plaintext.
        store.SavePassword(Id, "chosen");
        Assert.Equal("chosen", store.TryReadPassword(Id));
        Assert.False(File.Exists(LegacyFile()));
    }

    [Fact]
    public void ExplicitSaveNeverCreatesNewPlaintextCredential()
    {
        var vault = new TestVault();
        var store = new MigratingCredentialStore(vault, new FileCredentialStore(_root));

        store.SavePassword(Id, Password);
        Assert.Equal(Password, store.TryReadPassword(Id));
        Assert.False(Directory.Exists(Path.Combine(_root, "credentials")));

        vault.Failure = "save unavailable";
        Assert.Throws<IOException>(() => store.SavePassword(Id, "new value"));
        Assert.False(Directory.Exists(Path.Combine(_root, "credentials")));
        Assert.Throws<IOException>(() => new FileCredentialStore(_root).SavePassword(Id, "never"));
    }

    [Fact]
    public void ConcurrentLegacyChangeIsNotDeletedAfterSecureSave()
    {
        CreateLegacy();
        var vault = new TestVault { AfterSave = () => File.WriteAllText(LegacyFile(), "modified") };
        var store = new MigratingCredentialStore(vault, new FileCredentialStore(_root));

        Assert.Throws<IOException>(() => store.TryReadPassword(Id));

        Assert.Equal(Password, vault.Stored);
        Assert.Equal("modified", File.ReadAllText(LegacyFile()));
    }

    [Fact]
    public void DeleteRequiresVerifiedSecureRemovalBeforeLegacyCleanup()
    {
        CreateLegacy();
        var vault = new TestVault { Stored = Password, Failure = "delete ignored" };
        var store = new MigratingCredentialStore(vault, new FileCredentialStore(_root));

        Assert.Throws<IOException>(() => store.DeletePassword(Id));
        Assert.Equal(Password, File.ReadAllText(LegacyFile()));
        vault.Failure = null;
        store.DeletePassword(Id);
        Assert.False(File.Exists(LegacyFile()));
        Assert.Null(store.TryReadPassword(Id));
    }

    [Fact]
    public void LegacyLinkIsRejectedWithoutReadingOrDeletingTheTarget()
    {
        string outside = Path.Combine(_root, "unrelated.txt");
        File.WriteAllText(outside, "unrelated");
        Directory.CreateDirectory(Path.GetDirectoryName(LegacyFile())!);
        try { File.CreateSymbolicLink(LegacyFile(), outside); }
        catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException)
        { return; }

        var vault = new TestVault();
        var store = new MigratingCredentialStore(vault, new FileCredentialStore(_root));

        Assert.Throws<IOException>(() => store.TryReadPassword(Id));
        Assert.Equal("unrelated", File.ReadAllText(outside));
        Assert.Equal(0, vault.Saves);
        Assert.NotNull(new FileInfo(LegacyFile()).LinkTarget);
    }

    [Fact]
    public void NativeVaultRoundtripAndLegacyMigration()
    {
        // Opt-in only. Use a temporary, isolated keyring when running Linux
        // CI, or a disposable test account on macOS, never real credentials.
        if (Environment.GetEnvironmentVariable("CSHARPFAR_CREDENTIAL_INTEGRATION") != "1") return;
        ICredentialStore? store = NativeStore(_root);
        if (store is null) return;

        CreateLegacy();
        string otherRoot = Path.Combine(_root, "other");
        ICredentialStore other = NativeStore(otherRoot)!;
        try
        {
            Assert.Equal(Password, store.TryReadPassword(Id));
            Assert.False(File.Exists(LegacyFile()));
            Assert.Equal(Password, store.TryReadPassword(Id));
            Assert.Null(other.TryReadPassword(Id));
            other.SavePassword(Id, "separate");
            Assert.Equal("separate", other.TryReadPassword(Id));
            Assert.Equal(Password, store.TryReadPassword(Id));
            store.SavePassword(Id, "");
            Assert.Equal("", store.TryReadPassword(Id));
            store.SavePassword(Id, "updated");
            Assert.Equal("updated", store.TryReadPassword(Id));
        }
        finally
        {
            store.DeletePassword(Id);
            other.DeletePassword(Id);
        }
        Assert.Null(store.TryReadPassword(Id));
        Assert.Null(other.TryReadPassword(Id));
    }

    [Fact]
    public void LinuxNativeUnavailableVaultDoesNotReturnOrCreatePlaintext()
    {
        // Execute this in a process with a nonexistent/inaccessible D-Bus
        // session, not on a desktop with an active personal keyring.
        if (!OperatingSystem.IsLinux() ||
            Environment.GetEnvironmentVariable("CSHARPFAR_CREDENTIAL_UNAVAILABLE") != "1") return;

        CreateLegacy();
        var store = new LinuxSecretServiceCredentialStore(_root);
        IOException failure = Assert.Throws<IOException>(() => store.TryReadPassword(Id));
        Assert.Contains("Secret Service is unavailable", failure.Message);
        Assert.Equal(Password, File.ReadAllText(LegacyFile()));
        Assert.Throws<IOException>(() => store.SavePassword("new", "new password"));
        Assert.False(File.Exists(LegacyFile("new")));
        Assert.Throws<IOException>(() => store.DeletePassword(Id));
        Assert.Equal(Password, File.ReadAllText(LegacyFile()));
    }

    private static ICredentialStore? NativeStore(string root) =>
        OperatingSystem.IsLinux() ? new LinuxSecretServiceCredentialStore(root) :
        OperatingSystem.IsMacOS() ? new MacOsKeychainCredentialStore(root) : null;

    private sealed class TestVault : ICredentialStore
    {
        public string? Failure { get; set; }
        public string? Stored { get; set; }
        public int Saves { get; private set; }
        public Action? BeforeRead { get; set; }
        public Action? AfterSave { get; init; }

        public string? TryReadPassword(string credentialId)
        {
            BeforeRead?.Invoke();
            if (Failure == "read unavailable") throw new IOException("Vault unavailable.");
            return Failure == "unverified save" ? null : Stored;
        }

        public void SavePassword(string credentialId, string password)
        {
            if (Failure == "save unavailable") throw new IOException("Vault unavailable.");
            Stored = password;
            Saves++;
            AfterSave?.Invoke();
        }

        public void DeletePassword(string credentialId)
        {
            if (Failure != "delete ignored") Stored = null;
        }
    }
}
