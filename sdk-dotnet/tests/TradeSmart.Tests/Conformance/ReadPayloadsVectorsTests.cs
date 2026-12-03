using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// <c>read_payloads.json</c> (contract §2.3, §7.3): each read method's endpoint and exact body bytes, or the
/// <see cref="RequestValidationException"/> with its wire keys and nothing sent, in the blocking and the async form,
/// through the in-memory transport. Each vector <c>input.call</c> maps to a call on the client (<see cref="Calls"/>);
/// an argument C# cannot write is skipped through <see cref="Skips"/>.
/// </summary>
public sealed class ReadPayloadsVectorsTests
{
    /// <summary>The vectors' uid.</summary>
    private const string ClientId = "TEST123";

    /// <summary>The reply does not matter for the payload: a "no data" answer (an empty list, or an error).</summary>
    private const string NoData = "{\"stat\":\"Not_Ok\",\"emsg\":\"Error Occurred : 5 \\\"no data\\\"\"}";

    private const string FileName = "read_payloads.json";

    private static readonly VectorFile File = VectorFiles.Load(FileName);

    /// <summary>Each vector call: the blocking and the async form, from the case's arguments.</summary>
    private static readonly Dictionary<string, (Func<TradeSmart, OrderedMap, object?> Sync, Func<TradeSmart, OrderedMap, Task> Async)>
        Calls = new(StringComparer.Ordinal)
        {
            ["profile"] = ((c, _) => c.Profile(), (c, _) => c.ProfileAsync()),
            ["margins"] = ((c, _) => c.Margins(), (c, _) => c.MarginsAsync()),
            ["positions"] = ((c, _) => c.Positions(), (c, _) => c.PositionsAsync()),
            ["holdings"] = ((c, a) => c.Holdings(Holdings(a)), (c, a) => c.HoldingsAsync(Holdings(a))),
            ["orders"] = ((c, _) => c.Orders(), (c, _) => c.OrdersAsync()),
            ["order_history"] = (
                (c, a) => c.OrderHistory(Text(a, "order_id")),
                (c, a) => c.OrderHistoryAsync(Text(a, "order_id"))),
            ["trades"] = ((c, _) => c.Trades(), (c, _) => c.TradesAsync()),
            ["search_instruments"] = (
                (c, a) => c.SearchInstruments(Text(a, "text")),
                (c, a) => c.SearchInstrumentsAsync(Text(a, "text"))),
            ["quote"] = (
                (c, a) => c.Quote(Text(a, "exchange"), Text(a, "token")),
                (c, a) => c.QuoteAsync(Text(a, "exchange"), Text(a, "token"))),
            ["security_info"] = (
                (c, a) => c.SecurityInfo(Text(a, "exchange"), Text(a, "token")),
                (c, a) => c.SecurityInfoAsync(Text(a, "exchange"), Text(a, "token"))),
            ["option_chain"] = (
                (c, a) => c.OptionChain(
                    Text(a, "exchange"), Text(a, "tradingsymbol"), Text(a, "strike_price"), Integer(a, "count")),
                (c, a) => c.OptionChainAsync(
                    Text(a, "exchange"), Text(a, "tradingsymbol"), Text(a, "strike_price"), Integer(a, "count"))),
            ["historical_data"] = (
                (c, a) => c.HistoricalData(Text(a, "exchange"), Text(a, "token"), Series(a)),
                (c, a) => c.HistoricalDataAsync(Text(a, "exchange"), Text(a, "token"), Series(a))),
            ["daily_history"] = (
                (c, a) => c.DailyHistory(
                    Text(a, "exchange"), Text(a, "tradingsymbol"), Time(a["from_date"]), Time(a["to_date"])),
                (c, a) => c.DailyHistoryAsync(
                    Text(a, "exchange"), Text(a, "tradingsymbol"), Time(a["from_date"]), Time(a["to_date"]))),
            ["pending_gtts"] = ((c, _) => c.PendingGtts(), (c, _) => c.PendingGttsAsync()),
            ["triggered_gtts"] = ((c, _) => c.TriggeredGtts(), (c, _) => c.TriggeredGttsAsync()),
            ["gtt_alert_types"] = ((c, _) => c.GttAlertTypes(), (c, _) => c.GttAlertTypesAsync()),
        };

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
        var arguments = (OrderedMap)input["arguments"]!;
        Assert.True(Calls.ContainsKey(call), "a mapping for " + call);
        using var harness = new ClientHarness();
        harness.Transport.Reply(ScriptedReply.Ok(NoData));
        using TradeSmart client = harness.Create(clientId: ClientId);
        Exception? error = useAsync
            ? await Record.ExceptionAsync(() => Calls[call].Async(client, arguments))
            : Record.Exception(() => Calls[call].Sync(client, arguments));
        if (error is InexpressibleArgumentException)
        {
            Skips.Skip(FileName, name);
        }

