using System.Collections.Frozen;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Wire;

/// <summary>What the guards know about one endpoint name (contract §2.5).</summary>
/// <param name="Endpoint">The name to send: the documented spelling of a known name, else the trimmed name as given.</param>
/// <param name="StateChanging">
/// Whether the name itself is state-changing (never retried); a caller may still mark any call state-changing.
/// </param>
/// <param name="RateGroup">
/// <see cref="RequestNames.OrdersGroup"/>, <see cref="RequestNames.QuotesGroup"/>,
/// <see cref="RequestNames.TpSeriesGroup"/>, <see cref="RequestNames.OptionChainGroup"/>, or <see langword="null"/>
/// for no client-side limit.
/// </param>
internal sealed record CanonicalName(string Endpoint, bool StateChanging, string? RateGroup)
{
    /// <summary>
    /// The success words of <see cref="Endpoint"/> as data, sorted (contract §4.2.1): <c>Ok</c>, except the GTT and OCO
    /// writes (one word each, compared ignoring letter case) and the iceberg writes (<c>true</c>, exact). The
    /// table and the classification live in <see cref="SuccessWords"/> and the classifier.
    /// </summary>
    public IReadOnlyList<string> SuccessStats => SuccessWords.StatsOf(Endpoint);

    /// <summary>
    /// The field a success of <see cref="Endpoint"/> must carry as a non-blank string: <c>al_id</c> for the GTT and OCO
    /// writes, else <see langword="null"/>.
    /// </summary>
    public string? AckField => SuccessWords.AckField(Endpoint);
}

/// <summary>
/// Endpoint names for the low-level <c>Request()</c> (contract §2.5): the name rules that keep the safety and
/// rate-limit guards from being bypassed by another spelling.
/// </summary>
internal static class RequestNames
{
    /// <summary>The rate group of <c>PlaceOrder</c>, <c>PlaceMultiOrder</c>, <c>ModifyOrder</c>, <c>CancelOrder</c> and <c>ExitSNOOrder</c> (§3.4 "orders"; named <c>place_order</c> before 2026-12-05).</summary>
    public const string OrdersGroup = "orders";

    /// <summary>The rate group of <c>GetQuotes</c> and <c>GetQuotesMultiple</c>.</summary>
    public const string QuotesGroup = "quotes";

    /// <summary>The rate group of <c>TPSeries</c>.</summary>
    public const string TpSeriesGroup = "tpseries";

    /// <summary>The rate group of <c>GetOptionChain</c>: a fixed limit, not a <c>ClientConfig</c> setting.</summary>
    public const string OptionChainGroup = "option_chain";

    /// <summary>The names that change state or credentials: never retried, whatever the caller's flag.</summary>
    private static readonly FrozenSet<string> StateChangingNames = FrozenSet.Create(
        StringComparer.Ordinal,
        "PlaceOrder",
        "PlaceMultiOrder",
        "ModifyOrder",
        "CancelOrder",
        "ExitSNOOrder",
        "GenAcsTok",
        "PlaceGTTOrder",
        "ModifyGTTOrder",
        "CancelGTTOrder",
        "PlaceOCOOrder",
        "ModifyOCOOrder",
        "CancelOCOOrder",
        "PlaceIceBergOrder",
        "ModifyIceBergOrder",
        "CancelIceBergOrder");

    private static readonly FrozenDictionary<string, string> RateGroups = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["PlaceOrder"] = OrdersGroup,
        ["PlaceMultiOrder"] = OrdersGroup,
        ["ModifyOrder"] = OrdersGroup,
        ["CancelOrder"] = OrdersGroup,
        ["ExitSNOOrder"] = OrdersGroup,
        ["GetQuotes"] = QuotesGroup,
        ["GetQuotesMultiple"] = QuotesGroup,
        ["TPSeries"] = TpSeriesGroup,
        ["GetOptionChain"] = OptionChainGroup,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The documented spelling of every name the guards know, matched ignoring ASCII letter case.</summary>
    private static readonly FrozenDictionary<string, string> Spellings = StateChangingNames
        .Concat(RateGroups.Keys)
        .Distinct(StringComparer.Ordinal)
        .ToFrozenDictionary(name => name, name => name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="canonical"/> (a documented spelling) is one of the state-changing names.</summary>
    /// <param name="canonical">An endpoint name as <see cref="Canonical"/> returns it.</param>
    /// <returns><see langword="true"/> for <c>PlaceOrder</c>, ..., <c>GenAcsTok</c>, the GTT, OCO and iceberg writes.</returns>
    public static bool IsStateChanging(string canonical) => StateChangingNames.Contains(canonical);

    /// <summary>
    /// Normalises a <c>Request()</c> endpoint name: surrounding whitespace (Python's <c>str.strip()</c>) and then
    /// surrounding slashes are removed, the rest must be ASCII letters only, and a known name matches ignoring letter
    /// case and takes its documented spelling (<c>" /placeorder/ "</c> → <c>PlaceOrder</c>); any other name is kept as
    /// given (<c>limits</c> stays <c>limits</c>).
    /// </summary>
    /// <param name="endpoint">The name the caller passed.</param>
    /// <returns>The name to send and what the guards know about it.</returns>
    /// <exception cref="ConfigurationException">
    /// The name is not ASCII letters only after trimming; the message does not repeat the name.
    /// </exception>
    public static CanonicalName Canonical(string endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        string name = Whitespace.Strip(endpoint).Trim('/');
        if (name.Length == 0 || !name.All(char.IsAsciiLetter))
        {
            throw new ConfigurationException(
                "endpoint must be a TradeSmart endpoint name made of ASCII letters only (for example 'Limits'), "
                + "without slashes, dots or spaces");
        }

        string canonical = Spellings.TryGetValue(name, out string? known) ? known : name;
        return new CanonicalName(
            canonical,
            StateChangingNames.Contains(canonical),
            RateGroups.TryGetValue(canonical, out string? group) ? group : null);
    }
}
