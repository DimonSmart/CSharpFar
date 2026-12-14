using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace CSharpFar.Console.Ansi;

internal enum KittyCaptureStatus
{
    NotApplicable, Disabled, Unavailable, Ready, Faulted
}

internal sealed record KittyWindowIdentity(int Id, string CreatedAt, int Columns, int Rows, bool AlternateScreen);

internal sealed record KittyCaptureProbe(KittyCaptureStatus Status, string Reason, KittyRemoteClient? Client = null);

/// <summary>Local socket transport. No commands accepting arbitrary matches are exposed.</summary>
internal sealed class KittyRemoteClient
{
    private const string Prefix = "\x1bP@kitty-cmd";
    private const string End = "\x1b\\";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string _path;
    private readonly string _match;
    private readonly int _windowId;
    private readonly TimeSpan _timeout;
    private readonly int _maxResponseBytes;

    internal KittyRemoteClient(string path, int windowId, TimeSpan? timeout = null, int maxResponseBytes = 16_000_000)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxResponseBytes);
        _path = path;
        _windowId = windowId;
        _match = "id:" + windowId.ToString(CultureInfo.InvariantCulture);
        _timeout = timeout ?? TimeSpan.FromMilliseconds(100);
        if (_timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        _maxResponseBytes = maxResponseBytes;
    }

    internal static async Task<KittyCaptureProbe> ProbeAsync(bool enabled, bool interactive,
        string? windowId, string? listenOn, int columns, int rows, CancellationToken cancellationToken = default)
    {
        if (!interactive || !(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) ||
            !int.TryParse(windowId, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id <= 0)
            return new(KittyCaptureStatus.NotApplicable, "No interactive Kitty window");
        if (!enabled)
            return new(KittyCaptureStatus.Disabled, "Capture not enabled");
        // Do not open TCP connections or inherited file descriptors.
        if (listenOn is null || !listenOn.StartsWith("unix:/", StringComparison.Ordinal))
            return new(KittyCaptureStatus.Unavailable, "No supported local Unix socket");
        string stage = "connect";
        try
        {
            var client = new KittyRemoteClient(listenOn[5..], id);
            stage = "initial window metadata";
            KittyWindowIdentity before = await client.GetWindowIdentityAsync(cancellationToken).ConfigureAwait(false);
            if (before.Columns != columns || before.Rows != rows)
                return new(KittyCaptureStatus.Unavailable, "Kitty viewport does not match the TTY");
            stage = "screen capture";
            string raw = await client.GetTextAsync(cancellationToken).ConfigureAwait(false);
            stage = "final window metadata";
            if (before != await client.GetWindowIdentityAsync(cancellationToken).ConfigureAwait(false))
                return new(KittyCaptureStatus.Unavailable, "Kitty window changed during capture");
            stage = "snapshot parsing";
            _ = KittyTextSnapshot.Parse(raw, columns, rows);
            return new(KittyCaptureStatus.Ready, "Remote text snapshot supported", client);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(KittyCaptureStatus.Unavailable, $"Remote request timed out during {stage}");
        }
        catch (Exception ex) when (ex is IOException or SocketException or JsonException
            or NotSupportedException or ArgumentException or FormatException or OverflowException)
        {
            // Exception messages may contain terminal contents or socket paths.
            return new(KittyCaptureStatus.Faulted, $"Remote snapshot unavailable during {stage} ({ex.GetType().Name})");
        }
    }

    internal async Task<KittyWindowIdentity> GetWindowIdentityAsync(CancellationToken cancellationToken = default)
    {
        string json = await RequestAsync("ls", new { match = _match }, cancellationToken).ConfigureAwait(false);
        return DecodeWindowIdentity(json, _windowId);
    }

    internal static KittyWindowIdentity DecodeWindowIdentity(string json, int windowId)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            KittyWindowIdentity? identity = null;
            foreach (var osWindow in document.RootElement.EnumerateArray())
            foreach (var tab in osWindow.GetProperty("tabs").EnumerateArray())
            foreach (var window in tab.GetProperty("windows").EnumerateArray())
            {
                if (identity is not null || window.GetProperty("id").GetInt32() != windowId)
                    throw new IOException("Unexpected Kitty window identity");
                var created = window.GetProperty("created_at");
                int columns = window.GetProperty("columns").GetInt32();
                int rows = window.GetProperty("lines").GetInt32();
                if (created.ValueKind != JsonValueKind.Number || columns <= 0 || rows <= 0)
                    throw new IOException("Invalid Kitty window metadata");
                identity = new(windowId, created.GetRawText(), columns, rows, window.GetProperty("in_alternate_screen").GetBoolean());
            }
            return identity ?? throw new IOException("Kitty window not found");
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new IOException("Invalid Kitty window metadata");
        }
    }

    // The helper must be installed explicitly in Kitty's config directory.
    // No arbitrary path, arguments or other remote-control commands are accepted.
    internal async Task<KittyViewportState> GetViewportStateAsync(bool capture, CancellationToken cancellationToken = default)
    {
        string json = await RequestAsync("kitten", new
        {
            match = _match, kitten = "csharpfar_viewport.py", args = new[] { capture ? "capture" : "state" }
        }, cancellationToken).ConfigureAwait(false);
        return DecodeViewportState(json, _windowId, capture);
    }

    internal static KittyViewportState DecodeViewportState(string json, int windowId, bool capture)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            int id = root.GetProperty("id").GetInt32();
            int cols = root.GetProperty("columns").GetInt32();
            int rows = root.GetProperty("lines").GetInt32();
            var created = root.GetProperty("created_at");
            int scrolled = root.GetProperty("scrolled_by").GetInt32();
            if (root.GetProperty("protocol").GetInt32() != 1 || id != windowId ||
                cols <= 0 || rows <= 0 || scrolled < 0 || created.ValueKind != JsonValueKind.Number)
                throw new IOException("Invalid Kitty viewport helper metadata");
            var state = new KittyViewportState(
                new(id, created.GetRawText(), cols, rows, root.GetProperty("in_alternate_screen").GetBoolean()),
                scrolled, root.GetProperty("pixel_scroll").GetBoolean(),
                root.GetProperty("scroll_animation").GetBoolean(), root.GetProperty("screen").GetString());
            if ((capture && state.IsAtBottom) != (state.Screen is not null))
                throw new IOException("Unexpected Kitty viewport helper screen");
            return state;
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new IOException("Invalid Kitty viewport helper response");
        }
    }

    internal Task<string> GetTextAsync(CancellationToken cancellationToken = default) =>
        RequestAsync("get-text", new { match = _match, extent = "screen", ansi = true, cursor = true, wrap_markers = true }, cancellationToken);

    internal async Task ScrollToBottomAsync(CancellationToken cancellationToken = default) =>
        _ = await RequestAsync("scroll-window", new { match = _match, amount = new object?[] { "end", null } }, cancellationToken, TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);

    // Integration harness only; never used by the application's background render.
    internal async Task ScrollToTopForTestAsync(CancellationToken cancellationToken = default) =>
        _ = await RequestAsync("scroll-window", new { match = _match, amount = new object?[] { "start", null } }, cancellationToken, TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);

    private async Task<string> RequestAsync(string command, object payload, CancellationToken cancellationToken, TimeSpan? operationTimeout = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(operationTimeout ?? _timeout);
        var token = budget.Token;
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(_path), token).ConfigureAwait(false);
        byte[] request = Utf8.GetBytes(Prefix + JsonSerializer.Serialize(new
        {
            cmd = command, version = new[] { 0, 49, 2 }, no_response = false, payload
        }) + End);
        for (int sent = 0; sent < request.Length;)
        {
            int count = await socket.SendAsync(request.AsMemory(sent), SocketFlags.None, token).ConfigureAwait(false);
            if (count == 0)
                throw new IOException("Incomplete Kitty request");
            sent += count;
        }

        using var response = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (true)
        {
            int count = await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, token).ConfigureAwait(false);
            if (count == 0)
                throw new IOException("Incomplete Kitty response");
            if (response.Length + count > _maxResponseBytes)
                throw new IOException("Oversized Kitty response");
            response.Write(buffer, 0, count);
            var bytes = response.GetBuffer();
            // The only raw ESC after the prefix is the DCS terminator. JSON escapes control characters.
            if (response.Length < 2 || bytes[response.Length - 2] != 27 || bytes[response.Length - 1] != 92)
                continue;
            return DecodeResponse(Utf8.GetString(bytes, 0, checked((int)response.Length)), command is "get-text" or "ls" or "kitten");
        }
    }

    internal static string DecodeResponse(string response, bool requireText)
    {
        if (!response.StartsWith(Prefix, StringComparison.Ordinal) || !response.EndsWith(End, StringComparison.Ordinal))
            throw new IOException("Invalid Kitty response framing");
        using var json = JsonDocument.Parse(response[Prefix.Length..^End.Length]);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            throw new IOException("Kitty rejected the request");
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String)
            return data.GetString()!;
        if (requireText)
            throw new IOException("Missing Kitty text response");
        return "";
    }
}
