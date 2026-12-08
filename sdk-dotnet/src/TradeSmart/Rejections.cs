namespace TradeSmartOnline.Sdk;

/// <summary>
/// Reads the reason of an order refusal (contract §4.2.2): for an order-book row's <c>rejreason</c>, which carries the
/// same texts as the error's <c>emsg</c> when a refusal comes after an acknowledged place, or any message.
/// </summary>
public static class Rejections
{
    /// <summary>The kind returned for a price-band or circuit-limit refusal.</summary>
    internal const string PriceBand = "price_band";

    /// <summary>The markers of a price-band refusal, upper case, from observed texts (contract §4.2.2).</summary>
    private static readonly string[] PriceBandMarkers =
        ["LPP RANGE", "BEYOND LPP LIMIT", "CHECK CIRCUIT LIMIT", "BEYOND CIRCUIT LIMITS"];

    /// <summary>
    /// Classifies a refusal text: <c>price_band</c> when it holds one of the markers <c>LPP RANGE</c>,
    /// <c>BEYOND LPP LIMIT</c>, <c>CHECK CIRCUIT LIMIT</c> or <c>BEYOND CIRCUIT LIMITS</c>, else <see langword="null"/>.
    /// Only the ASCII letter case is ignored (<c>a</c> to <c>z</c> equal <c>A</c> to <c>Z</c>); every other character
    /// matches only itself, so a look-alike such as the dotless i is no match, whatever the machine's culture. Never
    /// throws.
    /// </summary>
    /// <param name="text">The text, or <see langword="null"/> (none).</param>
    /// <returns><c>"price_band"</c>, or <see langword="null"/> when the text holds no marker, is empty or is <see langword="null"/>.</returns>
    public static string? Kind(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        string folded = string.Create(text.Length, text, static (span, source) =>
        {
            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                span[i] = c is >= 'a' and <= 'z' ? (char)(c - ('a' - 'A')) : c;
            }
        });

        foreach (string marker in PriceBandMarkers)
        {
            if (folded.Contains(marker, StringComparison.Ordinal))
            {
                return PriceBand;
            }
        }

        return null;
    }

    /// <summary>Whether a refusal of <paramref name="endpoint"/> (canonical name) may be a <see cref="Errors.PriceBandException"/>.</summary>
    internal static bool IsPriceBandEndpoint(string endpoint) =>
        endpoint is "PlaceOrder" or "PlaceMultiOrder" or "ModifyOrder" or "ExitSNOOrder";
}
