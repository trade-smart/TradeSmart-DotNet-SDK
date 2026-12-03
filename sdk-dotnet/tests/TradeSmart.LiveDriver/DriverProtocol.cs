using System.Collections;
using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.LiveDriver;

/// <summary>
/// The value encoding and the error replies of the live-order driver protocol (specifications/live-driver.md): the
/// handshake line; the JSON the driver writes (ASCII only, so no character encoding can change a reply); the strict
/// conversion of a request's arguments to the SDK's own types, before any call (<see cref="Args"/>,
/// <see cref="CallParams"/>); the results and error objects it writes; the masking of every text it writes to stderr
/// or in an error (<see cref="Masker"/>). Account-id keys are removed from every value it writes, at any depth: the
/// handshake's <c>client_id</c> is the one account id the driver ever writes.
/// </summary>
internal static class DriverProtocol
{
    /// <summary>The SDK's name in the handshake.</summary>
    public const string Sdk = "dotnet";

    /// <summary>The protocol version (2 added the OCO calls).</summary>
    public const int Protocol = 2;

    /// <summary>The contract name of an ambiguous outcome.</summary>
    public const string Unknown = "OrderStatusUnknownError";

    /// <summary>What a masked secret becomes.</summary>
    public const string MaskText = "***";

    /// <summary>The deepest nesting written or read (the SDK's JSON reader stops at the same depth).</summary>
    public const int MaxDepth = JsonReader.MaxDepth;

