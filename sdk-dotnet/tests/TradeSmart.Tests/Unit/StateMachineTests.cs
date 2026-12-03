using TradeSmartOnline.Sdk.Core.Streaming;
using TradeSmartOnline.Sdk.Streaming;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The stream state machine (contract §9.6): <c>DISCONNECTED → CONNECTING → AUTHENTICATING → CONNECTED</c>, on loss
/// <c>CONNECTED → RECONNECTING → CONNECTED</c>, anything → <c>CLOSED</c> (terminal), each transition reported once.
/// </summary>
public sealed class StateMachineTests
{
    /// <summary>The allowed transitions of §9.6, and only them.</summary>
    private static readonly HashSet<(StreamState From, StreamState To)> Allowed =
    [
        (StreamState.DISCONNECTED, StreamState.CONNECTING),
        (StreamState.CONNECTING, StreamState.AUTHENTICATING),
        (StreamState.AUTHENTICATING, StreamState.CONNECTED),
        (StreamState.CONNECTED, StreamState.RECONNECTING),
        (StreamState.RECONNECTING, StreamState.CONNECTED),
        (StreamState.DISCONNECTED, StreamState.CLOSED),
        (StreamState.CONNECTING, StreamState.CLOSED),
        (StreamState.AUTHENTICATING, StreamState.CLOSED),
        (StreamState.CONNECTED, StreamState.CLOSED),
        (StreamState.RECONNECTING, StreamState.CLOSED),
    ];

    public static TheoryData<StreamState, StreamState> EveryPair()
    {
        var data = new TheoryData<StreamState, StreamState>();
        foreach (StreamState from in Enum.GetValues<StreamState>())
        {
            foreach (StreamState to in Enum.GetValues<StreamState>())
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryPair))]
    public void OnlyTheContractsTransitionsAreAllowed(StreamState from, StreamState to) =>
        Assert.Equal(Allowed.Contains((from, to)), StateMachine.Allowed(from, to));

    [Fact]
    public void TheFullLifecycleIsReportedOnceEach()
    {
        var reported = new List<StreamState>();
        var machine = new StateMachine(reported.Add);

        Assert.Equal(StreamState.DISCONNECTED, machine.State);
        StreamState[] path =
        [
            StreamState.CONNECTING, StreamState.AUTHENTICATING, StreamState.CONNECTED, StreamState.RECONNECTING,
            StreamState.CONNECTED, StreamState.RECONNECTING, StreamState.CONNECTED, StreamState.CLOSED,
        ];
        foreach (StreamState next in path)
        {
            Assert.True(machine.Transition(next));
            Assert.Equal(next, machine.State);
        }

        Assert.Equal(path, reported);
    }

    [Fact]
    public void TheSameStateIsNotReportedAgain()
    {
        var reported = new List<StreamState>();
        var machine = new StateMachine(reported.Add);

        Assert.True(machine.Transition(StreamState.CONNECTING));
        Assert.False(machine.Transition(StreamState.CONNECTING));

        Assert.Equal([StreamState.CONNECTING], reported);
    }

    [Theory]
    [InlineData(StreamState.DISCONNECTED)]
    [InlineData(StreamState.CONNECTING)]
    [InlineData(StreamState.AUTHENTICATING)]
    [InlineData(StreamState.CONNECTED)]
    [InlineData(StreamState.RECONNECTING)]
    [InlineData(StreamState.CLOSED)]
    public void ClosedIsTerminal(StreamState next)
    {
        var reported = new List<StreamState>();
        var machine = new StateMachine(reported.Add);
        Assert.True(machine.Transition(StreamState.CLOSED));

        Assert.False(machine.Transition(next));

        Assert.Equal(StreamState.CLOSED, machine.State);
        Assert.Equal([StreamState.CLOSED], reported);
    }

    [Theory]
    [InlineData(StreamState.CONNECTED)]
    [InlineData(StreamState.AUTHENTICATING)]
    [InlineData(StreamState.RECONNECTING)]
    public void AForbiddenTransitionThrowsAndChangesNothing(StreamState next)
    {
        var reported = new List<StreamState>();
        var machine = new StateMachine(reported.Add);

        Assert.Throws<InvalidOperationException>(() => machine.Transition(next));

        Assert.Equal(StreamState.DISCONNECTED, machine.State);
        Assert.Empty(reported);
    }

    [Fact]
    public void ReconnectingIsReachedOnlyFromConnected()
    {
        var machine = new StateMachine(_ => { });
        machine.Transition(StreamState.CONNECTING);
        machine.Transition(StreamState.AUTHENTICATING);

        Assert.Throws<InvalidOperationException>(() => machine.Transition(StreamState.RECONNECTING));
        Assert.Equal(StreamState.AUTHENTICATING, machine.State);
    }
}
