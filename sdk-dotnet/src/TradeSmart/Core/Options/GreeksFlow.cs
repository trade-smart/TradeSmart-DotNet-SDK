using System.Globalization;
using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Core.Streaming.Chain;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Params;
using GreeksResult = TradeSmartOnline.Sdk.Greeks.Greeks;
using OptionGreeksResult = TradeSmartOnline.Sdk.Greeks.OptionGreeks;
using OptionPricing = TradeSmartOnline.Sdk.Greeks.OptionPricing;

namespace TradeSmartOnline.Sdk.Core.Options;

/// <summary>
/// The non-I/O steps of <c>OptionGreeks</c> (contract §10.7; Python <c>_option_contracts.py</c>'s client assembly):
/// the step 0 checks, the plan (option, model, future), the expired check and the result. The client's derived
/// endpoints fetch the script master and the quotes and hand them here. The Greeks maths take and give
/// <see cref="double"/>s, so the rates and given prices live here as doubles, off the wire path; quoted prices arrive as
/// the quote's <see cref="decimal"/>s.
/// </summary>
internal static class GreeksFlow
{
    /// <summary>The Black-76 model name.</summary>
    public const string Black76 = "black76";

    /// <summary>The Black-Scholes-Merton model name.</summary>
    public const string Bsm = "bsm";

    /// <summary>
    /// Step 0 (§10.7): the rate and the dividend yield finite, then each price absent or a number, then the expiry
    /// time. Nothing is read or sent before this.
    /// </summary>
    /// <param name="options">The options; <see langword="null"/> for the defaults.</param>
    /// <returns>The checked inputs.</returns>
    /// <exception cref="ArgumentException">Naming the first failing parameter (a price's message never has its value).</exception>
    public static Inputs Check(OptionGreeksParams? options)
    {
        options ??= new OptionGreeksParams();
        double rate = Finite(options.Rate ?? OptionPricing.DefaultRate, "rate");
        double dividendYield = Finite(options.DividendYield ?? OptionPricing.DefaultDividendYield, "dividendYield");
        double? optionPrice = Price(options.OptionPrice, "optionPrice");
        double? underlyingPrice = Price(options.UnderlyingPrice, "underlyingPrice");
        double? spotPrice = Price(options.SpotPrice, "spotPrice");
        TimeOnly? expiryTime = options.ExpiryTime is null ? null : ClockTime(options.ExpiryTime, "expiryTime");
        return new Inputs(
            rate,
            dividendYield,
            options.OptionPrice.HasValue,
            optionPrice,
            options.UnderlyingPrice.HasValue,
            underlyingPrice,
            options.SpotPrice.HasValue,
            spotPrice,
            expiryTime);
    }

    /// <summary>The exchange code, the trading symbol and step 2's refusal: all before the script master is read.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="tradingSymbol">The option's trading symbol.</param>
    /// <param name="options">The checked inputs.</param>
    /// <returns>The exchange code.</returns>
    /// <exception cref="ArgumentException">An unknown exchange, or a spot and an underlying price together.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="tradingSymbol"/> is <see langword="null"/>.</exception>
    public static string Start(Exchange exchange, string tradingSymbol, Inputs options)
    {
        string code = ScriptMaster.ExchangeCode(exchange);
        ArgumentNullException.ThrowIfNull(tradingSymbol);
        if (options.SpotGiven && options.UnderlyingGiven)
        {
            throw new ArgumentException(
                "pass spotPrice (Black-Scholes-Merton) or underlyingPrice (Black-76), not both", nameof(options));
        }

        return code;
    }

    /// <summary>
    /// The option (§10.4) and the model: Black-Scholes-Merton on a given spot, else Black-76; the underlying future is
    /// selected only when no price was given for it.
    /// </summary>
    /// <param name="index">The exchange's script-master index.</param>
    /// <param name="code">The exchange code.</param>
    /// <param name="tradingSymbol">The option's trading symbol.</param>
    /// <param name="inputs">The checked inputs.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="ArgumentException">An unknown or malformed option, or no usable future.</exception>
    public static Plan PlanOf(RowCache.Index index, string code, string tradingSymbol, Inputs inputs)
    {
        OptionContract option = OptionContracts.FindOption(index.OptionRows(tradingSymbol), tradingSymbol);
        if (inputs.SpotGiven)
        {
            return new Plan(code, option, null, Bsm);
        }

        UnderlyingFuture? future = inputs.UnderlyingGiven ? null : OptionContracts.SelectFuture(FutureRows(index, option), option);
        return new Plan(code, option, future, Black76);
    }