    /// <summary>Keys that hold an account id; removed at any depth (contract names and wire keys alike).</summary>
    private static readonly FrozenSet<string> AccountKeys =
        new[] { "client_id", "user_id", "account_id", "uid", "actid" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Keys whose values are secrets; masked at any depth (with the SDK's own list).</summary>
    private static readonly FrozenSet<string> SecretKeys =
        new[]
        {
            "susertoken", "access_token", "accesstoken", "refresh_token", "secret_key", "app_key", "api_secret",
            "checksum", "jkey", "password", "authorization",
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Errors that say "nothing was sent"; after a write was handed over they cannot be believed.</summary>
    private static readonly FrozenSet<string> PreSend =
        new[] { "ValueError", "RequestValidationError", "ConfigurationError" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Property names whose contract name the plain PascalCase-to-snake_case rule does not give.</summary>
    private static readonly FrozenDictionary<string, string> NameExceptions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["C"] = "C",
            ["CstFrm"] = "cstFrm",
            ["High52w"] = "high_52w",
            ["Low52w"] = "low_52w",
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly Regex Number = new(
        @"\A-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?\z", RegexOptions.CultureInvariant);

    private static readonly Regex Integer = new(@"\A-?(?:0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant);

    private static readonly TimeSpan Ist = new(5, 30, 0);

    // ------------------------------------------------------------------ the handshake

    /// <summary>The handshake (live-driver.md, "Handshake").</summary>
    /// <param name="Sdk">The SDK's name (<c>dotnet</c>).</param>
    /// <param name="Version">The SDK's version.</param>
    /// <param name="Environment">The environment the client was built for (<c>uat</c>, <c>production</c>).</param>
    /// <param name="ClientId">The account the client holds (the one account id the driver writes).</param>
    /// <param name="Run">The run's nonce, echoed unchanged.</param>
    /// <param name="Protocol">The protocol version.</param>
    internal sealed record Hello(string Sdk, string Version, string Environment, string ClientId, string Run, int Protocol)
    {
        /// <summary>This SDK's handshake: <c>dotnet</c>, its version, protocol 2.</summary>
        public static Hello Of(string environment, string clientId, string run) =>
            new(DriverProtocol.Sdk, SdkVersion.Version, environment, clientId, run, DriverProtocol.Protocol);

        /// <summary>The handshake line, without its newline.</summary>
        public string Line()
        {
            var hello = new OrderedMap();
            hello.Set("sdk", Sdk);
            hello.Set("version", Version);
            hello.Set("environment", Environment);
            hello.Set("client_id", ClientId);
            hello.Set("run", Run);
            hello.Set("protocol", (long)Protocol);
            var line = new OrderedMap();
            line.Set("hello", hello);
            return Json(line);
        }
    }

    // ------------------------------------------------------------------ JSON

    /// <summary>
    /// <paramref name="value"/> as compact JSON, ASCII only: every character outside printable ASCII is a <c>\uXXXX</c>
    /// escape (a lone surrogate too), so a reply means the same in any encoding. Accepts maps with string keys, lists,
    /// strings, booleans, <see langword="null"/>, <see cref="JsonNumber"/>, <see cref="decimal"/> and the integer
    /// types (as numbers); a <see cref="double"/> is written only when finite (else <c>null</c>).
    /// </summary>
    /// <exception cref="ArgumentException">Any other value, or a nesting deeper than the reader's.</exception>
    public static string Json(object? value)
    {
        var output = new StringBuilder();
        Write(output, value, 0);
        return output.ToString();
    }

    private static void Write(StringBuilder output, object? value, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new ArgumentException("a value nested too deeply to write", nameof(value));
        }

        switch (value)
        {
            case null:
                output.Append("null");
                break;
            case string text:
                WriteString(output, text);
                break;
            case bool flag:
                output.Append(flag ? "true" : "false");
                break;
            case JsonNumber number:
                output.Append(Number.IsMatch(number.Text)
                    ? number.Text
                    : throw new ArgumentException("a JSON number whose text is not a number", nameof(value)));
                break;
            case decimal exact:
                output.Append(exact.ToString(CultureInfo.InvariantCulture));
                break;
            case long or int or short or sbyte or ulong or uint or ushort or byte:
                output.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
            case double or float:
                double real = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                output.Append(double.IsFinite(real) ? real.ToString("R", CultureInfo.InvariantCulture) : "null");
                break;
            case IReadOnlyDictionary<string, object?> map:
                output.Append('{');
                bool first = true;
                foreach ((string key, object? item) in map)
                {
                    if (!first)
                    {
                        output.Append(',');
                    }

                    first = false;
                    WriteString(output, key);
                    output.Append(':');
                    Write(output, item, depth + 1);
                }

                output.Append('}');
                break;
            case IEnumerable items:
                output.Append('[');
                bool firstItem = true;
                foreach (object? item in items)
                {
                    if (!firstItem)
                    {
                        output.Append(',');
                    }

                    firstItem = false;
                    Write(output, item, depth + 1);
                }

                output.Append(']');
                break;
            default:
                throw new ArgumentException("no JSON form for a " + value.GetType().Name, nameof(value));
        }
    }

    private static void WriteString(StringBuilder output, string text)
    {
        output.Append('"');
        foreach (char c in text)
        {
            switch (c)
            {
                case '"':
                    output.Append("\\\"");
                    break;
                case '\\':
                    output.Append("\\\\");
                    break;
                case '\b':
                    output.Append("\\b");
                    break;
                case '\f':
                    output.Append("\\f");
                    break;
                case '\n':
                    output.Append("\\n");
                    break;
                case '\r':
                    output.Append("\\r");
                    break;
                case '\t':
                    output.Append("\\t");
                    break;
                default:
                    if (c < 0x20 || c > 0x7e)
                    {
                        output.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        output.Append(c);
                    }

                    break;
            }
        }

        output.Append('"');
    }

    /// <summary>Parses one JSON text with the SDK's strict reader (numbers kept as their exact text).</summary>
    /// <exception cref="JsonParseException">The text is not JSON.</exception>
    public static object? Parse(string text) => JsonReader.Parse(text);

    /// <summary>Whether <paramref name="number"/> is a JSON integer (no fraction, no exponent).</summary>
    public static bool IsInteger(JsonNumber number) => Integer.IsMatch(number.Text);

    // ------------------------------------------------------------------ results

    /// <summary>
    /// The contract name of a model property: <c>OrderId</c> to <c>order_id</c>, <c>MNum</c> to <c>m_num</c>, with the
    /// few names the rule cannot give (<see cref="NameExceptions"/>; <c>EveryModelPropertyTakesItsContractName</c>
    /// checks every model against <c>specifications/models.json</c>).
    /// </summary>
    public static string ContractName(string propertyName)
    {
        ArgumentNullException.ThrowIfNull(propertyName);
        if (NameExceptions.TryGetValue(propertyName, out string? known))
        {
            return known;
        }

        var output = new StringBuilder();
        for (int i = 0; i < propertyName.Length; i++)
        {
            char c = propertyName[i];
            if (char.IsAsciiLetterUpper(c))
            {
                if (i > 0)
                {
                    output.Append('_');
                }

                output.Append(char.ToLowerInvariant(c));
            }
            else
            {
                output.Append(c);
            }
        }

        return output.ToString();
    }

    /// <summary>
    /// A value in the protocol's encoding (conformance README, "Value encoding"): a model becomes an object of its
    /// contract names, its decimals strings and its <c>raw</c> and <c>extra</c> kept as the SDK holds them; instants
    /// are ISO 8601 with the IST offset, dates <c>YYYY-MM-DD</c>, times <c>HH:MM</c>; account-id keys are removed and
    /// secret-named values masked at any depth.
    /// </summary>
    /// <exception cref="InvalidOperationException">A value with no encoding.</exception>
    public static object? Result(object? value) => Scrub(Encode(value, wire: false, depth: 0), 0);

    private static object? Encode(object? value, bool wire, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new InvalidOperationException("a result nested too deeply to encode");
        }

        switch (value)
        {
            case null or string or bool:
                return value;
            case long or int or short or sbyte or uint or ushort or byte:
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            case decimal exact:
                string text = exact.ToString(CultureInfo.InvariantCulture);
                return wire ? new JsonNumber(text) : text;
            case JsonNumber number:
                return wire ? number : number.Text;
            case double or float:
                double real = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return double.IsFinite(real) ? real : null;
            case DateTimeOffset instant:
                return instant.ToOffset(Ist).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);
            case DateTime dateTime when dateTime.Kind == DateTimeKind.Utc:
                return Encode(new DateTimeOffset(dateTime), wire, depth);
            case DateOnly day:
                return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case TimeOnly time:
                return time.ToString("HH:mm", CultureInfo.InvariantCulture);
            case TimeSpan span:
                return new JsonNumber(((decimal)span.Ticks / TimeSpan.TicksPerSecond).ToString(CultureInfo.InvariantCulture));
            case Secret:
                return MaskText;
            case Enum member:
                return member.ToString();
            case IReadOnlyDictionary<string, object?> map:
                var copy = new OrderedMap();
                foreach ((string key, object? item) in map)
                {
                    copy.Set(key, Encode(item, wire: true, depth + 1));
                }

                return copy;
            case IReadOnlyDictionary<string, string> strings:
                var row = new OrderedMap();
                foreach ((string key, string item) in strings)
                {
                    row.Set(key, item);
                }

                return row;
            case IDictionary dictionary:
                var entries = new OrderedMap();
                foreach (DictionaryEntry entry in dictionary)
                {
                    entries.Set(
                        Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? "", Encode(entry.Value, wire: true, depth + 1));
                }

                return entries;
            case IEnumerable items:
                var list = new List<object?>();
                foreach (object? item in items)
                {
                    list.Add(Encode(item, wire, depth + 1));
                }

                return list;
            case Exception:
                throw new InvalidOperationException("an exception is not a result");
        }

        Type type = value.GetType();
        if (type.Namespace == typeof(Exchange).Namespace)
        {
            return value.ToString(); // an open wire enum prints as its wire value
        }

        if (type.Namespace?.StartsWith("TradeSmartOnline.Sdk", StringComparison.Ordinal) == true)
        {
            var record = new OrderedMap();
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                // A model's fields are its init properties; a computed reader (Gtt.IsOco, StopLoss, Target) is not one.
                if (property.GetIndexParameters().Length > 0 || property.GetMethod is null || property.SetMethod is null)
                {
                    continue;
                }

                string name = ContractName(property.Name);
                record.Set(name, Encode(property.GetValue(value), wire || name is "raw" or "extra", depth + 1));
            }

            return record;
        }

        throw new InvalidOperationException("no protocol encoding for a " + type.Name);
    }

    /// <summary>
    /// <paramref name="value"/> with the account-id keys removed and the secret-named values masked, at any depth.
    /// </summary>
    public static object? Scrub(object? value, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new InvalidOperationException("a value nested too deeply to scrub");
        }

        switch (value)
        {
            case IReadOnlyDictionary<string, object?> map:
                var copy = new OrderedMap();
                foreach ((string key, object? item) in map)
                {
                    if (AccountKeys.Contains(key))
                    {
                        continue;
                    }

                    copy.Set(key, SecretKeys.Contains(key) || Redactor.IsSensitiveKey(key) ? MaskText : Scrub(item, depth + 1));
                }

                return copy;
            case IReadOnlyList<object?> list:
                var items = new List<object?>(list.Count);
                foreach (object? item in list)
                {
                    items.Add(Scrub(item, depth + 1));
                }

                return items;
            default:
                return value;
        }
    }

