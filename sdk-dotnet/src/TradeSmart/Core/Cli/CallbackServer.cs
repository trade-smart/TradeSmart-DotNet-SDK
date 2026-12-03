using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TradeSmartOnline.Sdk.Core.Http;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Cli;

/// <summary>
/// The local server that receives the login redirect <c>GET /callback?code=...</c> (contract §6.6 step 1), on a
/// <see cref="TcpListener"/> bound to the given address only; requests are read with the package's one HTTP/1.1 head
/// reader (<see cref="HttpHead"/>, shared with the offline broker's server).
/// </summary>
/// <remarks>
/// It answers 200 for the first request carrying a code, 409 "Login already received. You can close this window." for
/// every later one (the first code wins), 400 without a code, 404 for any other path and 501 for any other method.
/// Each connection is served on its own task and gets 10 s for the request and the reply (then up to 2 s more to drain
/// what the peer still sends), so an idle connection a browser opens speculatively never delays the real redirect. At
/// most 32 are open at once: a new one beyond that closes the oldest connection that has not sent a whole request line
/// yet, or is itself refused when every open one has, so a flood of idle connections from another local process cannot
/// use up sockets or push out a redirect in progress. Nothing is logged: the request line carries the code.
/// </remarks>
internal sealed class CallbackServer : IDisposable
{
    /// <summary>The path of the redirect URL.</summary>
    public const string CallbackPath = "/callback";

    /// <summary>The longest request head read; a longer one is refused.</summary>
    private const int MaxHead = 8192;

    /// <summary>The most connections served at once.</summary>
    public const int DefaultMaxConnections = 32;

    /// <summary>How long a connection may take to send its request and get the reply before it is closed.</summary>
    public static readonly TimeSpan DefaultConnectionTime = TimeSpan.FromSeconds(10);

    /// <summary>How long unread input is drained after a reply, so the reply is not lost to a reset.</summary>
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(2);

    private readonly TcpListener _listener;
    private readonly int _maxConnections;
    private readonly TimeSpan _connectionTime;
    private readonly CancellationTokenSource _stop = new();
    private readonly ManualResetEventSlim _received = new(false);
    private readonly Lock _gate = new();
    private readonly List<Connection> _open = []; // oldest first
    private readonly Task _accepting;
    private int _claimed;
    private int _accepted;
    private int _spoken;
    private volatile string? _code;
    private bool _disposed;

    private CallbackServer(TcpListener listener, int maxConnections, TimeSpan connectionTime)
    {
        _listener = listener;
        _maxConnections = maxConnections;
        _connectionTime = connectionTime;
        var bound = (IPEndPoint)listener.LocalEndpoint;
        Address = bound.Address;
        Port = bound.Port;
        _accepting = Task.Run(AcceptAsync);
    }

    /// <summary>The address the server listens on.</summary>
    public IPAddress Address { get; }

    /// <summary>The port the server listens on.</summary>
    public int Port { get; }

    /// <summary>Listens on <paramref name="host"/>:<paramref name="port"/> only.</summary>
    /// <param name="host">The address to bind (<c>127.0.0.1</c> unless <c>--listen-host</c> says otherwise).</param>
    /// <param name="port">The port (<c>0</c>: any free port, for tests).</param>
    /// <returns>The listening server.</returns>
    /// <exception cref="SocketException">The address cannot be bound (a busy port).</exception>
    public static CallbackServer Start(IPAddress host, int port) =>
        Start(host, port, DefaultMaxConnections, DefaultConnectionTime);

