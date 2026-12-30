using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Services;

namespace CSharpFar.FileSystem;

public sealed partial class FileOperationService
{
    // Providers with direct/best-effort writes may truncate the target when
    // the output stream is opened. Opening a source stream first is not
    // sufficient: two sessions may alias the same backing file. Read and
    // verify a complete, independent snapshot before opening the target.
    private sealed class ProviderReadSnapshot(string path, FileStream stream) : IAsyncDisposable
    {
        private bool _retained;
        public string Path { get; } = path;
        public Stream Stream { get; } = stream;

        public static async Task<ProviderReadSnapshot> PrepareAsync(
            IFilePanelSource source, string sourcePath, string destinationPath, long? expectedLength,
            FileOperationState state, CancellationToken cancellationToken)
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                $"csharpfar-copy-input-{Guid.NewGuid():N}.tmp");
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                BufferSize = CopyBufferSize,
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

            FileStream? snapshot = null;
            try
            {
                long length = 0;
                await using (var input = await source.AsAsync().OpenReadAsync(sourcePath, cancellationToken).ConfigureAwait(false))
                {
                    snapshot = new FileStream(path, options);
                    state.ReportValidation(sourcePath, destinationPath, expectedLength ?? 0,
                        "Reading a complete source snapshot before direct write...", null, null);
                    byte[] buffer = new byte[CopyBufferSize];
                    while (true)
                    {
                        state.WaitIfPaused(cancellationToken);
                        int read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                        if (read == 0) break;
                        await snapshot.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        length += read;
                    }
                }
                if (expectedLength is long expected && length != expected)
                    throw new IOException($"Incomplete source snapshot from '{sourcePath}' ({length}/{expected} bytes).");
                await snapshot.FlushAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                snapshot.Position = 0;
                return new ProviderReadSnapshot(path, snapshot);
            }
            catch (Exception error)
            {
                if (snapshot is not null)
                {
                    await snapshot.DisposeAsync().ConfigureAwait(false);
                    try { File.Delete(path); }
                    catch (Exception cleanup)
                    {
                        throw new IOException($"Source snapshot failed and temporary cleanup failed: '{path}'.",
                            new AggregateException(error, cleanup));
                    }
                }
                throw;
            }
        }

        public Exception RetainAfterPublicationFailure(string destination, Exception error, CancellationToken cancellationToken)
        {
            _retained = true;
            string message = $"Complete source snapshot retained at '{Path}' for recovery.";
            return error switch
            {
                UnknownFilePublicationException =>
                    new UnknownFilePublicationException(destination, Path, message, error),
                OperationCanceledException =>
                    new OperationCanceledException($"Partial data retained or possibly retained at '{destination}'. {message}",
                        error, cancellationToken),
                _ => new IOException($"{error.Message} {message}", error),
            };
        }

        public async ValueTask DisposeAsync()
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            if (!_retained) File.Delete(Path);
        }
    }
}