    /// <summary>
    /// A response body as the protocol's <c>raw</c>: the bytes as UTF-8 (an invalid byte replaced, as the SDK reads
    /// them), parsed by the SDK's strict reader (numbers kept exactly), account ids removed and secret-named values
    /// masked.
    /// </summary>
    /// <exception cref="Unreplyable">The body is not JSON.</exception>
    public static object? WireBody(byte[] body)
    {
        object? parsed;
        try
        {
            parsed = Parse(Encoding.UTF8.GetString(body));
        }
        catch (JsonParseException)
        {
            throw new Unreplyable("the response body is not JSON");
        }

        return Scrub(parsed, 0);
    }

    // ------------------------------------------------------------------ errors

    /// <summary>What an error reply needs to know about its call.</summary>
    /// <param name="Method">The protocol method.</param>
    /// <param name="Write">Whether the call is state-changing.</param>
    /// <param name="SentAny">Whether any request was handed over during the call.</param>
    /// <param name="WriteSent">Whether a state-changing request was handed over during the call.</param>
    /// <param name="Masker">Masks every text.</param>
    /// <param name="Partial">Builds the partial result of a sliced order (wire bodies included).</param>
    internal sealed record ErrorContext(
        string Method, bool Write, bool SentAny, bool WriteSent, Masker Masker, Func<SlicedOrderResult, OrderedMap> Partial);

    /// <summary>The contract name an SDK error maps to, or <see langword="null"/> when it is none of them.</summary>
    public static string? ContractErrorName(Exception error) => error switch
    {
        OrderRejectedException => "OrderRejectedError",
        AuthenticationException => "AuthenticationError",
        RateLimitException => "RateLimitError",
        NotFoundException => "NotFoundError",
        ServerException => "ServerError",
        ApiException => "APIError",
        OrderStatusUnknownException => Unknown,
        ResponseParseException => "ResponseParseError",
        RequestTimeoutException => "RequestTimeoutError",
        TransportException => "NetworkError",
        RequestValidationException => "RequestValidationError",
        ConfigurationException => "ConfigurationError",
        _ => null,
    };

