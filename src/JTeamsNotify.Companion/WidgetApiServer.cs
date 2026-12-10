using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace JTeamsNotify.Companion;

public sealed class WidgetApiServer : IDisposable
{
    public const int Port = 38473;

    private readonly TeamsActivityTracker _activityTracker;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly List<Channel<string>> _eventClients = [];
    private readonly object _eventClientsSync = new();
    private TcpListener? _listener;
    private Task? _listenerTask;
    private readonly int _port;
    private string _pairingKey;
    private CancellationTokenSource _keyCancellation = new();

    public WidgetApiServer(TeamsActivityTracker activityTracker, string pairingKey, int port = Port)
    {
        ValidatePairingKey(pairingKey);
        _pairingKey = pairingKey;
        _port = port;
        _activityTracker = activityTracker;
        _activityTracker.ActivityChanged += ActivityTracker_ActivityChanged;
    }

    public bool IsRunning => _listener is not null;
    internal int ListeningPort => (_listener?.LocalEndpoint as IPEndPoint)?.Port ?? _port;

    public string PairingKey
    {
        get
        {
            lock (_eventClientsSync)
            {
                return _pairingKey;
            }
        }
    }

    public void ReplacePairingKey(string pairingKey)
    {
        ValidatePairingKey(pairingKey);
        CancellationTokenSource previous;
        lock (_eventClientsSync)
        {
            _pairingKey = pairingKey;
            previous = _keyCancellation;
            _keyCancellation = new CancellationTokenSource();
        }

        previous.Cancel();
        previous.Dispose();
    }

    private static void ValidatePairingKey(string value)
    {
        if (value.Length != 64 || !value.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("A pairing key must contain 64 hexadecimal characters.", nameof(value));
        }
    }

    public void Start()
    {
        if (_listener is not null)
        {
            return;
        }

        _listener = new TcpListener(IPAddress.Loopback, _port);
        _listener.Start();
        _listenerTask = AcceptConnectionsAsync(_cancellation.Token);
    }

    public void Dispose()
    {
        _activityTracker.ActivityChanged -= ActivityTracker_ActivityChanged;
        _cancellation.Cancel();
        _keyCancellation.Cancel();
        _listener?.Stop();
        _listener = null;
        lock (_eventClientsSync)
        {
            foreach (var client in _eventClients)
            {
                client.Writer.TryComplete();
            }

            _eventClients.Clear();
        }
        _cancellation.Dispose();
        _keyCancellation.Dispose();
    }

    private async Task AcceptConnectionsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync(cancellationToken);
                _ = HandleClientAsync(client, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Widget API listener error: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                string? request;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    request = await ReadRequestHeadersAsync(stream, timeout.Token);
                }

                if (request is null)
                {
                    await WriteResponseAsync(stream, "400 Bad Request", [], cancellationToken);
                    return;
                }

                var lines = request.Split("\r\n", StringSplitOptions.None);
                var requestParts = lines[0].Split(' ', StringSplitOptions.None);
                var method = requestParts.ElementAtOrDefault(0);
                var path = requestParts.ElementAtOrDefault(1);
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
                {
                    var separator = line.IndexOf(':');
                    if (separator <= 0
                        || !headers.TryAdd(line[..separator], line[(separator + 1)..].Trim()))
                    {
                        await WriteResponseAsync(stream, "400 Bad Request", [], cancellationToken);
                        return;
                    }
                }

                if (requestParts.Length != 3 || requestParts[2] != "HTTP/1.1"
                    || !headers.TryGetValue("Host", out var host)
                    || host != $"127.0.0.1:{ListeningPort}")
                {
                    await WriteResponseAsync(stream, "400 Bad Request", [], cancellationToken);
                    return;
                }

                headers.TryGetValue("Origin", out var origin);
                // Qt file widgets use "file://"; other browsers use opaque "null".
                // Neither shared origin identifies a trusted widget without its key.
                if (origin is not null && origin != "null" && origin != "file://"
                    && origin != $"http://127.0.0.1:{ListeningPort}")
                {
                    await WriteResponseAsync(stream, "403 Forbidden", [], cancellationToken);
                    return;
                }

