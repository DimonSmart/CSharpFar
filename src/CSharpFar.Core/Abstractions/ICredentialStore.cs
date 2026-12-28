namespace CSharpFar.Core.Abstractions;

/// <summary>
/// The host's credential vault. An absent credential returns null; a locked,
/// unavailable or denied vault reports an error rather than appearing empty.
/// </summary>
public interface ICredentialStore
{
    void SavePassword(string credentialId, string password);
    string? TryReadPassword(string credentialId);
    void DeletePassword(string credentialId);
}