    /// <summary>
    /// The error object of a reply (live-driver.md, "Reply"). The type is the contract name of the SDK's error; a
    /// refused argument is <c>ValueError</c>, and so is the SDK's own <see cref="ArgumentException"/> (the contract's
    /// <c>ValueError</c>) when nothing it could act on was handed over: for a state-changing call no state-changing
    /// request (its reads may have gone out: <c>place_sliced_order</c> reads the instrument before it refuses a plan),
    /// for a read no request at all. Anything else is <c>OrderStatusUnknownError</c> for a state-changing call (its
    /// outcome is ambiguous) and <c>NetworkError</c> for a read. An error that says nothing was sent
    /// (<c>ValueError</c>, <c>RequestValidationError</c>, <c>ConfigurationError</c>) after a state-changing request was
    /// handed over is not believed: the outcome is unknown.
    /// </summary>
    public static OrderedMap Error(Exception error, ErrorContext context)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(context);
        Masker masker = context.Masker;
        string? named = ContractErrorName(error);
        string type;
        string message;
        if (error is Unreplyable)
        {
            type = context.Write ? Unknown : "NetworkError";
            message = masker.Mask(error.Message);
        }
        else if (named is not null)
        {
            type = named;
            message = masker.Mask(error.Message);
        }
        else if (error is ArgumentError
                 || (error is ArgumentException && !(context.Write ? context.WriteSent : context.SentAny)))
        {
            type = "ValueError";
            message = masker.Mask(error.Message);
        }
        else
        {
            type = context.Write ? Unknown : "NetworkError";
            message = masker.Mask(error.GetType().Name + ": " + error.Message);
        }

        if (context.Write && context.WriteSent && PreSend.Contains(type))
        {
            message = masker.Mask(type + " after the request was handed over, so the outcome is unknown: " + error.Message);
            type = Unknown;
        }

        if (message.Length == 0)
        {
            message = type;
        }

        object? raw = null;
        string? emsg = null;
        int? status = null;
        if (error is ApiException api && type == named)
        {
            raw = Scrub(api.Raw, 0);
            emsg = api.Emsg is null ? null : masker.Mask(api.Emsg);
            status = api.HttpStatus;
        }
        else if (error is OrderStatusUnknownException unknown)
        {
            raw = BodyValue(unknown.Body);
            status = unknown.HttpStatus;
        }
        else if (error is ResponseParseException parse && type == named)
        {
            raw = BodyValue(parse.Body);
            status = parse.HttpStatus;
        }

        if (raw is string rawText)
        {
            raw = masker.Mask(rawText);
        }

        var output = new OrderedMap();
        output.Set("type", type);
        output.Set("message", message);
        output.Set("stat", raw is IReadOnlyDictionary<string, object?> map && map.TryGetValue("stat", out object? stat) && stat is string word ? word : null);
        output.Set("emsg", emsg);
        output.Set("http_status", status is null ? null : (long)status.Value);
        output.Set("raw", raw);
        output.Set("sliced_result", null);
        output.Set("fields", type == "RequestValidationError" ? Fields(error) : []);
        if (type == "RateLimitError")
        {
            // "sent": false only when the SDK's own limiter refused before anything went out (no status).
            output.Set("sent", status is not null);
        }

        if (context.Method == "place_sliced_order" && error is OrderStatusUnknownException { SlicedResult: { } partial })
        {
            try
            {
                output.Set("sliced_result", context.Partial(partial));
            }
            catch (Exception)
            {
                output.Set("type", Unknown);
                output.Set("message", "the partial sliced result could not be backed by its wire bodies");
                output.Set("sliced_result", null);
            }
        }

        return output;
    }

    private static object? BodyValue(string? body)
    {
        if (body is null)
        {
            return null;
        }

        try
        {
            return Scrub(Parse(body), 0);
        }
        catch (JsonParseException)
        {
            return body; // masked by the caller
        }
    }

    private static List<string> Fields(Exception error) =>
        error is RequestValidationException validation
            ? [.. validation.Errors
                .Where(field => field.Loc.Count > 0)
                .Select(field => string.Join(".", field.Loc.Select(part => Convert.ToString(part, CultureInfo.InvariantCulture))))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)]
            : [];

    /// <summary>
    /// A reply that needs no allocation-heavy work: when even an error reply cannot be written, the outcome is still
    /// never a success.
    /// </summary>
    public static string FallbackReply(long id, bool write) =>
        "{\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"error\":{\"type\":\"" + (write ? Unknown : "NetworkError")
        + "\",\"message\":\"the driver could not write its reply\",\"stat\":null,\"emsg\":null,"
        + "\"http_status\":null,\"raw\":null,\"sliced_result\":null,\"fields\":[]}}";
}

/// <summary>An argument the driver cannot convert: refused as <c>ValueError</c>, nothing is called.</summary>
internal sealed class ArgumentError(string message) : Exception(message);

/// <summary>The SDK answered but its outcome cannot be put in a reply: never a success, never a guess.</summary>
internal sealed class Unreplyable(string message) : Exception(message);

/// <summary>
/// The arguments of one request, converted strictly before the SDK call: a value of the wrong JSON type, a decimal that
/// is not one (or is a JSON fraction: a binary float is never used), and an argument the method does not take are
/// refused (<see cref="ArgumentError"/>). <see langword="null"/> means absent. Each conversion marks its argument used;
/// <see cref="Done"/> refuses any other.
/// </summary>
internal sealed class Args(IReadOnlyDictionary<string, object?> values)
{
    private static readonly Regex Date = new(@"\A\d{4}-\d{2}-\d{2}\z", RegexOptions.CultureInvariant);

    private static readonly Regex Offset = new(@"(?:Z|[+-]\d{2}:\d{2})\z", RegexOptions.CultureInvariant);

    private static readonly string[] InstantFormats =
        ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mmK"];

