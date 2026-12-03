using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TradeSmartOnline.Sdk.Core.Json;

namespace TradeSmartOnline.Sdk.Core.Testing;

/// <summary>
/// The offline broker's stream endpoint: a minimal RFC 6455 WebSocket server on <c>127.0.0.1</c> and a free port
/// (contract §16 "Isolation"), speaking the protocol of <see cref="StreamRoutes"/>. Each connection has a reader thread
/// (handshake, masked client frames, text, ping/pong, close) and a writer thread draining one ordered queue, so replies and
/// state events (<c>om</c>, <c>pm</c>, <c>tf</c>, <c>df</c>) reach a connection in order and a state change never waits
/// for a client. Every thread is a named background thread (<c>tradesmart-offline-stream-*</c>), so the server never keeps
/// a process alive. It holds the broker's state, never the broker. Not API.
/// </summary>
internal sealed class WsServer : IDisposable
{
    /// <summary>The name prefix of the server's threads.</summary>
    public const string ThreadPrefix = "tradesmart-offline-stream";

    /// <summary>How long a new connection may take to send its opening handshake.</summary>
    private static readonly TimeSpan DefaultHandshakeTimeout = TimeSpan.FromSeconds(10);

    private static int _ids;

    private readonly TcpListener _listener;
    private readonly int _handshakeMilliseconds;
    private readonly ConcurrentDictionary<Peer, byte> _peers = new();
    private readonly ConcurrentDictionary<Thread, byte> _threads = new();
    private readonly Lock _gate = new();
    private volatile bool _closed;

    /// <summary>A server for <paramref name="state"/>, listening at once.</summary>
    public WsServer(BrokerState state)
        : this(state, DefaultHandshakeTimeout)
    {
    }

    /// <summary>A server with its handshake timeout (a test shortens it).</summary>
    public WsServer(BrokerState state, TimeSpan handshakeTimeout)
    {
        ArgumentNullException.ThrowIfNull(state);
        Routes = new StreamRoutes(state);
        _handshakeMilliseconds = (int)Math.Max(1, handshakeTimeout.TotalMilliseconds);
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        state.AddListener(Push);
        Start("-accept-" + NextId(), AcceptLoop);
    }

    /// <summary>The port the server listens on.</summary>
    public int Port { get; }

    /// <summary><c>ws://127.0.0.1:&lt;port&gt;/NorenWSAPI/</c>.</summary>
    public string Url => "ws://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture) + "/NorenWSAPI/";

    /// <summary>The protocol and its drills (a refused login, silence).</summary>
    public StreamRoutes Routes { get; }

    /// <summary>Cuts every open connection at once (a reset, no closing handshake); the clients reconnect.</summary>
    public void DropAll()
    {
        foreach (Peer peer in _peers.Keys)
        {
            peer.Abort();
        }
    }

