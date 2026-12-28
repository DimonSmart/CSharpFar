using CSharpFar.FileSystem;

namespace CSharpFar.Module.Ftp;

public sealed class FtpConnectionStore : IFtpConnectionStore
{
    private readonly AtomicJsonListStore<FtpConnectionInfo> _store;

    public FtpConnectionStore(string configDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        Directory.CreateDirectory(configDirectory);
        _store = new(Path.Combine(configDirectory, "ftp-connections.json"));
    }

    public IReadOnlyList<FtpConnectionInfo> Load() => _store.Load();

    public void Save(IReadOnlyList<FtpConnectionInfo> connections) => _store.Save(connections);
}