    private readonly HashSet<string> _used = new(StringComparer.Ordinal);

    public object? Take(string name)
    {
        _used.Add(name);
        return values.TryGetValue(name, out object? value) ? value : null;
    }

    /// <summary>Refuses every argument that was not taken (an absent <see langword="null"/> one is no argument).</summary>
    public void Done()
    {
        string[] unknown = [.. values
            .Where(entry => entry.Value is not null && !_used.Contains(entry.Key))
            .Select(entry => entry.Key)
            .Order(StringComparer.Ordinal)];
        if (unknown.Length > 0)
        {
            throw new ArgumentError("arguments this method does not take: " + string.Join(", ", unknown));
        }
    }

    /// <summary><paramref name="value"/> after <see cref="Done"/>: the last argument of a call, evaluated before it.</summary>
    public T Last<T>(T value)
    {
        Done();
        return value;
    }

    public string Required(string name) =>
        Take(name) is string text && text.Length > 0 ? text : throw new ArgumentError(name + " must be a non-empty string");

    public string? Text(string name) => Take(name) switch
    {
        null => null,
        string text => text,
        _ => throw new ArgumentError(name + " must be a string"),
    };

    public T? Enum<T>(string name, Func<string, T> of)
        where T : struct =>
        Text(name) is { } text ? of(text) : null;

    public long? Whole(string name) => Take(name) is { } value ? LongValue(name, value) : null;

    public int? Count(string name) => Take(name) is { } value ? IntValue(name, value) : null;

    public int RequiredCount(string name) =>
        Take(name) is { } value ? IntValue(name, value) : throw new ArgumentError(name + " is required");

    public bool? Flag(string name) => Take(name) switch
    {
        null => null,
        bool flag => flag,
        _ => throw new ArgumentError(name + " must be true or false"),
    };

    public bool RequiredFlag(string name) =>
        Take(name) is bool flag ? flag : throw new ArgumentError(name + " must be true or false");

    public PriceInput? Price(string name) => Take(name) is { } value ? DecimalValue(name, value) : null;

    public decimal RequiredDecimal(string name) =>
        Take(name) is { } value ? DecimalValue(name, value) : throw new ArgumentError(name + " is required");

    public TimeInput? Time(string name) => Take(name) is { } value ? TimeValue(name, value) : null;

    public TimeInput RequiredTime(string name) =>
        Take(name) is { } value ? TimeValue(name, value) : throw new ArgumentError(name + " is required");

    /// <summary>An OCO leg: <c>{"trigger_value", "price", "order_type", "trigger_price"}</c>, prices as strings.</summary>
    public OcoLeg? Leg(string name)
    {
        object? value = Take(name);
        if (value is null)
        {
            return null;
        }

        if (value is not IReadOnlyDictionary<string, object?> map)
        {
            throw new ArgumentError(name + " must be an object (an OCO leg)");
        }

        var leg = new Args(map);
        var built = new OcoLeg
        {
            TriggerValue = leg.Price("trigger_value"),
            Price = leg.Price("price"),
            TriggerPrice = leg.Price("trigger_price"),
        };
        if (leg.Enum("order_type", OrderType.Of) is { } orderType)
        {
            built = built with { OrderType = orderType };
        }

        try
        {
            leg.Done();
        }
        catch (ArgumentError error)
        {
            throw new ArgumentError(name + ": " + error.Message);
        }

        return built;
    }

    public static long LongValue(string name, object value) =>
        value is JsonNumber number && DriverProtocol.IsInteger(number)
            && long.TryParse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole)
            ? whole
            : throw new ArgumentError(name + " must be a whole number");

    public static int IntValue(string name, object value)
    {
        long whole = LongValue(name, value);
        return whole is >= int.MinValue and <= int.MaxValue ? (int)whole : throw new ArgumentError(name + " must be a whole number");
    }

    private static decimal DecimalValue(string name, object value)
    {
        switch (value)
        {
            case string text:
                return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal parsed)
                    ? parsed
                    : throw new ArgumentError(name + " is not a decimal number");
            case JsonNumber number when DriverProtocol.IsInteger(number):
                // A whole number is exact; a fraction must be a string.
                return decimal.TryParse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out decimal whole)
                    ? whole
                    : throw new ArgumentError(name + " is not a decimal number");
            default:
                throw new ArgumentError(name + " must be a decimal string");
        }
    }

    private static TimeInput TimeValue(string name, object value)
    {
        if (value is not string text)
        {
            return LongValue(name, value);
        }

        if (Date.IsMatch(text)
            && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day))
        {
            return day;
        }

        if (Offset.IsMatch(text)
            && DateTimeOffset.TryParseExact(
                text, InstantFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset instant))
        {
            return instant;
        }

        throw new ArgumentError(name + " is not a date or an ISO 8601 instant with an offset");
    }
}

