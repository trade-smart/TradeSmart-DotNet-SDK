using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>What the scripted server does with a request, decided as soon as its request line is read.</summary>
internal enum ServerAction
{
    /// <summary>Read the whole request and answer <c>200</c>; the connection stays open (keep-alive).</summary>
    Answer,

    /// <summary>Read the whole request (headers and body), then reset the connection without answering.</summary>
    ResetAfterBody,

    /// <summary>Close the connection right after the request line, without reading further or answering.</summary>
    CloseAfterRequestLine,

    /// <summary>Read the whole request and never answer, until the server stops.</summary>
    Hold,

    /// <summary>Read the whole request and write the responder's raw response text; the connection stays open.</summary>
    Respond,

    /// <summary>Read the whole request, write the responder's raw response text, then hold until the server stops.</summary>
    RespondAndHold,

    /// <summary>
    /// Read the whole request, then write the responder's raw response text in parts: it is split at each
    /// <see cref="LoopbackHttpServer.PartBreak"/>, and the server waits the part gap before each part after the first.
    /// The connection stays open.
    /// </summary>
    RespondInParts,
}

/// <summary>One request as the server saw it; counted as soon as its request line arrived.</summary>
internal sealed class ReceivedRequest
{
    public required int ConnectionId { get; init; }

    public required int IndexOnConnection { get; init; }

    public required int GlobalIndex { get; init; }

    public required string RequestLine { get; init; }

    /// <summary>The body, when it was read in full; <c>null</c> otherwise.</summary>
    public string? Body { get; set; }

    /// <summary>The header lines as received (<c>Name: value</c>), once the headers were read in full.</summary>
    public IReadOnlyList<string> Headers { get; set; } = [];

    public string Path => RequestLine.Split(' ')[1];

    /// <summary>The values of every header named <paramref name="name"/> (names compare ignoring case).</summary>
    public IReadOnlyList<string> HeaderValues(string name) =>
        [.. Headers
            .Where(line => line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))
            .Select(line => line[(name.Length + 1)..].Trim())];
}

/// <summary>
/// A scripted HTTP/1.1 server on a loopback <see cref="TcpListener"/>. It counts every request per
/// connection (a request counts once its request line is read) and, per request, answers, resets after
/// the body, closes after the request line or holds; optionally it closes connections that stay idle.
/// Call <see cref="StopAsync"/> after disposing the client: the counts are final only then.
/// </summary>
internal sealed class LoopbackHttpServer : IAsyncDisposable
{
    private const string AnswerBody = "{\"stat\":\"Ok\"}";

    private readonly TcpListener _listener;
    private readonly Func<ReceivedRequest, ServerAction> _script;
    private readonly Func<ReceivedRequest, string>? _responder;
    private readonly TimeSpan _partGap;
    private readonly TimeSpan? _idleClose;
    private readonly CancellationTokenSource _stopAccepting = new();
    private readonly CancellationTokenSource _releaseHeld = new();
    private readonly CancellationTokenSource _abort = new();
    private readonly Lock _gate = new();
    private readonly List<ReceivedRequest> _requests = [];
    private readonly List<Task> _handlers = [];
    private readonly List<TcpClient> _sockets = [];
    private readonly Task _acceptLoop;
    private int _connectionCount;
    private bool _stopped;

    /// <param name="script">What to do with each request.</param>
    /// <param name="idleClose">Close a connection idle for this long; <c>null</c> keeps it open.</param>
    /// <param name="responder">
    /// The raw HTTP response text (status line, headers, blank line, body) for <see cref="ServerAction.Respond"/> and
    /// <see cref="ServerAction.RespondAndHold"/>; also <see cref="ServerAction.RespondInParts"/>, split at
    /// <see cref="PartBreak"/>.
    /// </param>
    /// <param name="partGap">The pause before each part after the first, for <see cref="ServerAction.RespondInParts"/>.</param>
    public LoopbackHttpServer(
        Func<ReceivedRequest, ServerAction> script,
        TimeSpan? idleClose = null,
        Func<ReceivedRequest, string>? responder = null,
        TimeSpan partGap = default)
    {
        _script = script;
        _responder = responder;
        _partGap = partGap;
        _idleClose = idleClose;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        BaseUri = LoopbackGuard.CheckedUri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/");
        _acceptLoop = AcceptLoopAsync();
    }

