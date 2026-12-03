using System.Collections;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Streaming;
using ExchangeCode = TradeSmartOnline.Sdk.Enums.Exchange;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// The instruments argument of a stream (contract §2.6, §9.2; vectors <c>scrip_keys.json</c>): one <c>"EXCH|TOKEN"</c>
/// string, one <see cref="ScripKey"/>, or a sequence of them. The exchange is trimmed, accepted in any case and must be
/// a known exchange; the token must be non-empty without <c>|</c>, <c>#</c> or whitespace. Duplicates are removed, the
/// first kept, and the order is kept.
/// </summary>
/// <remarks>
/// Every refusal is a <see cref="RequestValidationException"/> with one entry whose <c>loc</c> is
/// <c>["instruments", index]</c>, type <c>value_error</c>, and whose message never holds a value:
/// <c>"Invalid request parameters: instruments.&lt;index&gt; (&lt;reason&gt;)"</c>.
/// </remarks>
internal static class ScripKeys
{
    /// <summary>The reason for an argument that is neither an instrument nor a sequence of them (contract §2.6).</summary>
    public const string NotInstruments = "expected 'EXCH|TOKEN', (exchange, token) or a list of them";

    private const string NotAnInstrument = "expected 'EXCH|TOKEN' or (exchange, token)";
    private const string NotStrings = "exchange and token must be strings";

    /// <summary>The keys of an instruments argument, validated, de-duplicated (the first kept) and in order.</summary>
    /// <param name="instruments">A <see cref="string"/>, a <see cref="ScripKey"/> or a sequence of them.</param>
    /// <returns>The keys (empty for an empty sequence).</returns>
    /// <exception cref="RequestValidationException">Any other argument (<see langword="null"/> included) or an invalid item.</exception>
    public static IReadOnlyList<ScripKey> Parse(object? instruments)
    {
        IEnumerable items = instruments switch
        {
            string or ScripKey => new[] { instruments },
            IEnumerable sequence => sequence,
            _ => throw Invalid(0, NotInstruments),
        };
        var keys = new List<ScripKey>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (object? item in items)
        {
            ScripKey key = Item(item, index);
            if (seen.Add(key.ToString()))
            {
                keys.Add(key);
            }

            index++;
        }

        return keys.AsReadOnly();
    }

    /// <summary>Exactly one instrument (contract §9.3, <c>Snapshot(key)</c>).</summary>
    /// <param name="instrument">An <c>"EXCH|TOKEN"</c> string or a <see cref="ScripKey"/>.</param>
    /// <returns>The key.</returns>
    /// <exception cref="RequestValidationException">A sequence, any other argument, or an invalid key.</exception>
    public static ScripKey One(object? instrument) => One(instrument, 0);

    /// <summary>As <see cref="One(object?)"/> for item <paramref name="index"/> of a list (named by a refusal).</summary>
    public static ScripKey One(object? instrument, int index) => instrument switch
    {
        string text => ParseKey(text, index),
        ScripKey key => Checked(key, index),
        _ => throw Invalid(index, "expected one instrument"),
    };

    /// <summary>Parses <c>"EXCH|TOKEN"</c> (split at the first <c>|</c>) for item <paramref name="index"/>.</summary>
    /// <exception cref="RequestValidationException">Naming <c>instruments.&lt;index&gt;</c> when invalid.</exception>
    public static ScripKey ParseKey(string? text, int index)
    {
        if (text is null)
        {
            throw Invalid(index, NotStrings);
        }

        int at = text.IndexOf('|', StringComparison.Ordinal);
        if (at < 0)
        {
            throw Invalid(index, "expected EXCH|TOKEN");
        }

        try
        {
            return new ScripKey(text[..at], text[(at + 1)..]);
        }
        catch (RequestValidationException e)
        {
            // Re-numbered for the item: the key's own checks name item 0.
            throw Invalid(index, e.Errors[0].Msg);
        }
    }

    /// <summary>The wire code of a known exchange given in any case and with surrounding whitespace.</summary>
    /// <exception cref="RequestValidationException">An unknown exchange, or <see langword="null"/>.</exception>
    public static string CheckedExchange(string? exchange, int index)
    {
        if (exchange is null)
        {
            throw Invalid(index, NotStrings);
        }

        var known = ExchangeCode.Of(Whitespace.Strip(exchange));
        return known.IsKnown ? known.Wire : throw Invalid(index, "unknown exchange");
    }

    /// <summary>
    /// <paramref name="token"/> when it is non-empty, without <c>|</c>, <c>#</c> or whitespace. A lone surrogate is
    /// refused too: it cannot be sent as UTF-8.
    /// </summary>
    /// <exception cref="RequestValidationException">Naming <c>instruments.&lt;index&gt;</c> otherwise.</exception>
    public static string CheckedToken(string? token, int index)
    {
        if (token is null)
        {
            throw Invalid(index, NotStrings);
        }

        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            bool pair = char.IsHighSurrogate(c) && i + 1 < token.Length && char.IsLowSurrogate(token[i + 1]);
            if (pair)
            {
                i++; // a supplementary character is never whitespace
                continue;
            }

            if (c is '|' or '#' || char.IsSurrogate(c) || Whitespace.IsSpace(c))
            {
                throw Invalid(index, "invalid token");
            }
        }

        return token.Length == 0 ? throw Invalid(index, "invalid token") : token;
    }

    /// <summary>
    /// The refusal of item <paramref name="index"/>: <c>loc</c> <c>["instruments", index]</c>, type
    /// <c>value_error</c>, <paramref name="reason"/> as <c>msg</c> (a fixed text, never a value).
    /// </summary>
    public static RequestValidationException Invalid(int index, string reason) =>
        new([new FieldError(["instruments", index], reason, "value_error")], reason);

    /// <summary>A key built by the caller: the <see langword="default"/> value holds no instrument.</summary>
    private static ScripKey Checked(ScripKey key, int index) =>
        key.Exchange is null || key.Token is null ? throw Invalid(index, NotAnInstrument) : key;

    private static ScripKey Item(object? item, int index) => item switch
    {
        string text => ParseKey(text, index),
        ScripKey key => Checked(key, index),
        _ => throw Invalid(index, NotAnInstrument),
    };
}
