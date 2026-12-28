using System.Text.Json;
using CSharpFar.App.Bootstrap;
using CSharpFar.App.Settings;
using CSharpFar.FileSystem;
using CSharpFar.Module.Ftp;
using CSharpFar.Module.Sftp;

namespace CSharpFar.Tests;

public sealed class AtomicConfigurationPersistenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CSharpFar-atomic-config-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_root, "settings.json");

    public AtomicConfigurationPersistenceTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void FailedSettingsPublicationRetainsOriginalAndNotifiesUi()
    {
        _ = new JsonSettingsStore(_root);
        string previous = File.ReadAllText(SettingsPath);
        int attempts = 0;
        var store = new JsonSettingsStore(_root, null, (staging, destination, overwrite) =>
        {
            attempts++;
            Assert.Equal(SettingsPath, destination);
            Assert.True(overwrite);
            Assert.Equal(Path.GetDirectoryName(destination), Path.GetDirectoryName(staging));
            Assert.Equal(previous, File.ReadAllText(destination));
            using var document = JsonDocument.Parse(File.ReadAllText(staging));
            Assert.False(document.RootElement.GetProperty("application").GetProperty("confirmExit").GetBoolean());
            throw new IOException("Simulated failure immediately before publication.");
        });
        store.Settings.Application.ConfirmExit = false;

        var error = Assert.Throws<SettingsPersistenceException>(() => store.Save());
        Assert.Contains("Simulated failure", error.Message);
        var messages = new List<string>();
        ApplicationServicesBuilder.SettingsSaveWithNotification(store.Save,
            (title, message) => messages.Add(title + ": " + message))!();

        Assert.Contains("not saved", Assert.Single(messages));
        Assert.True(attempts > 0);
        Assert.Equal(previous, File.ReadAllText(SettingsPath));
        Assert.True(new JsonSettingsStore(_root).Settings.Application.ConfirmExit);
        Assert.Empty(Directory.GetFiles(_root, ".settings.json.*.tmp"));
    }

    [Fact]
    public void StaleSettingsSessionCannotOverwriteNewerSettings()
    {
        var first = new JsonSettingsStore(_root);
        var stale = new JsonSettingsStore(_root);
        first.Settings.Application.ConfirmExit = false;
        first.Save();
        string saved = File.ReadAllText(SettingsPath);

        stale.Settings.Ui.Palette = "FarClassic";

        var conflict = Assert.Throws<SettingsPersistenceException>(() => stale.Save());
        Assert.Contains("changed on disk", conflict.Message);
        Assert.Equal(saved, File.ReadAllText(SettingsPath));
        Assert.False(new JsonSettingsStore(_root).Settings.Application.ConfirmExit);
        Assert.Equal("Default", new JsonSettingsStore(_root).Settings.Ui.Palette);
    }

    [Fact]
    public void PublicationRetryRechecksTheVersionInsteadOfOverwritingAnExternalEdit()
    {
        _ = new JsonSettingsStore(_root);
        const string newer = """{"application":{"confirmExit":true},"ui":{"palette":"FarClassic"}}""";
        int attempts = 0;
        var store = new JsonSettingsStore(_root, null, (_, destination, _) =>
        {
            attempts++;
            File.WriteAllText(destination, newer);
            throw new IOException("Simulated competing edit before failed publication.");
        });
        store.Settings.Application.ConfirmExit = false;

        var error = Assert.Throws<SettingsPersistenceException>(() => store.Save());

        Assert.Contains("changed on disk", error.Message);
        Assert.Equal(1, attempts);
        Assert.Equal(newer, File.ReadAllText(SettingsPath));
        Assert.Empty(Directory.GetFiles(_root, ".settings.json.*.tmp"));
    }

    [Fact]
    public void CorruptEditAfterLoadIsNotSilentlyReplaced()
    {
        var store = new JsonSettingsStore(_root);
        const string invalid = "{broken externally";
        File.WriteAllText(SettingsPath, invalid);
        store.Settings.Ui.Palette = "FarClassic";

        Assert.Throws<SettingsPersistenceException>(() => store.Save());
        Assert.Equal(invalid, File.ReadAllText(SettingsPath));
        Assert.Throws<InvalidDataException>(() => new JsonSettingsStore(_root));
    }

    [Fact]
    public void MigrationWriteFailureLeavesLegacySettingsReadableForRetry()
    {
        const string old = """{"shell":{"macOsPathMode":"appendStandard"}}""";
        File.WriteAllText(SettingsPath, old);
        Assert.Throws<SettingsPersistenceException>(() => new JsonSettingsStore(_root, null,
            (_, _, _) => throw new IOException("Simulated migration publication failure.")));
        Assert.Equal(old, File.ReadAllText(SettingsPath));
        Assert.Empty(Directory.GetFiles(_root, ".settings.json.*.tmp"));

        Assert.Equal("auto", new JsonSettingsStore(_root).Settings.Shell.MacOsPathMode);
    }

    [Fact]
    public async Task CompetingFirstRunSettingsStoresDoNotOverwriteTheWinner()
    {
        var tasks = Enumerable.Range(0, 8).Select(index => Task.Run(() =>
            new JsonSettingsStore(_root, () =>
            {
                var settings = new CSharpFar.Core.Models.AppSettings();
                settings.Shell.Executable = $"default-{index}";
                return settings;
            }).Settings.Shell.Executable)).ToArray();

        string[] defaults = await Task.WhenAll(tasks);
        Assert.Single(defaults.Distinct());
        Assert.Equal(defaults[0], new JsonSettingsStore(_root).Settings.Shell.Executable);
    }

    [Fact]
    public void LinkedSettingsFileIsNotSilentlyReplacedOrWrittenThrough()
    {
        string external = Path.Combine(_root, "other.json");
        var regular = new JsonSettingsStore(Path.Combine(_root, "regular"));
        File.Copy(Path.Combine(regular.ConfigDirectory, "settings.json"), external);
        string previous = File.ReadAllText(external);
        try { File.CreateSymbolicLink(SettingsPath, external); }
        catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException)
        { return; }

        var linked = new JsonSettingsStore(_root);
        linked.Settings.Ui.Palette = "FarClassic";

        Assert.Throws<SettingsPersistenceException>(() => linked.Save());
        Assert.NotNull(new FileInfo(SettingsPath).LinkTarget);
        Assert.Equal(previous, File.ReadAllText(external));
    }

    [Fact]
    public void FtpAndSftpRejectStaleConnectionListsAndKeepTheirOriginalFormats()
    {
        var ftp = new FtpConnectionStore(_root);
        var ftpStale = new FtpConnectionStore(_root);
        Assert.Empty(ftp.Load());
        Assert.Empty(ftpStale.Load());
        var ftpConnection = new FtpConnectionInfo { Id = "one", DisplayName = "FTP", Host = "ftp.test", Username = "user" };
        ftp.Save([ftpConnection]);
        Assert.Throws<IOException>(() => ftpStale.Save([ftpConnection with { Id = "two" }]));
        Assert.Equal("one", Assert.Single(ftpStale.Load()).Id);
        Assert.Contains("\"CredentialId\"", File.ReadAllText(Path.Combine(_root, "ftp-connections.json")));

        var sftp = new SftpConnectionStore(_root);
        var sftpStale = new SftpConnectionStore(_root);
        Assert.Empty(sftp.Load());
        Assert.Empty(sftpStale.Load());
        var sftpConnection = new SftpConnectionInfo { Id = "one", DisplayName = "SFTP", Host = "sftp.test", Username = "user" };
        sftp.Save([sftpConnection]);
        Assert.Throws<IOException>(() => sftpStale.Save([sftpConnection with { Id = "two" }]));
        Assert.Equal("one", Assert.Single(sftpStale.Load()).Id);
        Assert.Contains("\"CredentialId\"", File.ReadAllText(Path.Combine(_root, "connections.json")));
    }

    [Fact]
    public void DirectConnectionSaveDoesNotOverwriteInvalidExistingMetadata()
    {
        string path = Path.Combine(_root, "ftp-connections.json");
        const string invalid = "{incomplete JSON";
        File.WriteAllText(path, invalid);
        var store = new FtpConnectionStore(_root);

        Assert.Throws<InvalidDataException>(() => store.Save([]));
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    [Fact]
    public void FailedBinaryPublicationLeavesExistingProtectedBytesIntact()
    {
        string path = Path.Combine(_root, "credential.bin");
        byte[] before = [1, 2, 3, 4];
        File.WriteAllBytes(path, before);
        using var fileLock = AtomicConfigurationFile.Acquire(path);

        Assert.Throws<IOException>(() => AtomicConfigurationFile.WriteBytes(path,
            [5, 6, 7], (_, _, _) => throw new IOException("Simulated failure")));

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_root, ".credential.bin.*.tmp"));
    }
}
