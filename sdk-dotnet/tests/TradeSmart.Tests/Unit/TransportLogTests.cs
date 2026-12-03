using System.Globalization;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The Debug lines of <c>tradesmart.transport</c> for retries and client-side rate-limit waits (<c>docs/logging.md</c>):
/// one line before each back-off of a retried read, one line per rate-limit wait, none for a write (never retried) or
/// a call that did not wait, and never a secret.
/// </summary>
public sealed class TransportLogTests
{
    private static readonly RequestParams Read = new() { StateChanging = false };
    private static readonly RequestParams Write = new() { StateChanging = true };
    private static readonly RequestParams ListRead = new() { StateChanging = false, Expect = Expect.List };

    public static TheoryData<bool> BothForms() => [false, true];

    public static TheoryData<string, bool> FailuresAndForms() => new()
    {
        { "server", false },
        { "server", true },
        { "connection_reset", false },
        { "connection_reset", true },
        { "read_timeout", false },
        { "read_timeout", true },
    };

    [Theory]
    [MemberData(nameof(FailuresAndForms))]
    public async Task ARetriedReadWritesOneDebugLinePerRetry(string kind, bool useAsync)
    {
        using var harness = new ClientHarness();
        ScriptedReply failing = kind == "server" ? ScriptedReply.Of(503, "<html>busy</html>") : ScriptedReply.Failing(kind);
        harness.Transport.Reply(failing, 2).Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = harness.Create();

        await Call(client, "Limits", Read, useAsync);

        IReadOnlyList<TimeSpan> waits = harness.Sleeper!.Waits;
        Assert.Equal(2, waits.Count);
        Assert.Equal(
            [
                $"POST /Limits attempt 1 failed ({kind}); retrying in {Ms(waits[0])} ms",
                $"POST /Limits attempt 2 failed ({kind}); retrying in {Ms(waits[1])} ms",
            ],
            RetryLines(harness));
        AssertNoSecret(harness);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AServer429RetryNamesTheRateLimitKindAndTheRetryAfterDelay(bool useAsync)
    {
        using var harness = new ClientHarness();
        var limited = new ScriptedReply(
            429, "{\"stat\":\"Not_Ok\",\"emsg\":\"Too many\"}", null, new Dictionary<string, string> { ["Retry-After"] = "2" });
        harness.Transport.Reply(limited).Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = harness.Create();

        await Call(client, "Limits", Read, useAsync);

        Assert.Equal(["POST /Limits attempt 1 failed (rate_limit); retrying in 2000 ms"], RetryLines(harness));
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AReadThatSucceedsAtOnceWritesNoRetryOrWaitLine(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\"}"));
        using TradeSmart client = harness.Create();

        await Call(client, "Limits", Read, useAsync);

        Assert.Equal(["POST /Limits -> HTTP 200 stat=Ok in 0 ms"], TransportLines(harness));
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AWriteNeverWritesARetryLine(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Failing("connection_reset"), 3);
        using TradeSmart client = harness.Create();

        await Assert.ThrowsAsync<OrderStatusUnknownException>(() => Call(client, "PlaceOrder", Write, useAsync));

        Assert.Equal(1, harness.Transport.Count);
        Assert.Empty(harness.Sleeper!.Waits);
        Assert.Empty(RetryLines(harness));
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task ARateLimitWaitWritesOneDebugLineWithTheGroupAndTheWait(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("[]"), 6);
        using TradeSmart client = harness.Create();
        for (int i = 0; i < 5; i++)
        {
            await Call(client, "GetOptionChain", ListRead, useAsync);
        }

        Assert.Empty(WaitLines(harness));

        await Call(client, "GetOptionChain", ListRead, useAsync);

        Assert.Equal([TimeSpan.FromSeconds(1)], harness.Sleeper!.Waits);
        Assert.Equal(
            ["GetOptionChain: client-side rate limit option_chain (5 per second); waiting 1000 ms"],
            WaitLines(harness));
        AssertNoSecret(harness);
    }