                if (method == "OPTIONS")
                {
                    if (origin is null
                        || !headers.TryGetValue("Access-Control-Request-Method", out var requestedMethod)
                        || (requestedMethod != "GET" && requestedMethod != "POST")
                        || !headers.TryGetValue("Access-Control-Request-Headers", out var requestedHeaders)
                        || requestedHeaders.Split(',').Any(header =>
                            !header.Trim().Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                            && !header.Trim().Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
                    {
                        await WriteResponseAsync(stream, "403 Forbidden", [], cancellationToken);
                        return;
                    }

                    await WriteResponseAsync(stream, "204 No Content", [], cancellationToken, origin);
                    return;
                }

                CancellationToken keyCancellation;
                lock (_eventClientsSync)
                {
                    var expected = Encoding.ASCII.GetBytes($"Bearer {_pairingKey}");
                    headers.TryGetValue("Authorization", out var authorization);
                    if (!CryptographicOperations.FixedTimeEquals(
                        Encoding.ASCII.GetBytes(authorization ?? ""), expected))
                    {
                        keyCancellation = new CancellationToken(canceled: true);
                    }
                    else
                    {
                        keyCancellation = _keyCancellation.Token;
                    }
                }

                if (keyCancellation.IsCancellationRequested)
                {
                    await WriteResponseAsync(stream, "401 Unauthorized", [], cancellationToken, origin);
                    return;
                }

                using var session = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, keyCancellation);
                cancellationToken = session.Token;
                cancellationToken.ThrowIfCancellationRequested();

                if (method == "POST" && path == "/api/notifications/clear")
                {
                    _activityTracker.Clear();
                    await WriteResponseAsync(stream, "204 No Content", [], cancellationToken, origin);
                    return;
                }

                if (method == "POST"
                    && path?.StartsWith("/api/notifications/", StringComparison.Ordinal) == true
                    && path.EndsWith("/dismiss", StringComparison.Ordinal))
                {
                    var encodedId = path[
                        "/api/notifications/".Length..
                        ^"/dismiss".Length];
                    _activityTracker.Dismiss(Uri.UnescapeDataString(encodedId));
                    await WriteResponseAsync(stream, "204 No Content", [], cancellationToken, origin);
                    return;
                }

                if (method == "GET" && path == "/api/notifications/events")
                {
                    await WriteEventStreamAsync(stream, origin, cancellationToken);
                    return;
                }

                if (method != "GET" || path != "/api/notifications")
                {
                    await WriteResponseAsync(
                        stream,
                        "404 Not Found",
                        JsonSerializer.SerializeToUtf8Bytes(new { error = "Not found" }),
                        cancellationToken, origin);
                    return;
                }

                var body = Encoding.UTF8.GetBytes(SerializeSnapshot());

                await WriteResponseAsync(stream, "200 OK", body, cancellationToken, origin);
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Widget API request error: {ex.Message}");
            }
        }
    }

    private static async Task<string?> ReadRequestHeadersAsync(
        NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[16384];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (read == 0)
            {
                return null;
            }

            var start = Math.Max(0, length - 3);
            length += read;
            for (var index = start; index <= length - 4; index++)
            {
                if (buffer[index] == '\r' && buffer[index + 1] == '\n'
                    && buffer[index + 2] == '\r' && buffer[index + 3] == '\n')
                {
                    return Encoding.ASCII.GetString(buffer, 0, index);
                }
            }
        }

        return null;
    }

    private async Task WriteEventStreamAsync(
        NetworkStream stream,
        string? origin,
        CancellationToken cancellationToken)
    {
        var headers = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\n"
            + "Content-Type: text/event-stream; charset=utf-8\r\n"
            + "Cache-Control: no-store\r\n"
            + CorsHeaders(origin)
            + "Connection: keep-alive\r\n\r\n");
        await stream.WriteAsync(headers, cancellationToken);
        await stream.FlushAsync(cancellationToken);

        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

        lock (_eventClientsSync)
        {
            _eventClients.Add(channel);
        }

        channel.Writer.TryWrite(SerializeEvent());
        try
        {
            await foreach (var message in channel.Reader.ReadAllAsync(cancellationToken))
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes(message), cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
        }
        finally
        {
            lock (_eventClientsSync)
            {
                _eventClients.Remove(channel);
            }
        }
    }

    private void ActivityTracker_ActivityChanged(object? sender, EventArgs e)
    {
        var message = SerializeEvent();
        lock (_eventClientsSync)
        {
            foreach (var client in _eventClients)
            {
                client.Writer.TryWrite(message);
            }
        }
    }

    private string SerializeEvent()
    {
        return $"data: {SerializeSnapshot()}\n\n";
    }

    private string SerializeSnapshot()
    {
        var snapshot = _activityTracker.GetSnapshot();
        var notifications = snapshot.Items
            .Select(item => new
            {
                id = item.Id,
                label = item.Label,
                count = 1,
                observedAt = item.ObservedAt,
            })
            .ToArray();
        return JsonSerializer.Serialize(new
        {
            notifications,
            lastObservedAt = snapshot.LastObservedAt == default
                ? (DateTimeOffset?)null
                : snapshot.LastObservedAt,
        });
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        string status,
        byte[] body,
        CancellationToken cancellationToken,
        string? origin = null)
    {
        var headers = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\n"
            + "Content-Type: application/json; charset=utf-8\r\n"
            + "Cache-Control: no-store\r\n"
            + "X-Content-Type-Options: nosniff\r\n"
            + CorsHeaders(origin)
            + "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n"
            + "Access-Control-Allow-Headers: Authorization, Content-Type\r\n"
            + $"Content-Length: {body.Length}\r\n"
            + "Connection: close\r\n\r\n");

        await stream.WriteAsync(headers, cancellationToken);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body, cancellationToken);
        }
    }

    private static string CorsHeaders(string? origin) =>
        origin is null ? "" : $"Access-Control-Allow-Origin: {origin}\r\nVary: Origin\r\n";
}