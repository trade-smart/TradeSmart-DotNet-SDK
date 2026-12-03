using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// The stream's iteration (<c>ReadAllAsync</c>, the async stream's <c>async for</c>, contract §9.7): one reader at a time,
/// with its own <see cref="Backlog{TControl}"/>, so the backlog limit and merge rule apply to the messages it has not read
/// yet. The dispatcher <see cref="Offer"/>s each message after the handlers; once the stream has ended and every message
/// was read, the reader ends, or throws the stream's terminal error.
/// </summary>
/// <remarks>
/// Messages are kept only while a reader is attached. Attaching, offering and releasing are serialised by one lock (taken
/// before the backlog's own): a reader that attaches while another is released does so only after the release dropped
/// what waited, so the drop never takes a message offered to the new reader.
/// </remarks>
internal sealed class MessageChannel
{
    private readonly int _limit;
    private readonly SdkLog _log;
    private readonly Lock _gate = new();

    // Guarded by _gate.
    private Reader? _current;
    private bool _ended;
    private TradeSmartException? _terminal;

    /// <summary>A channel with no reader.</summary>
    /// <param name="limit"><c>stream_backlog_limit</c>.</param>
    /// <param name="log">The <c>tradesmart.stream</c> logger.</param>
    public MessageChannel(int limit, SdkLog log)
    {
        _limit = limit;
        _log = log;
    }

    /// <summary>Whether a reader is attached, so messages are kept for it.</summary>
    public bool Active
    {
        get
        {
            lock (_gate)
            {
                return _current is not null;
            }
        }
    }

    /// <summary>Attaches the one reader.</summary>
    /// <exception cref="InvalidOperationException">Another reader is attached.</exception>
    public Reader Attach()
    {
        lock (_gate)
        {
            if (_current is not null)
            {
                throw new InvalidOperationException(
                    "ReadAllAsync() allows one reader at a time; end the current loop first");
            }

            var reader = new Reader(this, new Backlog<object>(_limit, _log));
            if (_ended)
            {
                reader.Backlog.End();
            }

            _current = reader;
            return reader;
        }
    }

    /// <summary>One delivered message (from the dispatcher, in order); kept only while a reader is attached.</summary>
    public void Offer(StreamMessage message, IReadOnlyDictionary<string, object?>? wire)
    {
        lock (_gate)
        {
            if (_current is { } reader && !_ended)
            {
                reader.Backlog.Put(message, wire);
            }
        }
    }

    /// <summary>
    /// The stream has ended: after the waiting messages the reader (now or later) ends, or throws
    /// <paramref name="error"/>. Later calls do nothing.
    /// </summary>
    public void End(TradeSmartException? error)
    {
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            _terminal = error;
            _current?.Backlog.End();
        }
    }

    private void Release(Reader reader)
    {
        lock (_gate)
        {
            if (_current == reader)
            {
                reader.Backlog.Drain();
                _current = null;
            }
        }
    }

    private TradeSmartException? Terminal
    {
        get
        {
            lock (_gate)
            {
                return _terminal;
            }
        }
    }

    /// <summary>One attached reader.</summary>
    internal sealed class Reader
    {
        private readonly MessageChannel _channel;

        internal Reader(MessageChannel channel, Backlog<object> backlog)
        {
            _channel = channel;
            Backlog = backlog;
        }

        internal Backlog<object> Backlog { get; }

        /// <summary>
        /// The next message; <see langword="null"/> once the stream has ended and every message was read.
        /// </summary>
        /// <exception cref="TradeSmartException">The stream's terminal error, after the messages before it.</exception>
        /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
        public async Task<StreamMessage?> NextAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Backlog.TryTake(out BacklogItem<object> item))
                {
                    if (item.Kind == BacklogItemKind.Message)
                    {
                        return item.Message;
                    }

                    continue;
                }

                if (Backlog.IsEnded && Backlog.Count == 0)
                {
                    if (_channel.Terminal is { } error)
                    {
                        throw error;
                    }

                    return null;
                }

                await Backlog.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Detaches: no more messages are kept for this reader; what waits is dropped.</summary>
        public void Release() => _channel.Release(this);
    }
}
