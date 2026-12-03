using System.Globalization;
using TradeSmartOnline.Sdk.Core.Endpoints;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// <c>DerivedEndpoints.FetchAllAsync</c>, the async snapshot's bounded quotes (contract §11.4): the first failure
/// cancels the fetches in flight and those waiting for a slot.
/// </summary>
public sealed class FetchAllTests
{
    /// <summary>
    /// Ten fetches in flight (each waits for the stop token) and twenty waiting for a slot; the fifth fails once all
    /// thirty are started or waiting. The waiting ones must be cancelled before the failed fetch's slot is freed: a slot
    /// freed first goes to the first waiting fetch, which then starts (and may send its request) after the failure.
    /// </summary>
    [Fact]
    public async Task AFailureCancelsTheWaitingFetchesBeforeItsSlotIsFreed()
    {
        string?[] tokens = [.. Enumerable.Range(1, 30).Select(i => i.ToString(CultureInfo.InvariantCulture))];
        var failFifth = new TaskCompletionSource();
        int started = 0;

        async Task<object?> Fetch(string token, CancellationToken stop)
        {
            Interlocked.Increment(ref started);
            if (token == "5")
            {
                await failFifth.Task.ConfigureAwait(false);
                throw new InvalidOperationException("a fatal quote error");
            }

            await Task.Delay(Timeout.Infinite, stop).ConfigureAwait(false);
            return null;
        }

        Task<object?[]> call = DerivedEndpoints.FetchAllAsync(tokens, 10, Fetch, TestContext.Current.CancellationToken);
        Assert.Equal(10, Volatile.Read(ref started));

        failFifth.SetResult();
        Exception? error = await Record.ExceptionAsync(
            () => call.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));

        Assert.IsType<InvalidOperationException>(error);
        Assert.Equal(10, Volatile.Read(ref started));
    }
}
