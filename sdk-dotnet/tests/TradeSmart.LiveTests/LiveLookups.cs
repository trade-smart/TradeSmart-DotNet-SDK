using System.Globalization;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.LiveTests;

/// <summary>Lookups the live suite runs on what it has read: pure functions, tested offline (<c>LiveSupportTests</c>).</summary>
public static class LiveLookups
{
    /// <summary>
    /// How long a touchline test waits for a feed: 45 s (20 s once skipped both tests in a quiet spell on one scrip,
    /// 2026-12-01).
    /// </summary>
    public static readonly TimeSpan TouchlineWait = TimeSpan.FromSeconds(45);

    /// <summary>The liquid NSE equities a touchline test watches at once; a feed from either one is enough.</summary>
    public static IReadOnlyList<string> TouchlineSymbols { get; } = ["INFY", "RELIANCE"];

    /// <summary>
    /// The touchline keys from each scrip's search: <c>NSE|&lt;token&gt;</c> of every scrip found. A search that failed
    /// for an account or market condition (<see cref="Droppable"/>: a server error, a timeout or a network error, no data
    /// or a skip) drops only its scrip; with no scrip left the plan carries a skip reason that names each scrip's reason
    /// (the error type, never its text; a skip as <c>skipped</c>). Any other error (a login or configuration problem, a
    /// parse error or another SDK defect) is thrown, the first in scrip order: it fails the test.
    /// </summary>
    public static TouchlinePlan PlanTouchline(IReadOnlyList<EquityLookup> lookups)
    {
        ArgumentNullException.ThrowIfNull(lookups);
        if (lookups.FirstOrDefault(l => l.Error is not null && !Droppable(l.Error))?.Error is { } fatal)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(fatal);
        }

        string[] keys = [.. lookups.Where(l => l.Match?.Token is not null).Select(l => "NSE|" + l.Match!.Token)];
        string? reason = keys.Length > 0
            ? null
            : "no NSE equity for the touchline test: " + string.Join(
                ", ",
                lookups.Select(l => l.Symbol + " (" + Why(l.Error) + ")"));
        return new TouchlinePlan(keys, reason);
    }

    /// <summary>
    /// Whether a scrip's failed search is an account or market condition that drops only that scrip:
    /// <see cref="ServerException"/>, a transport error (<see cref="RequestTimeoutException"/>,
    /// <see cref="NetworkException"/>), <see cref="NotFoundException"/> (no data) or a skip raised inside the search.
    /// </summary>
    public static bool Droppable(Exception error) =>
        error is ServerException or TransportException or NotFoundException or Xunit.Sdk.SkipException;

    private static string Why(Exception? error) => error switch
    {
        null => "no NSE -EQ match",
        Xunit.Sdk.SkipException => "skipped",
        _ => error.GetType().Name,
    };

    /// <summary>
    /// The NSE equity of <paramref name="symbol"/> among search results: the match on <c>NSE</c> whose
    /// <c>Tradingsymbol</c> is exactly <c>&lt;symbol&gt;-EQ</c> and that has a token; <see langword="null"/> when none.
    /// </summary>
    public static ScripMatch? NseEquity(IReadOnlyList<ScripMatch> matches, string symbol)
    {
        ArgumentNullException.ThrowIfNull(matches);
        return matches.FirstOrDefault(match =>
            match.Exchange == "NSE" && match.Tradingsymbol == symbol + "-EQ" && match.Token is not null);
    }

    /// <summary>
    /// A NIFTY index option from the NFO script master rows: the <c>OPTIDX</c> rows of <c>Symbol</c> <c>NIFTY</c> with a
    /// readable <c>Expiry</c> (<c>DD-MON-YYYY</c>, the month in any case) on or after <paramref name="today"/> and a
    /// readable <c>StrikePrice</c>; of those, the nearest expiry; of its rows, the strike closest to the median of its
    /// distinct strikes (the lower one on a tie), then the first <c>TradingSymbol</c>.
    /// </summary>
    /// <returns>The row with its parsed expiry and strike, or <see langword="null"/> when no row qualifies.</returns>
    public static NiftyOption? FindNiftyOption(IReadOnlyList<IReadOnlyDictionary<string, string>> nfoRows, DateOnly today)
    {
        var byExpiry = new SortedDictionary<DateOnly, List<NiftyOption>>();
        foreach (IReadOnlyDictionary<string, string> row in nfoRows)
        {
            if (Cell(row, "Instrument") != "OPTIDX" || Cell(row, "Symbol") != "NIFTY")
            {
                continue;
            }

            if (!DateOnly.TryParseExact(Cell(row, "Expiry"), "dd-MMM-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly expiry)
                || !decimal.TryParse(Cell(row, "StrikePrice"), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal strike)
                || expiry < today)
            {
                continue;
            }

            if (!byExpiry.TryGetValue(expiry, out List<NiftyOption>? list))
            {
                byExpiry[expiry] = list = [];
            }

            list.Add(new NiftyOption(row, expiry, strike));
        }

        if (byExpiry.Count == 0)
        {
            return null;
        }

        List<NiftyOption> nearest = byExpiry.First().Value;
        decimal[] strikes = [.. nearest.Select(option => option.Strike).Distinct().Order()];
        int n = strikes.Length;
        decimal median = n % 2 == 1 ? strikes[n / 2] : (strikes[(n / 2) - 1] + strikes[n / 2]) / 2;
        return nearest
            .OrderBy(option => Math.Abs(option.Strike - median))
            .ThenBy(option => option.Strike)
            .ThenBy(option => Cell(option.Row, "TradingSymbol"), StringComparer.Ordinal)
            .First();
    }

    /// <summary>
    /// Whether <paramref name="error"/> is the live chain's refusal for a symbol and expiry without option contracts
    /// (a plain <see cref="ArgumentException"/> whose message starts <c>no option contracts for symbol</c>). Any other
    /// argument error is a parameter check, and a live test must fail on it rather than skip.
    /// </summary>
    public static bool IsNoMatchingContract(Exception error) =>
        error.GetType() == typeof(ArgumentException)
        && error.Message.StartsWith("no option contracts for symbol ", StringComparison.Ordinal);

    /// <summary>
    /// The skip reason for a margin read the account refused (an <see cref="ApiException"/> other than
    /// <see cref="AuthenticationException"/>, such as an insufficient balance on an empty account): the exception type
    /// and whether the server sent a message, never the message. <see langword="null"/> for anything else (the test
    /// fails on it).
    /// </summary>
    public static string? MarginSkipReason(Exception error) =>
        error is ApiException api and not AuthenticationException
            ? "OrderMargin: the account's margin read was refused (" + api.GetType().Name + ", "
                + (string.IsNullOrWhiteSpace(api.Emsg) ? "no server message" : "server message present") + ")"
            : null;

    private static string Cell(IReadOnlyDictionary<string, string> row, string column) =>
        row.TryGetValue(column, out string? value) ? value.Trim() : "";
}

