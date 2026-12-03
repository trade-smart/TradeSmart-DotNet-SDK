using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>The generated parsers apply the field types and the model rules of contract §7.1-7.2.</summary>
public sealed class ModelParsingTests
{
    private const string BigId = "26111500000123456789";

    private static readonly string Fixtures =
        Path.Combine(RepoPaths.SdkRoot, "..", "specifications", "test-fixtures");

    /// <summary>The first row of <c>order_book_success.json</c>, with <paramref name="edit"/> applied to its text.</summary>
    private static OrderedMap FirstOrderRow(Func<string, string>? edit = null)
    {
        string text = File.ReadAllText(Path.Combine(Fixtures, "order_book_success.json"));
        text = edit is null ? text : edit(text);
        var rows = (IReadOnlyList<object?>)JsonReader.Parse(text)!;
        return (OrderedMap)rows[0]!;
    }

    private static string FirstOccurrence(string text, string from, string to)
    {
        int at = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(at >= 0, from);
        return string.Concat(text.AsSpan(0, at), to, text.AsSpan(at + from.Length));
    }

    private static OrderedMap Object(string json) => (OrderedMap)JsonReader.Parse(json)!;

    [Fact]
    public void OrderIdKeepsEveryDigitWhenTheWireSendsANumber()
    {
        OrderedMap row = FirstOrderRow(text =>
            FirstOccurrence(text, "\"norenordno\": \"26062000004241\"", "\"norenordno\": " + BigId));

        var order = Order.Parse(row, ParseContext.Default);

        Assert.Equal(BigId, order.OrderId);
        Assert.Equal(BigId, order.Raw["norenordno"]);
    }

    [Fact]
    public void FieldTypesGiveDecimalPricesLongQuantitiesAndOpenEnums()
    {
        var order = Order.Parse(FirstOrderRow(), ParseContext.Default);

        decimal price = Assert.NotNull(order.Price);
        Assert.Equal("1584.00", price.ToString(CultureInfo.InvariantCulture));
        long quantity = Assert.NotNull(order.Quantity);
        Assert.Equal(1L, quantity);
        Assert.Equal(Product.BO, order.Product);
        Assert.Equal(OrderStatus.REJECTED, order.Status);
        Assert.Equal(OrderType.SL, order.OrderType);
        Assert.Equal("C", order.C);
    }

    [Fact]
    public void UnknownKeysGoToExtraAndRawKeepsWireOrderAndJsonNull()
    {
        OrderedMap row = FirstOrderRow(text =>
            FirstOccurrence(text, "\"stat\": \"Ok\",", "\"stat\": \"Ok\", \"zz_new\": \"v\", \"zz_null\": null,"));

        var order = Order.Parse(row, ParseContext.Default);

        Assert.Equal("v", order.Extra["zz_new"]);
        Assert.True(order.Extra.ContainsKey("zz_null"));
        Assert.DoesNotContain("norenordno", order.Extra.Keys);
        Assert.Equal(row.Keys, order.Raw.Keys);
        Assert.True(order.Raw.TryGetValue("zz_null", out object? none));
        Assert.Null(none);
    }

    [Fact]
    public void RawAndExtraAndListsAreReadOnly()
    {
        var order = Order.Parse(FirstOrderRow(), ParseContext.Default);
        var holding = Holding.Parse(
            Object("""{"exch_tsym": [{"exch": "NSE", "tsym": "INFY-EQ", "lp": "1.5"}], "holdqty": "2"}"""),
            ParseContext.Default);

        Assert.False(order.Raw is IDictionary<string, object?>);
        Assert.False(order.Extra is IDictionary<string, object?>);
        Assert.False(holding.Instruments is IList<HoldingInstrument> { IsReadOnly: false });
        Assert.Single(holding.Instruments);
    }

