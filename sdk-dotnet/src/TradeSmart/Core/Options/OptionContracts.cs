using System.Globalization;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Options;

/// <summary>
/// An option contract read from a script-master row (contract §10.4). Internal: the public
/// <see cref="TradeSmartOnline.Sdk.Models.OptionContract"/> is the option-chain wire model, a different type.
/// </summary>
/// <param name="Exchange">The row's <c>Exchange</c>, trimmed and upper-cased.</param>
/// <param name="Tradingsymbol">The row's <c>TradingSymbol</c>, trimmed.</param>
/// <param name="Token">The row's <c>Token</c>, trimmed (empty when absent).</param>
/// <param name="Symbol">The underlying <c>Symbol</c>, trimmed (letter case kept).</param>
/// <param name="Expiry">The expiry date.</param>
/// <param name="OptionType"><c>CE</c> or <c>PE</c>.</param>
/// <param name="Strike">The strike, its scale kept (<c>24000.00</c>).</param>
/// <param name="TickSize">The tick size, or <see langword="null"/> when blank or not a decimal.</param>
/// <param name="LotSize">The lot size (a fraction truncated), or <see langword="null"/> when blank or absent.</param>
internal sealed record OptionContract(
    string Exchange,
    string Tradingsymbol,
    string Token,
    string Symbol,
    DateOnly Expiry,
    string OptionType,
    decimal Strike,
    decimal? TickSize,
    int? LotSize);

/// <summary>The future an option's Black-76 price is taken from (contract §10.4).</summary>
/// <param name="Tradingsymbol">The future's <c>TradingSymbol</c>, trimmed.</param>
/// <param name="Token">The future's <c>Token</c>, trimmed (empty when absent).</param>
/// <param name="Expiry">The future's expiry date.</param>
/// <param name="SameExpiry">Whether it expires on the option's expiry date.</param>
internal sealed record UnderlyingFuture(string Tradingsymbol, string Token, DateOnly Expiry, bool SameExpiry);

/// <summary>
/// Option contract and underlying-future selection from script-master rows (contract §10.4; Python
/// <c>_option_contracts.py</c>): pure functions, no I/O. A refusal is an <see cref="ArgumentException"/> (the
/// contract's <c>ValueError</c>) naming the parameter; a message never carries a trading symbol, token or price, only
/// the underlying <c>Symbol</c>s a future was looked up by.
/// </summary>
internal static class OptionContracts
{
    /// <summary>The strike columns, in order: NFO and MCX write <c>StrikePrice</c>, BFO writes <c>Strike</c>.</summary>
    private static readonly string[] StrikeColumns = ["StrikePrice", "Strike"];

    /// <summary>
    /// The option row for <paramref name="tradingSymbol"/>: the first row whose <c>TradingSymbol</c> equals it (both
    /// trimmed, any case) and whose <c>Instrument</c> starts with <c>OPT</c>.
    /// </summary>
    /// <param name="rows">The script-master rows, in file order.</param>
    /// <param name="tradingSymbol">The option's trading symbol.</param>
    /// <returns>The contract.</returns>
    /// <exception cref="ArgumentException">
    /// The symbol is blank or no row matches (<paramref name="tradingSymbol"/>), or the matching row is malformed:
    /// blank <c>Symbol</c>, <c>OptionType</c> not CE/PE, a missing or unparseable <c>Expiry</c> or strike, a
    /// <c>LotSize</c> that is not a decimal or does not fit an <see cref="int"/> (<paramref name="rows"/>).
    /// </exception>
    public static OptionContract FindOption(IReadOnlyList<IReadOnlyDictionary<string, string>> rows, string tradingSymbol)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(tradingSymbol);
        string wanted = Normal(tradingSymbol);
        if (wanted.Length == 0)
        {
            throw new ArgumentException("tradingSymbol is required", nameof(tradingSymbol));
        }

        foreach (IReadOnlyDictionary<string, string> row in rows)
        {
            if (Normal(Cell(row, "TradingSymbol")) == wanted
                && Cell(row, "Instrument").ToUpperInvariant().StartsWith("OPT", StringComparison.Ordinal))
            {
                return ParseOption(row, nameof(rows));
            }
        }

