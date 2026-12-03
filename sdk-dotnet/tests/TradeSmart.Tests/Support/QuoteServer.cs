using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// The loopback server and what it answers: the script master zip, the chain, the series, and each quote by token
/// (a synthetic quote when none was set). Quote arrivals are numbered from 1 and timed.
/// </summary>
internal sealed partial class QuoteServer : IAsyncDisposable
{
    /// <summary>The answer to a read with no data.</summary>
    public const string NoData = "{\"stat\":\"Not_Ok\",\"emsg\":\"Error Occurred : 5 \\\"no data\\\"\"}";

    /// <summary>A synthetic NFO script master: options and futures of two underlyings, one option already expired.</summary>
    private const string ScriptMaster =
        "Exchange,Token,LotSize,Symbol,TradingSymbol,Expiry,Instrument,OptionType,StrikePrice,TickSize,\n"
        + "NFO,35001,65,NIFTY,NIFTY26DEC24000CE,29-DEC-2026,OPTIDX,CE,24000,0.05,\n"
        + "NFO,35002,65,NIFTY,NIFTY26NOV24000CE,24-NOV-2026,OPTIDX,CE,24000,0.05,\n"
        + "NFO,35010,65,NIFTY,NIFTY26DECFUT,29-DEC-2026,FUTIDX,XX,0,0.10,\n"
        + "NFO,36001,30,BANKNIFTY,BANKNIFTY26DEC50000PE,29-DEC-2026,OPTIDX,PE,50000,0.05,\n"
        + "NFO,36010,30,BANKNIFTY,BANKNIFTY27JANFUT,26-JAN-2027,FUTIDX,XX,0,0.05,\n"
        + "NFO,36011,30,BANKNIFTY,BANKNIFTY27FEBFUT,23-FEB-2027,FUTIDX,XX,0,0.05,\n";

    private readonly ConcurrentDictionary<string, string> _quotes = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly List<long> _arrivals = [];
    private readonly TimeSpan? _pause;

    /// <param name="pause">When set, every quote's answer ends only after this pause (written in two parts).</param>
    public QuoteServer(TimeSpan? pause = null)
    {
        _pause = pause;
        Http = new LoopbackHttpServer(Script, responder: Respond, partGap: pause ?? default);
    }

    public LoopbackHttpServer Http { get; }

    public string Chain { get; init; } = NoData;

    public string Series { get; init; } = NoData;

    /// <summary>Whether the quote of this arrival number is held unanswered.</summary>
    public Func<int, bool>? Hold { get; set; }

    /// <summary>The answer of every quote that is not held, when set (instead of the one by token).</summary>
    public string? Failure { get; set; }

    /// <summary>Runs when a quote's answer is written.</summary>
    public Action? OnQuote { get; set; }

    public int QuoteArrivals
    {
        get
        {
            lock (_gate)
            {
                return _arrivals.Count;
            }
        }
    }

    public QuoteServer Quote(string token, string last, string close = "100.00", string oi = "", string volume = "50")
    {
        string body = "{\"stat\":\"Ok\",\"exch\":\"NFO\",\"token\":\"" + token + "\",\"lp\":\"" + last + "\",\"c\":\"" + close + "\""
            + (oi.Length > 0 ? ",\"oi\":\"" + oi + "\"" : "") + ",\"v\":\"" + volume + "\"}";
        return Reply(token, Json(body));
    }

    public QuoteServer Reply(string token, string raw)
    {
        _quotes[token] = raw;
        return this;
    }

    public TradeSmart Client(ClientHarness harness) => harness.CreateWithRealTransport(new TradeSmartOptions
    {
        AccessToken = ClientHarness.Token,
        Config = new ClientConfig
        {
            BaseUrl = Http.BaseUri.ToString(),
            ScriptMasterBaseUrl = Http.BaseUri.ToString(),
            MaxRetries = 0,
            MaxConnections = 40,
            MaxKeepaliveConnections = 40,
            ReadTimeout = 15,
        },
    });

