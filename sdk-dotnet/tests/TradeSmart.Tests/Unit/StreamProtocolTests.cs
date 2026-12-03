using System.Net.WebSockets;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Streaming;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The sans-IO stream protocol (contract §9.1–9.3, §9.5): inbound parsing of every message type of the shared
/// fixture, the outbound frames, the merged snapshots, the reconnect delay, and the <see cref="ScripKey"/> type.
/// </summary>
public sealed class StreamProtocolTests
{
    /// <summary>The record each wire type <c>t</c> parses into.</summary>
    private static readonly Dictionary<string, Type> Records = new(StringComparer.Ordinal)
    {
        ["ak"] = typeof(ConnectAck),
        ["tk"] = typeof(TouchlineAck),
        ["tf"] = typeof(TouchlineFeed),
        ["dk"] = typeof(DepthAck),
        ["df"] = typeof(DepthFeed),
        ["om"] = typeof(OrderUpdate),
        ["pk"] = typeof(PositionAck),
        ["pm"] = typeof(PositionUpdate),
        ["uk"] = typeof(UnsubscribeAck),
        ["udk"] = typeof(UnsubscribeAck),
        ["uok"] = typeof(UnsubscribeAck),
        ["upk"] = typeof(UnsubscribeAck),
        ["hk"] = typeof(HeartbeatAck),
    };

    public static TheoryData<string> FixtureMessages() =>
        [.. ((OrderedMap)JsonReader.Parse(Fixtures.Text("ws_messages.json"))!).Keys];

    [Theory]
    [MemberData(nameof(FixtureMessages))]
    public void EveryFixtureMessageParsesIntoItsRecord(string name)
    {
        var fixture = (OrderedMap)((OrderedMap)JsonReader.Parse(Fixtures.Text("ws_messages.json"))!)[name]!;
        using var logs = new InMemoryLoggerProvider();

        Inbound inbound = Protocol.Parse(Protocol.Json(fixture), Log(logs));

        string type = (string)fixture["t"]!;
        Assert.IsType(Records[type], inbound.Message);
        Assert.Equal(type, inbound.Message.T);
        Assert.NotNull(inbound.Wire);
        Assert.Equal(fixture.Keys, inbound.Wire!.Keys);
        Assert.Empty(logs.Lines);
    }

    [Fact]
    public void EveryMessageTypeOfTheContractHasAFixture()
    {
        var fixture = (OrderedMap)JsonReader.Parse(Fixtures.Text("ws_messages.json"))!;

        Assert.Subset(fixture.Keys.ToHashSet(StringComparer.Ordinal), Records.Keys.ToHashSet(StringComparer.Ordinal));
    }

    [Fact]
    public void TheParsedFieldsKeepTheirExactText()
    {
        Inbound inbound = Protocol.Parse(
            """{"t":"tf","e":"NSE","tk":"22","lp":"1156.50","v":"819900"}""", SdkLog.None);

        TouchlineFeed feed = Assert.IsType<TouchlineFeed>(inbound.Message);
        Assert.Equal("NSE", feed.Exchange);
        Assert.Equal("22", feed.Token);
        Assert.Equal(1156.50m, feed.LastPrice);
        Assert.Equal("1156.50", inbound.Wire!["lp"]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"t\":")]
    [InlineData("[1,2]")]
    [InlineData("\"tf\"")]
    [InlineData("")]
    public void TextThatIsNotAJsonObjectIsAnUnknownMessageHoldingTheText(string text)
    {
        Inbound inbound = Protocol.Parse(text, SdkLog.None);

        UnknownMessage unknown = Assert.IsType<UnknownMessage>(inbound.Message);
        Assert.Equal("", unknown.T);
        Assert.Equal(text, unknown.Raw["text"]);
        Assert.Null(inbound.Wire);
    }

    [Fact]
    public void AnUnknownTypeIsAnUnknownMessageWithItsWire()
    {
        Inbound inbound = Protocol.Parse("""{"t":"zz","e":"NSE","tk":"22"}""", SdkLog.None);

        UnknownMessage unknown = Assert.IsType<UnknownMessage>(inbound.Message);
        Assert.Equal("zz", unknown.T);
        Assert.Equal("22", unknown.Extra["tk"]);
        Assert.NotNull(inbound.Wire);
    }

