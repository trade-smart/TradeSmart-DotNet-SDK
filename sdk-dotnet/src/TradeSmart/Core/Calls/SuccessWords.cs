using System.Collections.Frozen;
using System.Text;

namespace TradeSmartOnline.Sdk.Core.Calls;

/// <summary>
/// The per-endpoint success words (contract §4.2.1), the one table the SDK has: the classifier decides with it and
/// <c>RequestNames</c> exposes it as data.
/// </summary>
/// <remarks>
/// The three GTT and three OCO writes succeed on their word compared ignoring letter case only (Python's
/// <c>casefold()</c> on both sides, nothing trimmed or normalised) and need a non-blank string <c>al_id</c>; both
/// cancels succeed on the observed <c>OI deleted</c> (owner decision 2026-11-18: the documented
/// <c>Oi delete success</c> is unknown). <c>Invalid Oi</c> (same comparison) on the GTT and OCO modify and cancel is a
/// definite failure. The three iceberg writes succeed on the string <c>true</c>, exact; every other endpoint succeeds
/// only on <c>Ok</c>, exact. Endpoint names are the canonical spellings (such as <c>PlaceGTTOrder</c>).
/// </remarks>
internal static class SuccessWords
{
    /// <summary>The definite-failure <c>stat</c> of the GTT and OCO modify and cancel, and that error's message.</summary>
    public const string InvalidOi = "Invalid Oi";

    /// <summary>The field a GTT or OCO write's success reply must carry as a non-blank string.</summary>
    public const string AlertIdField = "al_id";

    /// <summary>The success word of every endpoint without its own.</summary>
    public const string Ok = "Ok";

    /// <summary>The definite-failure <c>stat</c> of the iceberg writes (exact).</summary>
    public const string IcebergFailure = "false";

    private static readonly IReadOnlyList<string> OkOnly = Array.AsReadOnly([Ok]);

