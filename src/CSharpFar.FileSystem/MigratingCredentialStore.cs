using System.Security.Cryptography;
using System.Text;
using CSharpFar.Core.Abstractions;

namespace CSharpFar.FileSystem;

/// <summary>
/// Migrates the legacy Unix credential on access, only after an independently
/// verified save in the platform vault. Vault errors are not missing credentials.
/// </summary>
public sealed class MigratingCredentialStore(ICredentialStore vault, ICredentialStore legacy) : ICredentialStore
{
    private readonly object _gate = new();

    public string? TryReadPassword(string credentialId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialId);
        lock (_gate)
        {
            // Never read plaintext as an availability fallback.
            string? saved = vault.TryReadPassword(credentialId);
            string? previous = legacy.TryReadPassword(credentialId);
            if (previous is null)
                return saved;

            if (saved is null)
            {
                vault.SavePassword(credentialId, previous);
                VerifySaved(credentialId, previous);
                saved = previous;
            }
            else if (!string.Equals(saved, previous, StringComparison.Ordinal))
            {
                throw new IOException("Secure and legacy credentials differ. The legacy credential was retained; re-save or remove it explicitly.");
            }

            RemoveLegacyIfUnchanged(credentialId, previous);
            return saved;
        }
    }

    public void SavePassword(string credentialId, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialId);
        ArgumentNullException.ThrowIfNull(password);
        lock (_gate)
        {
            string? previous = legacy.TryReadPassword(credentialId);
            vault.SavePassword(credentialId, password);
            VerifySaved(credentialId, password);
            if (previous is not null)
                RemoveLegacyIfUnchanged(credentialId, previous);
        }
    }

    public void DeletePassword(string credentialId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialId);
        lock (_gate)
        {
            string? previous = legacy.TryReadPassword(credentialId);
            vault.DeletePassword(credentialId);
            if (vault.TryReadPassword(credentialId) is not null)
                throw new IOException("The secure credential could not be verified as deleted. Legacy data was retained.");
            if (previous is not null)
                RemoveLegacyIfUnchanged(credentialId, previous);
        }
    }

    private void VerifySaved(string credentialId, string expected)
    {
        if (!string.Equals(vault.TryReadPassword(credentialId), expected, StringComparison.Ordinal))
            throw new IOException("The secure credential could not be verified after saving. Legacy data was retained.");
    }

    private void RemoveLegacyIfUnchanged(string credentialId, string expected)
    {
        string? current = legacy.TryReadPassword(credentialId);
        if (current is null) return;
        if (!string.Equals(current, expected, StringComparison.Ordinal))
            throw new IOException("The legacy credential changed during migration and was retained.");

        try { legacy.DeletePassword(credentialId); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException("Secure credential operation succeeded, but legacy credential cleanup failed. Remove the old credential file or retry.", error);
        }
    }

    // Each configuration root previously had its own credential directory.
    // Keep that isolation without publishing the local path as vault metadata.
    public static string NamespaceFor(string configDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configDirectory));
        return "org.dimonsmart.CSharpFar." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }
}