    [Fact]
    public void ARecordBuiltInCodeCopiesItsDictionariesAndLists()
    {
        var raw = new Dictionary<string, object?> { ["a"] = "1" };
        var items = new List<HoldingInstrument> { new() };
        var holding = new Holding { Raw = raw, Instruments = items };
        raw["b"] = "2";
        items.Add(new HoldingInstrument());

        Assert.Single(holding.Raw);
        Assert.Single(holding.Instruments);
        Assert.Empty(new Holding().Instruments);
        Assert.Empty(new Holding().Raw);
    }

    [Fact]
    public void ALenientFieldThatFailsIsNullAndReportedOnceWithoutValues()
    {
        OrderedMap row = FirstOrderRow(text => FirstOccurrence(
            FirstOccurrence(text, "\"prc\": \"1584.00\"", "\"prc\": \"abc\""), "\"qty\": \"1\"", "\"qty\": \"1.5\""));
        var reports = new List<(string Subject, IReadOnlyList<string> Keys)>();
        ParseContext ctx = ParseContext.Default with { OnLenientFields = (s, k) => reports.Add((s, k)) };

        var order = Order.Parse(row, ctx);

        Assert.Null(order.Price);
        Assert.Null(order.Quantity);
        Assert.Equal("abc", order.Raw["prc"]);
        (string subject, IReadOnlyList<string> keys) = Assert.Single(reports);
        Assert.Equal("Order", subject);
        Assert.Equal(["prc", "qty"], keys);
    }