/// <summary>The parameter records of the calls, from their contract (snake_case) argument names.</summary>
internal static class CallParams
{
    public static PlaceOrderParams PlaceOrder(Args a)
    {
        var p = new PlaceOrderParams
        {
            Exchange = a.Enum("exchange", Exchange.Of),
            Tradingsymbol = a.Text("tradingsymbol"),
            Quantity = a.Whole("quantity"),
            TransactionType = a.Enum("transaction_type", TransactionType.Of),
            Product = a.Enum("product", Product.Of),
            OrderType = a.Enum("order_type", OrderType.Of),
            Price = a.Price("price"),
            TriggerPrice = a.Price("trigger_price"),
            DisclosedQuantity = a.Whole("disclosed_quantity"),
            Tag = a.Text("tag"),
            BookLossPrice = a.Price("book_loss_price"),
            BookProfitPrice = a.Price("book_profit_price"),
            TrailPrice = a.Price("trail_price"),
            MarketProtection = a.Price("market_protection"),
            AlgoId = a.Text("algo_id"),
        };
        if (a.Enum("validity", Validity.Of) is { } validity)
        {
            p = p with { Validity = validity };
        }

        if (a.Flag("amo") is { } amo)
        {
            p = p with { Amo = amo };
        }

        a.Done();
        return p;
    }

    public static PlaceSlicedOrderParams PlaceSlicedOrder(Args a)
    {
        var p = new PlaceSlicedOrderParams
        {
            Exchange = a.Enum("exchange", Exchange.Of),
            Tradingsymbol = a.Text("tradingsymbol"),
            Quantity = a.Whole("quantity"),
            TransactionType = a.Enum("transaction_type", TransactionType.Of),
            Product = a.Enum("product", Product.Of),
            OrderType = a.Enum("order_type", OrderType.Of),
            Price = a.Price("price"),
            TriggerPrice = a.Price("trigger_price"),
            DisclosedQuantity = a.Whole("disclosed_quantity"),
            Tag = a.Text("tag"),
            BookLossPrice = a.Price("book_loss_price"),
            BookProfitPrice = a.Price("book_profit_price"),
            TrailPrice = a.Price("trail_price"),
            MarketProtection = a.Price("market_protection"),
            AlgoId = a.Text("algo_id"),
            MaxSliceQuantity = a.Whole("max_slice_quantity"),
        };
        if (a.Enum("validity", Validity.Of) is { } validity)
        {
            p = p with { Validity = validity };
        }

        if (a.Flag("amo") is { } amo)
        {
            p = p with { Amo = amo };
        }

        if (a.Count("max_slices") is { } maxSlices)
        {
            p = p with { MaxSlices = maxSlices };
        }

        a.Done();
        return p;
    }

    public static ModifyOrderParams ModifyOrder(Args a)
    {
        var p = new ModifyOrderParams
        {
            Exchange = a.Enum("exchange", Exchange.Of),
            Tradingsymbol = a.Text("tradingsymbol"),
            Quantity = a.Whole("quantity"),
            Price = a.Price("price"),
            OrderType = a.Enum("order_type", OrderType.Of),
            Product = a.Enum("product", Product.Of),
            TriggerPrice = a.Price("trigger_price"),
            Validity = a.Enum("validity", Validity.Of),
            Tag = a.Text("tag"),
            BookLossPrice = a.Price("book_loss_price"),
            BookProfitPrice = a.Price("book_profit_price"),
            TrailPrice = a.Price("trail_price"),
            AlgoId = a.Text("algo_id"),
        };
        a.Done();
        return p;
    }

    public static PlaceGttParams PlaceGtt(Args a)
    {
        var p = new PlaceGttParams
        {
            Exchange = a.Enum("exchange", Exchange.Of),
            Tradingsymbol = a.Text("tradingsymbol"),
            AlertType = a.Enum("alert_type", GttAlertType.Of),
            TriggerValue = a.Price("trigger_value"),
            Quantity = a.Whole("quantity"),
            TransactionType = a.Enum("transaction_type", TransactionType.Of),
            Product = a.Enum("product", Product.Of),
            OrderType = a.Enum("order_type", OrderType.Of),
            Tag = a.Text("tag"),
            Price = a.Price("price"),
            TriggerPrice = a.Price("trigger_price"),
            DisclosedQuantity = a.Whole("disclosed_quantity"),
        };
        if (a.Enum("validity", Validity.Of) is { } validity)
        {
            p = p with { Validity = validity };
        }

        if (a.Enum("alert_validity", GttValidity.Of) is { } alertValidity)
        {
            p = p with { AlertValidity = alertValidity };
        }

        a.Done();
        return p;
    }

    public static ModifyGttParams ModifyGtt(Args a)
    {
        var p = new ModifyGttParams
        {
            Exchange = a.Enum("exchange", Exchange.Of),
            Tradingsymbol = a.Text("tradingsymbol"),
            AlertType = a.Enum("alert_type", GttAlertType.Of),
            TriggerValue = a.Price("trigger_value"),
            Quantity = a.Whole("quantity"),
            TransactionType = a.Enum("transaction_type", TransactionType.Of),
            Product = a.Enum("product", Product.Of),
            OrderType = a.Enum("order_type", OrderType.Of),
            Tag = a.Text("tag"),
            Price = a.Price("price"),
            TriggerPrice = a.Price("trigger_price"),
            Validity = a.Enum("validity", Validity.Of),
            AlertValidity = a.Enum("alert_validity", GttValidity.Of),
            DisclosedQuantity = a.Whole("disclosed_quantity"),
        };
        a.Done();
        return p;
    }

