namespace CSharpFar.Console.Ansi;

/// <summary>
/// Used synchronously by the owner of the existing raw input stream. Bytes that
/// are not the private CPR response are returned to its normal replay queue.
/// </summary>
internal sealed class TerminalReplyRouter(
    IAnsiInputByteReader physicalInput,
    Action<IEnumerable<byte>> replay,
    Action<string> writeControl)
{
    private bool _inProgress;
    private bool _responseUncertain;

    internal bool TrySynchronize(int timeoutMilliseconds = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMilliseconds);
        // An untagged delayed reply must never satisfy a subsequent request.
        if (_inProgress || _responseUncertain)
            return false;

        cancellationToken.ThrowIfCancellationRequested();
        _inProgress = true;
        var deferred = new List<byte>();
        var candidate = new List<byte>(24);
        bool confirmed = false;
        long deadline = Environment.TickCount64 + timeoutMilliseconds;
        try
        {
            // DEC-private CPR is distinct from legacy CSI 1;modifier R (F3).
            writeControl("\x1b[?6n");
            while (Environment.TickCount64 < deadline && deferred.Count < 65536)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int remaining = (int)Math.Max(0, deadline - Environment.TickCount64);
                if (remaining == 0 || !physicalInput.WaitForInput(Math.Min(remaining, 20)))
                    continue;
                if (!physicalInput.TryReadByte(out byte value))
                    break;

                if (candidate.Count == 0 && value != 0x1b)
                {
                    deferred.Add(value);
                    continue;
                }

                candidate.Add(value);
                if (IsPrivateCursorReport(CollectionsMarshalSpan(candidate)))
                {
                    confirmed = true;
                    candidate.Clear();
                    return true;
                }

                if (IsPossiblePrivateCursorPrefix(CollectionsMarshalSpan(candidate)))
                    continue;

                // Preserve all unrelated bytes, including ordinary function keys.
                // A new ESC can begin a fresh candidate.
                if (value == 0x1b && candidate.Count > 1)
                {
                    deferred.AddRange(candidate.Take(candidate.Count - 1));
                    candidate.Clear();
                    candidate.Add(value);
                }
                else
                {
                    deferred.AddRange(candidate);
                    candidate.Clear();
                }
            }

            return false;
        }
        finally
        {
            _responseUncertain = !confirmed;
            _inProgress = false;
            deferred.AddRange(candidate);
            replay(deferred);
        }
    }

    private static ReadOnlySpan<byte> CollectionsMarshalSpan(List<byte> bytes) =>
        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bytes);

    internal static bool IsPrivateCursorReport(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 7 && bytes[^1] == (byte)'R' &&
        IsPossiblePrivateCursorPrefix(bytes[..^1]) &&
        HasPositiveCoordinates(bytes[3..^1]);

    private static bool IsPossiblePrivateCursorPrefix(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> prefix = "\x1b[?"u8;
        if (bytes.Length <= prefix.Length)
            return prefix.StartsWith(bytes);
        if (!bytes.StartsWith(prefix) || bytes.Length > 24)
            return false;
        bool separator = false;
        int digits = 0;
        foreach (byte value in bytes[prefix.Length..])
        {
            if (value == (byte)';' && !separator && digits > 0)
            {
                separator = true;
                digits = 0;
            }
            else if (value is >= (byte)'0' and <= (byte)'9' && digits < 10)
            {
                digits++;
            }
            else
                return false;
        }
        return true;
    }

    private static bool HasPositiveCoordinates(ReadOnlySpan<byte> bytes)
    {
        int separator = bytes.IndexOf((byte)';');
        return separator > 0 && separator < bytes.Length - 1 &&
            int.TryParse(bytes[..separator], out int row) && row > 0 &&
            int.TryParse(bytes[(separator + 1)..], out int column) && column > 0;
    }
}
