using System.Globalization;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Core.Slicing;

/// <summary>
/// The checks and the plan of a sliced order (contract §5.7; Python <c>_slicing.py</c>): pure functions, no I/O.
/// Quantities are in trade units on every exchange, MCX included (a whole multiple of the lot size); the freeze
/// quantity (<c>GetSecurityInfo</c> <c>frzqty</c>) and the lot size are in the same units. A refusal is
/// <see cref="ArgumentException"/> (Python's <c>ValueError</c>) unless stated; no message names a symbol or a price
/// (§13).
/// </summary>
internal static class SlicePlanner
{
    /// <summary>The orders rate group (contract §3.4), for the messages.</summary>
    private const string Orders = "place_order";

    /// <summary>
    /// The largest quantity one slice may carry: <c>floor(frzqty / lot) * lot</c> (a slice may equal <c>frzqty</c>).
    /// <paramref name="maxSliceQuantity"/> lowers it, never raises it, and must be a whole number of lots. A freeze
    /// quantity of <see langword="null"/> or at most 0 is unknown: <paramref name="maxSliceQuantity"/> is then required.
    /// </summary>
    /// <param name="lotSize">The lot size.</param>
    /// <param name="freezeQuantity">The freeze quantity, or <see langword="null"/>.</param>
    /// <param name="maxSliceQuantity">The caller's cap, or <see langword="null"/>.</param>
    /// <returns>The largest slice.</returns>
    /// <exception cref="ArgumentException">
    /// An invalid argument, an unknown freeze quantity without a cap, or a largest slice below one lot.
    /// </exception>
    public static long MaxSliceSize(long lotSize, long? freezeQuantity, long? maxSliceQuantity)
    {
        if (lotSize < 1)
        {
            throw new ArgumentException(Invariant($"lot size must be at least 1, got {lotSize}"), nameof(lotSize));
        }

        if (maxSliceQuantity is { } cap)
        {
            Positive(cap, "MaxSliceQuantity", nameof(maxSliceQuantity));
            if (cap % lotSize != 0)
            {
                throw new ArgumentException(
                    Invariant($"MaxSliceQuantity {cap} is not a whole number of lots (lot size {lotSize})"),
                    nameof(maxSliceQuantity));
            }
        }

        if (freezeQuantity is not { } freeze || freeze <= 0)
        {
            return maxSliceQuantity ?? throw new ArgumentException(
                "freeze quantity unknown for this contract: pass MaxSliceQuantity", nameof(freezeQuantity));
        }

        long lots = freeze / lotSize;
        if (lots < 1)
        {
            throw new ArgumentException(
                Invariant($"freeze quantity {freeze} is below one lot (lot size {lotSize})"), nameof(freezeQuantity));
        }

        long largest = lots * lotSize;
        return maxSliceQuantity is { } limit ? Math.Min(largest, limit) : largest;
    }

    /// <summary>
    /// Splits <paramref name="quantity"/> into slices: as many full slices as fit, then the remainder. A quantity at or
    /// below the largest slice is one slice.
    /// </summary>
    /// <param name="quantity">The quantity, a whole number of lots.</param>
    /// <param name="lotSize">The lot size.</param>
    /// <param name="freezeQuantity">The freeze quantity, or <see langword="null"/>.</param>
    /// <param name="maxSliceQuantity">The caller's cap, or <see langword="null"/>.</param>
    /// <param name="maxSlices">The most slices allowed.</param>
    /// <returns>The slices, in order (read-only).</returns>
    /// <exception cref="ArgumentException">
    /// An invalid argument, a slice size that cannot be found (<see cref="MaxSliceSize"/>) or more slices than
    /// <paramref name="maxSlices"/>.
    /// </exception>
    public static IReadOnlyList<long> Plan(
        long quantity, long lotSize, long? freezeQuantity, long? maxSliceQuantity, int maxSlices)
    {
        Positive(quantity, "Quantity", nameof(quantity));
        Positive(maxSlices, "MaxSlices", nameof(maxSlices));
        long size = MaxSliceSize(lotSize, freezeQuantity, maxSliceQuantity);
        if (quantity % lotSize != 0)
        {
            throw new ArgumentException(
                Invariant($"quantity {quantity} is not a whole number of lots (lot size {lotSize})"), nameof(quantity));
        }

        long full = quantity / size;
        long remainder = quantity % size;
        long count = full + (remainder == 0 ? 0 : 1);
        if (count > maxSlices)
        {
            throw new ArgumentException(
                Invariant(
                    $"quantity {quantity} needs {count} slices of at most {size}, more than MaxSlices={maxSlices}; pass MaxSlices = {count} or more to allow it"),
                nameof(maxSlices));
        }

        long[] slices = new long[count];
        Array.Fill(slices, size, 0, (int)full);
        if (remainder != 0)
        {
            slices[^1] = remainder;
        }

        return Array.AsReadOnly(slices);
    }

