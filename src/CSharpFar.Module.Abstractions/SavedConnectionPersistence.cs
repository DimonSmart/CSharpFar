using CSharpFar.Core.Abstractions;

namespace CSharpFar.Module.Abstractions;

/// <summary>
/// Persist a connection edit/removal before forgetting the old password.
/// The native vault and the metadata file are separate resources; if cleanup
/// fails, attempt to restore metadata only while the published list is current.
/// </summary>
public static class SavedConnectionPersistence
{
    public static void SaveThenRemoveCredential<T>(
        IReadOnlyList<T> previous,
        IReadOnlyList<T> updated,
        Func<IReadOnlyList<T>> load,
        Action<IReadOnlyList<T>> save,
        ICredentialStore credentials,
        string? credentialId)
    {
        // A failed or stale metadata save must never destroy the credential
        // referenced by the still-committed connection.
        save(updated);

        if (credentialId is null)
            return;

        try
        {
            credentials.DeletePassword(credentialId);
        }
        catch (Exception removal)
        {
            try
            {
                // Other processes may have changed the list while the vault
                // was unavailable. Never roll back over a different list.
                // The atomic metadata store also verifies its loaded version
                // again at publication.
                if (!load().SequenceEqual(updated))
                    throw new IOException("Connection metadata changed after the removal was saved.");
                save(previous);
            }
            catch (Exception restoration)
            {
                throw new IOException(
                    "Could not remove the saved credential or restore the previous connection metadata. " +
                    "The credential may remain in the vault; remove it manually or retry. " + removal.Message,
                    new AggregateException(removal, restoration));
            }

            throw new IOException("Could not remove the saved credential. Previous connection metadata was restored. " +
                removal.Message, removal);
        }
    }
}
