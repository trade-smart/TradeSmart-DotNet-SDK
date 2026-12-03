using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// One parsed inbound frame.
/// </summary>
/// <param name="Message">The typed message (<see cref="UnknownMessage"/> when it could not be typed).</param>
/// <param name="Wire">The frame's JSON object (numbers as exact text), or <see langword="null"/> when the frame is not a JSON object.</param>
internal readonly record struct Inbound(StreamMessage Message, IReadOnlyDictionary<string, object?>? Wire);

/// <summary>
/// The sans-IO stream protocol (contract §9.1, §9.2): the outbound requests as JSON text, the acceptance of the connect
/// acknowledgement and the parsing of inbound frames. Nothing here does I/O, and no frame is ever logged (the connect
/// frame carries the token, §13).
/// </summary>
internal static class Protocol
{
    /// <summary>The closing-handshake timeout (<c>CLOSE_TIMEOUT</c>, contract §9.7): 2 s.</summary>
    public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    /// <summary>The connect frame (§9.1 step 3). It carries the token: never log it.</summary>
    public static string Connect(string uid, string accessToken) =>
        Json(Pairs(("t", "a"), ("uid", uid), ("actid", uid), ("source", "API"), ("accesstoken", accessToken)));

    /// <summary>Subscribe to touchline: <c>{"t":"t","k":"EXCH|TOKEN#..."}</c>.</summary>
    public static string Touchline(IEnumerable<string> keys) => Keyed("t", keys);

    /// <summary>Unsubscribe from touchline: <c>{"t":"u","k":...}</c>.</summary>
    public static string UnsubscribeTouchline(IEnumerable<string> keys) => Keyed("u", keys);

    /// <summary>Subscribe to depth: <c>{"t":"d","k":...}</c>.</summary>
    public static string Depth(IEnumerable<string> keys) => Keyed("d", keys);

    /// <summary>Unsubscribe from depth: <c>{"t":"ud","k":...}</c>.</summary>
    public static string UnsubscribeDepth(IEnumerable<string> keys) => Keyed("ud", keys);

    /// <summary>Subscribe to order updates: <c>{"t":"o","actid":&lt;id&gt;}</c>.</summary>
    public static string Orders(string actid) => Json(Pairs(("t", "o"), ("actid", actid)));

    /// <summary>Unsubscribe from order updates: <c>{"t":"uo"}</c>.</summary>
    public static string UnsubscribeOrders() => """{"t":"uo"}""";

    /// <summary>Subscribe to position updates: <c>{"t":"p","uid":&lt;id&gt;}</c>.</summary>
    public static string Positions(string uid) => Json(Pairs(("t", "p"), ("uid", uid)));

    /// <summary>Unsubscribe from position updates: <c>{"t":"up"}</c>.</summary>
    public static string UnsubscribePositions() => """{"t":"up"}""";

    /// <summary>The heartbeat: <c>{"t":"h"}</c>.</summary>
    public static string Heartbeat() => """{"t":"h"}""";