    public static PlaceOcoParams PlaceOco(Args a)
    {
        var p = new PlaceOcoParams
        {
            Exchange = a.Enum("exchange", Exchange.Of),
            Tradingsymbol = a.Text("tradingsymbol"),
            TransactionType = a.Enum("transaction_type", TransactionType.Of),
            Quantity = a.Whole("quantity"),
            Product = a.Enum("product", Product.Of),
            StopLoss = a.Leg("stop_loss"),
            Target = a.Leg("target"),
            Tag = a.Text("tag"),
        };
        if (a.Enum("validity", Validity.Of) is { } validity)
        {
            p = p with { Validity = validity };
        }

        if (a.Enum("alert_validity", GttValidity.Of) is { } alertValidity)
        {
            p = p with { AlertValidity = alertValidity };
        }

        a.Done();
        return p;
    }

    public static ModifyOcoParams ModifyOco(Args a)
    {
        var p = new ModifyOcoParams
        {
            Exchange = a.Enum("exchange", Exchange.Of),
            Tradingsymbol = a.Text("tradingsymbol"),
            TransactionType = a.Enum("transaction_type", TransactionType.Of),
            Quantity = a.Whole("quantity"),
            Product = a.Enum("product", Product.Of),
            StopLoss = a.Leg("stop_loss"),
            Target = a.Leg("target"),
            Tag = a.Text("tag"),
            Validity = a.Enum("validity", Validity.Of),
            AlertValidity = a.Enum("alert_validity", GttValidity.Of),
        };
        a.Done();
        return p;
    }

    public static OrderMarginParams OrderMargin(Args a)
    {
        var p = new OrderMarginParams
        {
            Exchange = a.Enum("exchange", Exchange.Of),
            Tradingsymbol = a.Text("tradingsymbol"),
            Quantity = a.Whole("quantity"),
            Price = a.Price("price"),
            Product = a.Enum("product", Product.Of),
            TransactionType = a.Enum("transaction_type", TransactionType.Of),
            OrderType = a.Enum("order_type", OrderType.Of),
            TriggerPrice = a.Price("trigger_price"),
            BookLossPrice = a.Price("book_loss_price"),
            OrderId = a.Text("order_id"),
            SnoNumber = a.Text("sno_number"),
        };
        a.Done();
        return p;
    }

    public static HoldingsParams Holdings(Args a)
    {
        var p = new HoldingsParams();
        if (a.Enum("product", Product.Of) is { } product)
        {
            p = p with { Product = product };
        }

        a.Done();
        return p;
    }

    public static HistoricalDataParams HistoricalData(Args a)
    {
        var p = new HistoricalDataParams
        {
            From = a.Time("from_date"),
            To = a.Time("to_date"),
            Interval = a.Take("interval") switch
            {
                null => null,
                string text => text,
                object number => Args.IntValue("interval", number).ToString(CultureInfo.InvariantCulture),
            },
        };
        a.Done();
        return p;
    }

    public static DownloadInstrumentsParams DownloadInstruments(Args a)
    {
        var p = new DownloadInstrumentsParams { DestDir = a.Text("dest_dir") };
        if (a.Flag("force") is { } force)
        {
            p = p with { Force = force };
        }

        a.Done();
        return p;
    }

    /// <summary>The <c>request</c> payload: JSON numbers as exact SDK values, nested maps and lists kept.</summary>
    public static IReadOnlyDictionary<string, object?> Payload(Args a) =>
        a.Take("payload") is IReadOnlyDictionary<string, object?> map
            ? (IReadOnlyDictionary<string, object?>)PayloadValue(map, 0)!
            : throw new ArgumentError("payload must be an object");

    private static object? PayloadValue(object? value, int depth)
    {
        if (depth > DriverProtocol.MaxDepth)
        {
            throw new ArgumentError("payload is nested too deeply");
        }

        switch (value)
        {
            case JsonNumber number:
                if (DriverProtocol.IsInteger(number)
                    && long.TryParse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole))
                {
                    return whole;
                }

                return decimal.TryParse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal exact)
                    ? exact
                    : throw new ArgumentError("a payload number out of range");
            case IReadOnlyDictionary<string, object?> map:
                var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach ((string key, object? item) in map)
                {
                    copy[key] = PayloadValue(item, depth + 1);
                }

                return copy;
            case IReadOnlyList<object?> list:
                return list.Select(item => PayloadValue(item, depth + 1)).ToList();
            default:
                return value;
        }
    }

    public static RequestParams Request(Args a)
    {
        var p = new RequestParams { StateChanging = a.RequiredFlag("state_changing") };
        switch (a.Take("expect"))
        {
            case null:
                break;
            case "object":
                p = p with { Expect = Expect.Object };
                break;
            case "list":
                p = p with { Expect = Expect.List };
                break;
            default:
                throw new ArgumentError("expect must be \"object\" or \"list\"");
        }

        a.Done();
        return p;
    }
}

/// <summary>
/// Masks the secrets in a text: bearer tokens and secret <c>key=value</c> / JSON pairs (the SDK's own redaction), and
/// every known secret value (the token, the keys, the nonce, the account id), ignoring case. Values shorter than four
/// characters are not known secrets: they could match ordinary text. Thread-safe.
/// </summary>
internal sealed class Masker
{
    private const int MinSecret = 4;

