using System.Collections;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.LiveDriver;

/// <summary>
/// The .NET live-order driver (specifications/live-driver.md, protocol 2): a child process the live-order harness (the
/// UAT live-order matrix) starts to make its state-changing calls with this SDK's blocking methods. JSON lines in on
/// stdin, JSON lines out on stdout (nothing else is ever written there), masked logs on stderr.
/// </summary>
/// <remarks>
/// <para>
/// What this program never does: hold or re-implement a gate (the harness decides whether an order may be sent), send a
/// call the harness did not ask for, send two calls for one request, try a call again, batch, or look an order up after
/// an ambiguous reply. One request is exactly one SDK call. It refuses to start, exit status 2, before any client
/// exists unless the harness's per-run nonce (<see cref="NonceEnv"/>) and both order opt-ins are set. An unclear
/// outcome of a state-changing call is <c>OrderStatusUnknownError</c>, never a guess.
/// </para>
/// <para>
/// The protocol stream is the real stdout, taken first; the console's output and error writers are
/// then both a masking writer on the real stderr, so no library or logger can write on the protocol channel.
/// </para>
/// <para>
/// The client is built by <c>TradeSmart.FromEnv()</c> (the same resolution of the <c>TRADESMART_*</c> variables and the
/// saved login, for the environment the harness selected) on the SDK's own transport, wrapped in a
/// <see cref="WireTap"/> that records each response body: the protocol needs the wire body of every write, which the
/// SDK's return value does not carry.
/// </para>
/// </remarks>
internal static class Driver
{
    /// <summary>The harness's per-run nonce.</summary>
    public const string NonceEnv = "TRADESMART_LIVE_DRIVER_RUN";

    /// <summary>
    /// The run's per-minute order limit, set by the harness only when the owner's mock-only rate switch is on
    /// (live-driver.md, "Order rate"): a plain integer from 10 to 600, else the driver refuses to start. The harness's
    /// own switch variable is never read here.
    /// </summary>
    public const string OrderRateEnv = "TRADESMART_LIVE_DRIVER_ORDER_RATE";

    /// <summary>Exit status: stdin ended.</summary>
    public const int Ok = 0;

    /// <summary>Exit status: a protocol violation (no reply was written for it).</summary>
    public const int Violation = 1;

    /// <summary>Exit status: refused to start (nothing was written to stdout).</summary>
    public const int Refused = 2;

    /// <summary>The longest request line read (a longer one is a violation).</summary>
    public const int MaxLine = 1_000_000;

    private const string Production = "production";
    private const int MinOrderRate = 10;
    private const int MaxOrderRate = 600;
    private const string OrderRateRange = "from 10 to 600";

    private static readonly string[] UrlVariables =
        ["TRADESMART_ENV_BASE_URL", "TRADESMART_ENV_WS_URL", "TRADESMART_ENV_AUTHORIZE_URL"];

    private static readonly Regex EnvName = new(@"\A[a-z0-9-]+\z", RegexOptions.CultureInvariant);

    // ASCII digits only, no sign, no leading zero, nothing around it (not even a newline).
    private static readonly Regex OrderRate = new(@"\A[1-9][0-9]{0,2}\z", RegexOptions.CultureInvariant);

    private static readonly Regex Integer = new(@"\A-?(?:0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant);

    /// <summary>The wire tap of each client the driver serves (built by <see cref="Tapped"/> or the real builder).</summary>
    private static readonly ConditionalWeakTable<TradeSmart, WireTap> Taps = new();

    /// <summary>Builds the driver's client once the start-up checks have passed; may throw (the driver then exits 2).</summary>
    internal delegate Built Builder(IReadOnlyDictionary<string, string> env, DriverLog log);

    /// <summary>A built client.</summary>
    /// <param name="Client">The SDK client (built on a wire tap).</param>
    /// <param name="Environment">The environment it was built for (<c>uat</c>, <c>production</c>).</param>
    /// <param name="Secrets">Secret values to mask in every log and error text (the token, the keys).</param>
    /// <param name="Close">Closes the client and anything it owns.</param>
    internal sealed record Built(TradeSmart Client, string Environment, IReadOnlyList<string> Secrets, Action Close);

    /// <summary>A start-up refusal with a message that names no secret.</summary>
    internal sealed class Refusal(string message) : Exception(message);

    // ------------------------------------------------------------------ the program

    /// <summary>This process's environment variables (names compared as the operating system does).</summary>
    public static IReadOnlyDictionary<string, string> ProcessVariables()
    {
        var variables = new Dictionary<string, string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                variables[name] = value;
            }
        }

