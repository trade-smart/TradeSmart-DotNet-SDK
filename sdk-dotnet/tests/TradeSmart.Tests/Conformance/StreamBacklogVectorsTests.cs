using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Core.Streaming;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>stream_backlog.json</c> (contract §9.7): the backlog limit and the merge rule (rules a and b, the
/// shared-field copy, no merge across an ack or unknown message, per instrument) and the two WARNINGs. The messages are
/// put as received, <c>take n</c> takes as the consumer would, and the rest is drained at the end; the delivered wire
/// objects are compared as sets of keys and values.
/// </summary>
public sealed class StreamBacklogVectorsTests
{
    private const string File = "stream_backlog.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        using var logs = new InMemoryLoggerProvider();
        var backlog = new Backlog<string>(
            Int(input["limit"]), new SdkLog(logs.CreateFactory()));
        var delivered = new List<IReadOnlyDictionary<string, object?>>();

        foreach (OrderedMap op in ((IReadOnlyList<object?>)input["ops"]!).Cast<OrderedMap>())
        {
            if (op.TryGetValue("put", out object? put))
            {
                var wire = (OrderedMap)put!;
                backlog.Put(StreamMessages.Parse(wire), wire);
            }
            else
            {
                int count = Int(op["take"]);
                for (int i = 0; i < count; i++)
                {
                    Assert.True(backlog.TryTake(out BacklogItem<string> item));
                    delivered.Add(Wire(item));
                }
            }
        }

        delivered.AddRange(backlog.Drain().Select(Wire));

        List<SortedDictionary<string, string>> want =
            [.. ((IReadOnlyList<object?>)expected["delivered"]!).Select(o => Canonical((OrderedMap)o!))];
        Assert.Equal(want, delivered.Select(Canonical).ToList());
        Assert.Equal((long)Int(expected["merged"]), backlog.Merged);
        List<string> warnings = [.. ((IReadOnlyList<object?>)expected["warnings"]!).Cast<string>()];
        Assert.Equal(warnings, Warnings(logs));
    }

    [Fact]
    public void AMergedEntryIsRebuiltFromItsMergedFields()
    {
        var backlog = new Backlog<string>(2, SdkLog.None);
        backlog.Put(Message("""{"t":"tf","e":"NSE","tk":"22","lp":"1.00","v":"10"}"""));
        backlog.Put(Message("""{"t":"tf","e":"NSE","tk":"22","lp":"2.00"}"""));
        backlog.Put(Message("""{"t":"tf","e":"NSE","tk":"22","v":"30"}"""));

        Assert.True(backlog.TryTake(out BacklogItem<string> first));
        Assert.True(backlog.TryTake(out BacklogItem<string> merged));
        var feed = Assert.IsType<TouchlineFeed>(merged.Message);
        Assert.Equal(2.00m, feed.LastPrice);
        Assert.Equal(30m, feed.Volume);
        Assert.Equal(1.00m, Assert.IsType<TouchlineFeed>(first.Message).LastPrice);
        Assert.Equal(1, backlog.Merged);
    }

    [Theory]
    [InlineData("tf", "lp", true)]
    [InlineData("tf", "bp1", true)]
    [InlineData("tf", "bp2", false)]
    [InlineData("tf", "zz", false)]
    [InlineData("df", "lp", true)]
    [InlineData("df", "bp2", true)]
    [InlineData("df", "zz", false)]
    public void RuleBKnowsWhichFieldsEachFeedTypeCanCarry(string type, string key, bool expected)
    {
        Assert.Equal(expected, Backlog<string>.CanCarry(type, key));
        Assert.Equal(expected, Backlog<string>.CanCarry(type, key)); // the second answer (cached or probed) agrees
    }

    [Fact]
    public void ABarrierIsNeverMergedAcross()
    {
        var backlog = new Backlog<string>(1, SdkLog.None);
        backlog.Put(Message("""{"t":"tf","e":"NSE","tk":"22","lp":"1"}"""));
        backlog.PutBarrier("connected");
        backlog.Put(Message("""{"t":"tf","e":"NSE","tk":"22","lp":"2"}"""));

        IReadOnlyList<BacklogItem<string>> items = backlog.Drain();

        Assert.Equal(3, items.Count);
        Assert.Equal("connected", items[1].Control);
        Assert.Equal(BacklogItemKind.Control, items[1].Kind);
        Assert.Equal(0, backlog.Merged);
    }

    [Fact]
    public void TakeWaitsForAnEntryAndEndsOnceEndedAndEmpty()
    {
        var backlog = new Backlog<string>(10, SdkLog.None);
        BacklogItem<string>? taken = null;
        var taker = new Thread(() => taken = backlog.Take()) { IsBackground = true };
        taker.Start();
        Assert.False(taker.Join(100));

        backlog.Put(Message("""{"t":"om","norenordno":"1"}"""));

        Assert.True(taker.Join(TimeSpan.FromSeconds(10)));
        Assert.IsType<OrderUpdate>(taken!.Value.Message);
        backlog.End();
        Assert.Equal(BacklogItemKind.End, backlog.Take().Kind);
    }

    [Fact]
    public async Task WaitAsyncCompletesWhenAnEntryArrivesOrTheBacklogEnds()
    {
        var backlog = new Backlog<string>(10, SdkLog.None);
        Task waiting = backlog.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(waiting.IsCompleted);

        backlog.Put(Message("""{"t":"om","norenordno":"1"}"""));
        await waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(backlog.TryTake(out _));
        Task again = backlog.WaitAsync(TestContext.Current.CancellationToken);
        backlog.End();
        await again.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    private static int Int(object? value) =>
        int.Parse(((JsonNumber)value!).Text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture);

    private static (StreamMessage, IReadOnlyDictionary<string, object?>) Message(string json)
    {
        var wire = (OrderedMap)JsonReader.Parse(json)!;
        return (StreamMessages.Parse(wire), wire);
    }

    private static IReadOnlyDictionary<string, object?> Wire(BacklogItem<string> item)
    {
        Assert.Equal(BacklogItemKind.Message, item.Kind);
        return item.Wire!;
    }

    private static SortedDictionary<string, string> Canonical(IReadOnlyDictionary<string, object?> wire) =>
        new(wire.ToDictionary(p => p.Key, p => Protocol.Json(p.Value)), StringComparer.Ordinal);

    private static List<string> Warnings(InMemoryLoggerProvider logs) =>
    [
        .. logs.Lines
            .Where(l => l.Level == LogLevel.Warning && l.Category == SdkLog.StreamName)
            .Select(l => l.Message.StartsWith("Stream consumer is falling behind", StringComparison.Ordinal)
                ? "merging_started"
                : l.Message.StartsWith("Stream consumer caught up", StringComparison.Ordinal) ? "caught_up" : l.Message),
    ];
}

/// <summary>Puts a parsed message and its wire object (test sugar).</summary>
internal static class BacklogTestExtensions
{
    public static void Put<T>(this Backlog<T> backlog, (StreamMessage Message, IReadOnlyDictionary<string, object?> Wire) entry)
        where T : class => backlog.Put(entry.Message, entry.Wire);
}