    /// <summary>Whether the option's expiry instant is at or before <paramref name="now"/> (step 3).</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="inputs">The checked inputs (the expiry time).</param>
    /// <param name="now">The instant of the call.</param>
    /// <returns><see langword="true"/> once expired.</returns>
    /// <exception cref="ArgumentException">An exchange without a known close and no expiry time.</exception>
    public static bool HasExpired(Plan plan, Inputs inputs, DateTimeOffset now) =>
        ExpiryInstants.HasExpired(plan.Exchange, plan.Option.Expiry, inputs.ExpiryTime, now);

    /// <summary>
    /// Step 6 (§10.3, §10.5): the prices (a given one, else the quoted one), the forward, the Greeks and the result
    /// fields.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="inputs">The checked inputs.</param>
    /// <param name="optionQuote">The option's quoted last price, or <see langword="null"/> (not quoted, or none).</param>
    /// <param name="futureQuote">
    /// The selected future's quoted last price, or <see langword="null"/> (none, or a contract-specific failure after
    /// expiry).
    /// </param>
    /// <param name="now">The instant of the call (read once, before the quotes).</param>
    /// <returns>The result.</returns>
    /// <exception cref="ArgumentException">The carry factor overflows (<c>rate</c>), or the option's row is unusable.</exception>
    public static OptionGreeksResult Result(
        Plan plan, Inputs inputs, decimal? optionQuote, decimal? futureQuote, DateTimeOffset now)
    {
        OptionContract option = plan.Option;
        double? optionPrice = inputs.OptionGiven ? inputs.OptionPrice : AsDouble(optionQuote);
        double? underlying = inputs.SpotGiven ? inputs.SpotPrice
            : plan.Future is not null ? AsDouble(futureQuote)
            : inputs.UnderlyingPrice;
        DateTimeOffset expiry = ExpiryInstants.Instant(plan.Exchange, option.Expiry, inputs.ExpiryTime);
        double years = Carry.YearsBetween(now, expiry);
        bool black76 = plan.Model == Black76;
        double? forward = null;
        if (black76)
        {
            forward = underlying;
            if (forward is { } price && plan.Future is { } future)
            {
                double carried = Carry.OptionForward(
                    plan.Exchange, option.Expiry, future.Expiry, price, inputs.Rate, inputs.DividendYield, now, inputs.ExpiryTime).Value;
                forward = double.IsFinite(carried) ? carried : null;
            }
        }

        GreeksResult greeks = OptionPricing.GreeksFromPrice(
            optionPrice,
            black76 ? forward : underlying,
            (double)option.Strike,
            years,
            inputs.Rate,
            option.OptionType,
            plan.Model,
            inputs.DividendYield,
            option.TickSize is { } tick ? (double)tick : 0.0);
        return new OptionGreeksResult(
            greeks.Price,
            greeks.Iv,
            greeks.Delta,
            greeks.Gamma,
            greeks.Theta,
            greeks.Vega,
            greeks.Rho,
            greeks.Status,
            greeks.YearsToExpiry,
            option.Tradingsymbol,
            optionPrice,
            plan.Future?.Tradingsymbol,
            underlying,
            forward,
            plan.Future?.SameExpiry,
            plan.Model,
            inputs.Rate,
            inputs.DividendYield,
            expiry,
            now.ToOffset(FieldTypes.Ist));
    }

    /// <summary>The future rows of the option's <c>Symbol</c>, then of its <c>OPT</c>→<c>FUT</c> fallback, in file order.</summary>
    private static List<IReadOnlyDictionary<string, string>> FutureRows(RowCache.Index index, OptionContract option) =>
        [.. OptionContracts.FutureSymbols(option.Symbol).SelectMany(symbol => index.FutureRows(symbol, option.Exchange))];

    private static double? AsDouble(decimal? value) => value is { } number ? (double)number : null;