    [Fact]
    public void AModelFailureIsAnUnknownMessageAndOneWarningNamesTheFieldsOnly()
    {
        using var logs = new InMemoryLoggerProvider();

        Inbound inbound = Protocol.Parse("""{"t":"tf","e":"NSE","tk":"22","lp":"bad-price-777"}""", Log(logs));

        UnknownMessage unknown = Assert.IsType<UnknownMessage>(inbound.Message);
        Assert.Equal("tf", unknown.T);
        Assert.Equal("bad-price-777", unknown.Raw["lp"]);
        LogLine line = Assert.Single(logs.Lines);
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.Equal(SdkLog.StreamName, line.Category);
        Assert.Contains("\"tf\"", line.Message, StringComparison.Ordinal);
        Assert.Contains("lp", line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bad-price-777", line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASecretInAFrameIsMaskedInRaw()
    {
        Inbound inbound = Protocol.Parse("""{"t":"zz","accesstoken":"synthetic-secret-1"}""", SdkLog.None);

        Assert.Equal("***", inbound.Message.Raw["accesstoken"]);
    }

    [Fact]
    public void TheOutboundFramesAreTheContracts()
    {
        string[] keys = ["NSE|22", "NFO|43650"];

        Assert.Equal(
            """{"t":"a","uid":"TEST123","actid":"TEST123","source":"API","accesstoken":"synthetic-token"}""",
            Protocol.Connect("TEST123", "synthetic-token"));
        Assert.Equal("""{"t":"t","k":"NSE|22#NFO|43650"}""", Protocol.Touchline(keys));
        Assert.Equal("""{"t":"u","k":"NSE|22#NFO|43650"}""", Protocol.UnsubscribeTouchline(keys));
        Assert.Equal("""{"t":"d","k":"NSE|22#NFO|43650"}""", Protocol.Depth(keys));
        Assert.Equal("""{"t":"ud","k":"NSE|22#NFO|43650"}""", Protocol.UnsubscribeDepth(keys));
        Assert.Equal("""{"t":"o","actid":"TEST123"}""", Protocol.Orders("TEST123"));
        Assert.Equal("""{"t":"uo"}""", Protocol.UnsubscribeOrders());
        Assert.Equal("""{"t":"p","uid":"TEST123"}""", Protocol.Positions("TEST123"));
        Assert.Equal("""{"t":"up"}""", Protocol.UnsubscribePositions());
        Assert.Equal("""{"t":"h"}""", Protocol.Heartbeat());
    }

    [Fact]
    public void FrameTextIsEscapedAsJson()
    {
        Assert.Equal(
            "{\"t\":\"a\",\"uid\":\"a\\\"b\\\\c\\u0001\",\"actid\":\"a\\\"b\\\\c\\u0001\",\"source\":\"API\",\"accesstoken\":\"x\"}",
            Protocol.Connect("a\"b\\c\u0001", "x"));
    }

    [Fact]
    public void TheCloseTimeoutIsTwoSeconds() => Assert.Equal(TimeSpan.FromSeconds(2), Protocol.CloseTimeout);

    // --- snapshots (§9.3)

    [Fact]
    public void SnapshotsMergeTheChangedFieldsOfEachInstrument()
    {
        var store = new SnapshotStore();

        store.Update(Wire("""{"t":"tk","e":"NSE","tk":"22","lp":"1156.00","v":"819881","bp1":"1156.00"}"""));
        store.Update(Wire("""{"t":"tf","e":"NSE","tk":"22","lp":"1156.50","v":"819900"}"""));
        store.Update(Wire("""{"t":"df","e":"NSE","tk":"22","sp1":"1156.55","bq1":4}"""));
        store.Update(Wire("""{"t":"tf","e":"NSE","tk":"23","lp":"10.00"}"""));

        IReadOnlyDictionary<string, string> merged = store.Get("NSE|22")!;
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["e"] = "NSE",
                ["tk"] = "22",
                ["lp"] = "1156.50",
                ["v"] = "819900",
                ["bp1"] = "1156.00",
                ["sp1"] = "1156.55",
                ["bq1"] = "4",
            },
            merged);
        Assert.Equal("10.00", store.Get("NSE|23")!["lp"]);
        Assert.Null(store.Get("NSE|24"));
    }

