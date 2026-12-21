using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// One WebSocket of a stream (<see cref="ClientWebSocket"/>) and what is known about it: the connect acknowledgement,
/// whether it is lost, and when its last frame arrived.
/// </summary>
/// <remarks>
/// <para>
/// Reading: a background thread named <c>tradesmart-stream</c> receives frames, assembles each message (a binary one
/// decoded as UTF-8, invalid bytes replaced) and hands it to <see cref="IEvents.OnFrame"/>, which only parses and
/// enqueues (contract §9.7: the reader is never blocked by user code). Pings are answered by the socket itself; the
/// SDK sends no protocol-level pings (<see cref="ClientWebSocketOptions.KeepAliveInterval"/> is zero, §9.1).
/// </para>
/// <para>
/// Writing: <see cref="Send"/> only queues (never blocks, never throws, safe under the engine's lock); one writer task
/// sends the queue in order, so no lock is ever held across I/O. A send that fails drops the socket (the reader then
/// reports the loss). No frame is ever logged (the connect frame carries the token, §13).
/// </para>
/// <para>
/// Closing: <see cref="CloseGracefullyAsync"/> lets the frames already queued go first, then sends the close frame and
/// waits for the peer's close up to a timeout; a close frame from the peer is reported as a loss and answered by the
/// engine through the same method.
/// </para>
/// </remarks>
internal sealed class Connection
{
    /// <summary>The name of the reader thread.</summary>
    public const string ThreadName = "tradesmart-stream";

    /// <summary>
    /// The largest message accepted, counted over all its fragments: 1 MiB, as the other SDKs. A larger one drops the
    /// socket as a loss (one WARNING naming the limit only); the engine reconnects.
    /// </summary>
    public const int MaxMessageBytes = 1024 * 1024;

    /// <summary>The message buffer capacity kept between messages; a larger buffer is released after its message.</summary>
    private const int KeptBufferBytes = 64 * 1024;

    private static readonly object CloseSignal = new();