    [Fact]
    public void AnOrderWaitNamesTheOrdersGroupAndItsWindow()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\",\"norenordno\":\"26111000000001\"}"), 3);
        using TradeSmart client = harness.Create(new TradeSmartOptions
        {
            AccessToken = ClientHarness.Token,
            Config = new ClientConfig { OrderRateLimitPerSecond = 2 },
        });

        for (int i = 0; i < 3; i++)
        {
            client.Request("PlaceOrder", Empty(), Write, TestContext.Current.CancellationToken);
        }

        Assert.Equal(
            ["PlaceOrder: client-side rate limit place_order (2 per second); waiting 1000 ms"],
            WaitLines(harness));
    }

    [Fact]
    public void ARefusalInRaiseModeWritesNoWaitLine()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("[]"), 5);
        using TradeSmart client = harness.Create(new TradeSmartOptions
        {
            AccessToken = ClientHarness.Token,
            Config = new ClientConfig { RateLimitMode = "raise" },
        });
        for (int i = 0; i < 5; i++)
        {
            client.Request("GetOptionChain", Empty(), ListRead, TestContext.Current.CancellationToken);
        }

        Assert.Throws<RateLimitException>(
            () => client.Request("GetOptionChain", Empty(), ListRead, TestContext.Current.CancellationToken));

        Assert.Empty(WaitLines(harness));
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AnOrderRefusedForWaitingTooLongWritesNoWaitLine(bool useAsync)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok("{\"stat\":\"Ok\",\"norenordno\":\"26111000000001\"}"), 2);
        using TradeSmart client = harness.Create(new TradeSmartOptions
        {
            AccessToken = ClientHarness.Token,
            Config = new ClientConfig { OrderRateLimitPerSecond = 2, OrderRateLimitMaxWait = 0.5 },
        });
        for (int i = 0; i < 2; i++)
        {
            await Call(client, "PlaceOrder", Write, useAsync);
        }

        await Assert.ThrowsAsync<RateLimitException>(() => Call(client, "PlaceOrder", Write, useAsync));

        Assert.Equal(2, harness.Transport.Count);
        Assert.Empty(harness.Sleeper!.Waits);
        Assert.Empty(WaitLines(harness));
    }

    private static Task Call(TradeSmart client, string endpoint, RequestParams parameters, bool useAsync)
    {
        if (useAsync)
        {
            return client.RequestAsync(endpoint, Empty(), parameters, TestContext.Current.CancellationToken);
        }

        client.Request(endpoint, Empty(), parameters, TestContext.Current.CancellationToken);
        return Task.CompletedTask;
    }

    private static Dictionary<string, object?> Empty() => new(StringComparer.Ordinal);

    private static string Ms(TimeSpan wait) =>
        ((long)Math.Ceiling(wait.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture);

    private static List<string> TransportLines(ClientHarness harness) =>
        [.. harness.AllLines
            .Where(line => line.Category == SdkLog.TransportName && line.Level == LogLevel.Debug)
            .Select(line => line.Message)];

    private static List<string> RetryLines(ClientHarness harness) =>
        [.. TransportLines(harness).Where(line => line.Contains("; retrying in ", StringComparison.Ordinal))];

    private static List<string> WaitLines(ClientHarness harness) =>
        [.. TransportLines(harness).Where(line => line.Contains(": client-side rate limit ", StringComparison.Ordinal))];

    private static void AssertNoSecret(ClientHarness harness)
    {
        foreach (LogLine line in harness.AllLines)
        {
            Assert.DoesNotContain(ClientHarness.Token, line.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Bearer", line.Message, StringComparison.Ordinal);
            Assert.All(line.State, pair => Assert.DoesNotContain(ClientHarness.Token, pair.Value ?? "", StringComparison.Ordinal));
        }
    }
}