    /// <summary>The endpoint of every request in arrival order (the script master as <c>zip</c>).</summary>
    public List<string> Endpoints() =>
        [.. Http.Requests.Select(r => r.Path.EndsWith(".zip", StringComparison.Ordinal) ? "zip" : r.Path[(r.Path.LastIndexOf('/') + 1)..])];

    /// <summary>The token of every <c>GetQuotes</c> whose body arrived, in arrival order.</summary>
    public List<string> QuoteTokens() =>
        [.. Http.Requests
            .Where(r => r.Path.EndsWith("/GetQuotes", StringComparison.Ordinal) && r.Body is not null)
            .Select(r => TokenField().Match(r.Body!).Groups[1].Value)];

    /// <summary>The most quote arrivals within any window of <paramref name="window"/>.</summary>
    public int MostQuotesWithin(TimeSpan window)
    {
        long[] times;
        lock (_gate)
        {
            times = [.. _arrivals];
        }

        long span = (long)(window.TotalSeconds * Stopwatch.Frequency);
        int most = 0;
        for (int i = 0, j = 0; i < times.Length; i++)
        {
            while (times[i] - times[j] >= span)
            {
                j++;
            }

            most = Math.Max(most, i - j + 1);
        }

        return most;
    }

    public ValueTask DisposeAsync() => Http.DisposeAsync();

    private ServerAction Script(ReceivedRequest request)
    {
        if (!request.Path.EndsWith("/GetQuotes", StringComparison.Ordinal))
        {
            return ServerAction.Respond;
        }

        int arrival;
        lock (_gate)
        {
            _arrivals.Add(Stopwatch.GetTimestamp());
            arrival = _arrivals.Count;
        }

        if (Hold?.Invoke(arrival) == true)
        {
            return ServerAction.Hold;
        }

        return _pause is null ? ServerAction.Respond : ServerAction.RespondInParts;
    }

    private string Respond(ReceivedRequest request)
    {
        string path = request.Path;
        if (path.EndsWith(".zip", StringComparison.Ordinal))
        {
            byte[] zip = ZipFiles.Of(("NFO_symbols.txt", ScriptMaster));
            return "HTTP/1.1 200 OK\r\nContent-Length: " + zip.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n"
                + Encoding.Latin1.GetString(zip);
        }

        if (path.EndsWith("/GetOptionChain", StringComparison.Ordinal))
        {
            return Json(Chain);
        }

        if (path.EndsWith("/TPSeries", StringComparison.Ordinal))
        {
            return Json(Series);
        }

        if (!path.EndsWith("/GetQuotes", StringComparison.Ordinal))
        {
            return Answer(404, "{}");
        }

        OnQuote?.Invoke();
        string token = TokenField().Match(request.Body ?? "").Groups[1].Value;
        string raw = Failure ?? _quotes.GetValueOrDefault(token)
            ?? Json("{\"stat\":\"Ok\",\"exch\":\"NFO\",\"token\":\"" + token + "\",\"lp\":\"1.00\",\"c\":\"1.00\",\"oi\":\"1\"}");
        return _pause is null ? raw : raw[..^1] + LoopbackHttpServer.PartBreak + raw[^1..];
    }

    /// <summary>An HTTP 200 answer with a JSON body.</summary>
    public static string Json(string body) => Answer(200, body);

    /// <summary>An HTTP answer with <paramref name="status"/> and a JSON body.</summary>
    public static string Answer(int status, string body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        return "HTTP/1.1 " + status.ToString(CultureInfo.InvariantCulture) + " X\r\nContent-Type: application/json\r\nContent-Length: "
            + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n" + Encoding.Latin1.GetString(bytes);
    }

    [GeneratedRegex("\"token\":\"([^\"]*)\"")]
    private static partial Regex TokenField();
}