    private static readonly Regex SecretName = new(
        "TOKEN|SECRET|KEY|PASSWORD|CHECKSUM|AUTH|CODE|ACCOUNT|CLIENT_ID", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly Lock _gate = new();
    private readonly HashSet<string> _values = new(StringComparer.Ordinal);
    private volatile Regex? _pattern;

    public Masker(IEnumerable<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        foreach (string secret in secrets)
        {
            Add(secret);
        }
    }

    /// <summary>Adds a secret value (ignored when shorter than four characters after trimming).</summary>
    public void Add(string? secret)
    {
        if (secret is null)
        {
            return;
        }

        string value = secret.Trim();
        lock (_gate)
        {
            if (value.Length < MinSecret || !_values.Add(value))
            {
                return;
            }

            // Longest first, so a secret that contains another is masked whole.
            _pattern = new Regex(
                string.Join('|', _values.OrderByDescending(v => v.Length).Select(Regex.Escape)),
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }

    /// <summary><paramref name="text"/> with every secret masked (<c>""</c> for <see langword="null"/>).</summary>
    public string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        string output = Redactor.Redact(text);
        return _pattern is { } pattern ? pattern.Replace(output, DriverProtocol.MaskText) : output;
    }

    /// <summary>
    /// The secret values of an environment: every variable whose name says token, secret, key, password, checksum,
    /// auth, code, account or client id.
    /// </summary>
    public static List<string> EnvSecrets(IEnumerable<KeyValuePair<string, string>> env) =>
        [.. env.Where(entry => entry.Value is not null && SecretName.IsMatch(entry.Key)).Select(entry => entry.Value)];
}

/// <summary>
/// The driver's log: one masked line per entry (carriage returns and newlines become spaces), on the driver's stderr
/// in the program. <see cref="LoggerFactory"/> sends the SDK's own log lines (information and above) here too.
/// Thread-safe; a log that cannot be written is dropped.
/// </summary>
internal sealed class DriverLog
{
    private readonly TextWriter _sink;
    private readonly Lock _gate = new();

    public DriverLog(TextWriter sink, Masker masker)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        Masker = masker ?? throw new ArgumentNullException(nameof(masker));
        LoggerFactory = new Factory(this);
    }

    public Masker Masker { get; }

    /// <summary>A logger factory for the client's <see cref="ClientConfig.LoggerFactory"/>.</summary>
    public ILoggerFactory LoggerFactory { get; }

    /// <summary>Writes <paramref name="text"/> masked, as one line.</summary>
    public void Line(string text)
    {
        string masked = Masker.Mask(text).Replace('\r', ' ').Replace('\n', ' ');
        lock (_gate)
        {
            try
            {
                _sink.Write(masked + "\n");
                _sink.Flush();
            }
            catch (IOException)
            {
                // stderr is gone: nothing left to tell
            }
            catch (ObjectDisposedException)
            {
                // the same
            }
        }
    }

    private sealed class Factory(DriverLog log) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => new Logger(log, categoryName);

        public void AddProvider(ILoggerProvider provider)
        {
            // One sink only: the driver's stderr.
        }

        public void Dispose()
        {
            // Nothing to release.
        }
    }

    private sealed class Logger(DriverLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel is >= LogLevel.Information and < LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            ArgumentNullException.ThrowIfNull(formatter);
            log.Line(category + " " + logLevel + ": " + formatter(state, exception)
                + (exception is null ? "" : " (" + exception.GetType().Name + ")"));
        }
    }
}

/// <summary>
/// A writer that masks each line before it reaches <c>target</c>: the driver's stderr, and what any library writes to
/// the console's output writer once the protocol stream has been taken. A line is written whole (a partial line is held
/// until its newline, so a secret split across two writes is still masked), or in pieces of 64 Ki characters when it
/// is longer; <see cref="TextWriter.Dispose()"/> writes what is held. Thread-safe.
/// </summary>
internal sealed class MaskingWriter(TextWriter target, Masker masker) : TextWriter(CultureInfo.InvariantCulture)
{
    private const int MaxHeld = 65_536;

    private readonly Lock _gate = new();
    private readonly StringBuilder _held = new();

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        lock (_gate)
        {
            Hold(value);
        }
    }

    public override void Write(string? value)
    {
        if (value is null)
        {
            return;
        }

        lock (_gate)
        {
            foreach (char c in value)
            {
                Hold(c);
            }
        }
    }

    public override void Write(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        Write(new string(buffer, index, count));
    }

    public override void Flush()
    {
        lock (_gate)
        {
            Swallow(target.Flush);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_gate)
            {
                if (_held.Length > 0)
                {
                    Emit(newline: false);
                }

                Swallow(target.Flush);
            }
        }

        base.Dispose(disposing);
    }

    private void Hold(char c)
    {
        if (c == '\n')
        {
            Emit(newline: true);
            return;
        }

        _held.Append(c);
        if (_held.Length >= MaxHeld)
        {
            Emit(newline: false);
        }
    }

    private void Emit(bool newline)
    {
        string text = masker.Mask(_held.ToString()) + (newline ? "\n" : "");
        _held.Clear();
        Swallow(() =>
        {
            target.Write(text);
            target.Flush();
        });
    }

    private static void Swallow(Action write)
    {
        try
        {
            write();
        }
        catch (IOException)
        {
            // stderr is gone: nothing left to tell
        }
        catch (ObjectDisposedException)
        {
            // the same
        }
    }
}
