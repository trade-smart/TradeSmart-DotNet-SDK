using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TradeSmartOnline.Sdk.Core.Http;

namespace TradeSmartOnline.Sdk.Core.Testing;

/// <summary>One HTTP/1.1 request as <see cref="HttpServer"/> read it.</summary>
/// <param name="Method">The method, such as <c>POST</c>.</param>
/// <param name="Target">The request target as sent (path and query).</param>
/// <param name="Headers">The headers; names compare ignoring case; a repeated header keeps its last value.</param>
/// <param name="Body">The body (<c>Content-Length</c> bytes; empty without one).</param>
internal sealed record HttpRequest(string Method, string Target, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    /// <summary>The path of <see cref="Target"/>, without the query.</summary>
    public string Path => Target.Split('?', 2)[0];
}

/// <summary>What <see cref="HttpServer"/> answers to one request.</summary>
internal sealed class HttpReply
{
    private HttpReply(int status, string contentType, byte[] body, IReadOnlyList<KeyValuePair<string, string>> headers, bool cut)
    {
        Status = status;
        ContentType = contentType;
        Body = body;
        Headers = headers;
        Cut = cut;
    }

    /// <summary>No answer: the server resets the connection (the client sees it end without a response).</summary>
    public static HttpReply CutConnection { get; } = new(0, "", [], [], cut: true);

    /// <summary>The HTTP status.</summary>
    public int Status { get; }

    /// <summary>The <c>Content-Type</c>.</summary>
    public string ContentType { get; }

    /// <summary>The body.</summary>
    public byte[] Body { get; }

    /// <summary>More response headers.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }

    /// <summary>Whether the connection is reset instead of answered.</summary>
    public bool Cut { get; }

    /// <summary>An answer.</summary>
    public static HttpReply Of(int status, string contentType, byte[] body, params KeyValuePair<string, string>[] headers) =>
        new(status, contentType, body, headers, cut: false);

    /// <summary>A plain-text answer.</summary>
    public static HttpReply Text(int status, string text) => Of(status, "text/plain", Encoding.UTF8.GetBytes(text));
}

/// <summary>
/// A minimal HTTP/1.1 server on a loopback <see cref="TcpListener"/> (<c>127.0.0.1</c>, a free port) for the offline
/// broker: one request per connection (every answer says <c>Connection: close</c>), <c>Content-Length</c> bodies only,
/// no TLS, no redirects. The accept loop and every connection run on named background threads, so a server never keeps
/// a process alive. The handler decides each answer, or that the connection is cut (<see cref="HttpReply.CutConnection"/>).
/// Not API: the offline broker's REST routes and script master use it; the stream has its own <see cref="WsServer"/>.
/// </summary>
internal sealed class HttpServer : IDisposable
{
    /// <summary>The largest request head (request line and headers) read.</summary>
    public const int MaxHead = 64 * 1024;

    /// <summary>The largest request body read.</summary>
    public const int MaxBody = 16 * 1024 * 1024;

    /// <summary>How long a connection may sit idle before the server gives up on it.</summary>
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

    private readonly TcpListener _listener;
    private readonly Func<HttpRequest, HttpReply> _handler;
    private readonly string _name;
    private readonly Thread _acceptThread;
    private readonly Lock _gate = new();
    private readonly HashSet<Socket> _open = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Thread, byte> _threads = new();
    private bool _stopped;

    /// <summary>Starts listening on <c>127.0.0.1</c> at a free port.</summary>
    /// <param name="handler">Answers each request (on a connection thread); an exception becomes HTTP 500.</param>
    /// <param name="name">The name of the server's threads.</param>
    public HttpServer(Func<HttpRequest, HttpReply> handler, string name)
    {
        _handler = handler;
        _name = name;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptThread = Started(AcceptLoop, name);
    }

    /// <summary>The threads of this server still running (a test of the lifecycle reads it).</summary>
    public IReadOnlyList<Thread> LiveThreads() => [.. _threads.Keys.Where(thread => thread.IsAlive)];

    /// <summary>Starts a named background thread, listed in <see cref="LiveThreads"/> until it ends.</summary>
    private Thread Started(Action body, string name)
    {
        var thread = new Thread(() => Tracked(body)) { IsBackground = true, Name = name };
        _threads.TryAdd(thread, 0);
        thread.Start();
        return thread;
    }

    private void Tracked(Action body)
    {
        try
        {
            body();
        }
        finally
        {
            _threads.TryRemove(Thread.CurrentThread, out _);
        }
    }

    /// <summary>The port the server listens on.</summary>
    public int Port { get; }

    /// <summary>The server's origin, <c>http://127.0.0.1:&lt;port&gt;</c>.</summary>
    public string Origin => "http://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture);

