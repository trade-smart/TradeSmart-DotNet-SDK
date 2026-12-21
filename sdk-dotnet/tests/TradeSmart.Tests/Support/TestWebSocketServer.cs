using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// A minimal RFC 6455 WebSocket server on the loopback (<see cref="TcpListener"/>) for the stream tests: the opening
/// handshake (or a refusal), text frames both ways (fragmented client messages assembled), ping/pong and the closing
/// handshake from either side, plus an abrupt drop. Scripted replies: the connect frame (<c>"t":"a"</c>) is answered
/// with an <c>ak</c> whose <c>s</c> is <see cref="AckStatus"/> (none when <see langword="null"/>), a heartbeat
/// (<c>"t":"h"</c>) with an <c>hk</c> while <see cref="AnswerHeartbeats"/>, and <see cref="OnText"/> sees every text
/// frame after that. Its URL comes from <see cref="LoopbackGuard.CheckedUri"/>.
/// </summary>
internal sealed class TestWebSocketServer : IAsyncDisposable
{
    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(10);

    private readonly TcpListener _listener;
    private readonly List<Peer> _peers = [];
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _arrivals = new(0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private volatile string? _ackStatus = "Ok";
    private volatile bool _answerHeartbeats = true;
    private volatile bool _refuseHandshake;
    private int _handshakes;

    public TestWebSocketServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Url = LoopbackGuard.CheckedUri($"ws://127.0.0.1:{port}/NorenWSAPI/").ToString();
        _accepting = Task.Run(AcceptLoopAsync);
    }

    /// <summary>The server's <c>ws://</c> URL (loopback only).</summary>
    public string Url { get; }

    /// <summary>The <c>s</c> of the <c>ak</c> sent for a connect frame; <see langword="null"/> sends no <c>ak</c>.</summary>
    public string? AckStatus
    {
        get => _ackStatus;
        set => _ackStatus = value;
    }

    /// <summary>Whether a heartbeat <c>{"t":"h"}</c> is answered with an <c>hk</c>.</summary>
    public bool AnswerHeartbeats
    {
        get => _answerHeartbeats;
        set => _answerHeartbeats = value;
    }

    /// <summary>Whether the opening handshake is refused (HTTP 403, then the connection is closed).</summary>
    public bool RefuseHandshake
    {
        get => _refuseHandshake;
        set => _refuseHandshake = value;
    }

    /// <summary>Called with every text frame received, after the scripted replies.</summary>
    public Action<Peer, string>? OnText { get; set; }

    /// <summary>How many opening handshakes arrived (refused ones included).</summary>
    public int Handshakes => Volatile.Read(ref _handshakes);

    /// <summary>The accepted WebSocket connections, in order.</summary>
    public IReadOnlyList<Peer> Peers
    {
        get
        {
            lock (_gate)
            {
                return [.. _peers];
            }
        }
    }

    /// <summary>Waits for the accepted connection number <paramref name="index"/> (0-based).</summary>
    /// <exception cref="TimeoutException">It did not arrive in time.</exception>
    public Peer WaitForPeer(int index, TimeSpan? timeout = null)
    {
        Peer? peer = TryWaitForPeer(index, timeout ?? DefaultWait);
        return peer ?? throw new TimeoutException($"WebSocket connection {index} did not arrive");
    }

