using System.Diagnostics;
using System.Text;

namespace CSharpFar.FileSystem;

/// <summary>
/// A same-directory, exclusive staging file and cross-process sidecar lock
/// for local configuration documents. Acquire the lock across read/modify/write
/// when concurrent readers and writers must not lose changes.
/// </summary>
public static class AtomicConfigurationFile
{
    private const int LockAttempts = 50;
    private const int MoveAttempts = 5;
    private const int RetryDelayMilliseconds = 50;

    public static FileStream Acquire(string path)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string lockPath = path + ".lock";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < LockAttempts - 1)
            {
                Thread.Sleep(RetryDelayMilliseconds);
            }
        }
    }

    public static string? ReadTextOrNull(string path)
    {
        try { return File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    /// <summary>Publish only if the loaded document is still current, rechecking after staging.</summary>
    public static void WriteTextIfUnchanged(string path, string? expected, string proposed,
        Action<string, string, bool>? publish = null)
    {
        if (!RequiresWrite(path, expected, proposed))
            return;

        WriteText(path, proposed, (temporary, destination, overwrite) =>
        {
            // Check again immediately before publication. Other current
            // instances cooperate with the lock; this also narrows the race
            // against editors that do not participate in that lock.
            if (!RequiresWrite(destination, expected, proposed))
            {
                File.Delete(temporary);
                return;
            }
            (publish ?? File.Move)(temporary, destination, overwrite);
        });
    }

    private static bool RequiresWrite(string path, string? expected, string proposed)
    {
        string? current = ReadTextOrNull(path);
        if (string.Equals(current, proposed, StringComparison.Ordinal))
            return false;
        if (!string.Equals(current, expected, StringComparison.Ordinal))
            throw new IOException($"Configuration changed on disk: '{path}'. Reload before saving to avoid overwriting newer data.");
        return true;
    }

    public static void WriteText(string path, string content, Action<string, string, bool>? publish = null) =>
        WriteBytes(path, Encoding.UTF8.GetBytes(content), publish);

    public static void WriteBytes(string path, byte[] content, Action<string, string, bool>? publish = null)
    {
        path = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        RejectLinkedDestination(path);

        string temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        bool owned = false;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                owned = true;
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    RejectLinkedDestination(path);
                    (publish ?? File.Move)(temporary, path, true);
                    owned = false;
                    return;
                }
                catch (IOException) when (attempt < MoveAttempts - 1)
                {
                    Thread.Sleep(RetryDelayMilliseconds);
                }
            }
        }
        finally
        {
            if (owned)
            {
                try { File.Delete(temporary); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Cannot clean temporary configuration file '{temporary}' ({cleanup.GetType().Name}).");
                }
            }
        }
    }

    private static void RejectLinkedDestination(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Cannot atomically replace a linked configuration file: '{path}'. Use a regular file.");
    }
}
