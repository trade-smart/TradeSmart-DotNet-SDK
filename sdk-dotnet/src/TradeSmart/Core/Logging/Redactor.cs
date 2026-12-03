using System.Collections;
using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Text;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Core.Json;

namespace TradeSmartOnline.Sdk.Core.Logging;

/// <summary>
/// Secret redaction (contract §13): the redacted keys (any case), the text patterns, and the cut of error bodies.
/// The JSON-pair form is the stricter one of the other SDKs: a quoted value may hold escaped quotes or the other quote
/// character, an unquoted value (a number) is masked too, and a quoted secret without its closing quote is masked to
/// the end of the text.
/// </summary>
internal static partial class Redactor
{
    /// <summary>What every secret becomes.</summary>
    public const string Mask = "***";

    /// <summary>The longest error body kept, in characters (code points); script-master errors pass 500.</summary>
    public const int BodyLimit = 2000;

    /// <summary>Shown instead of a structure nested too deeply to walk (contract §4.2).</summary>
    public const string TooDeep = "<response nested too deeply to show>";

    /// <summary>
    /// The deepest nesting walked; above <see cref="JsonReader.MaxDepth"/>, so a parsed body is always redacted in
    /// full. Only a structure built in code (or a cycle) gets there.
    /// </summary>
    internal const int MaxDepth = 1000;

    /// <summary>The keys of contract §13, the one list the SDK has (lower case, compared ignoring case).</summary>
    private const string KeysAlternation =
        "access_token|accesstoken|app_key|authorization|checksum|code|password|refresh_token|secret_key|susertoken";

    private static readonly FrozenSet<string> SensitiveKeys =
        KeysAlternation.Split('|').ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the value of <paramref name="key"/> is a secret (any case).</summary>
    public static bool IsSensitiveKey(string key) => SensitiveKeys.Contains(key);

    /// <summary><paramref name="text"/> with every secret pattern of §13 masked.</summary>
    public static string Redact(string text)
    {
        string output = BearerPattern().Replace(text, "Bearer " + Mask);
        output = MaskJsonPairs(output);
        return PairPattern().Replace(output, "${key}=" + Mask);
    }

    /// <summary>
    /// <paramref name="text"/> redacted, then cut to at most <paramref name="maxLength"/> code points. Redaction comes
    /// first, so a secret is never half-shown at the cut, and the cut never splits a surrogate pair.
    /// </summary>
    public static string Redact(string text, int maxLength)
    {
        string output = Redact(text);
        if (output.Length <= maxLength)
        {
            return output;
        }

        int index = 0;
        for (int count = 0; count < maxLength && index < output.Length; count++)
        {
            index += char.IsSurrogatePair(output, index) ? 2 : 1;
        }

        return output[..index];
    }

    /// <summary>
    /// A read-only, order-keeping copy of <paramref name="map"/> with secrets masked, as <see cref="RedactValue"/>
    /// walks it, except that a part nested too deeply is replaced by <see cref="TooDeep"/> on its own. Never changes
    /// the input.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> RedactMap(IReadOnlyDictionary<string, object?> map)
    {
        bool tooDeep = false;
        return WalkMap(map, 0, ref tooDeep);
    }

    /// <summary>
    /// <paramref name="value"/> with secrets masked. A map (<see cref="IReadOnlyDictionary{TKey,TValue}"/> of string
    /// to object, or any <see cref="IDictionary"/>) becomes a read-only, order-keeping map whose values under a
    /// redacted key (any case) are <see cref="Mask"/>, whatever they are; any other sequence becomes a read-only list;
    /// a string is redacted as text; a JSON number read by the SDK becomes its exact text; an exception becomes
    /// <c>"&lt;TypeName&gt;: &lt;redacted message&gt;"</c>; anything else is returned as it is. A value nested too
    /// deeply to walk (or a cycle) becomes <see cref="TooDeep"/> as a whole (contract §4.2). Never changes the input.
    /// </summary>
    public static object? RedactValue(object? value)
    {
        bool tooDeep = false;
        object? output = Walk(value, 0, ref tooDeep);
        return tooDeep ? TooDeep : output;
    }

