using System.Diagnostics;
using TradeSmartOnline.Sdk.Core.Transport;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>The SDK's connection cap in front of the handler (contract §3.3 pool wait).</summary>
public sealed class ConnectionPermitsTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(200);

    public enum Form
    {
        Acquire,
        AcquireAsync,
    }

    [Theory]
    [InlineData(Form.Acquire)]
    [InlineData(Form.AcquireAsync)]
    public async Task UpToMaxPermitsAreHandedOutAtOnce(Form form)
    {
        var permits = new ConnectionPermits(2);

        using ConnectionPermits.Permit first = await AcquireAsync(permits, form, Short, TestContext.Current.CancellationToken);
        using ConnectionPermits.Permit second = await AcquireAsync(permits, form, Short, TestContext.Current.CancellationToken);

        Assert.Equal(0, permits.Available);
    }

    [Theory]
    [InlineData(Form.Acquire)]
    [InlineData(Form.AcquireAsync)]
    public async Task NoPermitInTimeIsThePoolTimeoutKindAfterTheWait(Form form)
    {
        var permits = new ConnectionPermits(1);
        using ConnectionPermits.Permit held = await AcquireAsync(permits, form, Short, TestContext.Current.CancellationToken);
        var clock = Stopwatch.StartNew();

        TransportFailure failure = await Assert.ThrowsAsync<TransportFailure>(() => AcquireAsync(permits, form, Short, TestContext.Current.CancellationToken));

        Assert.True(clock.Elapsed >= Short - TimeSpan.FromMilliseconds(20), $"failed after {clock.Elapsed}");
        Assert.Equal(FailureKind.PoolTimeout, failure.Kind);
        Assert.False(failure.SendStarted);
        Assert.Equal(0, permits.Available);
    }

    [Theory]
    [InlineData(Form.Acquire)]
    [InlineData(Form.AcquireAsync)]
    public async Task AReleasedPermitGoesToTheNextWaiter(Form form)
    {
        var permits = new ConnectionPermits(1);
        ConnectionPermits.Permit held = await AcquireAsync(permits, form, Short, TestContext.Current.CancellationToken);
        Task<ConnectionPermits.Permit> waiter = AcquireAsync(permits, form, TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        held.Dispose();
        held.Dispose(); // a second release gives nothing back
        using ConnectionPermits.Permit next = await waiter;

        Assert.Equal(0, permits.Available);
    }

    [Theory]
    [InlineData(Form.Acquire)]
    [InlineData(Form.AcquireAsync)]
    public async Task TheCallersCancellationWhileWaitingPassesThroughAndTakesNothing(Form form)
    {
        var permits = new ConnectionPermits(1);
        using ConnectionPermits.Permit held = await AcquireAsync(permits, form, Short, TestContext.Current.CancellationToken);
        using var cancel = new CancellationTokenSource(Short);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => AcquireAsync(permits, form, TimeSpan.FromSeconds(10), cancel.Token));

        held.Dispose();
        Assert.Equal(1, permits.Available);
    }

    [Fact]
    public void AtLeastOnePermit() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConnectionPermits(0));

    private static Task<ConnectionPermits.Permit> AcquireAsync(
        ConnectionPermits permits,
        Form form,
        TimeSpan wait,
        CancellationToken cancellationToken) =>
        form == Form.Acquire
            ? Task.Run(() => permits.Acquire(wait, cancellationToken), TestContext.Current.CancellationToken)
            : permits.AcquireAsync(wait, cancellationToken);
}
