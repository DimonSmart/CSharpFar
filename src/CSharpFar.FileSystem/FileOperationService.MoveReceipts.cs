using System.Security.Cryptography;
using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;
using CSharpFar.Core.Services;

namespace CSharpFar.FileSystem;

public sealed partial class FileOperationService
{
    // A receipt is issued only for a successfully published copy, never for a
    // planned/skipped entry. The digest is of the bytes actually transferred.
    private sealed record CopiedFileReceipt(
        PanelLocation Source, PanelLocation Destination, FilePanelItem ObservedSource,
        LocalMoveIdentity? LocalIdentity, string? Digest);
    private sealed record CopiedDirectoryReceipt(
        PanelLocation Source, PanelLocation Destination, FilePanelItem ObservedSource,
        LocalMoveIdentity? LocalIdentity);

    private sealed class MoveCopyReceipts
    {
        public List<CopiedFileReceipt> Files { get; } = [];
        public List<CopiedDirectoryReceipt> Directories { get; } = [];
        public bool Any => Files.Count != 0 || Directories.Count != 0;
    }

    private sealed record LocalMoveIdentity(
        SafeLocalFilePublisher.DestinationSnapshot Snapshot, string ParentIdentity, string? LinkTarget)
    {
        public static LocalMoveIdentity Capture(IFilePanelSource source, string path)
        {
            var snapshot = SafeLocalFilePublisher.CaptureDestination(path)
                ?? throw new IOException($"Source disappeared before copy: '{path}'.");
            string parent = Path.GetDirectoryName(Path.GetFullPath(path))
                ?? throw new IOException($"Source has no parent directory: '{path}'.");
            string? link = snapshot.Attributes.HasFlag(FileAttributes.ReparsePoint)
                ? new FileInfo(path).LinkTarget ?? new DirectoryInfo(path).LinkTarget
                    ?? throw new IOException($"Cannot identify symbolic link: '{path}'.")
                : null;
            return new(snapshot, FileCopyPlanBuilder.GetDirectoryIdentity(source, parent), link);
        }

        public bool Matches(LocalMoveIdentity current, bool directory, bool afterRename = false)
        {
            if (!PathsEqual(ParentIdentity, current.ParentIdentity) ||
                !string.Equals(LinkTarget, current.LinkTarget, StringComparison.Ordinal))
                return false;
            // Removing copied children changes a real directory's mtime. Do not
            // let that obscure name replacement or an unexpected directory link.
            // On Unix filesystems without a native birth time, .NET can
            // derive CreationTimeUtc from mutable inode metadata; our own
            // rename or child removal can change it.
            if (directory)
                return Snapshot.Attributes == current.Snapshot.Attributes &&
                    (!OperatingSystem.IsWindows() || Snapshot.CreationTimeUtc == current.Snapshot.CreationTimeUtc);
            if (afterRename && !OperatingSystem.IsWindows())
                return Snapshot with { CreationTimeUtc = current.Snapshot.CreationTimeUtc } == current.Snapshot;
            return Snapshot == current.Snapshot;
        }
    }