    /// <summary>Refuses bad sizes and a missing trading symbol before any request.</summary>
    /// <param name="quantity">The quantity.</param>
    /// <param name="maxSliceQuantity">The cap, or <see langword="null"/>.</param>
    /// <param name="maxSlices">The most slices allowed.</param>
    /// <param name="tradingsymbol">The trading symbol.</param>
    /// <exception cref="ArgumentException">One is missing or invalid.</exception>
    public static void CheckArguments(long? quantity, long? maxSliceQuantity, int maxSlices, string? tradingsymbol)
    {
        if (quantity is not { } q)
        {
            throw new ArgumentException("Quantity must be an integer of at least 1, got none", nameof(quantity));
        }

        Positive(q, "Quantity", nameof(quantity));
        Positive(maxSlices, "MaxSlices", nameof(maxSlices));
        if (maxSliceQuantity is { } cap)
        {
            Positive(cap, "MaxSliceQuantity", nameof(maxSliceQuantity));
        }

        if (tradingsymbol is null || Whitespace.IsBlank(tradingsymbol))
        {
            throw new ArgumentException("Tradingsymbol must be a non-empty string", nameof(tradingsymbol));
        }
    }

    /// <summary>The script-master row's <c>Token</c> (trimmed) and <c>LotSize</c> (a whole number of at least 1).</summary>
    /// <param name="row">The row, or <see langword="null"/> when there is none.</param>
    /// <param name="exchange">The exchange code (for the message).</param>
    /// <returns>The contract.</returns>
    /// <exception cref="ArgumentException">No row, or no token or usable lot size.</exception>
    public static Contract ContractOf(IReadOnlyDictionary<string, string>? row, string exchange)
    {
        if (row is null)
        {
            throw new ArgumentException("the trading symbol is not in the " + exchange + " script master", nameof(row));
        }

        string token = Whitespace.Strip(row.GetValueOrDefault("Token", ""));
        string text = Whitespace.Strip(row.GetValueOrDefault("LotSize", ""));
        long lot = decimal.TryParse(
                text,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture,
                out decimal number)
            && number >= 1 && number <= long.MaxValue && number == decimal.Truncate(number)
                ? (long)number
                : 0;
        if (token.Length == 0 || lot < 1)
        {
            throw new ArgumentException(
                "the trading symbol has no usable token or lot size in the " + exchange + " script master", nameof(row));
        }

        return new Contract(token, lot);
    }

    /// <summary>
    /// The freeze quantity of <c>SecurityInfo()</c> (<see langword="null"/> when absent; one that is not an integer
    /// already failed the read with <see cref="ResponseParseException"/>). Its lot size (<c>ls</c>), when present, must
    /// equal the script master's.
    /// </summary>
    /// <param name="info">The security info.</param>
    /// <param name="lotSize">The script master's lot size.</param>
    /// <returns>The freeze quantity, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentException">The lot sizes differ (stale data).</exception>
    public static long? FreezeQuantity(SecurityInfo info, long lotSize)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (info.LotSize is { } ls && ls != lotSize)
        {
            throw new ArgumentException(
                Invariant(
                    $"lot size differs: SecurityInfo() says {ls}, the script master {lotSize} (stale data; refresh with DownloadInstruments and Force = true)"),
                nameof(info));
        }