    /// <summary>Where <see cref="ServerAction.RespondInParts"/> splits a response (a character no test response holds).</summary>
    public const char PartBreak = '\u0001';

    public Uri BaseUri { get; }

    public int ConnectionCount
    {
        get
        {
            lock (_gate)
            {
                return _connectionCount;
            }
        }
    }

    public IReadOnlyList<ReceivedRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    public int CountRequests(string path) => Requests.Count(request => request.Path == path);

    public Uri UriFor(string path) => new(BaseUri, path.TrimStart('/'));

    /// <summary>
    /// Stops accepting, still serves every connection already waiting in the backlog, releases held
    /// requests and waits for every connection handler, so the counts include everything the client sent.
    /// </summary>
    public async Task StopAsync()
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
        }

        await _stopAccepting.CancelAsync().ConfigureAwait(false);
        await _acceptLoop.ConfigureAwait(false);
        while (_listener.Pending())
        {
            Track(_listener.AcceptTcpClient());
        }

        _listener.Stop();
        await _releaseHeld.CancelAsync().ConfigureAwait(false);
        Task[] handlers;
        lock (_gate)
        {
            handlers = [.. _handlers];
        }

        var all = Task.WhenAll(handlers);
        if (await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false) != all)
        {
            await _abort.CancelAsync().ConfigureAwait(false);
            CloseAllSockets();
            throw new TimeoutException("a loopback server connection handler did not finish");
        }

        await all.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        finally
        {
            await _abort.CancelAsync().ConfigureAwait(false);
            CloseAllSockets();
            _stopAccepting.Dispose();
            _releaseHeld.Dispose();
            _abort.Dispose();
        }
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (true)
            {
                TcpClient socket = await _listener.AcceptTcpClientAsync(_stopAccepting.Token).ConfigureAwait(false);
                Track(socket);
            }
        }
        catch (OperationCanceledException)
        {
            // StopAsync drains the backlog itself.
        }
    }

    private void Track(TcpClient socket)
    {
        lock (_gate)
        {
            _connectionCount++;
            int connectionId = _connectionCount;
            _sockets.Add(socket);
            _handlers.Add(Task.Run(() => HandleConnectionAsync(socket, connectionId)));
        }
    }

    private void CloseAllSockets()
    {
        lock (_gate)
        {
            foreach (TcpClient socket in _sockets)
            {
                socket.Dispose();
            }
        }
    }

    private async Task HandleConnectionAsync(TcpClient socket, int connectionId)
    {
        var reader = new ConnectionReader(socket.GetStream(), _abort.Token);
        try
        {
            for (int index = 1; ; index++)
            {
                if (!await reader.WaitForDataAsync(_idleClose).ConfigureAwait(false))
                {
                    // End of stream, or idle for longer than the idle-close time: close gracefully.
                    socket.Client.Shutdown(SocketShutdown.Both);
                    return;
                }

                string? requestLine = await reader.ReadLineAsync().ConfigureAwait(false);
                if (requestLine is null)
                {
                    return;
                }

                ReceivedRequest request;
                lock (_gate)
                {
                    request = new ReceivedRequest
                    {
                        ConnectionId = connectionId,
                        IndexOnConnection = index,
                        GlobalIndex = _requests.Count + 1,
                        RequestLine = requestLine,
                    };
                    _requests.Add(request);
                }

                ServerAction action = _script(request);
                if (action == ServerAction.CloseAfterRequestLine)
                {
                    socket.Client.Close();
                    return;
                }

                int contentLength = 0;
                var headers = new List<string>();
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { Length: > 0 } header)
                {
                    headers.Add(header);
                    const string Name = "content-length:";
                    if (header.StartsWith(Name, StringComparison.OrdinalIgnoreCase))
                    {
                        contentLength = int.Parse(header.AsSpan(Name.Length).Trim(), CultureInfo.InvariantCulture);
                    }
                }

                request.Headers = headers;
                byte[]? body = await reader.ReadExactlyAsync(contentLength).ConfigureAwait(false);
                if (body is null)
                {
                    return;
                }

                request.Body = Encoding.UTF8.GetString(body);
                switch (action)
                {
                    case ServerAction.ResetAfterBody:
                        socket.Client.LingerState = new LingerOption(true, 0);
                        socket.Client.Close();
                        return;
                    case ServerAction.Hold:
                        await Task.Delay(Timeout.Infinite, _releaseHeld.Token).ConfigureAwait(false);
                        return;
                    case ServerAction.Respond:
                    case ServerAction.RespondAndHold:
                        string reply = (_responder ?? throw new InvalidOperationException("no responder"))(request);
                        // Latin-1: each char is one byte, so a responder can write any byte (UTF-8 bodies included).
                        await socket.GetStream().WriteAsync(Encoding.Latin1.GetBytes(reply), _abort.Token)
                            .ConfigureAwait(false);
                        if (action == ServerAction.RespondAndHold)
                        {
                            await Task.Delay(Timeout.Infinite, _releaseHeld.Token).ConfigureAwait(false);
                            return;
                        }

                        break;
                    case ServerAction.RespondInParts:
                        string text = (_responder ?? throw new InvalidOperationException("no responder"))(request);
                        string[] parts = text.Split(PartBreak);
                        for (int part = 0; part < parts.Length; part++)
                        {
                            if (part > 0)
                            {
                                await Task.Delay(_partGap, _abort.Token).ConfigureAwait(false);
                            }

                            await socket.GetStream().WriteAsync(Encoding.Latin1.GetBytes(parts[part]), _abort.Token)
                                .ConfigureAwait(false);
                            await socket.GetStream().FlushAsync(_abort.Token).ConfigureAwait(false);
                        }

                        break;
                    default:
                        string response =
                            "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: "
                            + AnswerBody.Length.ToString(CultureInfo.InvariantCulture)
                            + "\r\n\r\n"
                            + AnswerBody;
                        await socket.GetStream().WriteAsync(Encoding.ASCII.GetBytes(response), _abort.Token)
                            .ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException
            or ObjectDisposedException)
        {
            // The client went away, or the server was stopped; the counts so far stand.
        }
        finally
        {
            socket.Dispose();
        }
    }

    /// <summary>A small buffered reader over one connection: lines, exact byte counts, idle waits.</summary>
    private sealed class ConnectionReader(NetworkStream stream, CancellationToken abort)
    {
        private readonly byte[] _buffer = new byte[8192];
        private int _start;
        private int _end;

        /// <summary>True when bytes are buffered or arrive; false on end of stream or after the idle time.</summary>
        public async Task<bool> WaitForDataAsync(TimeSpan? idle)
        {
            if (_start < _end)
            {
                return true;
            }

            if (idle is null)
            {
                return await FillAsync(abort).ConfigureAwait(false);
            }

            using var idleCancel = CancellationTokenSource.CreateLinkedTokenSource(abort);
            idleCancel.CancelAfter(idle.Value);
            try
            {
                return await FillAsync(idleCancel.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!abort.IsCancellationRequested)
            {
                return false;
            }
        }

        public async Task<string?> ReadLineAsync()
        {
            var line = new StringBuilder();
            while (true)
            {
                if (_start == _end && !await FillAsync(abort).ConfigureAwait(false))
                {
                    return null;
                }

                byte next = _buffer[_start++];
                if (next == (byte)'\n')
                {
                    return line.ToString().TrimEnd('\r');
                }

                line.Append((char)next);
            }
        }

        public async Task<byte[]?> ReadExactlyAsync(int count)
        {
            byte[] result = new byte[count];
            int filled = 0;
            while (filled < count)
            {
                if (_start == _end && !await FillAsync(abort).ConfigureAwait(false))
                {
                    return null;
                }

                int take = Math.Min(count - filled, _end - _start);
                Array.Copy(_buffer, _start, result, filled, take);
                _start += take;
                filled += take;
            }

            return result;
        }

        private async Task<bool> FillAsync(CancellationToken cancellationToken)
        {
            _start = 0;
            _end = await stream.ReadAsync(_buffer, cancellationToken).ConfigureAwait(false);
            return _end > 0;
        }
    }
}
