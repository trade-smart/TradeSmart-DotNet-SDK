using TradeSmartOnline.Sdk.Streaming;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// The stream's state machine (contract §9.6): <c>DISCONNECTED → CONNECTING → AUTHENTICATING → CONNECTED</c>; on loss
/// <c>CONNECTED → RECONNECTING → CONNECTED</c>; <c>close()</c>, a terminal error or a failed initial connect →
/// <c>CLOSED</c> (terminal, no further transitions). Each transition is reported once to the listener, inside this
/// machine's lock, so reports never overtake each other. Thread-safe.
/// </summary>
/// <param name="listener">Told every transition, once, in order; it must not block.</param>
internal sealed class StateMachine(Action<StreamState> listener)
{
    private readonly Lock _gate = new();
    private volatile StreamState _state = StreamState.DISCONNECTED;

    /// <summary>The current state.</summary>
    public StreamState State => _state;

    /// <summary>Whether §9.6 allows <paramref name="from"/> → <paramref name="to"/> (never from <c>CLOSED</c>, never to the same state).</summary>
    public static bool Allowed(StreamState from, StreamState to)
    {
        if (from == StreamState.CLOSED || from == to)
        {
            return false;
        }

        return to switch
        {
            StreamState.CLOSED => true,
            StreamState.CONNECTING => from == StreamState.DISCONNECTED,
            StreamState.AUTHENTICATING => from == StreamState.CONNECTING,
            StreamState.CONNECTED => from is StreamState.AUTHENTICATING or StreamState.RECONNECTING,
            StreamState.RECONNECTING => from == StreamState.CONNECTED,
            _ => false,
        };
    }

    /// <summary>Moves to <paramref name="next"/> and reports it.</summary>
    /// <returns>
    /// <see langword="true"/> when the state changed; <see langword="false"/> when it already was
    /// <paramref name="next"/> or is <c>CLOSED</c> (nothing reported).
    /// </returns>
    /// <exception cref="InvalidOperationException">§9.6 forbids the transition (a bug in the caller).</exception>
    public bool Transition(StreamState next)
    {
        lock (_gate)
        {
            StreamState current = _state;
            if (current == next || current == StreamState.CLOSED)
            {
                return false;
            }

            if (!Allowed(current, next))
            {
                throw new InvalidOperationException("stream state " + current + " cannot change to " + next);
            }

            _state = next;
            listener(next);
            return true;
        }
    }
}