    /// <summary>Stops listening and closes every open connection. Idempotent.</summary>
    public void Dispose()
    {
        Socket[] open;
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            open = [.. _open];
            _open.Clear();
        }

        _listener.Stop();
        foreach (Socket socket in open)
        {
            socket.Dispose();
        }

        _acceptThread.Join(TimeSpan.FromSeconds(5));
    }

    private void AcceptLoop()
    {
        while (true)
        {
            Socket socket;
            try
            {
                socket = _listener.AcceptSocket();
            }
            catch (Exception error) when (error is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return; // stopped
            }

            lock (_gate)
            {
                if (_stopped)
                {
                    socket.Dispose();
                    return;
                }

                _open.Add(socket);
            }

            Started(() => Serve(socket), _name + " connection");
        }
    }

    private void Serve(Socket socket)
    {
        try
        {
            socket.ReceiveTimeout = (int)IdleTimeout.TotalMilliseconds;
            socket.SendTimeout = (int)IdleTimeout.TotalMilliseconds;
            using var stream = new NetworkStream(socket, ownsSocket: false);
            HttpRequest? request = Read(stream, out int badStatus);
            if (request is null && badStatus == 0)
            {
                return;
            }

            HttpReply reply = request is null ? HttpReply.Text(badStatus, "Bad Request") : Answer(request);
            if (reply.Cut)
            {
                socket.LingerState = new LingerOption(true, 0); // a reset, not a graceful close
                return;
            }

            stream.Write(Head(reply));
            stream.Write(reply.Body);
            stream.Flush();
            socket.Shutdown(SocketShutdown.Send);
        }
        catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException)
        {
            // The client went away, or the server was stopped.
        }
        finally
        {
            lock (_gate)
            {
                _open.Remove(socket);
            }

            socket.Dispose();
        }
    }

    private HttpReply Answer(HttpRequest request)
    {
        try
        {
            return _handler(request);
        }
#pragma warning disable CA1031 // a handler bug answers 500 (as a real server would), never kills the server
        catch (Exception)
#pragma warning restore CA1031
        {
            return HttpReply.Text(500, "Internal Server Error");
        }
    }

    private static byte[] Head(HttpReply reply)
    {
        var head = new StringBuilder();
        head.Append("HTTP/1.1 ").Append(reply.Status.ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(Reason(reply.Status)).Append("\r\n");
        head.Append("Content-Type: ").Append(reply.ContentType).Append("\r\n");
        head.Append("Content-Length: ").Append(reply.Body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        foreach (KeyValuePair<string, string> header in reply.Headers)
        {
            head.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        }

        head.Append("Connection: close\r\n\r\n");
        return Encoding.ASCII.GetBytes(head.ToString());
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        400 => "Bad Request",
        401 => "Unauthorized",
        404 => "Not Found",
        411 => "Length Required",
        413 => "Content Too Large",
        429 => "Too Many Requests",
        >= 500 and < 600 => "Server Error",
        _ => "Status",
    };

    /// <summary>
    /// Reads one request; <see langword="null"/> with the status to answer when it is malformed, or with status 0 when the
    /// client stopped before the head ended.
    /// </summary>
    internal static HttpRequest? Read(Stream stream, out int badStatus)
    {
        badStatus = 400;
        HttpHead.Result read = HttpHead.Read(stream, MaxHead);
        if (read.What == HttpHead.Outcome.Ended)
        {
            badStatus = 0; // the client stopped before the head ended: nothing to answer
            return null;
        }

        if (read.What == HttpHead.Outcome.TooLong || HttpHead.Parse(read.Head) is not { } parsed)
        {
            return null;
        }

        byte[] rest = read.Rest;
        IReadOnlyDictionary<string, string> headers = parsed.Headers;
        if (headers.ContainsKey("Transfer-Encoding"))
        {
            badStatus = 411; // the SDK always sends Content-Length
            return null;
        }

        int length = 0;
        if (headers.TryGetValue("Content-Length", out string? text))
        {
            // Digits only; a number beyond any integer type is still a (huge) length: too large, not malformed.
            if (text.Length == 0 || !text.All(char.IsAsciiDigit))
            {
                return null;
            }

            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long announced) || announced > MaxBody)
            {
                badStatus = 413;
                return null;
            }

            length = (int)announced;
        }

        byte[] body = new byte[length];
        int copied = Math.Min(rest.Length, length);
        rest.AsSpan(0, copied).CopyTo(body);
        stream.ReadExactly(body, copied, length - copied);
        return new HttpRequest(parsed.Method, parsed.Target, headers, body);
    }
}