    /// <summary>Listens on <paramref name="host"/>:<paramref name="port"/> only, with the given limits (tests).</summary>
    /// <param name="host">The address to bind.</param>
    /// <param name="port">The port (<c>0</c>: any free port).</param>
    /// <param name="maxConnections">The most connections served at once (&gt;= 1).</param>
    /// <param name="connectionTime">How long one connection may take.</param>
    /// <returns>The listening server.</returns>
    /// <exception cref="SocketException">The address cannot be bound (a busy port).</exception>
    internal static CallbackServer Start(IPAddress host, int port, int maxConnections, TimeSpan connectionTime)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConnections, 1);
        var listener = new TcpListener(host, port);
        if (OperatingSystem.IsWindows())
        {
            // Never share the port with a program already listening on it.
            listener.ExclusiveAddressUse = true;
        }

        try
        {
            listener.Start();
        }
        catch
        {
            listener.Stop();
            throw;
        }

        return new CallbackServer(listener, maxConnections, connectionTime);
    }

    /// <summary>Waits for the first code.</summary>
    /// <param name="timeout">The longest wait.</param>
    /// <param name="cancellationToken">Ends the wait early (the user interrupted).</param>
    /// <returns>The code, or <see langword="null"/> when none came in time.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public string? WaitForCode(TimeSpan timeout, CancellationToken cancellationToken)
    {
        _received.Wait(timeout, cancellationToken);
        return _code;
    }

    /// <summary>How many connections were accepted so far (tests).</summary>
    internal int AcceptedCount => Volatile.Read(ref _accepted);

    /// <summary>How many connections sent a whole request line so far (tests).</summary>
    internal int SpokenCount => Volatile.Read(ref _spoken);

    /// <summary>Stops listening and closes every open connection. Idempotent.</summary>
    public void Dispose()
    {
        Connection[] open;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            open = [.. _open];
        }

        _stop.Cancel();
        _listener.Stop();
        foreach (Connection connection in open)
        {
            connection.Client.Dispose();
        }

        _accepting.Wait(TimeSpan.FromSeconds(5));
        _received.Dispose();
        _stop.Dispose();
    }

    // ---- the code in a query or a pasted text ------------------------------------------------------------

    /// <summary>
    /// The first non-empty <c>code</c> value of a raw query string, decoded (<c>+</c> is a space) and stripped;
    /// <see langword="null"/> when there is none or it is blank.
    /// </summary>
    /// <param name="rawQuery">The query, without <c>?</c>, or <see langword="null"/>.</param>
    /// <returns>The code, or <see langword="null"/>.</returns>
    internal static string? CodeOf(string? rawQuery)
    {
        if (rawQuery is null)
        {
            return null;
        }

        foreach (string pair in rawQuery.Split('&'))
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            string name = Decode(equals < 0 ? pair : pair[..equals]);
            string value = equals < 0 ? string.Empty : Decode(pair[(equals + 1)..]);
            if (name == "code" && value.Length > 0)
            {
                string stripped = Whitespace.Strip(value);
                return stripped.Length == 0 ? null : stripped;
            }
        }

        return null;
    }

    /// <summary>
    /// The code from a pasted redirect URL (<c>http://...?code=...</c>, <c>/callback?code=...</c>, <c>?code=...</c> or
    /// <c>code=...</c>), or the pasted text itself when it is a bare code.
    /// </summary>
    /// <param name="pasted">What the user pasted.</param>
    /// <returns>The code, or <see langword="null"/> when there is none.</returns>
    public static string? ExtractCode(string pasted)
    {
        ArgumentNullException.ThrowIfNull(pasted);
        string text = Whitespace.Strip(pasted);
        if (text.Length == 0)
        {
            return null;
        }

        if (text.Contains("://", StringComparison.Ordinal) || text.StartsWith('?') || text.StartsWith('/')
            || text.Contains("code=", StringComparison.Ordinal))
        {
            int mark = text.IndexOf('?', StringComparison.Ordinal);
            string query = mark >= 0 ? text[(mark + 1)..] : text;
            int hash = query.IndexOf('#', StringComparison.Ordinal);
            return CodeOf(hash >= 0 ? query[..hash] : query);
        }

        return text;
    }

    /// <summary>Form decoding; a malformed escape is kept as written.</summary>
    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));

    // ---- serving --------------------------------------------------------------------------------------------

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException
                or InvalidOperationException)
            {
                if (_stop.IsCancellationRequested)
                {
                    return;
                }

                // A connection that failed before it was accepted: go on listening, without spinning.
                await Task.Delay(10, CancellationToken.None).ConfigureAwait(false);
                continue;
            }

            Interlocked.Increment(ref _accepted);
            var connection = new Connection(client);
            TcpClient? closed = null;
            lock (_gate)
            {
                if (_disposed)
                {
                    client.Dispose();
                    return;
                }

                if (_open.Count >= _maxConnections)
                {
                    // Full: the oldest connection that has not sent a whole request line yet (one opened
                    // speculatively, or a flood) makes room; a request in progress is never dropped. When every open
                    // connection has sent its request line, the new one is refused instead.
                    int idle = _open.FindIndex(open => !open.Spoke);
                    if (idle < 0)
                    {
                        closed = client;
                        connection = null;
                    }
                    else
                    {
                        closed = _open[idle].Client;
                        _open.RemoveAt(idle);
                    }
                }

                if (connection is not null)
                {
                    _open.Add(connection);
                }
            }

            closed?.Dispose();
            if (connection is not null)
            {
                _ = Task.Run(() => ServeAsync(connection));
            }
        }
    }

    private async Task ServeAsync(Connection connection)
    {
        TcpClient client = connection.Client;
        try
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            idle.CancelAfter(_connectionTime);
            NetworkStream stream = client.GetStream();
            HttpHead.Result head = await HttpHead.ReadAsync(stream, MaxHead, idle.Token, () =>
            {
                connection.Spoke = true;
                Interlocked.Increment(ref _spoken);
            }).ConfigureAwait(false);
            if (head.What == HttpHead.Outcome.Ended)
            {
                return; // closed before the head ended (silent until the idle timeout: the catch below)
            }

            (int status, string text, string? code) = Decide(head);
            if (code is not null && Interlocked.CompareExchange(ref _claimed, 1, 0) == 0)
            {
                try
                {
                    await ReplyAsync(stream, 200, text, idle.Token).ConfigureAwait(false);
                }
                finally
                {
                    // Published only after the reply is written (the command may stop the server at once), and also
                    // when the browser went away mid-reply.
                    _code = code;
                    Publish();
                }
            }
            else
            {
                if (code is not null)
                {
                    (status, text) = (409, "Login already received. You can close this window.");
                }

                await ReplyAsync(stream, status, text, idle.Token).ConfigureAwait(false);
            }

            client.Client.Shutdown(SocketShutdown.Send);
            await DrainAsync(stream).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException
            or ObjectDisposedException or InvalidOperationException)
        {
            // A browser closing its connection early, an idle connection, or the server stopping: nothing to say.
        }
        finally
        {
            lock (_gate)
            {
                _open.Remove(connection);
            }

            client.Dispose();
        }
    }

    private void Publish()
    {
        try
        {
            _received.Set();
        }
        catch (ObjectDisposedException)
        {
            // The command already stopped waiting.
        }
    }

    /// <summary>The status, text and (for a callback with a code) the code of a request head.</summary>
    private static (int Status, string Text, string? Code) Decide(HttpHead.Result head)
    {
        if (head.What != HttpHead.Outcome.Read || HttpHead.Parse(head.Head) is not { } request)
        {
            return (400, "Bad request.", null); // too long, or malformed
        }

        if (request.Method != "GET")
        {
            return (501, "Unsupported method.", null);
        }

        string target = request.Target;
        int mark = target.IndexOf('?', StringComparison.Ordinal);
        string path = (mark < 0 ? target : target[..mark]).TrimEnd('/');
        if (path != CallbackPath)
        {
            return (404, "Not found.", null);
        }

        string? code = CodeOf(mark < 0 ? null : target[(mark + 1)..]);
        return code is null
            ? (400, "No authorisation code in the redirect.", null)
            : (200, "Login complete. You can close this window and return to the terminal.", code);
    }

    private static async Task ReplyAsync(NetworkStream stream, int status, string text, CancellationToken cancellationToken)
    {
        byte[] body = Encoding.UTF8.GetBytes(text);
        string reason = status switch
        {
            200 => "OK",
            400 => "Bad Request",
            404 => "Not Found",
            409 => "Conflict",
            _ => "Not Implemented",
        };
        string head = "HTTP/1.1 " + status.ToString(CultureInfo.InvariantCulture) + " " + reason + "\r\n"
            + "Content-Type: text/plain; charset=utf-8\r\n"
            + "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n"
            + "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads and drops what the peer still sends, until it closes or a short timeout passes.</summary>
    private async Task DrainAsync(NetworkStream stream)
    {
        using var drain = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        drain.CancelAfter(DrainTimeout);
        byte[] sink = new byte[4096];
        while (await stream.ReadAsync(sink, drain.Token).ConfigureAwait(false) > 0)
        {
        }
    }

    /// <summary>An open connection, and whether it has sent a whole request line.</summary>
    private sealed class Connection(TcpClient client)
    {
        private volatile bool _spoke;

        public TcpClient Client { get; } = client;

        public bool Spoke
        {
            get => _spoke;
            set => _spoke = value;
        }
    }
}