    [Fact]
    public void AProtectedKeyThatFailsFailsTheWholeLenientRecord()
    {
        OrderedMap row = FirstOrderRow(text =>
            FirstOccurrence(text, "\"status\": \"REJECTED\"", "\"status\": true"));

        ModelParseException e = Assert.Throws<ModelParseException>(() => Order.Parse(row, ParseContext.Default));

        Assert.True(e.ProtectedKey);
        Assert.Equal(["status"], e.Fields);
        Assert.Contains("Order", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("True", e.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AStrictRecordFailsOnABadFieldAndNamesTheEndpoint()
    {
        ParseContext ctx = ParseContext.Default with { Endpoint = "SingleOrdHist" };

        ModelParseException e = Assert.Throws<ModelParseException>(() =>
            HoldingInstrument.Parse(Object("""{"exch": "NSE", "lp": "secret-looking-value"}"""), ctx));

        Assert.False(e.ProtectedKey);
        Assert.Equal(["lp"], e.Fields);
        Assert.Contains("SingleOrdHist", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-looking-value", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANestedRecordThatFailsNullsTheLenientOwnersFieldAsAWhole()
    {
        var reports = new List<IReadOnlyList<string>>();
        ParseContext ctx = ParseContext.Default with { OnLenientFields = (_, k) => reports.Add(k) };

        var holding = Holding.Parse(
            Object("""{"exch_tsym": [{"exch": "NSE", "lp": "1.5"}, {"exch": "BSE", "lp": "x"}], "holdqty": "2"}"""),
            ctx);

        Assert.Empty(holding.Instruments);
        Assert.Equal(2L, holding.Holdqty);
        Assert.Equal(["exch_tsym"], Assert.Single(reports));
    }

    [Fact]
    public void ANestedRecordKeepsItsOwnRedactedRaw()
    {
        var holding = Holding.Parse(
            Object("""{"exch_tsym": [{"exch": "NSE", "susertoken": "tok-1", "lp": 1.50}]}"""),
            ParseContext.Default);

        HoldingInstrument instrument = Assert.Single(holding.Instruments);
        Assert.Equal("***", instrument.Raw["susertoken"]);
        Assert.Equal("1.50", instrument.Raw["lp"]);
        Assert.Equal(1.50m, instrument.LastPrice);
    }

    [Fact]
    public void RawRedactsSecretKeysAtAnyDepthInAnyCase()
    {
        OrderedMap row = FirstOrderRow(text => FirstOccurrence(text, "\"stat\": \"Ok\",",
            "\"stat\": \"Ok\", \"SuserToken\": \"tok-1\", \"zz\": {\"checksum\": \"c-1\", \"list\": [{\"access_token\": \"a\"}]},"));

        var order = Order.Parse(row, ParseContext.Default);

        Assert.Equal("***", order.Raw["SuserToken"]);
        var nested = (IReadOnlyDictionary<string, object?>)order.Raw["zz"]!;
        Assert.Equal("***", nested["checksum"]);
        var list = (IReadOnlyList<object?>)nested["list"]!;
        Assert.Equal("***", ((IReadOnlyDictionary<string, object?>)list[0]!)["access_token"]);
        Assert.DoesNotContain("tok-1", order.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ANestedItemThatIsNotAnObjectFailsAStrictOwner()
    {
        ModelParseException e = Assert.Throws<ModelParseException>(() =>
            UserDetails.Parse(Object("""{"prarr": [{"prd": "C"}, "x"]}"""), ParseContext.Default));

        Assert.Equal(["prarr.1"], e.Fields);
    }

    [Fact]
    public void AnAbsentListIsEmptyAndAListOfStringsKeepsNumbersAsText()
    {
        var user = UserDetails.Parse(
            Object("""{"prarr": [{"prd": "I", "exch": ["NSE", 7]}]}"""), ParseContext.Default);

        ProductInfo info = Assert.Single(user.Prarr);
        Assert.Equal(Product.MIS, info.Product);
        Assert.Equal(["NSE", "7"], info.Exch);
        Assert.Empty(UserDetails.Parse(Object("{}"), ParseContext.Default).Prarr);
    }

    [Fact]
    public void AnUnknownEnumValueIsKeptAndABlankOneIsNull()
    {
        var unknown = Order.Parse(Object("""{"norenordno": "1", "prd": "Z", "status": " "}"""), ParseContext.Default);

        Assert.Equal("Z", unknown.Product?.Wire);
        Assert.False(unknown.Product?.IsKnown);
        Assert.Null(unknown.Status);
    }

    [Fact]
    public void StreamMessagesDispatchOnTheTypeKey()
    {
        StreamMessage ack = StreamMessages.Parse(Object("""{"t": "ak", "uid": "U1", "s": "Ok", "zz": 1}"""));
        StreamMessage other = StreamMessages.Parse(Object("""{"t": "zz", "x": 1}"""));
        StreamMessage none = StreamMessages.Parse(Object("""{"x": 1}"""));

        ConnectAck connect = Assert.IsType<ConnectAck>(ack);
        Assert.Equal("ak", connect.T);
        Assert.Equal("Ok", connect.Status);
        Assert.Equal("1", connect.Extra["zz"]);
        UnknownMessage unknown = Assert.IsType<UnknownMessage>(other);
        Assert.Equal("zz", unknown.T);
        Assert.Equal("1", unknown.Extra["x"]);
        Assert.DoesNotContain("t", unknown.Extra.Keys);
        Assert.Equal("", Assert.IsType<UnknownMessage>(none).T);
    }

    [Fact]
    public void AStreamMessageThatFailsItsModelIsUnknownAndReported()
    {
        var failures = new List<ModelParseException>();
        ParseContext ctx = ParseContext.Default with { OnStreamFailure = failures.Add };

        StreamMessage message = StreamMessages.Parse(Object("""{"t": "tf", "tk": "22", "lp": "bad"}"""), ctx);

        UnknownMessage unknown = Assert.IsType<UnknownMessage>(message);
        Assert.Equal("tf", unknown.T);
        Assert.Equal("bad", unknown.Raw["lp"]);
        Assert.Equal(["lp"], Assert.Single(failures).Fields);
    }

    [Fact]
    public void EveryRecordedStreamMessageParsesToItsModel()
    {
        var messages = (OrderedMap)JsonReader.Parse(File.ReadAllText(Path.Combine(Fixtures, "ws_messages.json")))!;
        var failures = new List<ModelParseException>();
        ParseContext ctx = ParseContext.Default with { OnStreamFailure = failures.Add };

        foreach ((string name, object? value) in messages)
        {
            StreamMessage message = StreamMessages.Parse((OrderedMap)value!, ctx);
            Assert.False(message is UnknownMessage, name);
        }

        Assert.Empty(failures);
    }

    [Fact]
    public void AValueEnumPrintsItsExactValue()
    {
        Assert.Equal("long_buildup", Buildup.LONG_BUILDUP.Value());
        Assert.Equal("CONNECTED", StreamState.CONNECTED.Value());
    }

    [Fact]
    public void ANestedModelFieldIsParsedAndAFailingOneIsNulledAsAWhole()
    {
        var reports = new List<IReadOnlyList<string>>();
        ParseContext ctx = ParseContext.Default with { OnLenientFields = (_, k) => reports.Add(k) };

        var gtt = Gtt.Parse(
            Object("""
                {"al_id": "7", "place_order_params": {"trantype": "S", "qty": "65", "prc": "10.5"},
                 "place_order_params_leg2": {"qty": "6.5"}}
                """),
            ctx);

        OcoLegRow first = Assert.IsType<OcoLegRow>(gtt.OcoFirst);
        Assert.Equal(TransactionType.SELL, first.TransactionType);
        Assert.Equal(65L, first.Quantity);
        Assert.Null(gtt.OcoSecond);
        Assert.Equal(["place_order_params_leg2"], Assert.Single(reports));
    }

    [Fact]
    public void AListOfObjectsIsKeptAsReadOnlyMaps()
    {
        var update = PositionUpdate.Parse(
            Object("""{"t": "pm", "child_orders": [{"norenordno": 12345678901234567890, "x": [1]}]}"""),
            ParseContext.Default);

        IReadOnlyDictionary<string, object?> child = Assert.Single(update.ChildOrders);
        Assert.Equal("12345678901234567890", child["norenordno"]);
        Assert.False(child is IDictionary<string, object?>);
        Assert.Equal(["1"], (IReadOnlyList<object?>)child["x"]!);
    }

    [Fact]
    public void AnAliasIsReadWhenTheWireKeyIsAbsentAndIsNotExtra()
    {
        var info = SecurityInfo.Parse(Object("""{"symnam": "INFY"}"""), ParseContext.Default);
        var both = SecurityInfo.Parse(Object("""{"symname": "A", "symnam": "B"}"""), ParseContext.Default);

        Assert.Equal("INFY", info.Symname);
        Assert.Empty(info.Extra);
        Assert.Equal("A", both.Symname);
    }

    [Fact]
    public void AnUnknownDateTimeShapeIsNullAndReportedWithoutItsValue()
    {
        var shapes = new List<string>();
        ParseContext ctx = ParseContext.Default with
        {
            Shapes = new Core.Types.UnknownShapes(),
            OnUnknownShape = shapes.Add,
        };

        var candle = Candle.Parse(Object("""{"time": "2026/11/30 09:15"}"""), ctx);
        var known = Candle.Parse(Object("""{"time": "30-11-2026 09:15:00"}"""), ctx);

        Assert.Null(candle.Time);
        Assert.Equal(["9999/99/99 99:99"], shapes);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 9, 15, 0, new TimeSpan(5, 30, 0)), known.Time);
    }

    [Fact]
    public void ANullTypeKeyFailsItsModelAndANonTextTypeKeyMakesTheMessageUnknown()
    {
        var failures = new List<ModelParseException>();
        ParseContext ctx = ParseContext.Default with { OnStreamFailure = failures.Add };

        // A known type whose own model cannot hold a null t: dispatched by "ak" only when t is text, so feed the
        // model directly.
        ModelParseException e = Assert.Throws<ModelParseException>(() =>
            ConnectAck.Parse(Object("""{"t": null}"""), ctx));

        Assert.Equal(["t"], e.Fields);
        Assert.IsType<UnknownMessage>(StreamMessages.Parse(Object("""{"t": 5}"""), ctx));
        Assert.Empty(failures);
    }

    [Fact]
    public void ANonObjectNestedValueIsNotAnObjectFailure()
    {
        ModelParseException e = Assert.Throws<ModelParseException>(() =>
            OcoLegRow.ParseNested("text", ParseContext.Default));

        Assert.Empty(e.Fields);
        Assert.Contains("expected a JSON object", e.Message, StringComparison.Ordinal);
    }
}
