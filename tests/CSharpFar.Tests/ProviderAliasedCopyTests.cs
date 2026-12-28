using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;
using CSharpFar.Core.Services;
using CSharpFar.FileSystem;
using CSharpFar.Module.Ftp;
using CSharpFar.Module.Sftp;

namespace CSharpFar.Tests;

public sealed class ProviderAliasedCopyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "csharpfar-copy-alias-" + Guid.NewGuid().ToString("N"));

    public ProviderAliasedCopyTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task KnownPhysicalAliasIsRejectedBeforeReadingOrWriting()
    {
        byte[] bytes = CreateOriginal();
        var source = new KnownAliasSource("first", _root);
        var target = new KnownAliasSource("second", _root);
        var service = Service(source, target);
        var request = Request(source, target);

        await Assert.ThrowsAsync<IOException>(() => service.BuildPlanAsync(request));
        await Assert.ThrowsAsync<IOException>(() => service.ExecuteAsync(request, null, new OverwriteResolver()));

        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_root, "same.bin")));
        Assert.Equal(0, source.ReadCalls);
        Assert.Equal(0, target.WriteCalls);
    }

    [Fact]
    public async Task UndeclaredAliasWithTruncatingOutputCopiesFromIndependentSourceSnapshot()
    {
        byte[] bytes = CreateOriginal();
        var source = new AliasSource("first", _root);
        var target = new AliasSource("second", _root);

        var result = await Service(source, target).ExecuteAsync(Request(source, target), null, new OverwriteResolver());

        Assert.Empty(result.Errors);
        Assert.Equal(1, result.CopiedCount);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_root, "same.bin")));
        Assert.Equal(1, target.WriteCalls);
    }

    [Fact]
    public async Task UndeclaredAliasFailureRetainsCompleteSourceSnapshotForRecovery()
    {
        byte[] bytes = CreateOriginal();
        var source = new AliasSource("first", _root);
        var target = new AliasSource("second", _root) { TruncateAndFail = true };

        IOException error = await Assert.ThrowsAsync<IOException>(() =>
            Service(source, target).ExecuteAsync(Request(source, target), null, new OverwriteResolver()));
        const string marker = "Complete source snapshot retained at '";
        int start = error.Message.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        string recovery = error.Message[(start + marker.Length)..].Split((char)39)[0];
        try
        {
            Assert.Equal(bytes, File.ReadAllBytes(recovery));
            Assert.Equal(0, new FileInfo(Path.Combine(_root, "same.bin")).Length);
        }
        finally { File.Delete(recovery); }
    }

    [Fact]
    public async Task IncompleteSnapshotDoesNotOpenDestructiveDestination()
    {
        byte[] bytes = CreateOriginal();
        var source = new AliasSource("first", _root) { ReportExtraByte = true };
        var target = new AliasSource("second", _root);

        await Assert.ThrowsAsync<IOException>(() =>
            Service(source, target).ExecuteAsync(Request(source, target), null, new OverwriteResolver()));

        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_root, "same.bin")));
        Assert.Equal(0, target.WriteCalls);
    }

    [Fact]
    public void RemotePhysicalIdentityIgnoresProfileAndInitialDirectoryButNotCaseSensitiveAccount()
    {
        var ftp = new FtpConnectionInfo { Id = "one", DisplayName = "first", Host = "EXAMPLE.COM", Username = "User" };
        var secondFtp = ftp with { Id = "two", DisplayName = "second", Host = "example.com", RemoteRootPath = "/other" };
        using var first = new FtpFilePanelSource(ftp, "password");
        using var second = new FtpFilePanelSource(secondFtp, "different");
        using var otherAccount = new FtpFilePanelSource(secondFtp with { Username = "user" }, "password");
        Assert.NotEqual(first.SourceId, second.SourceId);
        Assert.Equal(first.PhysicalIdentity, second.PhysicalIdentity);
        Assert.NotEqual(first.PhysicalIdentity, otherAccount.PhysicalIdentity);
        Assert.DoesNotContain("password", first.PhysicalIdentity);
        Assert.False(ProviderContainerIdentity.CanRenameBetween(first, second));

        var sftp = new SftpConnectionInfo { Id = "one", DisplayName = "first", Host = "EXAMPLE.COM", Username = "User" };
        using var firstSftp = new SftpFilePanelSource(sftp, "password");
        using var secondSftp = new SftpFilePanelSource(sftp with { Id = "two", Host = "example.com", RemoteRootPath = "/other" }, "different");
        Assert.NotEqual(firstSftp.SourceId, secondSftp.SourceId);
        Assert.Equal(firstSftp.PhysicalIdentity, secondSftp.PhysicalIdentity);
        Assert.NotEqual(first.PhysicalIdentity, firstSftp.PhysicalIdentity);
        Assert.False(ProviderContainerIdentity.CanRenameBetween(firstSftp, secondSftp));
    }

    private byte[] CreateOriginal()
    {
        byte[] bytes = Enumerable.Range(0, 1_000_000).Select(i => (byte)(i % 251)).ToArray();
        File.WriteAllBytes(Path.Combine(_root, "same.bin"), bytes);
        return bytes;
    }

    private static FileOperationService Service(AliasSource source, AliasSource target) =>
        new(new FilePanelSourceRegistry([source, target]));

    private static FileOperationRequest Request(AliasSource source, AliasSource target) => new()
    {
        Kind = FileOperationKind.Copy,
        Sources = [new PanelLocation(source.SourceId, "/same.bin")],
        Destination = new PanelLocation(target.SourceId, "/"),
        Options = new FileOperationOptions { DefaultConflictDecision = ConflictDecisionMode.Overwrite },
    };

    private sealed class OverwriteResolver : IFileOperationConflictResolver
    {
        public FileOperationConflictDecision Resolve(FileOperationConflict conflict) =>
            FileOperationConflictDecision.FromMode(ConflictDecisionMode.Overwrite);
    }

    private sealed class KnownAliasSource(string id, string root) : AliasSource(id, root), IFileProviderPhysicalIdentity
    {
        public string PhysicalIdentity => "test:" + PhysicalRoot;
    }

    // Two sessions backed by exactly the same physical bytes but with no
    // common optional identity. Opening output truncates the backing file
    // immediately, just as a best-effort provider is allowed to do.
    private class AliasSource(string id, string root) : IFilePanelSource
    {
        public PanelSourceId SourceId { get; } = new(id);
        public string DisplayName => id;
        public int ReadCalls { get; private set; }
        public int WriteCalls { get; private set; }
        public bool ReportExtraByte { get; init; }
        public bool TruncateAndFail { get; init; }
        public PanelProviderCapabilities Capabilities =>
            PanelProviderCapabilities.Enumerate | PanelProviderCapabilities.OpenRead |
            PanelProviderCapabilities.OpenWrite | PanelProviderCapabilities.CopyFrom |
            PanelProviderCapabilities.CopyTo | PanelProviderCapabilities.CreateDirectory;
        public IReadOnlyCollection<char> PathSeparators => ['/'];
        public string NormalizePath(string path) => path;
        public bool IsRootPath(string path) => path == "/";
        public string? GetParentPath(string path) => path == "/" ? null : "/";
        protected string PhysicalRoot => root;
        private string Physical(string path) => Path.Combine(PhysicalRoot, path.TrimStart('/'));

        public IReadOnlyList<FilePanelItem> EnumerateDirectory(string path, CancellationToken token = default) =>
            Directory.EnumerateFileSystemEntries(Physical(path)).Select(file => GetItem("/" + Path.GetFileName(file), token)!).ToArray();

        public FilePanelItem? GetItem(string path, CancellationToken token = default)
        {
            string physical = Physical(path);
            if (Directory.Exists(physical))
                return new FilePanelItem { Name = Path.GetFileName(path), FullPath = path, SourceId = SourceId,
                    IsDirectory = true, Attributes = FileAttributes.Directory };
            if (!File.Exists(physical)) return null;
            return new FilePanelItem { Name = Path.GetFileName(path), FullPath = path, SourceId = SourceId,
                IsDirectory = false, Size = new FileInfo(physical).Length + (ReportExtraByte ? 1 : 0),
                LastWriteTime = File.GetLastWriteTimeUtc(physical), Attributes = FileAttributes.Normal };
        }

        public Task<Stream> OpenReadAsync(string path, CancellationToken token = default)
        {
            ReadCalls++;
            return Task.FromResult<Stream>(new FileStream(Physical(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        }

        public Task<Stream> OpenWriteAsync(string path, bool overwrite, CancellationToken token = default)
        {
            WriteCalls++;
            var stream = new FileStream(Physical(path), overwrite ? FileMode.Create : FileMode.CreateNew,
                FileAccess.Write, FileShare.ReadWrite);
            if (TruncateAndFail)
            {
                stream.Dispose();
                throw new IOException("Simulated server failure after opening a destructive write.");
            }
            return Task.FromResult<Stream>(stream);
        }

        public Task CreateDirectoryAsync(string path, CancellationToken token = default)
        {
            Directory.CreateDirectory(Physical(path));
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string path, bool recursive, CancellationToken token = default) => throw new NotSupportedException();
        public Task RenameAsync(string path, string destination, CancellationToken token = default) => throw new NotSupportedException();
    }
}