        return info.Frzqty;
    }

    /// <summary>The disclosed quantity may not exceed the smallest slice.</summary>
    /// <param name="disclosedQuantity">The disclosed quantity, or <see langword="null"/>.</param>
    /// <param name="slices">The slices.</param>
    /// <exception cref="ArgumentException">It does.</exception>
    public static void CheckDisclosedQuantity(long? disclosedQuantity, IReadOnlyList<long> slices)
    {
        long smallest = slices.Min();
        if (disclosedQuantity is { } disclosed && disclosed > smallest)
        {
            throw new ArgumentException(
                Invariant($"DisclosedQuantity {disclosed} is larger than the smallest slice {smallest}"),
                nameof(disclosedQuantity));
        }
    }

    /// <summary>
    /// Refuses slices the client-side order limiter (contract §3.4) would always stop part-way: more than
    /// <c>OrderRateLimitPerMinute</c>, or more than <c>OrderRateLimitPerSecond</c> while <c>RateLimitMode</c> is
    /// <c>raise</c> or <c>OrderRateLimitMaxWait</c> is below 1.0.
    /// </summary>
    /// <param name="sliceCount">The number of slices.</param>
    /// <param name="config">The client's configuration.</param>
    /// <exception cref="ConfigurationException">They would be stopped; nothing was sent.</exception>
    public static void CheckOrderRateFit(int sliceCount, ClientConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        int perMinute = config.OrderRateLimitPerMinute;
        if (sliceCount > perMinute)
        {
            throw new ConfigurationException(Invariant(
                $"PlaceSlicedOrder: {sliceCount} slices are more than order_rate_limit_per_minute={perMinute}, so the client-side rate limit could never send them all within one minute; nothing was sent. Raise order_rate_limit_per_minute (at most 600) or send fewer slices"));
        }

        int perSecond = config.OrderRateLimitPerSecond;
        if (sliceCount <= perSecond)
        {
            return;
        }

        string reason;
        if (config.RateLimitMode == "raise")
        {
            reason = "rate_limit_mode=\"raise\" never waits for the next second";
        }
        else if (config.OrderRateLimitMaxWait < 1.0)
        {
            reason = Invariant($"order_rate_limit_max_wait={config.OrderRateLimitMaxWait} is below the 1 second window");
        }
        else
        {
            return;
        }

        throw new ConfigurationException(Invariant(
            $"PlaceSlicedOrder: {sliceCount} slices are more than order_rate_limit_per_second={perSecond} and {reason}, so the client-side rate limit would stop the order after {perSecond} slices; nothing was sent. Use rate_limit_mode=\"wait\" with order_rate_limit_max_wait of at least 1.0, or send fewer slices"));
    }

    /// <summary>
    /// Refuses slices the current minute has no room for: <c>raise</c> mode never waits, and a wait above
    /// <c>OrderRateLimitMaxWait</c> is longer than the limiter would wait, so the order would stop part-way. When the
    /// room frees within that wait the order goes ahead and the limiter waits as usual.
    /// </summary>
    /// <param name="wait">The wait until every slice fits the per-minute window, or <see langword="null"/> for never.</param>
    /// <param name="config">The client's configuration.</param>
    /// <exception cref="RateLimitException">
    /// No room (endpoint <c>PlaceOrder</c>, no HTTP status, <see cref="RateLimitException.RetryAfter"/> the wait);
    /// nothing was sent.
    /// </exception>
    public static void CheckOrderRoom(TimeSpan? wait, ClientConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (wait is { } room && room <= TimeSpan.Zero)
        {
            return;
        }

        bool tooLong = wait is not { } needed || needed.TotalSeconds > config.OrderRateLimitMaxWait;
        if (config.RateLimitMode == "raise" || tooLong)
        {
            throw new RateLimitException(
                Invariant($"client-side rate limit for {Orders} ({config.OrderRateLimitPerMinute} per minute)"),
                "PlaceOrder",
                httpStatus: null,
                emsg: null,
                requestTime: null,
                raw: null,
                retryAfter: wait);
        }
    }

    private static void Positive(long value, string name, string parameter)
    {
        if (value < 1)
        {
            throw new ArgumentException(Invariant($"{name} must be an integer of at least 1, got {value}"), parameter);
        }
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>A script-master contract: its <c>Token</c> and <c>LotSize</c>.</summary>
    /// <param name="Token">The token, trimmed.</param>
    /// <param name="LotSize">The lot size, at least 1.</param>
    internal readonly record struct Contract(string Token, long LotSize);
}
