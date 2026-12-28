using CSharpFar.FileSystem;

namespace CSharpFar.Module.Sftp;

public sealed class SftpConnectionStore : ISftpConnectionStore
{
    private readonly AtomicJsonListStore<SftpConnectionInfo> _store;

    public SftpConnectionStore(string configDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        Directory.CreateDirectory(configDirectory);
        _store = new(Path.Combine(configDirectory, "connections.json"));
    }

    public IReadOnlyList<SftpConnectionInfo> Load() => _store.Load();

    public void Save(IReadOnlyList<SftpConnectionInfo> connections) => _store.Save(connections);
}
