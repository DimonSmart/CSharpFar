using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;

namespace CSharpFar.FileSystem;

// The caller owns staging reservation, metadata, checked publication and receipts.
// This service only transfers bytes into that already-reserved staging path.
internal sealed class LocalCopyTransfer(FileOperationServiceDependencies dependencies,
    IFileSystemPlatformOperations platformOperations)
{
    internal const int BufferSize = 1024 * 1024;
    private static readonly TimeSpan ReliableCopyRetryDelay = TimeSpan.FromSeconds(1);
    private const int ReliableCopyRetryCount = 20;
    private readonly FileOperationServiceDependencies _dependencies = dependencies;
    private readonly IFileSystemPlatformOperations _platformOperations = platformOperations;

    public async Task CopyToStagingAsync(string sourcePath, CopyResumeSourceSnapshot snapshot,
        string staging, string publishedDestination, FileOperationOptions options,
        FileOperationState state, CancellationToken cancellationToken)
    {
        bool retry = options.CopyMode == CopyMode.Reliable;
        bool wrap = retry || options.CopyMode == CopyMode.FastSalvage;
        long? resumeOffset = null;
        long accounted = 0;
        int attempts = 0;
        while (true)
        {
            try
            {
                await CopyFileAttemptAsync(sourcePath, snapshot, staging, resumeOffset,
                    wrap, Account, state, publishedDestination, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (CopyRetryableIOException ex) when (retry && attempts < ReliableCopyRetryCount)
            {
                attempts++;
                await WaitForReliableRetryAsync(sourcePath, snapshot, publishedDestination, state,
                    ex.FailureKind, ex.InnerException?.Message ?? ex.Message, cancellationToken)
                    .ConfigureAwait(false);
                // Only an operation-owned staging file may be resumed.
                resumeOffset = TryResolveTailValidatedResume(sourcePath, snapshot, staging, options, state,
                    cancellationToken);
                Account(resumeOffset.GetValueOrDefault());
                state.Report(sourcePath, publishedDestination, resumeOffset.GetValueOrDefault(), snapshot.Length);
            }
        }

        void Account(long current)
        {
            long delta = current - accounted;
            if (delta != 0) state.AddBytes(delta);
            accounted = current;
        }
    }

    private long? TryResolveTailValidatedResume(
        string sourcePath,
        CopyResumeSourceSnapshot snapshot,
        string destinationPath,
        FileOperationOptions options,
        FileOperationState state,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(destinationPath) || Directory.Exists(destinationPath))
            return null;

        if (_platformOperations.IsSymbolicLink(sourcePath) && options.SymlinkMode == SymlinkCopyMode.CopyLink)
            return null;

        long destinationLength;
        try
        {
            destinationLength = new FileInfo(destinationPath).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }

        if (destinationLength >= snapshot.Length)
            return null;

        state.ReportValidation(
            sourcePath,
            destinationPath,
            snapshot.Length,
            "Validating partial file...",
            resumeOffset: null,
            rollbackBytes: null);

        CopyResumePlan plan = _dependencies.AnalyzeResume(sourcePath, destinationPath, snapshot, cancellationToken);
        if (plan.Kind != CopyResumePlanKind.CanResume)
        {
            if (plan.ReadFailureSide == CopyResumeReadFailureSide.Source)
                return null;

            state.ReportValidation(
                sourcePath,
                destinationPath,
                snapshot.Length,
                "Tail mismatch detected",
                resumeOffset: null,
                rollbackBytes: null);
            return null;
        }

        string status = plan.RollbackBytes > 0
            ? "Tail mismatch detected"
            : "Tail validation passed";
        state.ReportValidation(
            sourcePath,
            destinationPath,
            snapshot.Length,
            status,
            plan.SafeResumeOffset,
            plan.RollbackBytes);

        return plan.SafeResumeOffset;
    }

    private async Task WaitForReliableRetryAsync(
        string sourcePath,
        CopyResumeSourceSnapshot snapshot,
        string destinationPath,
        FileOperationState state,
        string failureKind,
        string reason,
        CancellationToken cancellationToken)
    {
        string status = string.IsNullOrWhiteSpace(reason)
            ? $"{failureKind}; retrying..."
            : $"{failureKind}; retrying. {reason}";
        state.ReportValidation(
            sourcePath,
            destinationPath,
            snapshot.Length,
            status,
            resumeOffset: null,
            rollbackBytes: null);

        await _dependencies.DelayAsync(ReliableCopyRetryDelay, cancellationToken).ConfigureAwait(false);
    }

    private async Task CopyFileAttemptAsync(
        string sourcePath,
        CopyResumeSourceSnapshot snapshot,
        string staging,
        long? resumeOffset,
        bool wrapSourceReadFailures,
        Action<long> accountCurrentBytes,
        FileOperationState state,
        string publishedDestination,
        CancellationToken cancellationToken)
    {
        try
        {
            _ = new FileInfo(sourcePath).Attributes;
        }
        catch (Exception ex) when (wrapSourceReadFailures && IsFileAccessException(ex))
        {
            throw new CopyRetryableIOException("Read failed", ex);
        }

        await using Stream source = OpenFileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            FileOptions.Asynchronous | FileOptions.SequentialScan,
            wrapSourceReadFailures);

        await using Stream destination = OpenDestinationStream(
            staging,
            resumeOffset.HasValue
                ? FileMode.Open
                : FileMode.Create,
            resumeOffset.HasValue
                ? FileAccess.ReadWrite
                : FileAccess.Write,
            FileShare.None,
            FileOptions.Asynchronous | FileOptions.SequentialScan,
            wrapSourceReadFailures);

        if (resumeOffset.HasValue)
        {
            destination.SetLength(resumeOffset.Value);
            SeekSource(source, resumeOffset.Value, wrapSourceReadFailures);
            destination.Seek(resumeOffset.Value, SeekOrigin.Begin);
        }

        byte[] buffer = new byte[BufferSize];
        long currentBytes = resumeOffset.GetValueOrDefault();
        while (true)
        {
            state.WaitIfPaused(cancellationToken);
            int read = await ReadFromSourceAsync(source, buffer, wrapSourceReadFailures, cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                break;

            await WriteToDestinationAsync(destination, buffer, read, wrapSourceReadFailures, cancellationToken)
                .ConfigureAwait(false);
            currentBytes += read;
            accountCurrentBytes(currentBytes);
            state.Report(sourcePath, publishedDestination, currentBytes, snapshot.Length);
        }

        try { await destination.FlushAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (wrapSourceReadFailures && IsFileAccessException(ex))
        {
            throw new CopyRetryableIOException("Write failed", ex);
        }
    }

    private Stream OpenFileStream(
        string path,
        FileMode mode,
        FileAccess access,
        FileShare share,
        FileOptions options,
        bool wrapSourceReadFailures)
    {
        try
        {
            return _dependencies.OpenFileStream(path, mode, access, share, BufferSize, options);
        }
        catch (Exception ex) when (wrapSourceReadFailures && IsFileAccessException(ex))
        {
            throw new CopyRetryableIOException("Read failed", ex);
        }
    }

    private Stream OpenDestinationStream(
        string path,
        FileMode mode,
        FileAccess access,
        FileShare share,
        FileOptions options,
        bool wrapFailures)
    {
        try
        {
            return _dependencies.OpenFileStream(path, mode, access, share, BufferSize, options);
        }
        catch (Exception ex) when (wrapFailures && IsFileAccessException(ex))
        {
            throw new CopyRetryableIOException("Write failed", ex);
        }
    }

    private static async Task<int> ReadFromSourceAsync(
        Stream source,
        byte[] buffer,
        bool wrapSourceReadFailures,
        CancellationToken cancellationToken)
    {
        try
        {
            return await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (wrapSourceReadFailures && IsFileAccessException(ex))
        {
            throw new CopyRetryableIOException("Read failed", ex);
        }
    }

    private static async Task WriteToDestinationAsync(
        Stream destination,
        byte[] buffer,
        int count,
        bool wrapFailures,
        CancellationToken cancellationToken)
    {
        try
        {
            await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (wrapFailures && IsFileAccessException(ex))
        {
            throw new CopyRetryableIOException("Write failed", ex);
        }
    }

    private static void SeekSource(Stream source, long offset, bool wrapSourceReadFailures)
    {
        try
        {
            source.Seek(offset, SeekOrigin.Begin);
        }
        catch (Exception ex) when (wrapSourceReadFailures && IsFileAccessException(ex))
        {
            throw new CopyRetryableIOException("Read failed", ex);
        }
    }

    private static bool IsFileAccessException(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}

internal sealed class CopyRetryableIOException : IOException
{
    public CopyRetryableIOException(string failureKind, Exception innerException)
        : base(innerException.Message, innerException)
    {
        FailureKind = failureKind;
    }

    public string FailureKind { get; }
}
