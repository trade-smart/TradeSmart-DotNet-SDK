using System.Globalization;
using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Core.Options;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Streaming.Chain;

/// <summary>One option contract of a live chain's series: a CE or a PE at one strike.</summary>
/// <param name="Exchange">The exchange code, such as <c>NFO</c>.</param>
/// <param name="Token">The instrument token.</param>
/// <param name="TradingSymbol">The trading symbol (may be empty).</param>
/// <param name="Strike">The strike.</param>
/// <param name="OptionType"><c>CE</c> or <c>PE</c>.</param>
internal sealed record ChainContract(string Exchange, string Token, string TradingSymbol, decimal Strike, string OptionType)
{
    /// <summary>The stream instrument key, <c>EXCH|TOKEN</c>.</summary>
    public string Key => Exchange + "|" + Token;
}

/// <summary>A series: its expiry and its contracts, sorted by strike, then CE before PE.</summary>
/// <param name="Expiry">The expiry.</param>
/// <param name="Contracts">The contracts.</param>
internal sealed record ChainSeries(DateOnly Expiry, IReadOnlyList<ChainContract> Contracts);

/// <summary>
/// The live option chain's pure rules (contract §9.9 "Contracts", "Window", "Recentre"; vectors
/// <c>chain_window.json</c>): the series from the script master, the listed strikes, the window around a pivot and
/// the automatic-recentre target. No I/O, no state.
/// </summary>
internal static class ChainWindow
{
    /// <summary>How many similar symbols the no-match message lists.</summary>
    private const int SimilarLimit = 5;

    /// <summary>The strike columns, in order: NFO and MCX write <c>StrikePrice</c>, BFO writes <c>Strike</c>.</summary>
    private static readonly string[] StrikeColumns = ["StrikePrice", "Strike"];

    /// <summary>The month characters of a weekly contract's trading symbol, January first.</summary>
    private const string WeeklyMonths = "123456789OND";

    /// <summary>The distinct strikes, ascending (equal values such as <c>100</c> and <c>100.0</c> are one).</summary>
    public static List<decimal> Listed(IEnumerable<decimal> strikes)
    {
        List<decimal> listed = [.. strikes.Distinct()];
        listed.Sort();
        return listed;
    }

