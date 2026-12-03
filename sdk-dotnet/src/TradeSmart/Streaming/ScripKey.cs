using TradeSmartOnline.Sdk.Core.Streaming;

namespace TradeSmartOnline.Sdk.Streaming;

/// <summary>
/// One stream instrument: an exchange and a token, written <c>EXCH|TOKEN</c> on the wire (contract §9.2).
/// </summary>
/// <remarks>
/// The exchange is accepted in any case and with surrounding whitespace, and is kept as the exchange's upper-case wire
/// code (<c>new ScripKey(" nse ", "22")</c> is <c>NSE|22</c>); it must be a known exchange. The token must be
/// non-empty, without <c>|</c>, <c>#</c> or whitespace. An invalid key is a
/// <see cref="Errors.RequestValidationException"/> for the field <c>instruments.0</c>, whose message never contains the
/// value. The <see langword="default"/> value holds no instrument and is refused wherever an instrument is expected.
/// </remarks>
/// <param name="Exchange">The exchange, in any case (kept as its wire code, such as <c>NSE</c>).</param>
/// <param name="Token">The instrument token, such as <c>22</c>.</param>
public readonly record struct ScripKey(string Exchange, string Token)
{
    /// <summary>The exchange's wire code, such as <c>NSE</c>.</summary>
    public string Exchange { get; } = ScripKeys.CheckedExchange(Exchange, 0);

    /// <summary>The instrument token, such as <c>22</c>.</summary>
    public string Token { get; } = ScripKeys.CheckedToken(Token, 0);

    /// <summary>Parses one <c>EXCH|TOKEN</c> key, such as <c>"NSE|22"</c> or <c>"nse|22"</c> (split at the first <c>|</c>).</summary>
    /// <param name="key">The key.</param>
    /// <returns>The key, with the exchange's wire code.</returns>
    /// <exception cref="Errors.RequestValidationException">
    /// <paramref name="key"/> is <see langword="null"/>, has no <c>|</c>, names an unknown exchange, or has an invalid
    /// token.
    /// </exception>
    public static ScripKey Parse(string key) => ScripKeys.ParseKey(key, 0);

    /// <summary>The wire key.</summary>
    /// <returns><c>EXCH|TOKEN</c>, such as <c>NSE|22</c>.</returns>
    public override string ToString() => Exchange + "|" + Token;
}
