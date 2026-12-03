using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// <c>transport_failures.json</c> (contract §5.1, §5.2): a failure while sending, per kind and per call, in the blocking
/// and the async form: the error and how many requests were sent. A write is never retried; a read is retried for
/// <c>NetworkError</c> and <c>RequestTimeoutError</c> (three attempts, the back-off instant on a fake clock); an error
/// from the caller's own hook is never retried. <c>keyboard_interrupt</c> is the caller's cancellation after the
/// hand-over, as in <see cref="OutcomeWordsVectorsTests"/>.
/// </summary>
public sealed class TransportFailuresVectorsTests
{
    private static readonly VectorFile File = VectorFiles.Load("transport_failures.json");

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
        string call = (string)input["call"]!;
        string failure = (string)input["failure"]!;
        using var harness = new ClientHarness();

        // Enough replies for every attempt: a call that retries wrongly shows in the request count.
        harness.Transport.Reply(ScriptedReply.Failing(failure), 3);
        using TradeSmart client = harness.Create();
        using var cancel = new CancellationTokenSource();
        if (failure == "keyboard_interrupt")
        {
            harness.Transport.AfterSent = cancel.Cancel;
        }

        Exception? error = useAsync
            ? await Record.ExceptionAsync(() => VectorCalls.RunAsync(client, call, cancel.Token))
            : Record.Exception(() => VectorCalls.Run(client, call, cancel.Token));

        Assert.NotNull(error);
        Assert.Equal((string)expected["error"]!, VectorCalls.ErrorName(error));
        Assert.Equal(
            int.Parse(((JsonNumber)expected["requests"]!).Text, CultureInfo.InvariantCulture), harness.Transport.Count);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(ClientHarness.Token, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic hook failure", error.Message, StringComparison.Ordinal); // type name only
        if (error is OrderStatusUnknownException unknown)
        {
            Assert.Contains(call.Contains("gtt", StringComparison.Ordinal) ? "check pending_gtts()" : "check orders()", unknown.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EveryCaseIsRun() => Assert.Equal(File.Cases.Count * 2, Cases().Count);
}