    /// <summary>
    /// Whether the <c>s</c> of an <c>ak</c> accepts the connection (§9.1 step 5, <c>ws_connect_ack.json</c>): trimmed,
    /// it equals <c>ok</c> in any case. The docs say <c>Ok</c>; the live server sends <c>OK</c> (F18).
    /// </summary>
    public static bool AckAccepted(string? status) =>
        status is not null && string.Equals(Whitespace.Strip(status), "ok", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Parses one inbound frame (§9.2). Never throws: text that is not JSON, or JSON that is not an object, is an
    /// <see cref="UnknownMessage"/> whose <c>Raw</c> is <c>{"text": &lt;frame&gt;}</c>; an object with an unknown or
    /// missing <c>t</c> is an <see cref="UnknownMessage"/> holding it; a model failure is an
    /// <see cref="UnknownMessage"/> too, with one WARNING naming the failing fields only; any other failure while typing
    /// the message is an <see cref="UnknownMessage"/> with one WARNING naming the exception's type only.
    /// </summary>
    /// <param name="text">The frame's text.</param>
    /// <param name="log">Where the warnings go (<c>tradesmart.stream</c>).</param>
    public static Inbound Parse(string text, SdkLog log)
    {
        object? data;
        try
        {
            data = JsonReader.Parse(text);
        }
        catch (JsonParseException)
        {
            return NotAnObject(text);
        }

        if (data is not OrderedMap wire)
        {
            return NotAnObject(text);
        }

        string type = wire.TryGetValue("t", out object? t) && t is string s ? s : "";
        ParseContext context = ParseContext.Default with
        {
            OnStreamFailure = e => log.Write(
                LogCategory.Stream,
                LogLevel.Warning,
                "Unparseable " + Quoted(type) + " stream message delivered as UnknownMessage: fields "
                    + string.Join(", ", e.Fields)),
        };
        try
        {
            return new Inbound(StreamMessages.Parse(wire, context), wire);
        }
        catch (Exception e) // a frame must never stop the reader (§9.2: parsing never throws)
        {
            log.Write(
                LogCategory.Stream,
                LogLevel.Warning,
                "Unparseable " + Quoted(type) + " stream message delivered as UnknownMessage: " + e.GetType().Name);
            return new Inbound(StreamMessages.Unknown(wire), wire);
        }
    }

    /// <summary>
    /// Compact JSON text of a wire value: <see cref="string"/> (escaped as JSON), <see cref="JsonNumber"/> (its exact
    /// text), <see cref="bool"/>, <see langword="null"/>, and nested objects and lists of them, in their own order.
    /// A lone surrogate is written as its <c>\uXXXX</c> escape.
    /// </summary>
    public static string Json(object? value)
    {
        var json = new StringBuilder();
        Write(json, value);
        return json.ToString();
    }

    private static Inbound NotAnObject(string text)
    {
        var wire = new OrderedMap();
        wire.Set("text", text);
        return new Inbound(StreamMessages.Unknown(wire), null);
    }

    private static string Quoted(string type) => "\"" + type + "\"";

    private static string Keyed(string type, IEnumerable<string> keys) =>
        Json(Pairs(("t", type), ("k", string.Join('#', keys))));

    private static OrderedMap Pairs(params (string Key, string Value)[] pairs)
    {
        var map = new OrderedMap();
        foreach ((string key, string value) in pairs)
        {
            map.Set(key, value);
        }

        return map;
    }

    private static void Write(StringBuilder json, object? value)
    {
        switch (value)
        {
            case null:
                json.Append("null");
                break;
            case string text:
                WriteString(json, text);
                break;
            case bool flag:
                json.Append(flag ? "true" : "false");
                break;
            case JsonNumber number:
                json.Append(number.Text);
                break;
            case IReadOnlyDictionary<string, object?> map:
                json.Append('{');
                bool first = true;
                foreach ((string key, object? item) in map)
                {
                    json.Append(first ? "" : ",");
                    first = false;
                    WriteString(json, key);
                    json.Append(':');
                    Write(json, item);
                }

                json.Append('}');
                break;
            case IReadOnlyList<object?> list:
                json.Append('[');
                for (int i = 0; i < list.Count; i++)
                {
                    json.Append(i == 0 ? "" : ",");
                    Write(json, list[i]);
                }

                json.Append(']');
                break;
            default:
                // Never reached for values the JSON reader produced; shown as text rather than failing.
                WriteString(json, Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
                break;
        }
    }

    private static void WriteString(StringBuilder json, string text)
    {
        json.Append('"');
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool pair = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
            switch (c)
            {
                case '"':
                    json.Append("\\\"");
                    break;
                case '\\':
                    json.Append("\\\\");
                    break;
                case '\n':
                    json.Append("\\n");
                    break;
                case '\r':
                    json.Append("\\r");
                    break;
                case '\t':
                    json.Append("\\t");
                    break;
                default:
                    if (c < ' ' || (char.IsSurrogate(c) && !pair))
                    {
                        json.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else if (pair)
                    {
                        json.Append(c).Append(text[++i]);
                    }
                    else
                    {
                        json.Append(c);
                    }

                    break;
            }
        }

        json.Append('"');
    }
}