    /// <summary>The index of the listed strike nearest to <paramref name="price"/>; equally near: the lower one.</summary>
    /// <param name="listed">Distinct strikes, ascending, not empty.</param>
    /// <param name="price">The price.</param>
    public static int NearestIndex(IReadOnlyList<decimal> listed, decimal price)
    {
        int best = 0;
        for (int i = 1; i < listed.Count; i++)
        {
            // Ascending: a later strike wins only when strictly nearer, so a tie keeps the lower one.
            if (Math.Abs(listed[i] - price) < Math.Abs(listed[best] - price))
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary>
    /// The window: the <paramref name="count"/> listed strikes at or below the pivot (the pivot included) and the
    /// <paramref name="count"/> listed strikes above it, fewer at the edges, ascending. The pivot is the listed strike
    /// nearest to <paramref name="centre"/> (equally near: the lower). Strikes are counted in listed steps.
    /// </summary>
    /// <param name="strikes">The strikes (unsorted, repeated: a CE and a PE each).</param>
    /// <param name="centre">The centre.</param>
    /// <param name="count">Listed strikes on each side, at least 1.</param>
    /// <returns>The window; empty when nothing is listed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is below 1.</exception>
    public static IReadOnlyList<decimal> SelectWindow(IEnumerable<decimal> strikes, decimal centre, int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        List<decimal> listed = Listed(strikes);
        if (listed.Count == 0)
        {
            return [];
        }

        int pivot = NearestIndex(listed, centre);
        int from = Math.Max(0, pivot - count + 1);
        int to = Math.Min(listed.Count, pivot + count + 1);
        return listed.GetRange(from, to - from).AsReadOnly();
    }

    /// <summary>
    /// The new pivot for <paramref name="price"/> when it is at least 2 listed strikes from <paramref name="centre"/>
    /// (the current pivot, or else its nearest listed strike), else <see langword="null"/>. The target is the listed
    /// strike nearest to <paramref name="price"/> (equally near: the lower one).
    /// </summary>
    public static decimal? RecenterTarget(IEnumerable<decimal> strikes, decimal centre, decimal price)
    {
        List<decimal> listed = Listed(strikes);
        if (listed.Count == 0)
        {
            return null;
        }

        int target = NearestIndex(listed, price);
        return Math.Abs(target - NearestIndex(listed, centre)) >= 2 ? listed[target] : null;
    }

    /// <summary>
    /// The contracts of one series: the option rows of <paramref name="exchange"/> whose <c>Symbol</c> equals
    /// <paramref name="symbol"/> (trimmed, any case; on BFO else the one <c>Symbol</c> whose common name it is,
    /// <see cref="ResolveSymbol"/>) and whose <c>Expiry</c> is the expiry; with no expiry, the nearest listed one
    /// whose instant (§10.2) is after <paramref name="now"/>. Rows with an unparsable <c>Expiry</c> or
    /// strike, an <c>OptionType</c> other than <c>CE</c> / <c>PE</c>, or a blank <c>Token</c> are skipped.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// No contract matches: the message names the symbol, exchange and expiry and lists up to five similar option symbols
    /// (<see cref="Similar"/>). Or the symbol is the common name of several <c>Symbol</c>s: the message lists them.
    /// </exception>
    public static ChainSeries SeriesContracts(
        RowCache.Index index, string exchange, string symbol, DateOnly? expiry, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(index);
        string exchangeKey = Whitespace.Strip(exchange).ToUpperInvariant();
        string symbolKey = Whitespace.Strip(symbol).ToUpperInvariant();
        var parsed = new List<(DateOnly Expiry, ChainContract Contract)>();
        foreach (IReadOnlyDictionary<string, string> row in index.OptionSeries(ResolveSymbol(index, exchangeKey, symbolKey), exchangeKey))
        {
            if (Contract(exchangeKey, row) is { } found)
            {
                parsed.Add(found);
            }
        }

        DateOnly? chosen = expiry;
        if (expiry is null)
        {
            List<DateOnly> live = [.. parsed.Select(p => p.Expiry).Distinct()
                .Where(e => ExpiryInstants.Instant(exchangeKey, e) > now)];
            live.Sort();
            chosen = live.Count > 0 ? live[0] : null;
        }

        List<ChainContract> contracts = [.. parsed.Where(p => p.Expiry == chosen).Select(p => p.Contract)];
        if (chosen is not { } found2 || contracts.Count == 0)
        {
            string wanted = chosen is { } day
                ? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : "the nearest unexpired expiry";
            throw new ArgumentException(NoMatchMessage(index, exchangeKey, symbolKey, wanted));
        }

        contracts.Sort(static (a, b) =>
        {
            int byStrike = a.Strike.CompareTo(b.Strike);
            return byStrike != 0 ? byStrike : string.CompareOrdinal(a.OptionType, b.OptionType);
        });
        return new ChainSeries(found2, contracts.AsReadOnly());
    }

    /// <summary>
    /// The underlying's common name in a BFO option row's <c>TradingSymbol</c> (<c>SENSEX</c> in
    /// <c>SENSEX26DEC84000CE</c>), or <see langword="null"/>: the text before the row's own two-digit year, month
    /// (<c>DEC</c>, or a weekly contract's month character and two-digit day, <c>D24</c>), strike (as filed, or
    /// without its trailing decimal zeros) and option type.
    /// </summary>
    public static string? CommonName(IReadOnlyDictionary<string, string> row)
    {
        string tradingSymbol = Upper(row, "TradingSymbol");
        string optionType = Upper(row, "OptionType");
        string strike = Array.Find(StrikeColumns, row.ContainsKey) is { } column ? Upper(row, column) : "";
        if (optionType.Length == 0 || strike.Length == 0
            || OptionContracts.ParseExpiry(row.GetValueOrDefault("Expiry", "")) is not { } expiry)
        {
            return null;
        }

        string[] strikes = strike.Contains('.', StringComparison.Ordinal) ? [strike, strike.TrimEnd('0').TrimEnd('.')] : [strike];
        string year = expiry.ToString("yy", CultureInfo.InvariantCulture);
        string monthly = expiry.ToString("MMM", CultureInfo.InvariantCulture).ToUpperInvariant();
        string weekly = WeeklyMonths[expiry.Month - 1] + expiry.ToString("dd", CultureInfo.InvariantCulture);
        foreach (string date in (string[])[monthly, weekly])
        {
            foreach (string text in strikes)
            {
                string ending = year + date + text + optionType;
                if (tradingSymbol.EndsWith(ending, StringComparison.Ordinal))
                {
                    return tradingSymbol.Length > ending.Length ? tradingSymbol[..^ending.Length] : null;
                }
            }
        }

        return null;
    }

    /// <summary>A cell trimmed and upper-cased; empty when the row has none.</summary>
    private static string Upper(IReadOnlyDictionary<string, string> row, string column) =>
        Whitespace.Strip(row.GetValueOrDefault(column, "")).ToUpperInvariant();

    /// <summary>A BFO option <c>Symbol</c> and the common name of its first row that has one.</summary>
    private sealed record BfoSymbol(string Code, string? Name)
    {
        /// <summary>How a message names it: <c>SENSEX (BSXOPT)</c>, or the code alone.</summary>
        public string Label => Name is null ? Code : Name + " (" + Code + ")";

        /// <summary>How many characters <paramref name="symbol"/> shares with the beginning of the code or the name, whichever is more.</summary>
        public int Shared(string symbol) => Math.Max(SharedPrefix(symbol, Code), SharedPrefix(symbol, Name ?? ""));
    }

    private static List<BfoSymbol> BfoSymbols(RowCache.Index index) =>
        [.. index.OptionSymbols("BFO").Select(code => new BfoSymbol(
            code, index.OptionSeries(code, "BFO").Select(CommonName).FirstOrDefault(name => name is not null)))];

    /// <summary>How many characters the two share at their beginning.</summary>
    private static int SharedPrefix(string a, string b) => a.AsSpan().CommonPrefixLength(b);

    /// <summary>
    /// The option <c>Symbol</c> filed on <paramref name="exchange"/> for <paramref name="symbol"/> (both trimmed and
    /// upper-cased): the symbol itself when option rows are filed under it, when the exchange is not BFO or when nothing
    /// matches; on BFO else the one <c>Symbol</c> whose common name it is.
    /// </summary>
    /// <exception cref="ArgumentException">The name is shared by several; the message lists them.</exception>
    private static string ResolveSymbol(RowCache.Index index, string exchange, string symbol)
    {
        if (exchange != "BFO" || index.OptionSeries(symbol, exchange).Count > 0)
        {
            return symbol;
        }

        List<string> codes = [.. BfoSymbols(index).Where(s => s.Name == symbol).Select(s => s.Code)];
        codes.Sort(StringComparer.Ordinal);
        return codes.Count switch
        {
            0 => symbol,
            1 => codes[0],
            _ => throw new ArgumentException(
                "symbol " + Protocol.Json(symbol) + " on " + exchange + " is the name of more than one underlying: "
                + string.Join(", ", codes) + "; pass one of these instead"),
        };
    }

    /// <summary>
    /// The option symbols a no-match message may list: on BFO, as <c>NAME (CODE)</c>, those whose name or code shares a
    /// beginning with <paramref name="symbol"/>, the longest first, then by text; elsewhere those starting with
    /// <paramref name="first"/> (its first letter), sorted.
    /// </summary>
    private static List<string> Similar(RowCache.Index index, string exchange, string symbol, string first)
    {
        if (exchange == "BFO")
        {
            return [.. BfoSymbols(index)
                .Where(s => s.Shared(symbol) > 0)
                .OrderByDescending(s => s.Shared(symbol))
                .ThenBy(s => s.Label, StringComparer.Ordinal)
                .Select(s => s.Label)];
        }

        List<string> similar = [.. index.OptionSymbols(exchange)
            .Where(name => first.Length > 0 && name.StartsWith(first, StringComparison.Ordinal))];
        similar.Sort(StringComparer.Ordinal);
        return similar;
    }

    /// <summary>The row's expiry and contract, or <see langword="null"/> when the row is unusable (skipped).</summary>
    private static (DateOnly Expiry, ChainContract Contract)? Contract(string exchange, IReadOnlyDictionary<string, string> row)
    {
        string optionType = Whitespace.Strip(row.GetValueOrDefault("OptionType", "")).ToUpperInvariant();
        if (optionType is not ("CE" or "PE"))
        {
            return null;
        }

        string token = Whitespace.Strip(row.GetValueOrDefault("Token", ""));
        if (token.Length == 0)
        {
            return null;
        }

        // The one expiry reader of the SDK, so the live chain and the option Greeks read an expiry the same way.
        if (!row.TryGetValue("Expiry", out string? expiryText) || OptionContracts.ParseExpiry(expiryText) is not { } expiry)
        {
            return null;
        }

        string? column = Array.Find(StrikeColumns, row.ContainsKey);
        if (column is null || !Decimals.TryParse(Whitespace.Strip(row[column]), out decimal strike))
        {
            return null;
        }

        string tradingSymbol = Whitespace.Strip(row.GetValueOrDefault("TradingSymbol", ""));
        return (expiry, new ChainContract(exchange, token, tradingSymbol, strike, optionType));
    }

    /// <summary>The no-match error text; the same as the Python and JavaScript SDKs.</summary>
    private static string NoMatchMessage(RowCache.Index index, string exchange, string symbol, string expiry)
    {
        string first = symbol.Length > 0 ? symbol[..1] : "";
        List<string> similar = Similar(index, exchange, symbol, first);
        string quoted = Protocol.Json(first);
        string hint = similar.Count > 0
            ? "; option symbols of " + exchange + " starting with " + quoted + ": "
              + string.Join(", ", similar.Take(SimilarLimit))
            : "; no option symbol of " + exchange + " starts with " + quoted;

        return "no option contracts for symbol " + Protocol.Json(symbol) + " on " + exchange + " expiring " + expiry + hint;
    }
}