        throw new ArgumentException("option contract not found in the script master", nameof(tradingSymbol));
    }

    /// <summary>
    /// The <c>Symbol</c>s to look the underlying future up by, in order: the option's own (trimmed, upper-cased), then,
    /// when it ends in <c>OPT</c> after a non-empty stem, the stem plus <c>FUT</c> (BFO files its SENSEX options under
    /// <c>BSXOPT</c> and their futures under <c>BSXFUT</c>).
    /// </summary>
    /// <param name="symbol">The option's <c>Symbol</c>.</param>
    /// <returns>One or two symbols.</returns>
    public static IReadOnlyList<string> FutureSymbols(string symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        string own = Normal(symbol);
        return own.Length > 3 && own.EndsWith("OPT", StringComparison.Ordinal)
            ? [own, own[..^3] + "FUT"]
            : [own];
    }

    /// <summary>
    /// The underlying future of <paramref name="option"/>: the same expiry, else the nearest later, else the nearest
    /// earlier; ties go to the first row in file order. A usable row has an <c>Instrument</c> starting <c>FUT</c>, the
    /// option's <c>Symbol</c> and <c>Exchange</c> (trimmed, any case), a non-blank <c>TradingSymbol</c> and a parseable
    /// <c>Expiry</c>. Only when no row of the option's own <c>Symbol</c> is usable are the rows of the
    /// <c>OPT</c>→<c>FUT</c> fallback (<see cref="FutureSymbols"/>) used.
    /// </summary>
    /// <param name="rows">The script-master rows, in file order.</param>
    /// <param name="option">The option.</param>
    /// <returns>The future.</returns>
    /// <exception cref="ArgumentException">
    /// The option's <c>Symbol</c> is blank (<paramref name="option"/>), or no usable future exists
    /// (<paramref name="rows"/>; the message names every symbol tried).
    /// </exception>
    public static UnderlyingFuture SelectFuture(IReadOnlyList<IReadOnlyDictionary<string, string>> rows, OptionContract option)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(option);
        IReadOnlyList<string> symbols = FutureSymbols(option.Symbol);
        if (symbols[0].Length == 0)
        {
            throw new ArgumentException("the option has a blank Symbol; cannot find its future", nameof(option));
        }

        string exchange = Normal(option.Exchange);
        List<(DateOnly Expiry, IReadOnlyDictionary<string, string> Row)> futures = [];
        foreach (string symbol in symbols)
        {
            futures = UsableFutures(rows, symbol, exchange);
            if (futures.Count > 0)
            {
                break;
            }
        }

        if (futures.Count == 0)
        {
            string tried = symbols.Count == 1 ? "" : " (tried " + string.Join(", ", symbols) + ")";
            throw new ArgumentException("no underlying future found for symbol " + symbols[0] + tried, nameof(rows));
        }

        DateOnly wanted = option.Expiry;
        (DateOnly Expiry, IReadOnlyDictionary<string, string> Row)? same = null;
        (DateOnly Expiry, IReadOnlyDictionary<string, string> Row)? later = null;
        (DateOnly Expiry, IReadOnlyDictionary<string, string> Row)? earlier = null;
        foreach ((DateOnly Expiry, IReadOnlyDictionary<string, string> Row) future in futures)
        {
            // Strict comparisons keep the first of rows that share an expiry.
            if (future.Expiry == wanted)
            {
                same ??= future;
            }
            else if (future.Expiry > wanted)
            {
                if (later is not { } l || future.Expiry < l.Expiry)
                {
                    later = future;
                }
            }
            else if (earlier is not { } e || future.Expiry > e.Expiry)
            {
                earlier = future;
            }
        }

        (DateOnly expiry, IReadOnlyDictionary<string, string> row) = same ?? later ?? earlier!.Value;
        return new UnderlyingFuture(
            Whitespace.Strip(Cell(row, "TradingSymbol")),
            Whitespace.Strip(Cell(row, "Token")),
            expiry,
            expiry == wanted);
    }

    /// <summary>
    /// A script-master expiry such as <c>26-NOV-2026</c> (Python <c>%d-%b-%Y</c> after <c>strip()</c> and
    /// <c>title()</c>; the invariant culture's month abbreviations, any letter case), or <see langword="null"/>.
    /// </summary>
    internal static DateOnly? ParseExpiry(string text) =>
        DateOnly.TryParseExact(
            TitleCase(Whitespace.Strip(text)), "d-MMM-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
            ? date
            : null;

    private static OptionContract ParseOption(IReadOnlyDictionary<string, string> row, string rowsName)
    {
        string symbol = Whitespace.Strip(Cell(row, "Symbol"));
        if (symbol.Length == 0)
        {
            throw Malformed("missing Symbol", rowsName);
        }

        if (!row.TryGetValue("OptionType", out string? optionTypeText))
        {
            throw Malformed("missing OptionType", rowsName);
        }

        string optionType = Normal(optionTypeText);
        if (optionType is not ("CE" or "PE"))
        {
            throw Malformed("OptionType is not CE or PE", rowsName);
        }

        if (!row.TryGetValue("Expiry", out string? expiryText))
        {
            throw Malformed("missing Expiry", rowsName);
        }

        if (ParseExpiry(expiryText) is not { } expiry)
        {
            throw Malformed("unparseable Expiry", rowsName);
        }

        string? column = Array.Find(StrikeColumns, row.ContainsKey);
        if (column is null)
        {
            throw Malformed("missing StrikePrice (or Strike)", rowsName);
        }

        if (ParseDecimal(row[column]) is not { } strike)
        {
            throw Malformed("invalid " + column, rowsName);
        }

        return new OptionContract(
            Normal(Cell(row, "Exchange")),
            Whitespace.Strip(Cell(row, "TradingSymbol")),
            Whitespace.Strip(Cell(row, "Token")),
            symbol,
            expiry,
            optionType,
            strike,
            ParseDecimal(Cell(row, "TickSize")),
            LotSize(Cell(row, "LotSize"), rowsName));
    }

    private static List<(DateOnly Expiry, IReadOnlyDictionary<string, string> Row)> UsableFutures(
        IReadOnlyList<IReadOnlyDictionary<string, string>> rows, string symbol, string exchange)
    {
        List<(DateOnly Expiry, IReadOnlyDictionary<string, string> Row)> futures = [];
        foreach (IReadOnlyDictionary<string, string> row in rows)
        {
            if (Normal(Cell(row, "Symbol")) == symbol
                && Cell(row, "Instrument").ToUpperInvariant().StartsWith("FUT", StringComparison.Ordinal)
                && Normal(Cell(row, "Exchange")) == exchange
                && !Whitespace.IsBlank(Cell(row, "TradingSymbol"))
                && row.TryGetValue("Expiry", out string? expiryText)
                && ParseExpiry(expiryText) is { } expiry)
            {
                futures.Add((expiry, row));
            }
        }

        return futures;
    }

    /// <summary>Decimal text in the contract's grammar (trimmed), or <see langword="null"/> when blank or not a decimal.</summary>
    private static decimal? ParseDecimal(string text) =>
        Decimals.TryParse(Whitespace.Strip(text), out decimal value) ? value : null;

    /// <summary>A lot size: blank is <see langword="null"/>; a fraction truncates toward zero.</summary>
    /// <exception cref="ArgumentException">Not a decimal, or beyond <see cref="int"/>.</exception>
    private static int? LotSize(string text, string rowsName)
    {
        if (Whitespace.IsBlank(text))
        {
            return null;
        }

        if (ParseDecimal(text) is not { } value)
        {
            throw Malformed("invalid LotSize", rowsName);
        }

        decimal whole = decimal.Truncate(value);
        if (whole < int.MinValue || whole > int.MaxValue)
        {
            throw Malformed("invalid LotSize", rowsName);
        }

        return (int)whole;
    }

    /// <summary>Python's <c>str.title()</c> for the ASCII letters an expiry has: upper after a non-letter, else lower.</summary>
    /// <remarks>
    /// Kept for parity with Python's <c>strptime(text.strip().title(), "%d-%b-%Y")</c>: .NET's <c>MMM</c> match already
    /// ignores letter case, so it does not change which expiries parse.
    /// </remarks>
    private static string TitleCase(string text)
    {
        return string.Create(text.Length, text, static (span, source) =>
        {
            bool previousIsLetter = false;
            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                span[i] = char.IsAsciiLetter(c) ? (previousIsLetter ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)) : c;
                previousIsLetter = char.IsLetter(c);
            }
        });
    }

    private static ArgumentException Malformed(string why, string rowsName) =>
        new("malformed instrument row for the option: " + why, rowsName);

    private static string Cell(IReadOnlyDictionary<string, string> row, string key) =>
        row.TryGetValue(key, out string? value) ? value : "";

    /// <summary>Trimmed (Python <c>str.strip()</c>) and upper-cased (invariant).</summary>
    private static string Normal(string text) => Whitespace.Strip(text).ToUpperInvariant();
}