    private readonly IEvents _events;
    private readonly SdkLog _log;
    private readonly TimeProvider _time;
    private readonly ClientWebSocket _socket;
    private readonly Channel<object> _outbound =
        Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });
    private readonly TaskCompletionSource<ConnectAck> _ack = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closeSent = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _sendGate = new();
    private long _lastFrame;
    private int _dropped;
    private volatile bool _closing;
    private volatile bool _closedByPeer;
    private volatile bool _closedNormally;
    private volatile bool _open;

    /// <summary>Creates the connection; nothing is opened until <see cref="OpenAsync"/>.</summary>
    /// <param name="events">Told each frame and the loss.</param>
    /// <param name="log">The SDK's loggers.</param>
    /// <param name="time">The clock of <see cref="LastFrameTimestamp"/> and of the close timeout.</param>
    /// <param name="userAgent">The handshake's <c>User-Agent</c>.</param>
    public Connection(IEvents events, SdkLog log, TimeProvider time, string userAgent)
    {
        _events = events;
        _log = log;
        _time = time;
        _socket = CreateSocket(userAgent);
        _lastFrame = time.GetTimestamp();
    }

    /// <summary>What the connection reports to the engine.</summary>
    public interface IEvents
    {
        /// <summary>One complete message, on the reader thread.</summary>
        void OnFrame(Connection connection, string text);

        /// <summary>
        /// The socket was closed by the peer or failed; never called after <see cref="Abort"/> or once a graceful close
        /// started. Called on the reader thread.
        /// </summary>
        void OnLost(Connection connection);
    }

    /// <summary>The <c>ak</c> received on this socket; fails with <see cref="NetworkException"/> when the socket is lost first.</summary>
    public Task<ConnectAck> AckOrLost => _ack.Task;

    /// <summary>Whether the socket is gone (closed by either side, failed or aborted).</summary>
    public bool IsLost => _lost.Task.IsCompleted;

    /// <summary>Whether the server closed the socket with a close frame this side had not asked for.</summary>
    public bool ClosedByPeer => _closedByPeer;

    /// <summary>Whether <see cref="ClosedByPeer"/>'s close frame had the code 1000, a normal close, or no code (.NET reports both as 1000).</summary>
    public bool ClosedNormally => _closedNormally;

    /// <summary>When the last complete message arrived (a <see cref="TimeProvider.GetTimestamp"/> value).</summary>
    public long LastFrameTimestamp => Interlocked.Read(ref _lastFrame);

    /// <summary>The socket of a stream: the <c>User-Agent</c> header, and no protocol-level pings.</summary>
    public static ClientWebSocket CreateSocket(string userAgent)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("User-Agent", userAgent);
        socket.Options.KeepAliveInterval = TimeSpan.Zero;
        return socket;
    }

    /// <summary>Opens the socket, then starts the reader thread and the writer.</summary>
    /// <exception cref="Exception">Whatever <see cref="ClientWebSocket.ConnectAsync(Uri, CancellationToken)"/> throws.</exception>
    public async Task OpenAsync(Uri uri, CancellationToken cancellationToken)
    {
        await _socket.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
        lock (_sendGate)
        {
            if (Volatile.Read(ref _dropped) != 0)
            {
                throw new OperationCanceledException("the connection was dropped while opening");
            }

            _open = true;
        }

        MarkFrame(_time.GetTimestamp());
        var reader = new Thread(ReadLoop) { IsBackground = true, Name = ThreadName };
        reader.Start();
        _ = Task.Run(WriteLoopAsync, CancellationToken.None);
    }

    /// <summary>Records the <c>ak</c>; a later one is ignored.</summary>
    public void Acknowledge(ConnectAck ack) => _ack.TrySetResult(ack);

    /// <summary>Restarts the silence clock (when the connection becomes CONNECTED).</summary>
    public void MarkFrame(long timestamp) => Interlocked.Exchange(ref _lastFrame, timestamp);

    /// <summary>
    /// Queues <paramref name="frame"/> after every earlier send; never blocks and never throws. Skipped (DEBUG) once a
    /// graceful close started or the socket was dropped.
    /// </summary>
    public void Send(string frame)
    {
        lock (_sendGate)
        {
            if (_closing || Volatile.Read(ref _dropped) != 0 || !_outbound.Writer.TryWrite(frame))
            {
                _log.Write(LogCategory.Stream, LogLevel.Debug, "send skipped: connection closing");
            }
        }
    }

    /// <summary>
    /// Closes with a closing handshake (status 1000) after the frames already queued; a peer that does not answer
    /// within <paramref name="timeout"/> is disconnected. Nothing is sent afterwards. A socket not open yet is dropped.
    /// </summary>
    /// <returns>Completes once the socket is gone; never fails.</returns>
    public async Task CloseGracefullyAsync(TimeSpan timeout)
    {
        bool open;
        lock (_sendGate)
        {
            open = _open && Volatile.Read(ref _dropped) == 0;
            if (open && !_closing)
            {
                _closing = true;
                _outbound.Writer.TryWrite(CloseSignal);
                _outbound.Writer.TryComplete();
            }
        }

        if (!open)
        {
            Abort(); // not open (yet): nothing to say goodbye to
            return;
        }

        using var cancel = new CancellationTokenSource();
        var deadline = Task.Delay(timeout, _time, cancel.Token);
        var both = Task.WhenAll(_lost.Task, _closeSent.Task);
        await Task.WhenAny(both, deadline).ConfigureAwait(false);
        await cancel.CancelAsync().ConfigureAwait(false);
        Abort(); // both closes are done, or the peer did not answer: release the socket now
    }

    /// <summary>Drops the socket at once (idempotent); the engine is not told.</summary>
    public void Abort()
    {
        if (Interlocked.Exchange(ref _dropped, 1) != 0)
        {
            return;
        }

        _socket.Abort();
        _socket.Dispose();
        _outbound.Writer.TryComplete();
        Lose(report: false);
        _closeSent.TrySetResult();
    }

    private void ReadLoop()
    {
        byte[] buffer = new byte[16 * 1024];
        var message = new MemoryStream();
        try
        {
            while (true)
            {
                WebSocketReceiveResult result =
                    _socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None).GetAwaiter().GetResult();
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    _log.Write(LogCategory.Stream, LogLevel.Debug, "WebSocket closed by the server");
                    if (!_closing)
                    {
                        _closedNormally = result.CloseStatus == WebSocketCloseStatus.NormalClosure;
                        _closedByPeer = true; // not the answer to our own close
                    }

                    Lose(report: true);
                    return;
                }

                if (message.Length + result.Count > MaxMessageBytes)
                {
                    // As the other SDKs (Python's websockets max_size, JS, Java): the socket is dropped as a loss and
                    // the engine reconnects. Only the limit is logged, never the content.
                    _log.Write(
                        LogCategory.Stream,
                        LogLevel.Warning,
                        "WebSocket message over " + MaxMessageBytes.ToString(CultureInfo.InvariantCulture)
                        + " bytes; closing the connection");
                    message.Dispose();
                    message = new MemoryStream(); // the part kept is released
                    Lose(report: true);
                    Abort();
                    return;
                }

                message.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    string text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                    if (message.Capacity > KeptBufferBytes)
                    {
                        message.Dispose();
                        message = new MemoryStream(); // a large message does not keep its peak buffer for good
                    }
                    else
                    {
                        message.SetLength(0);
                    }

                    Deliver(text);
                }
            }
        }
        catch (Exception e) // a reader thread must never end the process: every failure is a lost socket
        {
            _log.Write(LogCategory.Stream, LogLevel.Debug, "WebSocket failed: " + e.GetType().Name);
            Lose(report: true);
        }
        finally
        {
            message.Dispose();
        }
    }

    private void Deliver(string text)
    {
        if (Volatile.Read(ref _dropped) != 0)
        {
            return;
        }

        MarkFrame(_time.GetTimestamp());
        try
        {
            _events.OnFrame(this, text);
        }
        catch (Exception e) // the reader must survive a bug in the engine
        {
            _log.Write(LogCategory.Stream, LogLevel.Error, "stream reader failed: " + e.GetType().Name);
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (object item in _outbound.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (item is string frame)
                {
                    ReadOnlyMemory<byte> bytes = Encoding.UTF8.GetBytes(frame);
                    await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                else
                {
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None)
                        .ConfigureAwait(false);
                    _closeSent.TrySetResult();
                    return;
                }
            }
        }
        catch (Exception e) // a failed send is a lost socket
        {
            _log.Write(LogCategory.Stream, LogLevel.Debug, "send failed: " + e.GetType().Name);
            Lose(report: true); // the engine reconnects (unless it is closing, or dropped the socket itself)
            Abort();
        }
        finally
        {
            _closeSent.TrySetResult();
        }
    }

    private void Lose(bool report)
    {
        _lost.TrySetResult();
        if (_ack.TrySetException(new NetworkException("WebSocket closed during authentication")))
        {
            _ = _ack.Task.Exception; // observed: a socket lost after it stopped waiting for its ak is no error
        }
        if (report && !_closing && Volatile.Read(ref _dropped) == 0)
        {
            try
            {
                _events.OnLost(this);
            }
            catch (Exception e) // the reader must survive a bug in the engine
            {
                _log.Write(LogCategory.Stream, LogLevel.Error, "stream reader failed: " + e.GetType().Name);
            }
        }
    }
}
