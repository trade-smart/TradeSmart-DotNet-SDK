using System.Text;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Wire;

/// <summary>
/// The REST request body (contract §3.2): <c>jData=</c> followed by the payload as compact JSON in the payload's own
/// key order, with only <c>%</c>, <c>&amp;</c> and <c>+</c> percent-encoded (in that order), as UTF-8 bytes. A value
/// is a <see cref="string"/>, or a nested object (<see cref="IReadOnlyDictionary{TKey,TValue}"/> of
/// <see cref="string"/> to <see cref="object"/>) or list (<see cref="IReadOnlyList{T}"/>) of such values (the OCO
/// bodies, §2.9): keys and items keep their enumeration order, which is the wire order, and every string at any depth
/// follows the same rules. The escaping is written by hand, so no JSON library default (HTML escaping, <c>\uXXXX</c>
/// for non-ASCII, U+2028) can change a byte.
/// </summary>
internal static class JData
{
    /// <summary>
    /// The deepest nesting of containers below a top-level value. Python's <c>MAX_WIRE_DEPTH</c> is also 100 but counts
    /// from 0, so it accepts one level more (101); no real payload comes near either.
    /// </summary>
    public const int MaxDepth = 100;

    private const string StringUnicode = "string_unicode";
    private const string NotUtf8 = "text is not valid UTF-8";

    /// <summary>U+FFFD, shown for a lone surrogate in a key named by an error.</summary>
    private const char ReplacementCharacter = (char)0xFFFD;

    /// <summary>Strict UTF-8: a lone surrogate would throw, but <see cref="Encode"/> refuses one before this runs.</summary>
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Encodes <paramref name="payload"/>; the bytes exist before anything is sent.</summary>
    /// <param name="payload">Wire keys to wire values, in wire order.</param>
    /// <returns>The body bytes.</returns>
    /// <exception cref="RequestValidationException">
    /// A key or string at any depth holds a lone surrogate (it cannot be encoded as UTF-8): one <c>string_unicode</c>
    /// entry per top-level key that holds one (a nested value is named by its top-level key), sorted ordinally; the
    /// value is never shown.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A value at any depth is <see langword="null"/> or of another type, or the nesting is deeper than
    /// <see cref="MaxDepth"/> (a programming error: the caller converts values to wire text first); the message names
    /// the top-level key only.
    /// </exception>
    public static byte[] Encode(IReadOnlyDictionary<string, object?> payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var bad = new SortedSet<string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> entry in payload)
        {
            string key = entry.Key;
            if (!IsWireValue(entry.Value, 0, out bool encodable))
            {
                throw new ArgumentException(
                    "the jData value of " + Displayed(key)
                    + " is not a wire value (a null or another type at some depth, or nested too deeply)",
                    nameof(payload));
            }

            if (HasLoneSurrogate(key) || !encodable)
            {
                bad.Add(Displayed(key));
            }
        }

        if (bad.Count > 0)
        {
            throw new RequestValidationException([.. bad.Select(key => new FieldError([key], NotUtf8, StringUnicode))]);
        }

        var json = new StringBuilder("jData=");
        WriteObject(json, payload);
        return Utf8.GetBytes(json.ToString());
    }

    /// <summary>
    /// Whether <paramref name="value"/> is a wire value at every depth; <paramref name="encodable"/> says whether every
    /// key and string in it encodes as UTF-8. The whole value is walked, so a <see langword="null"/> after a lone
    /// surrogate is still found.
    /// </summary>
    private static bool IsWireValue(object? value, int depth, out bool encodable)
    {
        encodable = true;
        switch (value)
        {
            case string text:
                encodable = !HasLoneSurrogate(text);
                return true;
            case IReadOnlyDictionary<string, object?> map:
                if (depth >= MaxDepth)
                {
                    return false;
                }

                foreach (KeyValuePair<string, object?> entry in map)
                {
                    if (entry.Key is null || !IsWireValue(entry.Value, depth + 1, out bool ok))
                    {
                        return false;
                    }

                    encodable &= ok && !HasLoneSurrogate(entry.Key);
                }

                return true;
            case IReadOnlyList<object?> list:
                if (depth >= MaxDepth)
                {
                    return false;
                }

                foreach (object? item in list)
                {
                    if (!IsWireValue(item, depth + 1, out bool ok))
                    {
                        return false;
                    }

                    encodable &= ok;
                }

                return true;
            default:
                return false;
        }
    }

    private static void WriteValue(StringBuilder json, object? value)
    {
        switch (value)
        {
            case string text:
                WriteString(json, text);
                break;
            case IReadOnlyDictionary<string, object?> map:
                WriteObject(json, map);
                break;
            default:
                // Checked by IsWireValue before anything is written.
                var list = (IReadOnlyList<object?>)value!;
                json.Append('[');
                for (int i = 0; i < list.Count; i++)
                {
                    if (i > 0)
                    {
                        json.Append(',');
                    }

                    WriteValue(json, list[i]);
                }

                json.Append(']');
                break;
        }
    }

    private static void WriteObject(StringBuilder json, IReadOnlyDictionary<string, object?> map)
    {
        json.Append('{');
        bool first = true;
        foreach (KeyValuePair<string, object?> entry in map)
        {
            if (!first)
            {
                json.Append(',');
            }

            first = false;
            WriteString(json, entry.Key);
            json.Append(':');
            WriteValue(json, entry.Value);
        }

        json.Append('}');
    }

    /// <summary>
    /// A JSON string with exactly §3.2's escapes, and <c>%</c>, <c>&amp;</c>, <c>+</c> percent-encoded in the same pass
    /// (the JSON escapes never produce one of the three, so this equals encoding the finished JSON text in order).
    /// </summary>
    private static void WriteString(StringBuilder json, string text)
    {
        json.Append('"');
        foreach (char c in text)
        {
            switch (c)
            {
                case '"':
                    json.Append("\\\"");
                    break;
                case '\\':
                    json.Append("\\\\");
                    break;
                case '\b':
                    json.Append("\\b");
                    break;
                case '\t':
                    json.Append("\\t");
                    break;
                case '\n':
                    json.Append("\\n");
                    break;
                case '\f':
                    json.Append("\\f");
                    break;
                case '\r':
                    json.Append("\\r");
                    break;
                case '%':
                    json.Append("%25");
                    break;
                case '&':
                    json.Append("%26");
                    break;
                case '+':
                    json.Append("%2B");
                    break;
                case < ' ':
                    json.Append("\\u00").Append(HexDigit(c >> 4)).Append(HexDigit(c & 0xF));
                    break;
                default:
                    json.Append(c);
                    break;
            }
        }

        json.Append('"');
    }

    /// <summary>A lower-case hex digit.</summary>
    private static char HexDigit(int nibble) => (char)(nibble < 10 ? '0' + nibble : 'a' + nibble - 10);

    /// <summary>Whether <paramref name="text"/> has a surrogate that is not part of a pair.</summary>
    private static bool HasLoneSurrogate(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary><paramref name="key"/> with each lone surrogate shown as U+FFFD, so an error stays valid text.</summary>
    private static string Displayed(string key)
    {
        if (!HasLoneSurrogate(key))
        {
            return key;
        }

        var text = new StringBuilder(key.Length);
        for (int i = 0; i < key.Length; i++)
        {
            char c = key[i];
            if (char.IsHighSurrogate(c) && i + 1 < key.Length && char.IsLowSurrogate(key[i + 1]))
            {
                text.Append(c).Append(key[++i]);
            }
            else
            {
                text.Append(char.IsSurrogate(c) ? ReplacementCharacter : c);
            }
        }

        return text.ToString();
    }
}