    /// <summary>The accepted connection number <paramref name="index"/>, or <see langword="null"/> after the wait.</summary>
    public Peer? TryWaitForPeer(int index, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            lock (_gate)
            {
                if (_peers.Count > index)
                {
                    return _peers[index];
                }
            }

            TimeSpan left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero || !_arrivals.Wait(left))
            {
                lock (_gate)
                {
                    return _peers.Count > index ? _peers[index] : null;
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _accepting;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The listener was stopped.
        }

        foreach (Peer peer in Peers)
        {
            peer.Drop();
        }

        _stop.Dispose();
        _arrivals.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        NetworkStream stream = client.GetStream();
        Dictionary<string, string> headers;
        try
        {
            headers = await ReadHandshakeAsync(stream);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidDataException)
        {
            client.Dispose();
            return;
        }

        Interlocked.Increment(ref _handshakes);
        if (RefuseHandshake || !headers.TryGetValue("Sec-WebSocket-Key", out string? key))
        {
            await WriteAsciiAsync(stream, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            client.Dispose();
            return;
        }

        await WriteAsciiAsync(
            stream,
            "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "
            + AcceptKey(key) + "\r\n\r\n");
        var peer = new Peer(this, client, headers);
        lock (_gate)
        {
            _peers.Add(peer);
        }

        _arrivals.Release();
        await peer.ReadLoopAsync();
    }

    private void Received(Peer peer, string text)
    {
        if (text.Contains("\"t\":\"a\"", StringComparison.Ordinal) && AckStatus is { } status)
        {
            peer.SendText("{\"t\":\"ak\",\"uid\":\"TEST123\",\"s\":\"" + status + "\"}");
        }
        else if (text == "{\"t\":\"h\"}" && AnswerHeartbeats)
        {
            peer.SendText("{\"t\":\"hk\",\"ft\":\"1730966400\"}");
        }

        OnText?.Invoke(peer, text);
    }

    private static async Task<Dictionary<string, string>> ReadHandshakeAsync(NetworkStream stream)
    {
        var bytes = new List<byte>();
        byte[] one = new byte[1];
        while (bytes.Count < 4 || !(bytes[^4] == '\r' && bytes[^3] == '\n' && bytes[^2] == '\r' && bytes[^1] == '\n'))
        {
            if (await stream.ReadAsync(one) == 0 || bytes.Count > 16_384)
            {
                throw new InvalidDataException("no opening handshake");
            }

            bytes.Add(one[0]);
        }

        string[] lines = Encoding.ASCII.GetString([.. bytes]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        return headers;
    }

    private static async Task WriteAsciiAsync(NetworkStream stream, string text)
    {
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(text));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // The client went away.
        }
    }

    // SHA-1 is what RFC 6455 §4.2.2 prescribes for Sec-WebSocket-Accept; nothing here is a security use.
#pragma warning disable CA5350
    private static string AcceptKey(string key) =>
        Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
#pragma warning restore CA5350

    /// <summary>One accepted WebSocket connection.</summary>
    internal sealed class Peer
    {
        private const int Text = 0x1;
        private const int Binary = 0x2;
        private const int Close = 0x8;
        private const int Ping = 0x9;
        private const int Pong = 0xA;

        private readonly TestWebSocketServer _server;
        private readonly TcpClient _client;
        private readonly NetworkStream _stream;
        private readonly Lock _writeGate = new();
        private readonly BlockingCollection<string> _frames = [];
        private readonly List<string> _all = [];
        private readonly ConcurrentQueue<byte[]> _pongs = new();
        private readonly TaskCompletionSource<int> _closedByClient =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _closeSent;
        private int _dropped;

        internal Peer(TestWebSocketServer server, TcpClient client, IReadOnlyDictionary<string, string> headers)
        {
            _server = server;
            _client = client;
            _stream = client.GetStream();
            Headers = headers;
        }

        /// <summary>The opening handshake's headers (names compared ignoring case).</summary>
        public IReadOnlyDictionary<string, string> Headers { get; }

        /// <summary>Every text frame received so far, in order.</summary>
        public IReadOnlyList<string> Frames
        {
            get
            {
                lock (_all)
                {
                    return [.. _all];
                }
            }
        }

        /// <summary>Whether a close frame from the client is left unanswered (and the connection kept).</summary>
        public bool SuppressCloseReply { get; set; }

        /// <summary>The pong payloads received.</summary>
        public IReadOnlyList<byte[]> Pongs => [.. _pongs];

        /// <summary>Completes with the client's close status once the client sent a close frame.</summary>
        public Task<int> ClosedByClient => _closedByClient.Task;

        /// <summary>Completes once the TCP connection is gone.</summary>
        public Task Gone => _gone.Task;

        /// <summary>The next text frame not yet taken (in order).</summary>
        /// <exception cref="TimeoutException">None arrived in time.</exception>
        public string NextFrame(TimeSpan? timeout = null) =>
            _frames.TryTake(out string? frame, timeout ?? DefaultWait)
                ? frame
                : throw new TimeoutException("no WebSocket frame arrived");

        /// <summary>The next text frame not yet taken, or <see langword="null"/> when none arrives in time.</summary>
        public string? TryNextFrame(TimeSpan timeout) => _frames.TryTake(out string? frame, timeout) ? frame : null;

        /// <summary>Sends a text frame (unmasked, one fragment); ignored once the connection is gone.</summary>
        public void SendText(string text) => Write(Text, Encoding.UTF8.GetBytes(text));

        /// <summary>Sends a binary frame.</summary>
        public void SendBinary(byte[] payload) => Write(Binary, payload);