    /// <summary>The success word of every endpoint that does not answer <c>Ok</c>.</summary>
    private static readonly FrozenDictionary<string, string> Words = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["PlaceGTTOrder"] = "Oi created",
        ["ModifyGTTOrder"] = "Oi replaced",
        ["CancelGTTOrder"] = "OI deleted",
        ["PlaceOCOOrder"] = "OI created",
        ["ModifyOCOOrder"] = "OI replaced",
        ["CancelOCOOrder"] = "OI deleted",
        ["PlaceIceBergOrder"] = "true",
        ["ModifyIceBergOrder"] = "true",
        ["CancelIceBergOrder"] = "true",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary><see cref="Words"/> as the one-word lists <see cref="StatsOf"/> returns.</summary>
    private static readonly FrozenDictionary<string, IReadOnlyList<string>> WordLists =
        Words.ToFrozenDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)Array.AsReadOnly([pair.Value]), StringComparer.Ordinal);

    /// <summary>The GTT and OCO writes: word compared ignoring letter case, <c>al_id</c> required.</summary>
    private static readonly FrozenSet<string> AlertWrites = FrozenSet.Create(
        StringComparer.Ordinal,
        "PlaceGTTOrder",
        "ModifyGTTOrder",
        "CancelGTTOrder",
        "PlaceOCOOrder",
        "ModifyOCOOrder",
        "CancelOCOOrder");

    /// <summary>The writes on which <see cref="InvalidOi"/> is a definite failure.</summary>
    private static readonly FrozenSet<string> InvalidOiWrites = FrozenSet.Create(
        StringComparer.Ordinal, "ModifyGTTOrder", "CancelGTTOrder", "ModifyOCOOrder", "CancelOCOOrder");

    /// <summary>The iceberg writes: <c>false</c> is a definite failure for these names only.</summary>
    private static readonly FrozenSet<string> IcebergWrites = FrozenSet.Create(
        StringComparer.Ordinal, "PlaceIceBergOrder", "ModifyIceBergOrder", "CancelIceBergOrder");

    private static readonly string FoldedInvalidOi = Fold(InvalidOi);

    /// <summary>
    /// Whether <paramref name="stat"/> is the endpoint's success word. A <c>stat</c> that is not a string (a JSON
    /// boolean, a number, <see langword="null"/>) never matches. The word alone: the GTT and OCO <c>al_id</c> and
    /// <c>emsg</c> conditions are the classifier's.
    /// </summary>
    public static bool IsSuccess(string endpoint, object? stat)
    {
        if (stat is not string text)
        {
            return false;
        }

        string word = Words.TryGetValue(endpoint, out string? own) ? own : Ok;
        return AlertWrites.Contains(endpoint)
            ? string.Equals(Fold(text), Fold(word), StringComparison.Ordinal)
            : string.Equals(text, word, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether <paramref name="stat"/> is the endpoint's definite-failure word: <c>Invalid Oi</c>, letter case ignored as
    /// for the success words, nothing trimmed, on <c>ModifyGTTOrder</c>, <c>CancelGTTOrder</c>, <c>ModifyOCOOrder</c>
    /// and <c>CancelOCOOrder</c> only. A <c>stat</c> that is not a string never matches.
    /// </summary>
    public static bool IsFailureWord(string endpoint, object? stat) =>
        stat is string text
        && InvalidOiWrites.Contains(endpoint)
        && string.Equals(Fold(text), FoldedInvalidOi, StringComparison.Ordinal);

    /// <summary>Whether the endpoint has its own success word (the GTT, OCO and iceberg writes).</summary>
    public static bool HasOwnWords(string endpoint) => Words.ContainsKey(endpoint);

    /// <summary>The endpoints with a success word of their own (a test checks each is a state-changing name).</summary>
    public static IEnumerable<string> EndpointsWithOwnWords => Words.Keys;

    /// <summary>The success words of the endpoint as data (one word; <c>Ok</c> for every endpoint without its own).</summary>
    public static IReadOnlyList<string> StatsOf(string endpoint) =>
        WordLists.TryGetValue(endpoint, out IReadOnlyList<string>? words) ? words : OkOnly;

    /// <summary>The field a success reply must carry as a non-blank string (<c>al_id</c>), or <see langword="null"/>.</summary>
    public static string? AckField(string endpoint) => AlertWrites.Contains(endpoint) ? AlertIdField : null;

    /// <summary>Whether <c>false</c> is a definite failure of the endpoint (the iceberg writes).</summary>
    public static bool IsIcebergWrite(string endpoint) => IcebergWrites.Contains(endpoint);

    /// <summary>The read that tells what an ambiguous call did: <c>pending_gtts()</c> or <c>orders()</c>.</summary>
    public static string CheckHint(string endpoint) => AlertWrites.Contains(endpoint) ? "pending_gtts()" : "orders()";

    /// <summary>
    /// Case folding for comparing against an ASCII word: equal to Python's <c>str.casefold()</c> whenever that result is
    /// ASCII. ASCII letters are lower-cased, and the non-ASCII characters whose Python case fold is pure ASCII expand
    /// (the sharp s in both cases, the long s, the Kelvin sign and the ff/fi/fl/ffi/ffl/st ligatures). Any other
    /// character is kept: its Python fold is not ASCII, so it cannot match an ASCII word either way. Not a general
    /// Unicode case fold, and independent of the machine's culture.
    /// </summary>
    internal static string Fold(string text)
    {
        var output = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            switch (c)
            {
                case 'ß' or 'ẞ':
                    output.Append("ss");
                    break;
                case 'ſ':
                    output.Append('s');
                    break;
                case 'K': // Kelvin sign
                    output.Append('k');
                    break;
                case 'ﬀ':
                    output.Append("ff");
                    break;
                case 'ﬁ':
                    output.Append("fi");
                    break;
                case 'ﬂ':
                    output.Append("fl");
                    break;
                case 'ﬃ':
                    output.Append("ffi");
                    break;
                case 'ﬄ':
                    output.Append("ffl");
                    break;
                case 'ﬅ' or 'ﬆ':
                    output.Append("st");
                    break;
                default:
                    output.Append(char.IsAsciiLetterUpper(c) ? (char)(c + ('a' - 'A')) : c);
                    break;
            }
        }

        return output.ToString();
    }
}