    private static LocalMoveIdentity? CaptureLocalMoveIdentity(IFilePanelSource source, string path) =>
        source.SourceId == PanelSourceId.Local ? LocalMoveIdentity.Capture(source, path) : null;

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<string> HashProviderFileAsync(
        IFilePanelSource source, string path, CancellationToken cancellationToken)
    {
        await using var stream = await source.AsAsync().OpenReadAsync(path, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private async Task RemoveCopiedFileAsync(
        IFilePanelSource source, CopiedFileReceipt receipt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.SourceId != receipt.Source.SourceId)
            throw new IOException("Copy receipt refers to a different source provider.");
        string path = receipt.Source.SourcePath;
        if (receipt.LocalIdentity is { } local)
        {
            _dependencies.BeforeDeletePath(path);
            EnsureLocalSourceUnchanged(source, path, local, directory: false);
            if (receipt.Digest is not null &&
                !string.Equals(await HashFileAsync(path, cancellationToken).ConfigureAwait(false),
                    receipt.Digest, StringComparison.Ordinal))
                throw SourceChanged(path);
            EnsureLocalSourceUnchanged(source, path, local, directory: false);
            cancellationToken.ThrowIfCancellationRequested();

            // A portable filesystem has no compare-and-delete operation. First
            // rename the verified entry to an exclusive sibling name, then
            // verify the entry that was actually renamed. If a concurrent
            // replacement was caught, restore it without overwriting a new
            // source, or report the recoverable sibling path.
            // Unix derives the Hidden attribute from the name itself. Keep
            // the same visibility when renaming for verification.
            string quarantine = Path.Combine(Path.GetDirectoryName(path)!,
                (local.Snapshot.Attributes.HasFlag(FileAttributes.Hidden) ? "." : "") +
                $"csharpfar-move-source-{Guid.NewGuid():N}.tmp");
            SafeLocalFilePublisher.MoveStagingPath(path, quarantine);
            try
            {
                var renamed = LocalMoveIdentity.Capture(source, quarantine);
                if (!local.Matches(renamed, directory: false, afterRename: true))
                    throw SourceChanged(path);
                if (receipt.Digest is not null &&
                    !string.Equals(await HashFileAsync(quarantine, cancellationToken).ConfigureAwait(false),
                        receipt.Digest, StringComparison.Ordinal))
                    throw SourceChanged(path);
                EnsureLocalSourceUnchanged(source, quarantine, renamed, directory: false);
                cancellationToken.ThrowIfCancellationRequested();
                if (local.Snapshot.Attributes.HasFlag(FileAttributes.Directory))
                    _platformOperations.DeleteDirectory(quarantine, recursive: false, useRecycleBin: false);
                else
                    _platformOperations.DeleteFile(quarantine, useRecycleBin: false);
            }
            catch (Exception error)
            {
                if (!SafeLocalFilePublisher.PathExists(quarantine))
                    throw;
                try { SafeLocalFilePublisher.MoveStagingPath(quarantine, path); }
                catch (Exception recovery)
                {
                    throw new IOException($"Source removal failed; retained source at '{quarantine}'.",
                        new AggregateException(error, recovery));
                }
                throw;
            }
            return;
        }

        // Non-local move sources must be batch providers (enforced by move
        // admission); the batch establishes its own commit/revision boundary.
        if (!SafeFileWriteService.SameDestination(receipt.ObservedSource,
                await source.AsAsync().GetItemAsync(path, cancellationToken).ConfigureAwait(false)) ||
            receipt.Digest is null ||
            !string.Equals(await HashProviderFileAsync(source, path, cancellationToken).ConfigureAwait(false),
                receipt.Digest, StringComparison.Ordinal) ||
            !SafeFileWriteService.SameDestination(receipt.ObservedSource,
                await source.AsAsync().GetItemAsync(path, cancellationToken).ConfigureAwait(false)))
            throw SourceChanged(path);
        await source.AsAsync().DeleteAsync(path, recursive: false, cancellationToken).ConfigureAwait(false);
    }

    private async Task RemoveCopiedDirectoryAsync(
        IFilePanelSource source, CopiedDirectoryReceipt receipt, bool requireEmpty,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.SourceId != receipt.Source.SourceId)
            throw new IOException("Copy receipt refers to a different source provider.");
        string path = receipt.Source.SourcePath;
        if (receipt.LocalIdentity is { } local)
        {
            _dependencies.BeforeDeletePath(path);
            EnsureLocalSourceUnchanged(source, path, local, directory: true);
            if (Directory.EnumerateFileSystemEntries(path).Any())
            {
                if (requireEmpty) throw SourceChanged(path);
                return;
            }
            // Never recursively remove a directory after copying; someone can
            // create a child after the copy plan was expanded.
            _platformOperations.DeleteDirectory(path, recursive: false, useRecycleBin: false);
            return;
        }

        var current = await source.AsAsync().GetItemAsync(path, cancellationToken).ConfigureAwait(false);
        if (current is not { IsDirectory: true } ||
            current.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            current.Attributes != receipt.ObservedSource.Attributes)
            throw SourceChanged(path);
        if ((await source.AsAsync().EnumerateDirectoryAsync(path, cancellationToken).ConfigureAwait(false))
                .Any(item => !item.IsParentDirectory))
        {
            if (requireEmpty) throw SourceChanged(path);
            return;
        }
        await source.AsAsync().DeleteAsync(path, recursive: false, cancellationToken).ConfigureAwait(false);
    }

    private static void EnsureLocalSourceUnchanged(
        IFilePanelSource source, string path, LocalMoveIdentity expected, bool directory)
    {
        if (!expected.Matches(LocalMoveIdentity.Capture(source, path), directory))
            throw SourceChanged(path);
    }

    private static IOException SourceChanged(string path) =>
        new($"Source changed after copying; source retained: '{path}'.");

    private static void EnsureNoFollowedMoveLinks(
        IEnumerable<ProviderOperationPlanItem> plan, IReadOnlyList<PanelLocation> originalRoots)
    {
        // Moving a followed directory link's children would delete files
        // outside the selected link. Explicit copy is the supported operation
        // for materializing a link's target; move the link itself instead.
        foreach (ProviderOperationPlanItem item in plan)
        {
            if (item.Item is null) continue;
            if (item.Item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Move cannot follow a symbolic link: '{item.SourcePath}'. Use CopyLink or Copy.");
            if (item.Source.SourceId == PanelSourceId.Local)
            {
                // Masked plans contain flattened file paths. Check the original
                // selected directories, not just the final file attributes.
                string current = Path.GetFullPath(item.SourcePath);
                string[] roots = originalRoots.Where(root => root.SourceId == PanelSourceId.Local)
                    .Select(root => Path.GetFullPath(root.SourcePath))
                    .Where(root => PathsEqual(current, root) || IsPathInside(current, root))
                    .ToArray();
                if (roots.Length != 0)
                {
                    string root = roots.OrderByDescending(path => path.Length).First();
                    while (!PathsEqual(current, root))
                    {
                        current = Path.GetDirectoryName(current)!;
                        if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                            throw new IOException($"Move cannot follow a symbolic link: '{current}'. Use CopyLink or Copy.");
                    }
                }
            }
            EnsureNoFollowedMoveLinks(item.Children, originalRoots);
        }
    }
}