    [Fact]
    public void ASnapshotIsACopyThatLaterUpdatesDoNotChange()
    {
        var store = new SnapshotStore();
        store.Update(Wire("""{"t":"tk","e":"NSE","tk":"22","lp":"1.00"}"""));
        IReadOnlyDictionary<string, string> before = store.Get("NSE|22")!;

        store.Update(Wire("""{"t":"tf","e":"NSE","tk":"22","lp":"2.00"}"""));

        Assert.Equal("1.00", before["lp"]);
        Assert.Equal("2.00", store.Get("NSE|22")!["lp"]);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)before)["lp"] = "3.00");
    }

    [Fact]
    public void SnapshotValuesAreExactWireTextAndSecretsAreMasked()
    {
        var store = new SnapshotStore();

        store.Update(Wire("""{"t":"tk","e":"NSE","tk":"22","n":1.50,"b":true,"z":null,"o":{"x":[1,"y"]},"code":"c1"}"""));

        IReadOnlyDictionary<string, string> merged = store.Get("NSE|22")!;
        Assert.Equal("1.50", merged["n"]);
        Assert.Equal("true", merged["b"]);
        Assert.Equal("null", merged["z"]);
        Assert.Equal("""{"x":[1,"y"]}""", merged["o"]);
        Assert.Equal("***", merged["code"]);
    }

    [Fact]
    public void AMessageWithoutAnInstrumentKeepsNoSnapshot()
    {
        var store = new SnapshotStore();

        store.Update(Wire("""{"t":"tf","tk":"22","lp":"1.00"}"""));
        store.Update(Wire("""{"t":"tf","e":"","tk":"22","lp":"1.00"}"""));

        Assert.Null(store.Get("|22"));
        Assert.Null(SnapshotStore.KeyOf(Wire("""{"e":"NSE"}""")));
        Assert.Equal("NSE|22", SnapshotStore.KeyOf(Wire("""{"e":"NSE","tk":22}""")));
    }

    [Fact]
    public async Task TheEnginesSnapshotTakesExactlyOneNormalisedKey()
    {
        await using var engine = new StreamEngine(
            StreamCredentials.Of("TEST123", "synthetic-token"), new ClientConfig(), _ => { });

        Assert.Null(engine.Snapshot("nse|22"));
        Assert.Null(engine.Snapshot(new ScripKey("NSE", "22")));
        Assert.Throws<RequestValidationException>(() => engine.Snapshot("NSE22"));
        Assert.Throws<RequestValidationException>(() => engine.Snapshot("XYZ|22"));
        Assert.Throws<RequestValidationException>(() => engine.Snapshot((string)null!));
        Assert.Throws<RequestValidationException>(() => engine.Snapshot(default(ScripKey)));
    }

    // --- reconnect delay (§9.5)

    [Theory]
    [InlineData(0, 0.0, 0.5)]
    [InlineData(0, 1.0, 1.0)]
    [InlineData(1, 0.0, 1.0)]
    [InlineData(2, 0.5, 3.0)]
    [InlineData(5, 1.0, 32.0)]
    [InlineData(6, 1.0, 60.0)]
    [InlineData(6, 0.0, 30.0)]
    [InlineData(100_000, 1.0, 60.0)]
    public void TheReconnectDelayIsTheCappedExponentialWithJitter(int attempt, double u, double seconds) =>
        Assert.Equal(seconds, ReconnectPolicy.DelaySeconds(attempt, 1.0, 60.0, u), 12);

    [Fact]
    public void TheReconnectBudgetCountsAttemptsAndResets()
    {
        var policy = new ReconnectPolicy(2, 1.0, 60.0, () => 0.0);

        Assert.True(policy.HasAttemptsLeft);
        Assert.Equal(TimeSpan.FromSeconds(0.5), policy.NextDelay());
        Assert.Equal(1, policy.RecordAttempt());
        Assert.Equal(TimeSpan.FromSeconds(1), policy.NextDelay());
        Assert.Equal(2, policy.RecordAttempt());
        Assert.False(policy.HasAttemptsLeft);
        policy.Reset();
        Assert.True(policy.HasAttemptsLeft);
        Assert.Equal(0, policy.Attempts);
        Assert.True(new ReconnectPolicy(null, 1.0, 60.0, () => 0.5).HasAttemptsLeft);
        Assert.False(new ReconnectPolicy(0, 1.0, 60.0, () => 0.5).HasAttemptsLeft);
    }

    [Fact]
    public void AHugeDelayIsCutToWhatATimerHolds()
    {
        var policy = new ReconnectPolicy(null, 1e300, 1e300, () => 1.0);

        TimeSpan delay = policy.NextDelay();

        Assert.True(delay > TimeSpan.FromDays(40));
        Assert.True(delay <= TimeSpan.FromMilliseconds(uint.MaxValue - 1.0));
    }

    // --- ScripKey

    [Fact]
    public void AScripKeyNormalisesItsExchangeAndPrintsTheWireKey()
    {
        var key = new ScripKey(" nse ", "22");

        Assert.Equal("NSE", key.Exchange);
        Assert.Equal("22", key.Token);
        Assert.Equal("NSE|22", key.ToString());
        Assert.Equal(key, ScripKey.Parse("nse|22"));
        Assert.Equal(new ScripKey("MCX", "1"), ScripKey.Parse("MCX|1"));
    }

    [Theory]
    [InlineData("XYZ", "22")]
    [InlineData("NSE", "")]
    [InlineData("NSE", "2 2")]
    [InlineData("NSE", "2#2")]
    [InlineData("NSE", "2|2")]
    public void AnInvalidScripKeyIsRefusedWithoutShowingTheValue(string exchange, string token)
    {
        RequestValidationException e = Assert.Throws<RequestValidationException>(() => new ScripKey(exchange, token));

        Assert.StartsWith("Invalid request parameters: instruments.0 (", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("XYZ", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("NSE22")]
    [InlineData("XYZ|22")]
    [InlineData("NSE|")]
    public void AnInvalidKeyTextIsRefused(string text) =>
        Assert.Throws<RequestValidationException>(() => ScripKey.Parse(text));

    [Fact]
    public void ATokenWithALoneSurrogateIsRefusedAndASupplementaryCharacterIsNot()
    {
        // Built in code: theory data would replace a lone surrogate before the test sees it.
        string lone = "2" + (char)0xD800;
        string pair = "2" + char.ConvertFromUtf32(0x1F600);

        Assert.Throws<RequestValidationException>(() => new ScripKey("NSE", lone));
        Assert.Throws<RequestValidationException>(() => new ScripKey("NSE", (char)0xDC00 + "2"));
        Assert.Equal("NSE|" + pair, new ScripKey("NSE", pair).ToString());
    }

    [Fact]
    public void ANullScripKeyPartIsRefused()
    {
        Assert.Throws<RequestValidationException>(() => new ScripKey(null!, "22"));
        Assert.Throws<RequestValidationException>(() => new ScripKey("NSE", null!));
        Assert.Throws<RequestValidationException>(() => ScripKey.Parse(null!));
    }

    [Theory]
    [InlineData(22)]
    [InlineData(null)]
    [InlineData(true)]
    public void AnArgumentThatIsNotInstrumentsIsTheContractsError(object? argument)
    {
        RequestValidationException e = Assert.Throws<RequestValidationException>(() => ScripKeys.Parse(argument));

        Assert.Equal(
            "Invalid request parameters: instruments.0 (expected 'EXCH|TOKEN', (exchange, token) or a list of them)",
            e.Message);
    }

    [Fact]
    public void TheInstrumentsArgumentTakesScripKeysAndSequences()
    {
        Assert.Equal(["NSE|22"], ScripKeys.Parse(new ScripKey("NSE", "22")).Select(k => k.ToString()));
        Assert.Equal(
            ["NSE|22", "BSE|1"],
            ScripKeys.Parse(new object[] { "NSE|22", new ScripKey("BSE", "1"), "nse|22" }).Select(k => k.ToString()));
        Assert.Equal(["NSE|22"], ScripKeys.Parse(new List<string> { "NSE|22" }).Select(k => k.ToString()));
        RequestValidationException e =
            Assert.Throws<RequestValidationException>(() => ScripKeys.Parse(new object?[] { "NSE|22", 5 }));
        Assert.Equal(
            "Invalid request parameters: instruments.1 (expected 'EXCH|TOKEN' or (exchange, token))", e.Message);
        Assert.Throws<RequestValidationException>(() => ScripKeys.Parse(new object?[] { default(ScripKey) }));
    }

    [Fact]
    public void TheSocketSendsNoProtocolPingsAndTheSdkUserAgent()
    {
        using ClientWebSocket socket = Connection.CreateSocket("tradesmart-dotnet/2.2.0");

        Assert.Equal(TimeSpan.Zero, socket.Options.KeepAliveInterval);
    }

    private static SdkLog Log(InMemoryLoggerProvider logs) => new(logs.CreateFactory());

    private static OrderedMap Wire(string json) => (OrderedMap)JsonReader.Parse(json)!;
}