/// <summary>
/// Counts the live ticks among a chain's <c>Updated</c> rows. Each contract's first priced value is its subscription
/// acknowledgement, which carries the last price even when the market is closed, so it is not a tick; a later update of
/// that contract with a new <see cref="ChainRow.UpdatedAt"/> is. Thread-safe.
/// </summary>
public sealed class LiveChainTicks
{
    private readonly Dictionary<string, DateTimeOffset?> _seen = new(StringComparer.Ordinal);
    private int _count;

    /// <summary>The live ticks counted so far.</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>Takes one <c>Updated</c> row; returns whether it was a live tick.</summary>
    public bool Observe(ChainRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.LastPrice is null)
        {
            return false;
        }

        lock (_seen)
        {
            bool first = !_seen.TryGetValue(row.Token, out DateTimeOffset? previous);
            _seen[row.Token] = row.UpdatedAt;
            if (first || previous == row.UpdatedAt)
            {
                return false;
            }
        }

        Interlocked.Increment(ref _count);
        return true;
    }
}

/// <summary>
/// Counts the touchline feeds (<c>tf</c>) of the watched keys (<c>NSE|&lt;token&gt;</c>); a subscription acknowledgement
/// (<c>tk</c>) is not a tick. The test skips only when no watched key ticked. Thread-safe.
/// </summary>
public sealed class TouchlineTicks(IReadOnlyList<string> keys)
{
    private readonly Lock _lock = new();
    private int _count;
    private string? _first;

    /// <summary>The feeds counted so far.</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>The first key that ticked, or <see langword="null"/>.</summary>
    public string? FirstTicked
    {
        get
        {
            lock (_lock)
            {
                return _first;
            }
        }
    }

    /// <summary>Takes one message; returns whether it was a feed of a watched key.</summary>
    public bool Observe(StreamMessage message)
    {
        if (message is not TouchlineFeed { Exchange: { } exchange, Token: { } token })
        {
            return false;
        }

        string key = exchange + "|" + token;
        if (!keys.Contains(key, StringComparer.Ordinal))
        {
            return false;
        }

        lock (_lock)
        {
            _first ??= key;
        }

        Interlocked.Increment(ref _count);
        return true;
    }

    /// <summary>The skip reason: no key to watch, or no feed from any of them within the wait; <see langword="null"/> once one ticked.</summary>
    public string? SkipReason() =>
        keys.Count == 0 ? "no NSE equity for the touchline test in the search results"
        : Count > 0 ? null
        : "no touchline tick from " + string.Join(" or ", keys) + " within "
            + LiveLookups.TouchlineWait.TotalSeconds.ToString(CultureInfo.InvariantCulture) + " s (market closed?)";
}

/// <summary>One scrip's search for the touchline test: its match, or the error the search ended with.</summary>
public sealed record EquityLookup(string Symbol, ScripMatch? Match, Exception? Error);

/// <summary>The touchline keys to watch, or (none found) why the test skips.</summary>
public sealed record TouchlinePlan(IReadOnlyList<string> Keys, string? SkipReason);

/// <summary>A script-master row of a NIFTY option, with its parsed expiry and strike.</summary>
public sealed record NiftyOption(IReadOnlyDictionary<string, string> Row, DateOnly Expiry, decimal Strike);
