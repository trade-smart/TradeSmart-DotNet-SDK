using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// <c>outcome_words.json</c> (contract §5.6): the order outcome line of one call (without its time), its WARNING, the
/// error and the number of requests, in the blocking and the async form, through the in-memory transport.
/// </summary>
/// <remarks>
/// <c>keyboard_interrupt</c> is .NET's cancellation: the caller's token is cancelled from the transport's
/// hand-over, while the call waits for the answer; the call throws <see cref="OperationCanceledException"/>, the line is
/// <c>unknown</c> with the outcome WARNING, and the order is never resent.
/// </remarks>
public sealed class OutcomeWordsVectorsTests
{
    private const string Ack = "{\"stat\":\"Ok\",\"norenordno\":\"26111000000001\",\"request_time\":\"10:00:00 10-11-2026\"}";

    private static readonly VectorFile File = VectorFiles.Load("outcome_words.json");

    public static TheoryData<string, bool> Cases()
    {
        var data = new TheoryData<string, bool>();
        foreach (VectorCase c in File.Cases)
        {
            data.Add(c.Name, false);
            data.Add(c.Name, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Vector(string name, bool useAsync)
    {
        VectorCase c = File.Cases.Single(item => item.Name == name);
        var input = (OrderedMap)c.Input!;
        var expected = (OrderedMap)c.Expected!;
        using var harness = new ClientHarness();

        ClientConfig config = ClientConfig.Default with
        {
            RateLimitMode = (string)input["rate_limit_mode"]!,
            OrderRateLimitMaxWait = Number(input["order_rate_limit_max_wait"]),
            OrderRateLimitPerMinute = (int)Number(input["order_rate_limit_per_minute"]),
        };
        TradeSmartOptions options = (string)input["token"]! switch
        {
            "valid" => new TradeSmartOptions { AccessToken = ClientHarness.Token, Config = config },
            "expired" => new TradeSmartOptions
            {
                Token = AccessToken.Of(ClientHarness.Token, ClientHarness.Start.AddDays(-3)),
                Config = config,
            },
            "none" => new TradeSmartOptions { Config = config },
            string other => throw new InvalidOperationException("unknown token kind " + other),
        };

        int prior = (int)Number(input["prior_orders"]);
        harness.Transport.Reply(ScriptedReply.Ok(Ack), prior);
        bool interrupt = false;
        foreach (OrderedMap reply in ((IReadOnlyList<object?>)input["replies"]!).Cast<OrderedMap>())
        {
            if (reply.TryGetValue("failure", out object? failure) && failure is string kind)
            {
                interrupt |= kind == "keyboard_interrupt";
                harness.Transport.Reply(ScriptedReply.Failing(kind));
            }
            else
            {
                int status = reply.TryGetValue("status", out object? code) && code is not null ? (int)Number(code) : 200;
                harness.Transport.Reply(ScriptedReply.Of(status, (string)reply["body"]!));
            }
        }

        string call = (bool)input["invalid_parameters"]! ? "place_order_invalid" : (string)input["call"]!;
        using TradeSmart client = harness.Create(options);
        for (int i = 0; i < prior; i++)
        {
            client.Request(
                "PlaceOrder",
                new Dictionary<string, object?> { ["exch"] = "NSE" },
                new RequestParams { StateChanging = true },
                TestContext.Current.CancellationToken);
        }

        // The prior orders ran at limiter time 0 (the clock stands still); the call runs at call_at seconds.
        harness.Clock.Advance(TimeSpan.FromSeconds(Number(input["call_at"])));
        harness.Transport.ClearRequests();
        harness.ClearLogs();
        if ((bool)input["closed"]!)
        {
            client.Dispose();
        }

        using var cancel = new CancellationTokenSource();
        if (interrupt)
        {
            harness.Transport.AfterSent = cancel.Cancel;
        }

        Exception? error = useAsync
            ? await Record.ExceptionAsync(() => VectorCalls.RunAsync(client, call, cancel.Token))
            : Record.Exception(() => VectorCalls.Run(client, call, cancel.Token));

        if (expected["error"] is string errorName)
        {
            Assert.NotNull(error);
            Assert.Equal(errorName, VectorCalls.ErrorName(error));
            Assert.Null(error.InnerException);
            if (expected.TryGetValue("message", out object? message))
            {
                // Only a client-side RateLimitError carries one (contract §3.4): asserted verbatim.
                Assert.Equal((string?)message, error.Message);
            }
        }
        else
        {
            Assert.Null(error);
        }

        Assert.Equal((int)Number(expected["requests"]), harness.Transport.Count);
        Assert.Equal(expected["info"] is string info ? [info] : [], harness.OutcomeLines);
        Assert.Equal(expected["warning"] is string warning ? [warning] : [], harness.OutcomeWarnings);
    }

    [Fact]
    public void EveryCaseIsRun() => Assert.Equal(File.Cases.Count * 2, Cases().Count);

    private static double Number(object? value) =>
        double.Parse(((JsonNumber)value!).Text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
