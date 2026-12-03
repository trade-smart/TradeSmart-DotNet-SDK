using System.Globalization;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Endpoints;

/// <summary>A model parser: one wire object to a model (the generated <c>Parse</c>).</summary>
/// <typeparam name="T">The model.</typeparam>
internal delegate T ModelParser<out T>(IReadOnlyDictionary<string, object?> wire, ParseContext context);

/// <summary>
/// What every read endpoint shares (contract §2.3, §4.3, §7.3; Python <c>endpoints/base.py</c>): the read call spec,
/// the argument checks and the decoders of an object, a list and a <c>values</c> list.
/// </summary>
internal static class Reads
{
    /// <summary>
    /// A read: not state-changing, authenticated, retried by the call path (§5.1); a name with a rate group keeps it
    /// (<c>GetQuotes</c>, <c>TPSeries</c>, <c>GetOptionChain</c>).
    /// </summary>
    public static CallSpec<T> Read<T>(
        string endpoint, OrderedMap payload, Expect expect, bool allowEmpty, Func<Classified, ResponseInfo, T> decode) =>
        new(endpoint, payload, decode, stateChanging: false, expect, allowEmpty);

    /// <summary>A payload from key, value pairs, in their order.</summary>
    public static OrderedMap Payload(params ReadOnlySpan<(string Key, string Value)> entries)
    {
        var payload = new OrderedMap();
        foreach ((string key, string value) in entries)
        {
            payload.Set(key, value);
        }

        return payload;
    }

    /// <summary>The upper-case wire code of a known exchange.</summary>
    /// <exception cref="RequestValidationException">Field <c>exch</c>: not one of <see cref="Exchange"/>'s members.</exception>
    public static string ExchangeCode(Exchange exchange) =>
        exchange.IsKnown ? exchange.Wire : throw RequestValidationException.Of("exch", "enum", "unknown exchange");

    /// <summary><paramref name="value"/> unchanged; <see langword="null"/> is refused (Python <c>require_str</c>).</summary>
    /// <exception cref="RequestValidationException">On <paramref name="field"/>.</exception>
    public static string Text(string? value, string field) => value ?? throw Invalid(field, "must be a string");

    /// <summary>The wire text of a request time (§2.3): epoch seconds.</summary>
    /// <exception cref="RequestValidationException">Field <c>time</c>: a local or unspecified <see cref="DateTime"/>, or no value.</exception>
    public static string Epoch(TimeInput time) =>
        TimeConversion.ToEpochSeconds(time).ToString(CultureInfo.InvariantCulture);

    /// <summary>One field refused with <c>value_error</c> (Python <c>invalid_field</c>).</summary>
    public static RequestValidationException Invalid(string field, string message) =>
        RequestValidationException.Of(field, "value_error", message);

    /// <summary>
    /// The parse context of <paramref name="endpoint"/>: an unrecognised timestamp shape and fields set to
    /// <see langword="null"/> are WARNINGs on the <c>tradesmart</c> logger, as Python logs them.
    /// </summary>
    public static ParseContext Context(SdkLog log, string endpoint) => new()
    {
        Endpoint = endpoint,
        OnUnknownShape = shape => log.Write(
            LogCategory.Root, LogLevel.Warning, "Unrecognised timestamp format '" + shape + "'; value left as null"),
        OnLenientFields = (subject, keys) => log.Write(
            LogCategory.Root,
            LogLevel.Warning,
            "Could not parse field(s) " + string.Join(", ", keys.Order(StringComparer.Ordinal)) + " of a " + subject
                + " record; set to null (original value kept in Raw)"),
    };

    /// <summary>Decodes a success object into one model.</summary>
    public static Func<Classified, ResponseInfo, T> Object<T>(string endpoint, ParseContext context, ModelParser<T> parse) =>
        (result, _) => result is Classified.Ok { Body: IReadOnlyDictionary<string, object?> body }
            ? parse(body, context)
            : throw NotAnObject(endpoint);

    /// <summary>
    /// Decodes a success list into models: the empty signal and <c>[]</c> are an empty list, a body that is not a list
    /// or an item that is not an object is a <see cref="ResponseParseException"/>.
    /// </summary>
    public static Func<Classified, ResponseInfo, IReadOnlyList<T>> List<T>(
        string endpoint, ParseContext context, ModelParser<T> parse) =>
        (result, response) => result switch
        {
            Classified.Empty => ModelSupport.Own<T>([]),
            Classified.Ok { Body: IReadOnlyList<object?> items } => Models(endpoint, items, context, parse),
            _ => throw ParseError(endpoint, "expected a JSON list", response),
        };

    /// <summary>
    /// Decodes <c>{"stat":"Ok","values":[...]}</c> into models (<c>SearchScrip</c>, <c>GetOptionChain</c>): the empty
    /// signal and <c>[]</c> are an empty list; a missing <c>values</c> list is a <see cref="ResponseParseException"/>.
    /// </summary>
    public static Func<Classified, ResponseInfo, IReadOnlyList<T>> Values<T>(
        string endpoint, ParseContext context, ModelParser<T> parse) =>
        (result, response) => result switch
        {
            Classified.Empty or Classified.Ok { Body: IReadOnlyList<object?> { Count: 0 } } => ModelSupport.Own<T>([]),
            Classified.Ok { Body: IReadOnlyDictionary<string, object?> body }
                when body.TryGetValue("values", out object? values) && values is IReadOnlyList<object?> items =>
                Models(endpoint, items, context, parse),
            _ => throw ParseError(endpoint, "response has no 'values' list", response),
        };

    /// <summary>Each item parsed, in order, as a read-only list; an item that is not an object fails the response.</summary>
    /// <exception cref="ModelParseException">An item is not an object, or cannot be parsed.</exception>
    public static IReadOnlyList<T> Models<T>(
        string endpoint, IReadOnlyList<object?> items, ParseContext context, ModelParser<T> parse)
    {
        var models = new T[items.Count];
        for (int i = 0; i < models.Length; i++)
        {
            models[i] = items[i] is IReadOnlyDictionary<string, object?> item ? parse(item, context) : throw NotAnObject(endpoint);
        }

        return ModelSupport.Own(models);
    }

    /// <summary><c>&lt;Endpoint&gt;: &lt;what&gt;</c>, with the response's status and (redacted) body.</summary>
    public static ResponseParseException ParseError(string endpoint, string what, ResponseInfo response) =>
        new(endpoint + ": " + what, endpoint, response.HttpStatus, response.BodyText);

    /// <summary>"Could not parse &lt;Endpoint&gt; response (expected a JSON object)" (§4.3).</summary>
    private static ModelParseException NotAnObject(string endpoint) => new(endpoint, endpoint, [], protectedKey: false);
}
