using System.Diagnostics;
using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;

namespace CSharpFar.FileSystem;

internal sealed class FileOperationState : IFileOperationErrorSink
{
    private readonly FileOperationKind _kind;
    private readonly IProgress<FileOperationProgress>? _progress;
    private readonly IFileOperationPauseController? _pauseController;
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly Stopwatch _progressStopwatch = new();
    private long _totalBytes;
    private int _totalItems;
    private long _bytesProcessed;
    private int _itemsDone;
    private int _foldersDone;

    public FileOperationState(
        FileOperationKind kind,
        IProgress<FileOperationProgress>? progress,
        IFileOperationPauseController? pauseController)
    {
        _kind = kind;
        _progress = progress;
        _pauseController = pauseController;
    }

    public void WaitIfPaused(CancellationToken cancellationToken) =>
        _pauseController?.WaitIfPaused(cancellationToken);

    public int CopiedCount { get; set; }
    public int MovedCount { get; set; }
    public int DeletedCount { get; set; }
    public int CreatedDirectoryCount { get; set; }
    public int SkippedCount { get; set; }
    public bool Cancelled { get; set; }
    public bool PartiallyMoved { get; set; }
    public bool PublicationUnknown { get; set; }
    public FileConflictDecisionPolicy Conflicts { get; } = new();
    public List<FileOperationItemError> Errors { get; } = [];
    public List<FileOperationItemError> Warnings { get; } = [];
    public void AddWarning(string path, string message) => Warnings.Add(new FileOperationItemError { Path = path, Message = message });

    public void SetTotals(long totalBytes, int totalItems)
    {
        _totalBytes = totalBytes;
        _totalItems = totalItems;
    }

    public void StartProgressTimer()
    {
        if (!_progressStopwatch.IsRunning)
            _progressStopwatch.Start();
    }

    public void AddBytes(long bytes) => _bytesProcessed += bytes;

    public void CompleteItem() => _itemsDone++;

    public void CompleteFolder() => _foldersDone++;

    public void AddError(string path, string message)
    {
        Errors.Add(new FileOperationItemError { Path = path, Message = message });
    }

    public void ReportScanning(string currentPath, int fileCount, int folderCount, long byteCount)
    {
        _progress?.Report(new FileOperationProgress
        {
            Kind = _kind,
            Phase = FileOperationPhase.Scanning,
            CurrentPath = currentPath,
            CurrentBytesDone = 0,
            CurrentBytesTotal = 0,
            TotalBytesDone = byteCount,
            TotalBytesTotal = 0,
            ItemsDone = fileCount,
            ItemsTotal = 0,
            FoldersDone = folderCount,
            BytesPerSecond = 0,
            TimeRemaining = null,
            Elapsed = _stopwatch.Elapsed,
        });
    }

    public void ReportValidation(
        string currentPath,
        string currentDestinationPath,
        long currentBytesTotal,
        string statusMessage,
        long? resumeOffset,
        long? rollbackBytes)
    {
        long acceptedBytes = resumeOffset.GetValueOrDefault();
        _progress?.Report(new FileOperationProgress
        {
            Kind = _kind,
            Phase = FileOperationPhase.Validating,
            CurrentPath = currentPath,
            CurrentDestinationPath = currentDestinationPath,
            StatusMessage = statusMessage,
            CurrentBytesDone = acceptedBytes,
            CurrentBytesTotal = currentBytesTotal,
            TotalBytesDone = _bytesProcessed + acceptedBytes,
            TotalBytesTotal = _totalBytes,
            ResumeOffset = resumeOffset,
            ResumeRollbackBytes = rollbackBytes,
            ItemsDone = _itemsDone,
            ItemsTotal = _totalItems,
            FoldersDone = _foldersDone,
            BytesPerSecond = 0,
            TimeRemaining = null,
            Elapsed = _progressStopwatch.Elapsed,
        });
    }

    public void ReportDeleting(string currentPath, long currentBytesDone, long currentBytesTotal)
    {
        double seconds = Math.Max(_progressStopwatch.Elapsed.TotalSeconds, 0.001);
        double speed = _bytesProcessed / seconds;
        TimeSpan? remaining = speed <= 0 || _totalBytes <= _bytesProcessed
            ? null
            : TimeSpan.FromSeconds((_totalBytes - _bytesProcessed) / speed);

        _progress?.Report(new FileOperationProgress
        {
            Kind = _kind,
            Phase = FileOperationPhase.Deleting,
            CurrentPath = currentPath,
            StatusMessage = "Deleting the file",
            CurrentBytesDone = currentBytesDone,
            CurrentBytesTotal = currentBytesTotal,
            TotalBytesDone = _bytesProcessed,
            TotalBytesTotal = _totalBytes,
            ItemsDone = _itemsDone,
            ItemsTotal = _totalItems,
            FoldersDone = _foldersDone,
            BytesPerSecond = speed,
            TimeRemaining = remaining,
            Elapsed = _progressStopwatch.Elapsed,
        });
    }

    public void Report(string currentPath, string? currentDestinationPath, long currentBytesDone, long currentBytesTotal)
    {
        double seconds = Math.Max(_progressStopwatch.Elapsed.TotalSeconds, 0.001);
        double speed = _bytesProcessed / seconds;
        TimeSpan? remaining = speed <= 0 || _totalBytes <= _bytesProcessed
            ? null
            : TimeSpan.FromSeconds((_totalBytes - _bytesProcessed) / speed);

        _progress?.Report(new FileOperationProgress
        {
            Kind = _kind,
            Phase = FileOperationPhase.Copying,
            CurrentPath = currentPath,
            CurrentDestinationPath = currentDestinationPath,
            CurrentBytesDone = currentBytesDone,
            CurrentBytesTotal = currentBytesTotal,
            TotalBytesDone = _bytesProcessed,
            TotalBytesTotal = _totalBytes,
            ItemsDone = _itemsDone,
            ItemsTotal = _totalItems,
            FoldersDone = _foldersDone,
            BytesPerSecond = speed,
            TimeRemaining = remaining,
            Elapsed = _progressStopwatch.Elapsed,
        });
    }

    public void ReportCommitting(string destinationPath)
    {
        _progress?.Report(new FileOperationProgress
        {
            Kind = _kind,
            Phase = FileOperationPhase.Committing,
            CurrentPath = destinationPath,
            StatusMessage = "Committing changes",
            TotalBytesDone = _bytesProcessed,
            TotalBytesTotal = _totalBytes,
            ItemsDone = _itemsDone,
            ItemsTotal = _totalItems,
            FoldersDone = _foldersDone,
            Elapsed = _progressStopwatch.Elapsed,
        });
    }

    public FileOperationResult ToResult() =>
        new()
        {
            Kind = _kind,
            CopiedCount = CopiedCount,
            MovedCount = MovedCount,
            DeletedCount = DeletedCount,
            CreatedDirectoryCount = CreatedDirectoryCount,
            SkippedCount = SkippedCount,
            Cancelled = Cancelled,
            PartiallyMoved = PartiallyMoved,
            PublicationUnknown = PublicationUnknown,
            BytesProcessed = _bytesProcessed,
            TotalBytes = _totalBytes,
            Errors = Errors,
            Warnings = Warnings,
        };
}