        /// <summary>Sends a ping.</summary>
        public void SendPing(byte[] payload) => Write(Ping, payload);

        /// <summary>Starts the closing handshake from the server (status <paramref name="code"/>, <see langword="null"/> for none); the TCP connection ends after the reply.</summary>
        public void SendClose(int? code = 1000)
        {
            _closeSent = true;
            Write(Close, code is { } c ? [(byte)(c >> 8), (byte)c] : []);
        }

        /// <summary>Drops the connection at once (a TCP reset, no closing handshake).</summary>
        public void Drop()
        {
            if (Interlocked.Exchange(ref _dropped, 1) != 0)
            {
                return;
            }

            try
            {
                _client.Client.LingerState = new LingerOption(true, 0);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // Already gone.
            }

            _client.Dispose();
            _gone.TrySetResult();
        }

        internal async Task ReadLoopAsync()
        {
            var message = new List<byte>();
            try
            {
                while (true)
                {
                    (bool fin, int opcode, byte[] payload) = await ReadFrameAsync();
                    switch (opcode)
                    {
                        case 0x0:
                        case Text:
                        case Binary:
                            message.AddRange(payload);
                            if (fin)
                            {
                                string text = Encoding.UTF8.GetString([.. message]);
                                message.Clear();

                                // The scripted reply is decided before the frame is visible to the test, so a test
                                // that changes AckStatus after seeing a frame never races with that frame's reply.
                                _server.Received(this, text);
                                lock (_all)
                                {
                                    _all.Add(text);
                                }

                                _frames.Add(text);
                            }

                            break;
                        case Ping:
                            Write(Pong, payload);
                            break;
                        case Pong:
                            _pongs.Enqueue(payload);
                            break;
                        case Close:
                            int status = payload.Length >= 2 ? (payload[0] << 8) | payload[1] : 1005;
                            if (SuppressCloseReply)
                            {
                                _closedByClient.TrySetResult(status);
                                break; // never answered: the client must give up on its own
                            }

                            if (!_closeSent)
                            {
                                Write(Close, payload.Length >= 2 ? payload[..2] : []);
                            }

                            _closedByClient.TrySetResult(status);
                            Drop();
                            return;
                        default:
                            Drop();
                            return;
                    }
                }
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
                                          or InvalidDataException)
            {
                _closedByClient.TrySetCanceled();
                Drop();
            }
        }

        private async Task<(bool Fin, int Opcode, byte[] Payload)> ReadFrameAsync()
        {
            byte[] head = await ReadExactlyAsync(2);
            bool fin = (head[0] & 0x80) != 0;
            int opcode = head[0] & 0x0F;
            bool masked = (head[1] & 0x80) != 0;
            long length = head[1] & 0x7F;
            if (length == 126)
            {
                byte[] ext = await ReadExactlyAsync(2);
                length = (ext[0] << 8) | ext[1];
            }
            else if (length == 127)
            {
                byte[] ext = await ReadExactlyAsync(8);
                length = 0;
                foreach (byte b in ext)
                {
                    length = (length << 8) | b;
                }
            }

            if (!masked || length > 64 * 1024 * 1024)
            {
                throw new InvalidDataException("a client frame must be masked and of a sane size");
            }

            byte[] mask = await ReadExactlyAsync(4);
            byte[] payload = await ReadExactlyAsync((int)length);
            for (int i = 0; i < payload.Length; i++)
            {
                payload[i] ^= mask[i % 4];
            }

            return (fin, opcode, payload);
        }

        private async Task<byte[]> ReadExactlyAsync(int count)
        {
            byte[] buffer = new byte[count];
            await _stream.ReadExactlyAsync(buffer);
            return buffer;
        }

        private void Write(int opcode, byte[] payload)
        {
            var frame = new List<byte> { (byte)(0x80 | opcode) };
            if (payload.Length < 126)
            {
                frame.Add((byte)payload.Length);
            }
            else if (payload.Length <= ushort.MaxValue)
            {
                frame.Add(126);
                frame.Add((byte)(payload.Length >> 8));
                frame.Add((byte)payload.Length);
            }
            else
            {
                frame.Add(127);
                for (int shift = 56; shift >= 0; shift -= 8)
                {
                    frame.Add((byte)((long)payload.Length >> shift));
                }
            }

            frame.AddRange(payload);
            try
            {
                lock (_writeGate)
                {
                    _stream.Write([.. frame]);
                }
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
                                          or InvalidOperationException)
            {
                // The connection is gone.
            }
        }
    }
}