    /// <summary>Stops listening and cuts every connection; its threads end. Idempotent; never blocks.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
        }

        _listener.Stop();
        DropAll();
    }

    /// <summary>The threads of this server still running (a test of the lifecycle reads it).</summary>
    public IReadOnlyList<Thread> LiveThreads() => [.. _threads.Keys.Where(thread => thread.IsAlive)];

    /// <summary>The port and the number of connections, or that it is closed.</summary>
    /// <returns>For example <c>WsServer(port 40000, 2 connections)</c>.</returns>
    public override string ToString() =>
        _closed
            ? "WsServer(closed)"
            : "WsServer(port " + Port.ToString(CultureInfo.InvariantCulture) + ", "
              + _peers.Count.ToString(CultureInfo.InvariantCulture) + " connections)";

    private static string NextId() => Interlocked.Increment(ref _ids).ToString(CultureInfo.InvariantCulture);

    /// <summary>Starts a named background thread, listed in <see cref="LiveThreads"/> until it ends.</summary>
    private void Start(string suffix, Action body)
    {
        var thread = new Thread(() => Tracked(body)) { IsBackground = true, Name = ThreadPrefix + suffix };
        _threads.TryAdd(thread, 0);
        thread.Start();
    }

    private void Tracked(Action body)
    {
        try
        {
            body();
        }
#pragma warning disable CA1031 // a bug in the server (routes, replies) ends its connection, never the test process
        catch (Exception)
#pragma warning restore CA1031
        {
        }
        finally
        {
            _threads.TryRemove(Thread.CurrentThread, out _);
        }
    }

    /// <summary>A state listener: hands the event to the connections that want it; never blocks.</summary>
    private void Push(IReadOnlyDictionary<string, object?> stateEvent)
    {
        if (_closed)
        {
            return;
        }

        byte[] frame = WsFrames.TextFrame(Replies.Json(stateEvent));
        foreach (Peer peer in _peers.Keys)
        {
            peer.Push(stateEvent, frame);
        }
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

            string id = NextId();
            Start("-read-" + id, () => Serve(socket, id));
        }
    }

    private void Serve(Socket socket, string id)
    {
        // Registered at once, before the handshake is read or answered: a drop or Dispose reaches a connection at every
        // step (a client that never speaks too), and the cut fails the read or the write below.
        var peer = new Peer(this, socket);
        _peers.TryAdd(peer, 0);
        NetworkStream? stream = null;
        bool writing = false;
        try
        {
            if (_closed)
            {
                return; // disposed while this connection was accepted
            }

            socket.NoDelay = true;
            stream = new NetworkStream(socket, ownsSocket: false);
            socket.ReceiveTimeout = _handshakeMilliseconds; // a client that never sends its request
            string head = WsFrames.ReadHandshake(stream);
            socket.ReceiveTimeout = 0; // once connected, silence is the client's to detect
            string? key = WsFrames.Header(head, "Sec-WebSocket-Key");
            if (!WsFrames.IsUpgrade(head) || key is null)
            {
                stream.Write(WsFrames.BadRequest());
                return;
            }

            stream.Write(WsFrames.SwitchingProtocols(key));
            NetworkStream output = stream;
            Start("-write-" + id, () => peer.Write(output));
            writing = true;
            Read(peer, stream);
        }
        catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException)
        {
            // the connection ended, was cut or timed out in its handshake
        }
        finally
        {
            _peers.TryRemove(peer, out _);
            if (writing)
            {
                peer.End(); // the writer sends what is queued, then closes the socket and the stream
            }
            else
            {
                stream?.Dispose();
                socket.Dispose();
            }
        }
    }

    private static void Read(Peer peer, NetworkStream stream)
    {
        using var message = new MemoryStream();
        bool inMessage = false;
        while (true)
        {
            WsFrame frame;
            try
            {
                frame = WsFrames.Read(stream);
            }
            catch (WsProtocolException error)
            {
                peer.Enqueue(WsFrames.CloseFrame(error.Code));
                return;
            }

            switch (frame.Opcode)
            {
                case WsFrames.Text or WsFrames.Binary or WsFrames.Continuation:
                    if ((frame.Opcode == WsFrames.Continuation) != inMessage)
                    {
                        peer.Enqueue(WsFrames.CloseFrame(WsFrames.ProtocolError));
                        return;
                    }

                    if (message.Length + frame.Payload.Length > WsFrames.MaxPayload)
                    {
                        peer.Enqueue(WsFrames.CloseFrame(WsFrames.TooBig));
                        return;
                    }

                    message.Write(frame.Payload);
                    inMessage = !frame.Fin;
                    if (frame.Fin)
                    {
                        string text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                        message.SetLength(0);
                        Handle(peer, text);
                    }

                    break;
                case WsFrames.Close:
                    peer.Enqueue(WsFrames.CloseReply(frame.Payload));
                    return;
                case WsFrames.Ping:
                    peer.Enqueue(WsFrames.Frame(WsFrames.Pong, frame.Payload));
                    break;
                case WsFrames.Pong:
                    break; // nothing to do
                default:
                    peer.Enqueue(WsFrames.CloseFrame(WsFrames.ProtocolError));
                    return;
            }
        }
    }

    private static void Handle(Peer peer, string text)
    {
        object? message;
        try
        {
            message = JsonReader.Parse(text);
        }
        catch (JsonParseException)
        {
            return; // not JSON: ignored
        }

        if (message is IReadOnlyDictionary<string, object?> fields)
        {
            peer.Answer(fields);
        }
    }

    /// <summary>One client connection: its subscriptions and its ordered outgoing queue.</summary>
    private sealed class Peer
    {
        private readonly WsServer _server;
        private readonly Socket _socket;
        private readonly StreamSession _session = new();

        /// <summary>Makes a subscription change and its replies one step for <see cref="Push"/>; never held on I/O.</summary>
        private readonly Lock _lock = new();

        /// <summary>Guards <see cref="_queue"/> and <see cref="_ended"/>; the writer waits on it.</summary>
        private readonly object _queueGate = new();

        /// <summary>
        /// The frames to send, in order; <see langword="null"/> ends the writer. Unbounded: test tooling, where a client
        /// that stops reading while a test keeps ticking only grows this queue until the connection or the broker ends.
        /// </summary>
        private readonly Queue<byte[]?> _queue = new();

        private bool _ended;

        public Peer(WsServer server, Socket socket)
        {
            _server = server;
            _socket = socket;
        }

        /// <summary>Applies a client message and queues its replies.</summary>
        public void Answer(IReadOnlyDictionary<string, object?> message)
        {
            lock (_lock)
            {
                foreach (IReadOnlyDictionary<string, object?> reply in _server.Routes.Answer(_session, message))
                {
                    Enqueue(WsFrames.TextFrame(Replies.Json(reply)));
                }
            }
        }

        /// <summary>Queues a state event when the connection subscribed to it.</summary>
        public void Push(IReadOnlyDictionary<string, object?> stateEvent, byte[] frame)
        {
            lock (_lock)
            {
                if (_session.Wants(stateEvent))
                {
                    Enqueue(frame);
                }
            }
        }

        public void Enqueue(byte[] frame)
        {
            lock (_queueGate)
            {
                if (!_ended)
                {
                    _queue.Enqueue(frame);
                    Monitor.Pulse(_queueGate);
                }
            }
        }

        /// <summary>No more frames: the writer sends what is queued, then closes the socket.</summary>
        public void End()
        {
            lock (_queueGate)
            {
                _ended = true;
                _queue.Enqueue(null);
                Monitor.Pulse(_queueGate);
            }
        }

        /// <summary>Cuts the connection now, without a closing handshake (a reset, as a dropped network).</summary>
        public void Abort()
        {
            try
            {
                _socket.LingerState = new LingerOption(true, 0);
            }
            catch (Exception error) when (error is SocketException or ObjectDisposedException)
            {
                // closing anyway
            }

            _socket.Dispose();
            End();
        }

        /// <summary>The writer thread: sends the queued frames in order, then closes the stream and the socket.</summary>
        public void Write(NetworkStream stream)
        {
            try
            {
                while (true)
                {
                    byte[]? frame;
                    lock (_queueGate)
                    {
                        while (_queue.Count == 0)
                        {
                            Monitor.Wait(_queueGate);
                        }

                        frame = _queue.Dequeue();
                    }

                    if (frame is null)
                    {
                        return;
                    }

                    stream.Write(frame);
                }
            }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException)
            {
                // the connection ended while sending
            }
            finally
            {
                lock (_queueGate)
                {
                    _ended = true;
                }

                stream.Dispose();
                _socket.Dispose();
            }
        }
    }
}
