using TradeSmartOnline.Sdk.Testing;

namespace TradeSmartOnline.Sdk.LiveDriver.Offline;

/// <summary>
/// TEST ONLY: the live-order driver on the offline broker, for the offline end-to-end check of the driver seam
/// that the live-order harness's own tests run (specifications/live-driver.md). It is the real driver's protocol loop
/// (<see cref="Driver.Serve(TextReader, TextWriter, TradeSmart, DriverProtocol.Hello, DriverLog)"/>, on the process
/// streams as the driver takes them: the handshake, one SDK call per request, the wire tap, masked stderr) with one
/// difference: the client is an <see cref="OfflineBroker"/>'s, on loopback, so nothing here can reach a network. It never
/// reads the order opt-ins and never builds a client from the environment: no login is read and no real credential
/// exists. The handshake reports the account <c>TRADESMART_LIVE_ORDER_ACCOUNT</c> of the given (fake) environment, so
/// the harness's account match passes, the environment <c>TRADESMART_ENV</c> (<c>production</c> when unset), and the
/// harness's nonce, echoed as the protocol asks.
/// </summary>
/// <remarks>
/// Test controls (this program's environment only): <c>OFFLINE_DRIVER_PLACE</c> sets how new orders are booked
/// (<c>open</c>, <c>pending</c>, <c>reject</c>); <c>OFFLINE_DRIVER_DRILL</c> arms one failure for the next call of an
/// endpoint, as <c>Endpoint:drill</c> (<c>PlaceOrder:reject</c>, <c>PlaceOrder:timeoutAfterSend</c>, ...).
/// </remarks>
internal static class Program
{
    private const string PlaceVariable = "OFFLINE_DRIVER_PLACE";
    private const string DrillVariable = "OFFLINE_DRIVER_DRILL";

    private static readonly Dictionary<string, Func<Drill>> KnownDrills = new(StringComparer.Ordinal)
    {
        ["reject"] = () => Drills.Reject("RMS:Margin Exceeds"),
        ["timeoutAfterSend"] = Drills.TimeoutAfterSend,
        ["connectError"] = Drills.ConnectError,
        ["rateLimit"] = () => Drills.RateLimit(),
        ["serverError"] = () => Drills.ServerError(),
        ["badBody"] = Drills.BadBody,
        ["sessionExpired"] = Drills.SessionExpired,
    };

    private static int Main()
    {
        IReadOnlyDictionary<string, string> env = Driver.ProcessVariables();
        return Driver.OnProcessStreams(env, (input, output, log) => Serve(env, input, output, log));
    }

    private static int Serve(IReadOnlyDictionary<string, string> env, TextReader input, TextWriter output, DriverLog log)
    {
        string account = Value(env, "TRADESMART_LIVE_ORDER_ACCOUNT");
        if (account.Length == 0)
        {
            log.Line("refusing to start: TRADESMART_LIVE_ORDER_ACCOUNT is not set (the offline driver's account)");
            return Driver.Refused;
        }

        using var broker = new OfflineBroker(account);
        broker.AddInstrument(new Instrument("NFO", "2003", "NIFTY27NOV27C24000")
        {
            LotSize = 75,
            InstrumentType = "OPTIDX",
            Expiry = new DateOnly(2027, 11, 25),
            Strike = 24000,
            OptionType = "CE",
            Underlying = "NIFTY",
            Extra = new Dictionary<string, object?>(StringComparer.Ordinal) { ["frzqty"] = 1801 },
        });
        broker.AddInstrument(new Instrument("NSE", "3045", "ITC-EQ"));
        string place = Value(env, PlaceVariable);
        if (place.Length > 0)
        {
            broker.DefaultPlace = place;
        }

        string armed = Value(env, DrillVariable);
        if (armed.Length > 0)
        {
            string[] parts = armed.Split(':', 2);
            if (parts.Length != 2 || !KnownDrills.TryGetValue(parts[1], out Func<Drill>? drill))
            {
                log.Line("refusing to start: " + DrillVariable + " is not Endpoint:drill with a known drill");
                return Driver.Refused;
            }

            broker.FailNext(parts[0], drill());
        }

        using TradeSmart client = Driver.Tapped(broker.Client(new ClientConfig { MaxRetries = 0 }));
        string environment = Value(env, "TRADESMART_ENV").ToLowerInvariant();
        var hello = DriverProtocol.Hello.Of(
            environment.Length == 0 ? "production" : environment, client.ClientId, Value(env, Driver.NonceEnv));
        return Driver.Serve(input, output, client, hello, log);
    }

    private static string Value(IReadOnlyDictionary<string, string> env, string name) =>
        env.TryGetValue(name, out string? value) ? value.Trim() : "";
}