        return variables;
    }

    /// <summary>The whole program on the process streams: <see cref="OnProcessStreams"/>, then <see cref="Run"/>.</summary>
    public static int Launch(IReadOnlyDictionary<string, string> env, Builder builder)
    {
        return OnProcessStreams(env, (input, output, log) => Run(env, input, output, log, builder));
    }

    /// <summary>
    /// Runs <paramref name="body"/> on the process streams: takes the protocol stream (the real stdout) first, points
    /// the console's output and error writers at a masking writer on the real stderr, reads stdin as
    /// strict UTF-8 (an invalid byte is a protocol violation). Reads no variable but for the masker's secrets.
    /// </summary>
    public static int OnProcessStreams(IReadOnlyDictionary<string, string> env, Func<TextReader, TextWriter, DriverLog, int> body)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(body);
        var protocol = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = false, NewLine = "\n" };
        var realErr = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var masker = new Masker(Masker.EnvSecrets(env));
        var masked = new MaskingWriter(realErr, masker);
        Console.SetOut(masked);
        Console.SetError(masked);
        var input = new StreamReader(
            Console.OpenStandardInput(), new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: false);
        var log = new DriverLog(masked, masker);
        try
        {
            return body(input, protocol, log);
        }
        catch (Exception error)
        {
            // An exception on the driver's thread never gets the runtime's own crash report (unmasked, on the real
            // stderr): one masked line, a violation. (Another thread's crash is not caught here; the driver's own code
            // starts no thread, and the harness masks the driver's stderr as well.)
            log.Line("driver: stopped by an unexpected " + error.GetType().FullName + ": " + error.Message);
            return Violation;
        }
        finally
        {
            try
            {
                protocol.Flush();
            }
            catch (IOException)
            {
                // stdout is gone: the harness has stopped reading
            }

            masked.Dispose();
        }
    }

    /// <summary>
    /// Refuses (exit 2) before any client exists unless the nonce and both opt-ins are set; else builds the client
    /// once, serves the protocol and closes the client.
    /// </summary>
    public static int Run(
        IReadOnlyDictionary<string, string> env, TextReader input, TextWriter output, DriverLog log, Builder builder)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(builder);
        foreach (string secret in Masker.EnvSecrets(env))
        {
            log.Masker.Add(secret);
        }

        log.Masker.Add(Value(env, NonceEnv));
        string? refusal = StartRefusal(env);
        if (refusal is not null)
        {
            log.Line(refusal);
            return Refused;
        }

        Built built;
        try
        {
            built = builder(env, log);
        }
        catch (Exception error)
        {
            log.Line("could not build the client: " + error.GetType().Name + ": " + error.Message);
            return Refused;
        }

        foreach (string secret in built.Secrets)
        {
            log.Masker.Add(secret);
        }

        try
        {
            var hello = DriverProtocol.Hello.Of(built.Environment, built.Client.ClientId, env[NonceEnv]);
            return Serve(input, output, built.Client, hello, log);
        }
        finally
        {
            try
            {
                built.Close();
            }
            catch (Exception error)
            {
                log.Line("driver: closing the client failed: " + error.GetType().Name);
            }
        }
    }

    /// <summary>Why the driver must not start (live-driver.md, "Start-up refusal"), or <see langword="null"/>.</summary>
    public static string? StartRefusal(IReadOnlyDictionary<string, string> env)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (!env.TryGetValue(NonceEnv, out string? nonce) || string.IsNullOrWhiteSpace(nonce))
        {
            return "refusing to start: " + NonceEnv
                + " is not set (the live-order harness gives each run a nonce; a driver started by hand has none)";
        }

        foreach (string name in new[] { "TRADESMART_LIVE_TESTS", "TRADESMART_LIVE_ORDER_TESTS" })
        {
            if (!env.TryGetValue(name, out string? value) || value != "1")
            {
                return "refusing to start: " + name + " must be 1 (both order opt-ins)";
            }
        }

        if (env.TryGetValue(OrderRateEnv, out string? rate) && ParseOrderRate(rate) is null)
        {
            return "refusing to start: " + OrderRateEnv + " must be a plain integer " + OrderRateRange
                + " (the harness sets it only with the mock-only rate switch on)";
        }

        return null;
    }

    /// <summary>The harness's per-minute order limit: a plain integer 10 to 600, else <see langword="null"/>.</summary>
    private static int? ParseOrderRate(string text) =>
        OrderRate.IsMatch(text)
        && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int rate)
        && rate is >= MinOrderRate and <= MaxOrderRate
            ? rate
            : null;

    // ------------------------------------------------------------------ the protocol loop

    /// <summary>
    /// <see cref="Serve(TextReader, TextWriter, TradeSmart, DriverProtocol.Hello, DriverLog)"/> logging to
    /// <see cref="Console.Error"/> (the masking writer, in the program).
    /// </summary>
    public static int Serve(TextReader input, TextWriter output, TradeSmart client, DriverProtocol.Hello hello) =>
        Serve(input, output, client, hello, new DriverLog(Console.Error, new Masker([])));

    /// <summary>
    /// Serves the protocol: writes the handshake, then answers one request at a time, each before the next is read,
    /// with exactly one SDK call. Returns 0 when <paramref name="input"/> ends, 1 on a protocol violation (a line that
    /// is not a JSON object, a request without an integer <c>id</c> or a method, <c>args</c> that is not an object, an
    /// unknown method, a last line without its newline, input that is not UTF-8, a line over 1,000,000 characters):
    /// that line gets no reply and no call.
    /// </summary>
    /// <param name="input">The request lines.</param>
    /// <param name="output">The protocol stream.</param>
    /// <param name="client">A client built by <see cref="Tapped"/> or <see cref="BuildFromEnvironment"/>.</param>
    /// <param name="hello">The handshake.</param>
    /// <param name="log">Where the masked logs go.</param>
    /// <exception cref="ArgumentException"><paramref name="client"/> has no wire tap.</exception>
    public static int Serve(TextReader input, TextWriter output, TradeSmart client, DriverProtocol.Hello hello, DriverLog log)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(hello);
        ArgumentNullException.ThrowIfNull(log);
        if (!Taps.TryGetValue(client, out WireTap? tap))
        {
            throw new ArgumentException("the client has no wire tap: build it with Driver.Tapped", nameof(client));
        }

        log.Masker.Add(hello.Run);
        log.Masker.Add(hello.ClientId);
        if (!Send(output, hello.Line()))
        {
            log.Line("driver: the protocol stream is closed");
            return Violation;
        }

        while (true)
        {
            Line? line;
            try
            {
                line = ReadLine(input);
            }
            catch (ProtocolViolation violation)
            {
                return Violated(log, violation.Message);
            }
            catch (DecoderFallbackException error)
            {
                return Violated(log, "input that is not UTF-8 text (" + error.GetType().Name + ")");
            }
            catch (IOException error)
            {
                return Violated(log, "stdin could not be read (" + error.GetType().Name + ")");
            }

            if (line is null)
            {
                return Ok;
            }

            if (!line.Terminated)
            {
                return Violated(log, "the last line has no newline");
            }

            Request request;
            try
            {
                request = Request.Parse(line.Text);
            }
            catch (ProtocolViolation violation)
            {
                return Violated(log, violation.Message);
            }

            string reply;
            try
            {
                reply = DriverProtocol.Json(Answer(request, client, tap, log));
            }
            catch (Exception error)
            {
                // The type only (masked): the reply bytes stay the fixed fallback, never a success.
                log.Line("driver: " + request.Method + ": the reply could not be written: " + error.GetType().Name);
                reply = DriverProtocol.FallbackReply(request.Id, request.Write);
            }

            if (!Send(output, reply))
            {
                log.Line("driver: the protocol stream is closed");
                return Violation;
            }
        }
    }

    private static int Violated(DriverLog log, string reason)
    {
        log.Line("driver: protocol violation: " + reason);
        return Violation;
    }

    private static bool Send(TextWriter output, string line)
    {
        try
        {
            output.Write(line + "\n");
            output.Flush();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>One line: its text and whether its newline came (the last line may lack it).</summary>
    private sealed record Line(string Text, bool Terminated);

    /// <summary>A protocol violation; its message is the reason (it quotes at most an unknown method name, cut to 40 characters).</summary>
    private sealed class ProtocolViolation(string message) : Exception(message);

    private static Line? ReadLine(TextReader input)
    {
        var text = new StringBuilder();
        while (true)
        {
            int c = input.Read();
            if (c < 0)
            {
                return text.Length == 0 ? null : new Line(text.ToString(), false);
            }

            if (c == '\n')
            {
                return new Line(text.ToString(), true);
            }

            if (text.Length >= MaxLine)
            {
                throw new ProtocolViolation("a line longer than " + MaxLine.ToString(CultureInfo.InvariantCulture) + " characters");
            }

            text.Append((char)c);
        }
    }

    /// <summary>A request: its id, method, arguments and whether it is a state-changing call.</summary>
    private sealed record Request(long Id, string Method, IReadOnlyDictionary<string, object?> Args, bool Write)
    {
        public static Request Parse(string line)
        {
            object? message;
            try
            {
                message = DriverProtocol.Parse(line);
            }
            catch (JsonParseException)
            {
                throw new ProtocolViolation("a line that is not JSON");
            }

            if (message is not IReadOnlyDictionary<string, object?> map)
            {
                throw new ProtocolViolation("a line that is not a JSON object");
            }

            if (!map.TryGetValue("id", out object? idValue)
                || idValue is not JsonNumber number
                || !Integer.IsMatch(number.Text))
            {
                throw new ProtocolViolation("a request without an integer id");
            }

            if (!long.TryParse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long id))
            {
                throw new ProtocolViolation("a request whose id is not a 64-bit integer");
            }

            if (!map.TryGetValue("method", out object? methodValue) || methodValue is not string method || method.Length == 0)
            {
                throw new ProtocolViolation("a request without a method");
            }

            map.TryGetValue("args", out object? argsValue);
            if (argsValue is not null and not IReadOnlyDictionary<string, object?>)
            {
                throw new ProtocolViolation("args is not an object");
            }

            if (!Table.Calls.TryGetValue(method, out Call? call))
            {
                throw new ProtocolViolation("unknown method " + (method.Length > 40 ? method[..40] + "..." : method));
            }

            var values = argsValue as IReadOnlyDictionary<string, object?> ?? new OrderedMap();
            bool write = call.Kind != Kind.Read
                || (method == "request" && values.TryGetValue("state_changing", out object? flag) && flag is true);
            return new Request(id, method, values, write);
        }
    }

    /// <summary>The reply to one request: exactly one SDK call, its result or its error.</summary>
    private static OrderedMap Answer(Request request, TradeSmart client, WireTap tap, DriverLog log)
    {
        Call call = Table.Calls[request.Method];
        tap.Reset();
        int handedOver = tap.HandedOver;
        int writes = tap.Writes;
        var reply = new OrderedMap();
        reply.Set("id", request.Id);
        try
        {
            object? value = call.Body(client, new Args(request.Args));
            switch (call.Kind)
            {
                case Kind.Write:
                    // A success is reported only with the wire body of its one request (the harness acts on the body,
                    // never on the result).
                    IReadOnlyList<WireTap.Entry> seen = tap.Entries();
                    if (value is not string id
                        || seen.Count != 1
                        || seen[0].Endpoint != call.Endpoint
                        || tap.Writes - writes != 1)
                    {
                        throw new Unreplyable("the SDK answered " + request.Method + " but its wire body was not seen exactly once");
                    }

                    object? raw = DriverProtocol.WireBody(seen[0].Body);
                    reply.Set("result", id);
                    reply.Set("raw", raw);
                    reply.Set("http_status", (long)seen[0].Status);
                    break;
                case Kind.Sliced:
                    reply.Set("result", Sliced((SlicedOrderResult)value!, tap, log.Masker));
                    break;
                default:
                    reply.Set("result", DriverProtocol.Result(value));
                    break;
            }

            return reply;
        }
        catch (Exception error)
        {
            if (DriverProtocol.ContractErrorName(error) is null && error is not ArgumentError)
            {
                log.Line("driver: " + request.Method + ": unexpected " + error.GetType().FullName + ": " + error.Message);
            }

            var context = new DriverProtocol.ErrorContext(
                request.Method,
                request.Write,
                tap.HandedOver != handedOver,
                tap.Writes != writes,
                log.Masker,
                partial => Sliced(partial, tap, log.Masker));
            var failed = new OrderedMap();
            failed.Set("id", request.Id);
            failed.Set("error", DriverProtocol.Error(error, context));
            return failed;
        }
    }

    /// <summary>A sliced result with the wire body of every placed slice (in order, one per order id).</summary>
    private static OrderedMap Sliced(SlicedOrderResult result, WireTap tap, Masker masker)
    {
        WireTap.Entry[] placed = [.. tap.Entries().Where(entry => entry.Endpoint == "PlaceOrder")];
        IReadOnlyList<string> ids = result.OrderIds;
        if (placed.Length < ids.Count)
        {
            throw new Unreplyable("fewer wire bodies than placed slices");
        }

        var slices = new List<object?>();
        for (int i = 0; i < ids.Count; i++)
        {
            var slice = new OrderedMap();
            slice.Set("order_id", ids[i]);
            slice.Set("raw", DriverProtocol.WireBody(placed[i].Body));
            slice.Set("http_status", (long)placed[i].Status);
            slices.Add(slice);
        }

        var output = new OrderedMap();
        output.Set("requested_quantity", result.RequestedQuantity);
        output.Set("slice_quantities", result.SliceQuantities.Select(quantity => (object?)quantity).ToList());
        output.Set("order_ids", ids.Select(id => (object?)id).ToList());
        output.Set("placed_quantity", result.PlacedQuantity);
        output.Set("unsent_quantity", result.UnsentQuantity);
        output.Set("complete", result.Complete);
        // The failing slice's own error, as the SDK classified it (one slice: never a partial result).
        output.Set(
            "error",
            result.Error is null
                ? null
                : DriverProtocol.Error(
                    result.Error,
                    new DriverProtocol.ErrorContext(
                        "place_order", true, true, false, masker, _ => throw new Unreplyable("a slice has no partial result"))));
        output.Set("slices", slices);
        return output;
    }

    // ------------------------------------------------------------------ the methods

    /// <summary>How a method's reply is built.</summary>
    private enum Kind
    {
        /// <summary>A state-changing call that returns an id: the reply carries its wire body.</summary>
        Write,

        /// <summary><c>place_sliced_order</c>: the result carries one wire body per placed slice.</summary>
        Sliced,

        /// <summary>A read: the result as returned.</summary>
        Read,
    }

    private sealed record Call(Kind Kind, string Endpoint, Func<TradeSmart, Args, object?> Body);

    private static KeyValuePair<string, Call> Write(string method, string endpoint, Func<TradeSmart, Args, object?> body) =>
        new(method, new Call(Kind.Write, endpoint, body));

    private static KeyValuePair<string, Call> Sliced(string method, Func<TradeSmart, Args, object?> body) =>
        new(method, new Call(Kind.Sliced, "PlaceOrder", body));

    private static KeyValuePair<string, Call> Read(string method, Func<TradeSmart, Args, object?> body) =>
        new(method, new Call(Kind.Read, "", body));

    /// <summary>A read without arguments: one sent anyway is refused before the call.</summary>
    private static KeyValuePair<string, Call> Read(string method, Func<TradeSmart, object?> body) =>
        Read(method, (client, a) =>
        {
            a.Done();
            return body(client);
        });

    /// <summary>
    /// Every protocol method, by its contract (snake_case) name: exactly one SDK call each, with every argument
    /// converted (and an unknown one refused) before the call: a call's last argument is <c>a.Last(...)</c>, or its
    /// parameter record's builder refuses the rest.
    /// </summary>
    private static class Table
    {
        public static readonly KeyValuePair<string, Call>[] Entries =
        [
            // ---- the call table (DriverScanTests: one c.Method( per entry)
            Write("place_order", "PlaceOrder", (c, a) => c.PlaceOrder(CallParams.PlaceOrder(a))),
            Sliced("place_sliced_order", (c, a) => c.PlaceSlicedOrder(CallParams.PlaceSlicedOrder(a))),
            Write("modify_order", "ModifyOrder", (c, a) => c.ModifyOrder(a.Required("order_id"), CallParams.ModifyOrder(a))),
            Write("cancel_order", "CancelOrder", (c, a) => c.CancelOrder(a.Last(a.Required("order_id")))),
            Write("exit_order", "ExitSNOOrder", (c, a) => c.ExitOrder(a.Required("order_id"), a.Last(Product.Of(a.Required("product"))))),
            Write("place_gtt", "PlaceGTTOrder", (c, a) => c.PlaceGtt(CallParams.PlaceGtt(a))),
            Write("modify_gtt", "ModifyGTTOrder", (c, a) => c.ModifyGtt(a.Required("alert_id"), CallParams.ModifyGtt(a))),
            Write("cancel_gtt", "CancelGTTOrder", (c, a) => c.CancelGtt(a.Last(a.Required("alert_id")))),
            Write("place_oco", "PlaceOCOOrder", (c, a) => c.PlaceOco(CallParams.PlaceOco(a))),
            Write("modify_oco", "ModifyOCOOrder", (c, a) => c.ModifyOco(a.Required("alert_id"), CallParams.ModifyOco(a))),
            Write("cancel_oco", "CancelOCOOrder", (c, a) => c.CancelOco(a.Last(a.Required("alert_id")))),
            Read("profile", c => c.Profile()),
            Read("margins", c => c.Margins()),
            Read("positions", c => c.Positions()),
            Read("holdings", (c, a) => c.Holdings(CallParams.Holdings(a))),
            Read("orders", c => c.Orders()),
            Read("order_history", (c, a) => c.OrderHistory(a.Last(a.Required("order_id")))),
            Read("trades", c => c.Trades()),
            Read("order_margin", (c, a) => c.OrderMargin(CallParams.OrderMargin(a))),
            Read("pending_gtts", c => c.PendingGtts()),
            Read("triggered_gtts", c => c.TriggeredGtts()),
            Read("gtt_alert_types", c => c.GttAlertTypes()),
            Read("search_instruments", (c, a) => c.SearchInstruments(a.Last(a.Required("text")))),
            Read("quote", (c, a) => c.Quote(Exchange.Of(a.Required("exchange")), a.Last(a.Required("token")))),
            Read("security_info", (c, a) => c.SecurityInfo(Exchange.Of(a.Required("exchange")), a.Last(a.Required("token")))),
            Read("option_chain", (c, a) => c.OptionChain(
                Exchange.Of(a.Required("exchange")),
                a.Required("tradingsymbol"),
                a.RequiredDecimal("strike_price"),
                a.Last(a.RequiredCount("count")))),
            Read("historical_data", (c, a) => c.HistoricalData(
                Exchange.Of(a.Required("exchange")), a.Required("token"), CallParams.HistoricalData(a))),
            Read("daily_history", (c, a) => c.DailyHistory(
                Exchange.Of(a.Required("exchange")),
                a.Required("tradingsymbol"),
                a.RequiredTime("from_date"),
                a.Last(a.RequiredTime("to_date")))),
            Read("instruments", (c, a) => c.Instruments(a.Last(Exchange.Of(a.Required("exchange"))))),
            Read("download_instruments", (c, a) => c.DownloadInstruments(
                Exchange.Of(a.Required("exchange")), CallParams.DownloadInstruments(a))),
            Read("request", (c, a) => c.Request(a.Required("endpoint"), CallParams.Payload(a), CallParams.Request(a))),
            // ---- end of the call table
        ];

        public static readonly Dictionary<string, Call> Calls = Entries.ToDictionary(StringComparer.Ordinal);
    }

    /// <summary>The protocol methods the driver answers, in the table's order.</summary>
    public static IReadOnlyList<string> Methods { get; } = [.. Table.Entries.Select(entry => entry.Key)];

    /// <summary>The state-changing protocol methods, in the table's order.</summary>
    public static IReadOnlyList<string> Writes { get; } =
        [.. Table.Entries.Where(entry => entry.Value.Kind != Kind.Read).Select(entry => entry.Key)];

    // ------------------------------------------------------------------ the client

    /// <summary>
    /// A driver client with the settings and login of <paramref name="template"/> (which is disposed), on the SDK's own
    /// transport (wrapped by <paramref name="around"/>, for tests) through a <see cref="WireTap"/>. The offline broker's
    /// clients become driver clients this way (the tests, the offline twin of the program).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="template"/> holds no <see cref="AccessToken"/>.</exception>
    public static TradeSmart Tapped(TradeSmart template, Func<ITransport, ITransport>? around = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        AccessToken token = template.AccessToken
            ?? throw new ArgumentException("the template client holds no AccessToken", nameof(template));
        ClientConfig config = template.Config;
        WireTap tap = NewTap(config, around);
        TradeSmart client;
        try
        {
            client = new TradeSmart(
                template.ClientId,
                new TradeSmartOptions { Token = token, Config = config },
                tap,
                new ProcessEnvironment(),
                TimeProvider.System,
                null);
        }
        catch
        {
            tap.Dispose();
            throw;
        }

        Taps.AddOrUpdate(client, tap);
        template.Dispose();
        return client;
    }

    private static WireTap NewTap(ClientConfig config, Func<ITransport, ITransport>? around)
    {
        ITransport inner = new HandlerTransport(config);
        return new WireTap(around is null ? inner : around(inner), () => HandlerTransport.ForSingleDownload(config));
    }

    /// <summary>
    /// The live client, built by <c>TradeSmart.FromEnv()</c> for the environment the harness selected
    /// (<see cref="PlanEnvironment"/>): the same resolution of the client id, the token and the saved login, on the
    /// SDK's own transport through a <see cref="WireTap"/>, with the driver's masked log as its logger. Without a usable
    /// login it refuses: the driver never logs in.
    /// </summary>
    /// <exception cref="Refusal">The environment cannot be used, or there is no usable login.</exception>
    public static Built BuildFromEnvironment(IReadOnlyDictionary<string, string> env, DriverLog log)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(log);
        var process = new ProcessEnvironment();
        EnvironmentPlan plan = PlanEnvironment(env, process.Platform, process.CurrentDirectory, TimeProvider.System);
        ClientConfig config = plan.Config with { LoggerFactory = log.LoggerFactory };
        ResolvedCredentials found;
        try
        {
            found = EnvResolver.Resolve(plan.Environment, TimeProvider.System, EnvResolver.Kind.Client, config.CheckTokenExpiry);
        }
        catch (TradeSmartException error)
        {
            throw new Refusal("no usable login (" + error.Message + "); log in first: the driver never logs in");
        }

        if (!found.HasToken)
        {
            throw new Refusal("no usable login (" + found.MissingTokenReason + "); log in first: the driver never logs in");
        }

        WireTap tap = NewTap(config, null);
        TradeSmart client;
        try
        {
            client = TradeSmart.FromEnv(config, tap, plan.Environment, TimeProvider.System, null);
        }
        catch
        {
            tap.Dispose();
            throw;
        }

        Taps.AddOrUpdate(client, tap);
        List<string> secrets = Masker.EnvSecrets(plan.Variables);
        foreach (Secret? secret in new[] { found.EnvToken, found.SavedToken?.Value, found.AppKey, found.SecretKey })
        {
            if (secret is not null)
            {
                secrets.Add(secret.Reveal());
            }
        }

        return new Built(client, plan.Name, secrets, client.Dispose);
    }

    /// <summary>The environment the harness selected.</summary>
    /// <param name="Name"><c>production</c>, or the lower-case <c>TRADESMART_ENV</c> name.</param>
    /// <param name="Config">The client settings for it (its URLs, the order rate).</param>
    /// <param name="Variables">The variables the client is built from (the environment's own token file set).</param>
    /// <param name="Environment">The same, as the SDK reads them.</param>
    internal sealed record EnvironmentPlan(
        string Name, ClientConfig Config, IReadOnlyDictionary<string, string> Variables, IEnvironment Environment);

    /// <summary>
    /// The environment the harness selected, planned as the live-order harness plans its own client:
    /// <c>TRADESMART_ENV</c> unset or <c>production</c> keeps the <c>TRADESMART_BASE_URL</c> override; any other name
    /// needs <c>TRADESMART_ENV_BASE_URL</c>, <c>TRADESMART_ENV_WS_URL</c> and <c>TRADESMART_ENV_AUTHORIZE_URL</c>
    /// (<c>TRADESMART_ENV_SCRIPT_MASTER_URL</c> optional), never a fallback to production, and keeps its login in
    /// <c>&lt;token folder&gt;/&lt;env&gt;-token.json</c>. Outside production an explicit <c>TRADESMART_TOKEN_FILE</c>
    /// that is the production token file (links followed) or is named <c>token.json</c> (any case) is refused, and so are
    /// <c>TRADESMART_ACCESS_TOKEN</c> in the shell and a <c>TRADESMART_CLIENT_ID</c> that differs from the client id of
    /// the environment's token file. The SDK's default timeouts are kept (the harness's reply timeout assumes them).
    /// Nothing is built here.
    /// </summary>
    /// <exception cref="Refusal">The environment cannot be used.</exception>
    public static EnvironmentPlan PlanEnvironment(
        IReadOnlyDictionary<string, string> given, Platform platform, string cwd, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(given);
        ArgumentNullException.ThrowIfNull(time);
        StringComparer names = platform == Platform.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var env = new Dictionary<string, string>(names);
        foreach ((string key, string value) in given)
        {
            env[key] = value;
        }

        string name = Value(given, "TRADESMART_ENV").ToLowerInvariant();
        if (name.Length == 0)
        {
            name = Production;
        }

        if (!EnvName.IsMatch(name))
        {
            throw new Refusal(
                "TRADESMART_ENV=\"" + name + "\" is not a valid environment name (use lower-case letters, digits and hyphens only)");
        }

        // Only the harness sets it (the owner's mock-only rate switch); unset, the SDK default stands. The per-second
        // limit stays the SDK's.
        int? rate = null;
        if (given.TryGetValue(OrderRateEnv, out string? rateText))
        {
            rate = ParseOrderRate(rateText) ?? throw new Refusal(OrderRateEnv + " must be a plain integer " + OrderRateRange);
        }

        int perMinute = rate ?? ClientConfig.Default.OrderRateLimitPerMinute;
        if (name == Production)
        {
            string baseUrl = Value(given, "TRADESMART_BASE_URL");
            var production = new ClientConfig { OrderRateLimitPerMinute = perMinute };
            if (baseUrl.Length > 0)
            {
                production = production with { BaseUrl = baseUrl };
            }

            return new EnvironmentPlan(name, production, env, new MapEnvironment(env, platform, cwd));
        }

        string[] missing = [.. UrlVariables.Where(variable => Value(given, variable).Length == 0)];
        if (missing.Length > 0)
        {
            throw new Refusal("TRADESMART_ENV=" + name + " needs: " + string.Join(", ", missing));
        }

        var withoutOverride = new Dictionary<string, string>(env, names);
        withoutOverride.Remove(TokenFile.EnvVar);
        string productionFile = TokenFile.ResolvePath(new MapEnvironment(withoutOverride, platform, cwd));
        string tokenFile;
        if (Value(given, TokenFile.EnvVar).Length > 0)
        {
            tokenFile = TokenFile.ResolvePath(new MapEnvironment(env, platform, cwd));
            if (SameFile(tokenFile, productionFile, platform))
            {
                throw new Refusal(
                    "TRADESMART_ENV=" + name + ": TRADESMART_TOKEN_FILE is the production token file; unset it (each"
                    + " environment keeps its own login)");
            }

            if (string.Equals(Path.GetFileName(tokenFile), "token.json", StringComparison.OrdinalIgnoreCase))
            {
                throw new Refusal(
                    "TRADESMART_ENV=" + name + ": TRADESMART_TOKEN_FILE is named token.json (the production login's name);"
                    + " unset it");
            }
        }
        else
        {
            tokenFile = Path.Combine(Path.GetDirectoryName(productionFile) ?? "", name + "-token.json");
        }

        if (Value(given, "TRADESMART_ACCESS_TOKEN").Length > 0)
        {
            throw new Refusal(
                "TRADESMART_ENV=" + name + ": TRADESMART_ACCESS_TOKEN is set in the shell; it would bypass "
                + Path.GetFileName(tokenFile) + " and could send another environment's token; unset it");
        }

        string clientId = Value(given, "TRADESMART_CLIENT_ID");
        if (clientId.Length > 0)
        {
            StoredLogin? saved = null;
            try
            {
                saved = TokenFile.Read(tokenFile, time, platform);
            }
            catch (ConfigurationException)
            {
                // the client reports the unusable file itself
            }

            if (saved is not null && !string.Equals(saved.ClientId, clientId, StringComparison.OrdinalIgnoreCase))
            {
                throw new Refusal(
                    "TRADESMART_ENV=" + name + ": TRADESMART_CLIENT_ID differs from the client id in "
                    + Path.GetFileName(tokenFile) + "; unset it (the environment's login names its own client id)");
            }
        }

        env[TokenFile.EnvVar] = tokenFile;
        var config = new ClientConfig
        {
            BaseUrl = Value(given, "TRADESMART_ENV_BASE_URL"),
            WsUrl = Value(given, "TRADESMART_ENV_WS_URL"),
            AuthorizeUrl = Value(given, "TRADESMART_ENV_AUTHORIZE_URL"),
            OrderRateLimitPerMinute = perMinute,
        };
        string master = Value(given, "TRADESMART_ENV_SCRIPT_MASTER_URL");
        if (master.Length > 0)
        {
            config = config with { ScriptMasterBaseUrl = master };
        }

        return new EnvironmentPlan(name, config, env, new MapEnvironment(env, platform, cwd));
    }

    private static string Value(IReadOnlyDictionary<string, string> env, string name) =>
        env.TryGetValue(name, out string? value) && value is not null ? value.Trim() : "";

    /// <summary>Whether two paths name the same file: links followed, case folded on Windows.</summary>
    private static bool SameFile(string a, string b, Platform platform) =>
        string.Equals(Real(a), Real(b), platform == Platform.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary><paramref name="path"/> made absolute, with every link of its existing part resolved.</summary>
    private static string Real(string path)
    {
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
        {
            return full;
        }

        string current = root;
        foreach (string part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                if (info.Exists && info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                {
                    current = target.FullName;
                }
            }
            catch (IOException)
            {
                return full;
            }
            catch (UnauthorizedAccessException)
            {
                return full;
            }
        }

        return current;
    }

    /// <summary>A dictionary of variables as the SDK reads an environment.</summary>
    private sealed class MapEnvironment(IReadOnlyDictionary<string, string> variables, Platform platform, string cwd) : IEnvironment
    {
        public string HomeFolder
        {
            get
            {
                string home = ProcessEnvironment.HomeFrom(Get, Platform);
                return home.Length > 0 ? home : System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
            }
        }

        public Platform Platform => platform;

        public string CurrentDirectory => cwd;

        public string? Get(string name) => variables.TryGetValue(name, out string? value) ? value : null;
    }

    // ------------------------------------------------------------------ the wire tap

    /// <summary>
    /// The driver client's transport: <c>inner</c> (the SDK's own), recording the status and body of every REST
    /// response (a POST) and counting the requests handed over, the state-changing ones apart. It never sends anything
    /// itself and never changes a request or a response; a script-master download (a GET) goes to a transport from
    /// <c>downloads</c> (disposed after it) and is not recorded. <see cref="Reset"/> forgets the recorded bodies (the
    /// driver calls it before each request, so only the current call's bodies are kept). No lock is held while a
    /// request is in flight.
    /// </summary>
    internal sealed class WireTap(ITransport inner, Func<ITransport> downloads) : ITransport
    {
        private readonly Lock _gate = new();
        private readonly List<Entry> _entries = [];
        private int _handedOver;
        private int _writes;

        /// <summary>One recorded response.</summary>
        /// <param name="Endpoint">The endpoint (the last part of the URL path).</param>
        /// <param name="Status">The HTTP status.</param>
        /// <param name="Body">The body bytes.</param>
        internal sealed record Entry(string Endpoint, int Status, byte[] Body);

        /// <summary>How many requests were handed over so far.</summary>
        public int HandedOver => Volatile.Read(ref _handedOver);

        /// <summary>How many state-changing requests were handed over so far.</summary>
        public int Writes => Volatile.Read(ref _writes);

        /// <summary>Forgets the recorded responses.</summary>
        public void Reset()
        {
            lock (_gate)
            {
                _entries.Clear();
            }
        }

        /// <summary>The responses recorded since the last reset, in order.</summary>
        public IReadOnlyList<Entry> Entries()
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }

        public RawResponse Send(PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (request.Body is null)
            {
                using ITransport download = downloads();
                return download.Send(request, Counted(options), cancellationToken);
            }

            RawResponse response = inner.Send(request, Counted(options), cancellationToken);
            Record(request, response);
            return response;
        }

        /// <summary>Not used by the driver, whose calls are blocking; kept equivalent to <see cref="Send"/>.</summary>
        public async Task<RawResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (request.Body is null)
            {
                using ITransport download = downloads();
                return await download.SendAsync(request, Counted(options), cancellationToken).ConfigureAwait(false);
            }

            RawResponse response = await inner.SendAsync(request, Counted(options), cancellationToken).ConfigureAwait(false);
            Record(request, response);
            return response;
        }

        public void Dispose() => inner.Dispose();

        public override string ToString() => "WireTap[" + inner + "]";

        private SendOptions Counted(SendOptions options) => options with
        {
            OnSent = () =>
            {
                Interlocked.Increment(ref _handedOver);
                if (options.StateChanging)
                {
                    Interlocked.Increment(ref _writes);
                }

                options.OnSent();
            },
        };

        private void Record(PreparedRequest request, RawResponse response)
        {
            string path = request.Uri.AbsolutePath;
            var entry = new Entry(path[(path.LastIndexOf('/') + 1)..], response.Status, response.BodyBytes.ToArray());
            lock (_gate)
            {
                _entries.Add(entry);
            }
        }
    }
}
