using System.Text;
using CSharpFar.Core.Abstractions;

namespace CSharpFar.FileSystem;

/// <summary>
/// Read/delete access to the old Unix plaintext file format, solely for migration.
/// New credentials must be stored in the platform's secure credential store.
/// </summary>
public sealed class FileCredentialStore : ICredentialStore
{
    private readonly string _directory;

    public FileCredentialStore(string configDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        _directory = Path.Combine(configDirectory, "credentials");
    }

    public void SavePassword(string credentialId, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialId);
        ArgumentNullException.ThrowIfNull(password);
        throw new IOException("Plaintext credential storage is disabled. Use the platform credential store.");
    }

    public string? TryReadPassword(string credentialId)
    {
        string path = CredentialPath(credentialId);
        return IsRegularFile(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
    }

    public void DeletePassword(string credentialId)
    {
        string path = CredentialPath(credentialId);
        if (IsRegularFile(path))
            File.Delete(path);
    }

    private string CredentialPath(string credentialId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialId);
        foreach (char ch in Path.GetInvalidFileNameChars())
            credentialId = credentialId.Replace(ch, '_');

        // Retain the old mapping, including unprefixed SFTP IDs. Do not follow
        // a linked legacy credentials directory or a linked credential file.
        var attributes = GetAttributes(_directory);
        if (attributes is { } directory &&
            (!directory.HasFlag(FileAttributes.Directory) || directory.HasFlag(FileAttributes.ReparsePoint)))
            throw new IOException("Legacy credentials directory is not a regular directory.");

        return Path.Combine(_directory, credentialId + ".txt");
    }

    private static bool IsRegularFile(string path)
    {
        var attributes = GetAttributes(path);
        if (attributes is null) return false;
        if ((attributes.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Legacy credential is not a regular file.");
        return true;
    }

    private static FileAttributes? GetAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
