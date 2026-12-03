using System.Globalization;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The read-retry decision beyond <c>retry_schedule.json</c> (contract §5.1, §5.2): the transport failure kinds of
/// <c>transport_failures.json</c>, state-changing calls, and the edges of the delay and <c>Retry-After</c> rules.
/// </summary>
public sealed class RetryPolicyTests
{
    private static readonly RetryPolicy Policy = new(ClientConfig.Default, () => 0.0);

    /// <summary>The vectors' failure words, as the transport hands them to the policy (the transport classifies them).</summary>
    private static readonly Dictionary<string, FailureKind> TransportKinds = new(StringComparer.Ordinal)
    {
        ["connect_error"] = FailureKind.ConnectError,
        ["connect_timeout"] = FailureKind.ConnectTimeout,
        ["pool_timeout"] = FailureKind.PoolTimeout,
        ["read_timeout"] = FailureKind.ReadTimeout,
        ["write_timeout"] = FailureKind.WriteTimeout,
        ["connection_reset"] = FailureKind.ConnectionReset,
        ["remote_protocol_error"] = FailureKind.RemoteProtocolError,
        ["decoding_error"] = FailureKind.DecodingError,
        ["hook_exception"] = FailureKind.HookException,
        ["hook_sdk_error"] = FailureKind.HookSdkError,
        ["keyboard_interrupt"] = FailureKind.Cancelled,
    };

    [Fact]
    public void EveryTransportFailureOfTheVectorsHasAKind()
    {
        IEnumerable<string> failures = VectorFiles.Load("transport_failures.json").Cases
            .Select(c => (string)((OrderedMap)c.Input!)["failure"]!)
            .Distinct(StringComparer.Ordinal);

        Assert.All(failures, failure => Assert.True(TransportKinds.ContainsKey(failure), failure));
    }

    [Fact]
    public void AReadIsRetriedForExactlyTheTransportFailuresTheVectorsRetry()
    {
        // A read case of transport_failures.json sends 3 requests (max_retries 2) when its failure is retried, else 1.
        var reads = VectorFiles.Load("transport_failures.json").Cases
            .Select(c => (Input: (OrderedMap)c.Input!, Expected: (OrderedMap)c.Expected!))
            .Where(c => (string)c.Input["call"]! == "limits")
            .ToList();
        Assert.NotEmpty(reads);

        Assert.All(reads, read =>
        {
            FailureKind kind = TransportKinds[(string)read.Input["failure"]!];
            int requests = int.Parse(((JsonNumber)read.Expected["requests"]!).Text, CultureInfo.InvariantCulture);

            Assert.Equal(requests == 3, RetryPolicy.IsRetried(kind));
            Assert.Equal(requests == 3, Policy.Next(0, null, kind, stateChanging: false) is not null);
            Assert.Equal(requests == 3, Policy.Next(1, null, kind, stateChanging: false) is not null);
            Assert.Null(Policy.Next(2, null, kind, stateChanging: false));
        });
    }

    [Fact]
    public void AStateChangingCallIsNeverRetried()
    {
        Assert.All(Enum.GetValues<FailureKind>(), kind => Assert.Null(Policy.Next(0, null, kind, stateChanging: true)));
    }

    [Fact]
    public void AServerErrorRaisedByTheCallersHookIsNotRetried()
    {
        Assert.NotNull(Policy.Next(0, null, FailureKind.Server, stateChanging: false));
        Assert.Null(Policy.Next(0, null, FailureKind.HookSdkError, stateChanging: false));
    }

    [Fact]
    public void NextUsesTheRetryAfterAndOtherwiseTheBackOff()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), Policy.Next(0, TimeSpan.FromSeconds(3), FailureKind.RateLimit, false));
        Assert.Equal(TimeSpan.FromSeconds(0.5), Policy.Next(1, null, FailureKind.Server, false));
    }

    [Fact]
    public void ANegativeAttemptIsAProgrammingError()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Policy.Delay(-1, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => Policy.Next(-1, null, FailureKind.Network, false));
    }

    [Fact]
    public void AHugeCapOrAttemptNeverOverflows()
    {
        var policy = new RetryPolicy(ClientConfig.Default with { BackoffCap = 1e300, MaxRetries = 5000 }, () => 0.0);

        // min(cap, base * 2^4000) is the cap, which saturates at TimeSpan.MaxValue; U = 0 halves it.
        Assert.InRange(policy.Delay(4000, null), (TimeSpan.MaxValue / 2) - TimeSpan.FromSeconds(1), TimeSpan.MaxValue / 2);
        Assert.Equal(TimeSpan.MaxValue, policy.Delay(0, TimeSpan.MaxValue));
    }

    [Fact]
    public void TheBackOffStaysBelowItsCeilingForEveryRandomValue()
    {
        var policy = new RetryPolicy(ClientConfig.Default, () => Math.BitDecrement(1.0));

        Assert.True(policy.Delay(0, null) < TimeSpan.FromSeconds(0.5));
        Assert.True(policy.Delay(10, null) < TimeSpan.FromSeconds(8));
    }

    [Fact]
    public void SecondsConvertsToTheNearestTickAndSaturates()
    {
        Assert.Equal(TimeSpan.FromSeconds(1.5), RetryPolicy.Seconds(1.5));
        Assert.Equal(TimeSpan.FromTicks(1), RetryPolicy.Seconds(0.00000006));
        Assert.Equal(TimeSpan.FromSeconds(-5), RetryPolicy.Seconds(-5));
        Assert.Equal(TimeSpan.MaxValue, RetryPolicy.Seconds(1e300));
        Assert.Equal(TimeSpan.MinValue, RetryPolicy.Seconds(-1e300));
        Assert.Null(RetryPolicy.Seconds(double.NaN));
        Assert.Null(RetryPolicy.Seconds(double.PositiveInfinity));
        Assert.Null(RetryPolicy.Seconds(double.NegativeInfinity));
    }

    [Theory]
    [InlineData("+3", 3.0)]
    [InlineData("1e1", 10.0)]
    [InlineData(".5", 0.5)]
    [InlineData("2.", 2.0)]
    [InlineData("\t4\r\n", 4.0)]
    public void ARetryAfterHeaderIsAnyDecimalNumberOfSeconds(string header, double seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), RetryPolicy.RetryAfterHeader(429, header));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("3s")]
    [InlineData("0x10")]
    [InlineData("1,5")]
    [InlineData("1_000")]
    [InlineData("Infinity")]
    [InlineData("-inf")]
    [InlineData("NaN")]
    [InlineData("1e999")]
    [InlineData("٣")]
    public void AnythingElseInRetryAfterIsIgnored(string header)
    {
        Assert.Null(RetryPolicy.RetryAfterHeader(429, header));
    }

    [Fact]
    public void RetryAfterIsReadTheSameUnderEveryCulture()
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(TimeSpan.FromSeconds(1.5), RetryPolicy.RetryAfterHeader(429, "1.5"));
            Assert.Null(RetryPolicy.RetryAfterHeader(429, "1,5"));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }
}