    /// <summary>A finite rate; else <see cref="ArgumentException"/> naming it with its value (a rate is not a price).</summary>
    private static double Finite(double value, string name) =>
        double.IsFinite(value)
            ? value
            : throw new ArgumentException(
                name + " must be a finite number, got " + value.ToString("R", CultureInfo.InvariantCulture), name);

    /// <summary>
    /// A given price as a <see cref="double"/>: <see langword="null"/> when absent, NaN or infinite; refused (naming the
    /// parameter, never the value) when it is <c>default</c> or text outside the decimal grammar.
    /// </summary>
    private static double? Price(PriceInput? input, string name)
    {
        if (input is not { } price)
        {
            return null;
        }

        switch (price.Kind)
        {
            case PriceInput.Form.Decimal:
                return (double)price.Number;
            case PriceInput.Form.Integer:
                return price.Integer;
            case PriceInput.Form.Double:
                return double.IsFinite(price.Binary) ? price.Binary : null;
            case PriceInput.Form.Text:
                return Decimals.TryParse(Whitespace.Strip(price.Text!), out decimal number)
                    ? (double)number
                    : throw new ArgumentException(name + " must be a finite number, got text that is not a decimal number", name);
            default:
                throw new ArgumentException(
                    name + " must be a finite number, got no value (a default PriceInput or null text)", name);
        }
    }

    /// <summary><c>HH:MM</c> or <c>HH:MM:SS</c> in ASCII digits, a valid 24-hour time; else refused.</summary>
    private static TimeOnly ClockTime(string text, string name)
    {
        bool shape = text.Length is 5 or 8
            && IsDigit(text, 0) && IsDigit(text, 1) && text[2] == ':' && IsDigit(text, 3) && IsDigit(text, 4)
            && (text.Length == 5 || (text[5] == ':' && IsDigit(text, 6) && IsDigit(text, 7)));
        if (shape)
        {
            int hour = Number(text, 0);
            int minute = Number(text, 3);
            int second = text.Length == 8 ? Number(text, 6) : 0;
            if (hour <= 23 && minute <= 59 && second <= 59)
            {
                return new TimeOnly(hour, minute, second);
            }
        }

        throw new ArgumentException(name + " must be HH:MM[:SS] in IST", name);

        static bool IsDigit(string s, int at) => char.IsAsciiDigit(s[at]);
        static int Number(string s, int at) => ((s[at] - '0') * 10) + (s[at + 1] - '0');
    }

    /// <summary>The checked inputs of <c>OptionGreeks</c>: a price is "given" even when it counts as no price (NaN).</summary>
    /// <param name="Rate">The rate.</param>
    /// <param name="DividendYield">The dividend yield.</param>
    /// <param name="OptionGiven">Whether an option price was given (then the option is not quoted).</param>
    /// <param name="OptionPrice">The given option price, or <see langword="null"/>.</param>
    /// <param name="UnderlyingGiven">Whether an underlying price was given (then no future is selected).</param>
    /// <param name="UnderlyingPrice">The given underlying price, or <see langword="null"/>.</param>
    /// <param name="SpotGiven">Whether a spot was given (Black-Scholes-Merton).</param>
    /// <param name="SpotPrice">The given spot, or <see langword="null"/>.</param>
    /// <param name="ExpiryTime">The expiry time, or <see langword="null"/> for the close.</param>
    internal sealed record Inputs(
        double Rate,
        double DividendYield,
        bool OptionGiven,
        double? OptionPrice,
        bool UnderlyingGiven,
        double? UnderlyingPrice,
        bool SpotGiven,
        double? SpotPrice,
        TimeOnly? ExpiryTime);

    /// <summary>What <c>OptionGreeks</c> fetches: the future is quoted when one was selected.</summary>
    /// <param name="Exchange">The exchange code.</param>
    /// <param name="Option">The option.</param>
    /// <param name="Future">The selected future, or <see langword="null"/> (a price was given for the underlying).</param>
    /// <param name="Model"><see cref="Black76"/> or <see cref="Bsm"/>.</param>
    internal sealed record Plan(string Exchange, OptionContract Option, UnderlyingFuture? Future, string Model);
}