        Skips.Ran(FileName, name);

        if (expected.TryGetValue("error", out object? errorValue) && errorValue is string errorName)
        {
            Assert.Equal("RequestValidationError", errorName);
            RequestValidationException refused = Assert.IsType<RequestValidationException>(error);
            List<string> fields = [.. refused.Errors.SelectMany(entry => entry.Loc).Select(part => part.ToString()!)];
            fields.Sort(StringComparer.Ordinal);
            Assert.Equal(((IReadOnlyList<object?>)expected["fields"]!).Cast<string>(), fields);
            Assert.Equal(0, harness.Transport.Count);
            return;
        }

        // The canned "no data" reply is an empty list, or an ApiException for an object read; the request is what counts.
        Assert.True(error is null || error.GetType() == typeof(ApiException), error?.ToString());
        Assert.Equal(1, harness.Transport.Count);
        string path = harness.Transport.Requests[0].Uri.AbsolutePath;
        Assert.Equal("/" + (string)expected["endpoint"]!, path[path.LastIndexOf('/')..]);
        Assert.Equal((string)expected["body"]!, Encoding.UTF8.GetString(harness.Transport.Requests[0].Body!));
    }

    /// <summary>A string parameter: any other JSON value (an integer id) has no C# form.</summary>
    private static string Text(OrderedMap arguments, string key) =>
        arguments[key] as string ?? throw new InexpressibleArgumentException(key);

    /// <summary>An int parameter: any other JSON value has no C# form.</summary>
    private static int Integer(OrderedMap arguments, string key) =>
        arguments[key] is JsonNumber number && IsWhole(number)
            ? int.Parse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
            : throw new InexpressibleArgumentException(key);

    private static HoldingsParams? Holdings(OrderedMap arguments) =>
        arguments.TryGetValue("product", out object? product) ? new HoldingsParams { Product = (string)product! } : null;

    private static HistoricalDataParams Series(OrderedMap arguments) => new()
    {
        From = arguments.TryGetValue("from_date", out object? from) ? Time(from) : null,
        To = arguments.TryGetValue("to_date", out object? to) ? Time(to) : null,
        Interval = arguments.TryGetValue("interval", out object? interval) ? ((JsonNumber)interval!).Text : null,
    };

    /// <summary>
    /// A vector time: <c>{"datetime"}</c> (with an offset a <see cref="DateTimeOffset"/>, without one .NET's naive
    /// <see cref="DateTime"/> of kind <see cref="DateTimeKind.Unspecified"/>), <c>{"date"}</c> or integer epoch seconds.
    /// </summary>
    private static TimeInput Time(object? value)
    {
        if (value is OrderedMap map && map.TryGetValue("datetime", out object? text))
        {
            string iso = (string)text!;
            return DateTimeOffset.TryParseExact(
                iso, "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset aware)
                ? (TimeInput)aware
                : (TimeInput)DateTime.ParseExact(iso, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None);
        }

        if (value is OrderedMap day && day.TryGetValue("date", out object? date))
        {
            return DateOnly.ParseExact((string)date!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        // Epoch seconds are a long: a fractional number or text has no TimeInput form.
        return value is JsonNumber number && IsWhole(number)
            ? long.Parse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
            : throw new InexpressibleArgumentException("time");
    }

    private static bool IsWhole(JsonNumber number) =>
        number.Text.AsSpan().TrimStart('-').IndexOfAnyExceptInRange('0', '9') < 0;
}
