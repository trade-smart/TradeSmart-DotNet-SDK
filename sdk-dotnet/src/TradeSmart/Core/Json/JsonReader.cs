using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TradeSmartOnline.Sdk.Core.Json;

/// <summary>
/// A strict RFC 8259 JSON reader on <see cref="Utf8JsonReader"/> that keeps every number as its exact text.
/// </summary>
/// <remarks>
/// Objects become <see cref="OrderedMap"/> (source order; a duplicate key keeps the last value at the first key's
/// position), arrays a read-only <see cref="IReadOnlyList{T}"/>, strings <see cref="string"/>, <c>true</c>/<c>false</c>
/// <see cref="bool"/>, <c>null</c> <see langword="null"/>, numbers <see cref="JsonNumber"/>. Comments, trailing
/// commas, <c>NaN</c>/<c>Infinity</c>, leading zeros, raw control characters in strings, invalid UTF-8, a lone
/// surrogate escape (unless asked to keep it), trailing text and nesting deeper than <see cref="MaxDepth"/> are
/// refused with <see cref="JsonParseException"/>, whose message holds a position and never any input.
/// </remarks>
internal static class JsonReader
{
    /// <summary>The deepest nesting of arrays and objects accepted.</summary>
    public const int MaxDepth = 512;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonReaderOptions Options = new()
    {
        MaxDepth = MaxDepth,
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        AllowMultipleValues = false,
    };

    /// <summary>Parses one JSON document held as text.</summary>
    /// <exception cref="JsonParseException">The text is not valid JSON (or holds a lone surrogate).</exception>
    public static object? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] utf8;
        try
        {
            utf8 = StrictUtf8.GetBytes(text);
        }
        catch (EncoderFallbackException e)
        {
            throw new JsonParseException($"invalid JSON at character {e.Index}: a lone surrogate");
        }

        return Parse(utf8);
    }

    /// <summary>Parses one JSON document held as UTF-8 bytes (surrounding whitespace allowed).</summary>
    /// <param name="utf8">The document.</param>
    /// <param name="keepLoneSurrogates">
    /// <see langword="true"/> keeps a lone surrogate escape (<c>"\ud800"</c>) in the string, as Python's
    /// <c>json.loads</c> does; only the conformance-vector loader asks for it (a vector feeds such a string to the
    /// request writer, which must refuse it). The default refuses it.
    /// </param>
    /// <exception cref="JsonParseException">The bytes are not valid JSON.</exception>
    public static object? Parse(ReadOnlySpan<byte> utf8, bool keepLoneSurrogates = false)
    {
        var reader = new Utf8JsonReader(utf8, Options);
        try
        {
            if (!reader.Read())
            {
                throw new JsonParseException("invalid JSON at byte 0: no value");
            }

            object? value = ReadValue(ref reader, keepLoneSurrogates);
            if (reader.Read())
            {
                throw new JsonParseException($"invalid JSON at byte {reader.TokenStartIndex}: text after the value");
            }

            return value;
        }
        catch (JsonException e)
        {
            // The reader's own message quotes input characters: keep only its position, and no inner exception.
            throw new JsonParseException(
                $"invalid JSON at line {(e.LineNumber ?? 0) + 1}, byte {(e.BytePositionInLine ?? 0) + 1}");
        }
    }

    private static object? ReadValue(ref Utf8JsonReader reader, bool keepLoneSurrogates)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                var map = new OrderedMap();
                while (Next(ref reader) != JsonTokenType.EndObject)
                {
                    string key = ReadString(ref reader, keepLoneSurrogates);
                    Next(ref reader);
                    map.Set(key, ReadValue(ref reader, keepLoneSurrogates));
                }

                return map;
            case JsonTokenType.StartArray:
                var list = new List<object?>();
                while (Next(ref reader) != JsonTokenType.EndArray)
                {
                    list.Add(ReadValue(ref reader, keepLoneSurrogates));
                }

                return list.AsReadOnly();
            case JsonTokenType.String:
                return ReadString(ref reader, keepLoneSurrogates);
            case JsonTokenType.Number:
                // A number never holds escapes, and the input is one contiguous span.
                return new JsonNumber(Encoding.UTF8.GetString(reader.ValueSpan));
            case JsonTokenType.True:
                return true;
            case JsonTokenType.False:
                return false;
            case JsonTokenType.Null:
                return null;
            default:
                throw new JsonParseException($"invalid JSON at byte {reader.TokenStartIndex}: unexpected token");
        }
    }

    private static JsonTokenType Next(ref Utf8JsonReader reader) =>
        reader.Read()
            ? reader.TokenType
            : throw new JsonParseException($"invalid JSON at byte {reader.BytesConsumed}: unexpected end");

    /// <summary>A string or property name; invalid UTF-8 (always) or a lone surrogate escape (by default) is refused.</summary>
    private static string ReadString(ref Utf8JsonReader reader, bool keepLoneSurrogates)
    {
        try
        {
            return reader.GetString()!;
        }
        catch (InvalidOperationException)
        {
            if (keepLoneSurrogates && reader.ValueIsEscaped)
            {
                try
                {
                    return Unescape(reader.ValueSpan);
                }
                catch (DecoderFallbackException)
                {
                    // Invalid UTF-8: refused below.
                }
            }

            throw new JsonParseException(
                $"invalid JSON at byte {reader.TokenStartIndex}: invalid UTF-8 or a lone surrogate in a string");
        }
    }

    /// <summary>
    /// Decodes a string's raw bytes (escapes already validated by the reader), keeping each <c>\uXXXX</c> escape as
    /// one UTF-16 code unit: a pair forms one character, a lone surrogate stays as it is.
    /// </summary>
    /// <exception cref="DecoderFallbackException">The unescaped parts are not valid UTF-8.</exception>
    private static string Unescape(ReadOnlySpan<byte> raw)
    {
        var text = new StringBuilder(raw.Length);
        int run = 0;
        int i = 0;
        while (i < raw.Length)
        {
            if (raw[i] != (byte)'\\')
            {
                i++;
                continue;
            }

            text.Append(StrictUtf8.GetString(raw[run..i]));
            byte escape = raw[i + 1];
            i += 2;
            switch (escape)
            {
                case (byte)'b':
                    text.Append('\b');
                    break;
                case (byte)'f':
                    text.Append('\f');
                    break;
                case (byte)'n':
                    text.Append('\n');
                    break;
                case (byte)'r':
                    text.Append('\r');
                    break;
                case (byte)'t':
                    text.Append('\t');
                    break;
                case (byte)'u':
                    text.Append((char)ushort.Parse(raw.Slice(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default:
                    // '"', '\\' and '/' stand for themselves (the reader refused every other escape).
                    text.Append((char)escape);
                    break;
            }

            run = i;
        }

        text.Append(StrictUtf8.GetString(raw[run..]));
        return text.ToString();
    }
}