    private static object? Walk(object? value, int depth, ref bool tooDeep)
    {
        switch (value)
        {
            case null:
                return null;
            case string text:
                return Redact(text);
            case JsonNumber number:
                return number.Text;
            case Exception error:
                return Redact(error.GetType().Name + ": " + error.Message);
            case IReadOnlyDictionary<string, object?> or IDictionary or IEnumerable when depth >= MaxDepth:
                tooDeep = true;
                return TooDeep;
            case IReadOnlyDictionary<string, object?> map:
                return WalkMap(map, depth, ref tooDeep);
            case IDictionary dictionary:
                var copy = new OrderedMap();
                foreach (DictionaryEntry entry in dictionary)
                {
                    string key = Convert.ToString(entry.Key, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                    copy.Set(key, IsSensitiveKey(key) ? Mask : Walk(entry.Value, depth + 1, ref tooDeep));
                }

                return copy;
            case IEnumerable items:
                var list = new List<object?>();
                foreach (object? item in items)
                {
                    list.Add(Walk(item, depth + 1, ref tooDeep));
                }

                return new ReadOnlyCollection<object?>(list);
            default:
                return value;
        }
    }

    private static OrderedMap WalkMap(IReadOnlyDictionary<string, object?> map, int depth, ref bool tooDeep)
    {
        var copy = new OrderedMap();
        foreach ((string key, object? item) in map)
        {
            copy.Set(key, IsSensitiveKey(key) ? Mask : Walk(item, depth + 1, ref tooDeep));
        }

        return copy;
    }

    /// <summary>Masks the value of every <c>"key": value</c> / <c>'key': value</c> pair of a secret key.</summary>
    private static string MaskJsonPairs(string text)
    {
        StringBuilder? output = null;
        int copied = 0;
        int from = 0;
        while (from < text.Length)
        {
            Match key = JsonKeyPattern().Match(text, from);
            if (!key.Success)
            {
                break;
            }

            int start = key.Index + key.Length;
            from = start;
            if (start >= text.Length)
            {
                break;
            }

            char first = text[start];
            string masked;
            int end;
            if (first is '"' or '\'')
            {
                int close = ClosingQuote(text, start);
                end = close < 0 ? text.Length : close + 1;
                masked = close < 0 ? first + Mask : first + Mask + first;
            }
            else
            {
                end = BareEnd(text, start);
                masked = Mask;
            }

            if (end == start)
            {
                continue;
            }

            output ??= new StringBuilder(text.Length);
            output.Append(text, copied, start - copied).Append(masked);
            copied = end;
            from = end;
        }

        return output is null ? text : output.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>The index of the unescaped quote closing the value that opens at <paramref name="open"/>, else -1.</summary>
    private static int ClosingQuote(string text, int open)
    {
        char quote = text[open];
        int i = open + 1;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\\')
            {
                i += 2;
            }
            else if (c == quote)
            {
                return i;
            }
            else
            {
                i++;
            }
        }

        return -1;
    }

    /// <summary>The end of an unquoted value: the first comma, brace, bracket, quote or white space.</summary>
    private static int BareEnd(string text, int start)
    {
        int i = start;
        while (i < text.Length && text[i] is not (',' or '}' or ']' or '"' or '\'') && !char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        return i;
    }

    /// <summary><c>Bearer</c> and the credential after it.</summary>
    [GeneratedRegex(@"Bearer\s+\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerPattern();

    /// <summary>A quoted secret key and its colon; the value is scanned by hand, in linear time.</summary>
    [GeneratedRegex("""(["'])(?:""" + KeysAlternation + """)\1\s*:\s*""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex JsonKeyPattern();

    /// <summary>A <c>key=value</c> pair of a secret key (a query string, a form body, a log line).</summary>
    [GeneratedRegex(@"\b(?<key>" + KeysAlternation + @")=[^&\s]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PairPattern();
}
