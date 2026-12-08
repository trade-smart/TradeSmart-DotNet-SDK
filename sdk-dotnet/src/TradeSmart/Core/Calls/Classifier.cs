using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Calls;

/// <summary>The outcome of <see cref="Classifier.Classify(string, int, string, bool, Expect)"/>.</summary>
internal abstract record Classified
{
    private Classified()
    {
    }

    /// <summary>A success: the parsed body.</summary>
    /// <param name="Body">An <see cref="OrderedMap"/> or a read-only list, as <see cref="JsonReader"/> gives it.</param>
    internal sealed record Ok(object? Body) : Classified;

    /// <summary>The empty signal: a <c>Not_Ok</c> "no data" reply on an endpoint that allows empty (contract §4.3).</summary>
    internal sealed record Empty : Classified
    {
        /// <summary>The one instance.</summary>
        public static readonly Empty Instance = new();
    }

    /// <summary>A failure.</summary>
    /// <param name="Error">The exception to throw.</param>
    internal sealed record Failed(TradeSmartException Error) : Classified;
}

/// <summary>A response body parsed once: what the classifier reads and what a response log line takes its stat from.</summary>
/// <param name="Text">The body as text, as received.</param>
/// <param name="IsJson">Whether the text is valid JSON (a body too deep to parse counts as not valid).</param>
/// <param name="Data">The parsed value when <paramref name="IsJson"/>, else <see langword="null"/>.</param>
internal sealed record ParsedBody(string Text, bool IsJson, object? Data)
{
    /// <summary>The top-level <c>stat</c> when the body is a JSON object whose <c>stat</c> is a string, else <see langword="null"/>.</summary>
    public string? Stat => Data is OrderedMap map && map.TryGetValue("stat", out object? stat) ? stat as string : null;
}

/// <summary>
/// Response classification (contract §4.2 rows 1 to 18, §4.2.1, §4.3), the sans-IO part shared by the blocking and the
/// async path.
/// </summary>
/// <remarks>
/// The body is parsed whatever the HTTP status; <c>stat</c> and <c>emsg</c> decide. On a state-changing call a body
/// that neither confirms nor definitely rejects the request is an <see cref="OrderStatusUnknownException"/>, never a
/// success or a rejection. No error chains the parser's exception (its message could hold body text). Turning a
/// success body into a model is the call path's step after this one: there an internal <c>ModelParseException</c>
/// becomes <see cref="ResponseParseException"/> on a read and <see cref="OrderStatusUnknownException"/> on a
/// state-changing call, never chained.
/// </remarks>
internal static class Classifier
{
    private const string NotOk = "Not_Ok";

    /// <summary>The authentication words of row 11, lower case; matched with <see cref="AuthFold"/>.</summary>
    private static readonly string[] AuthWords =
        ["session expired", "invalid access token", "invalid session", "invalid user id", "invalid acct id"];

    private static readonly string[] EmsgKeys = ["emsg"];
    private static readonly string[] IcebergReasonKeys = ["rejreason", "emsg"];

    /// <summary>
    /// Parses a body once. Text that is not one JSON document (a lone surrogate escape and nesting deeper than
    /// <see cref="JsonReader.MaxDepth"/> included) is marked not JSON. A leading byte-order mark (U+FEFF, the decoded
    /// <c>EF BB BF</c>) is not skipped: such a body is not JSON, as in Python and Java.
    /// </summary>
    public static ParsedBody Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            return new ParsedBody(text, true, JsonReader.Parse(text));
        }
        catch (JsonParseException)
        {
            return new ParsedBody(text, false, null);
        }
    }

    /// <summary>
    /// Classifies a body on an endpoint that never allows empty, with no <c>Retry-After</c> on a
    /// <see cref="RateLimitException"/>.
    /// </summary>
    /// <param name="endpoint">The canonical endpoint name, such as <c>PlaceGTTOrder</c>.</param>
    /// <param name="httpStatus">The HTTP status (a 3xx is classified like a 2xx).</param>
    /// <param name="bodyText">The response body as text.</param>
    /// <param name="stateChanging">Whether the call is never retried (an ambiguous answer is unknown).</param>
    /// <param name="expect">The shape the caller asked for.</param>
    public static Classified Classify(string endpoint, int httpStatus, string bodyText, bool stateChanging, Expect expect) =>
        Classify(endpoint, httpStatus, bodyText, stateChanging, expect, allowEmpty: false, retryAfter: null);

    /// <summary>Classifies one response.</summary>
    /// <param name="endpoint">The canonical endpoint name, such as <c>PlaceGTTOrder</c>.</param>
    /// <param name="httpStatus">The HTTP status (a 3xx is classified like a 2xx).</param>
    /// <param name="bodyText">The response body as text.</param>
    /// <param name="stateChanging">Whether the call is never retried (an ambiguous answer is unknown).</param>
    /// <param name="expect">The shape the caller asked for.</param>
    /// <param name="allowEmpty">
    /// Whether a <c>Not_Ok</c> "no data" reply (or a bare <c>[]</c>) is an empty list (contract §4.3); ignored on the
    /// GTT, OCO and iceberg writes.
    /// </param>
    /// <param name="retryAfter">A finite <c>Retry-After</c> from the response headers, put on a <see cref="RateLimitException"/>.</param>
    /// <returns>The parsed body, the empty signal, or the exception to throw.</returns>
    public static Classified Classify(
        string endpoint, int httpStatus, string bodyText, bool stateChanging, Expect expect, bool allowEmpty, TimeSpan? retryAfter) =>
        Classify(endpoint, httpStatus, Parse(bodyText), stateChanging, expect, allowEmpty, retryAfter);

    /// <summary>Classifies one response already parsed by <see cref="Parse"/> (the call path parses each body once).</summary>
    /// <param name="endpoint">The canonical endpoint name.</param>
    /// <param name="httpStatus">The HTTP status.</param>
    /// <param name="body">The parsed body.</param>
    /// <param name="stateChanging">Whether the call is never retried.</param>
    /// <param name="expect">The shape the caller asked for.</param>
    /// <param name="allowEmpty">Whether a "no data" reply is an empty list.</param>
    /// <param name="retryAfter">A finite <c>Retry-After</c>, put on a <see cref="RateLimitException"/>.</param>
    /// <returns>The parsed body, the empty signal, or the exception to throw.</returns>
    public static Classified Classify(
        string endpoint, int httpStatus, ParsedBody body, bool stateChanging, Expect expect, bool allowEmpty, TimeSpan? retryAfter)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(body);
        return new Call(endpoint, httpStatus, body.Text, stateChanging, retryAfter).Classify(body, expect, allowEmpty);
    }

    /// <summary>Whether <paramref name="emsg"/> holds an authentication word, ignoring case as Python's <c>re.IGNORECASE</c>.</summary>
    internal static bool IsAuthenticationMessage(string emsg)
    {
        string folded = AuthFold(emsg);
        foreach (string word in AuthWords)
        {
            if (folded.Contains(word, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The case equivalence of Python's <c>re.IGNORECASE</c> on a str pattern, for the ASCII words of row 11: ASCII
    /// letters lower-cased, and the non-ASCII characters that match an ASCII letter there (the dotted capital I and the
    /// dotless i match <c>i</c>, the long s matches <c>s</c>, the Kelvin sign matches <c>k</c>). Any other character is
    /// kept and so never matches. Independent of the machine's culture.
    /// </summary>
    private static string AuthFold(string text) =>
        string.Create(text.Length, text, static (span, source) =>
        {
            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                span[i] = c switch
                {
                    >= 'A' and <= 'Z' => (char)(c + ('a' - 'A')),
                    'İ' or 'ı' => 'i',
                    'ſ' => 's',
                    'K' => 'k',
                    _ => c,
                };
            }
        });

    /// <summary>Why a success word is not a success, or <see langword="null"/> when it is (contract §4.2.1).</summary>
    private static string? AckProblem(OrderedMap map, string ackField)
    {
        if (!map.TryGetValue(ackField, out object? ack) || ack is not string id || Whitespace.IsBlank(id))
        {
            return "without a non-blank " + ackField;
        }

        map.TryGetValue("emsg", out object? emsg);
        return emsg is null || (emsg is string text && Whitespace.IsBlank(text)) ? null : "with an error message";
    }

    /// <summary>The first non-blank string among <paramref name="keys"/>, else the first string, else <see langword="null"/>.</summary>
    private static string? Reason(OrderedMap map, string[] keys)
    {
        string? first = null;
        foreach (string key in keys)
        {
            if (map.TryGetValue(key, out object? value) && value is string text)
            {
                if (!Whitespace.IsBlank(text))
                {
                    return text;
                }

                first ??= text;
            }
        }

        return first;
    }

    private static string? RequestTime(OrderedMap map) =>
        map.TryGetValue("request_time", out object? value) ? value as string : null;

    /// <summary>The API error classes a response can map to.</summary>
    private enum Kind
    {
        Authentication,
        RateLimit,
        Server,
        NotFound,
        Rejected,
        PriceBand,
        Api,
    }

    /// <summary>One response being classified.</summary>
    private sealed class Call(string endpoint, int status, string text, bool stateChanging, TimeSpan? retryAfter)
    {
        public Classified Classify(ParsedBody body, Expect expect, bool allowEmpty)
        {
            if (!body.IsJson)
            {
                // Rows 1-3 (a body too deep to parse counts as not valid JSON).
                return Unexpected("response is not valid JSON");
            }

            bool ownWords = SuccessWords.HasOwnWords(endpoint);
            if (body.Data is IReadOnlyList<object?> list)
            {
                // Rows 4-7. An endpoint with its own success words acknowledges with an object, whatever expect says.
                if (ownWords || (stateChanging && (status >= 400 || expect == Expect.Object)))
                {
                    return Unknown("expected a JSON object but received a list");
                }

                if (status >= 400)
                {
                    return Failed(
                        StatusClass() ?? (status == 404 ? Kind.NotFound : Kind.Api),
                        endpoint + " failed: HTTP " + status.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        emsg: null,
                        requestTime: null,
                        raw: list);
                }

                if (expect == Expect.List || (allowEmpty && list.Count == 0))
                {
                    return new Classified.Ok(list);
                }

                return ParseError("expected a JSON object but received a list");
            }

            string what = "unexpected response shape";
            if (body.Data is OrderedMap map)
            {
                map.TryGetValue("stat", out object? stat);
                if (SuccessWords.IsFailureWord(endpoint, stat))
                {
                    // Invalid Oi: a definite failure decided by the stat alone (al_id, emsg and the HTTP status do not
                    // matter), before the success check.
                    return Failed(Kind.Rejected, SuccessWords.InvalidOi, (string)stat!, RequestTime(map), map);
                }

                bool success = SuccessWords.IsSuccess(endpoint, stat);
                string? ackField = SuccessWords.AckField(endpoint);
                if (success && ackField is not null && AckProblem(map, ackField) is { } problem)
                {
                    success = false;
                    what = "success word " + problem;
                }

                if (success)
                {
                    // Rows 8-9.
                    if (expect == Expect.Object)
                    {
                        return new Classified.Ok(map);
                    }

                    const string Wrong = "expected a JSON list but received an object";
                    return stateChanging ? Unknown(Wrong) : ParseError(Wrong);
                }

                if (NotOk.Equals(stat))
                {
                    return NotOkFailure(map, EmsgKeys, allowEmpty && !ownWords);
                }

                if (SuccessWords.IcebergFailure.Equals(stat) && SuccessWords.IsIcebergWrite(endpoint))
                {
                    return NotOkFailure(map, IcebergReasonKeys, allowEmpty: false);
                }
            }

            // Rows 17-18: any other JSON (an object without a valid stat, a scalar).
            return Unexpected(what);
        }

        /// <summary>Rows 10-16: a definite failure; the text is the first non-blank string of <paramref name="keys"/>.</summary>
        private Classified NotOkFailure(OrderedMap map, string[] keys, bool allowEmpty)
        {
            string? emsg = Reason(map, keys);
            if (allowEmpty && emsg is not null && emsg.ToLowerInvariant().Contains("no data", StringComparison.Ordinal))
            {
                return Classified.Empty.Instance;
            }

            Kind kind;
            if (status is 401 or 403 || (emsg is not null && IsAuthenticationMessage(emsg)))
            {
                kind = Kind.Authentication;
            }
            else if (status == 429)
            {
                kind = Kind.RateLimit;
            }
            else if (status >= 500)
            {
                // A JSON Not_Ok is a definitive answer: the order was not accepted.
                kind = stateChanging ? Kind.Rejected : Kind.Server;
            }
            else if (status == 404)
            {
                kind = Kind.NotFound;
            }
            else
            {
                kind = stateChanging ? Kind.Rejected : Kind.Api;
            }

            if (kind == Kind.Rejected && Rejections.IsPriceBandEndpoint(endpoint)
                && Rejections.Kind(emsg) == Rejections.PriceBand)
            {
                // Contract §4.2.2: a refusal for its price. Only rows 13 and 15 get here (the rows before them won).
                kind = Kind.PriceBand;
            }

            string message = emsg is not null && !Whitespace.IsBlank(emsg)
                ? endpoint + " failed: " + emsg
                : endpoint + " failed (no error message from the server)";
            return Failed(kind, message, emsg, RequestTime(map), map);
        }

        /// <summary>Rows 1-3 and 17-18: unknown on a write; on a read the status class, else a parse error.</summary>
        private Classified.Failed Unexpected(string what)
        {
            if (stateChanging)
            {
                return Unknown(what);
            }

            return StatusClass() is { } kind
                ? Failed(kind, endpoint + " failed: HTTP " + StatusText, emsg: null, requestTime: null, raw: text)
                : ParseError(what);
        }

        private Classified.Failed Unknown(string what) =>
            new(new OrderStatusUnknownException(
                endpoint,
                what + " (HTTP " + StatusText + "); the request may have been executed, check "
                + SuccessWords.CheckHint(endpoint) + " before retrying",
                status,
                text));

        private Classified.Failed ParseError(string what) =>
            new(new ResponseParseException(endpoint + ": " + what, endpoint, status, text));

        private string StatusText => status.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>429, 401/403 and 5xx; <see langword="null"/> for any other status (404 and 3xx included).</summary>
        private Kind? StatusClass() => status switch
        {
            429 => Kind.RateLimit,
            401 or 403 => Kind.Authentication,
            >= 500 => Kind.Server,
            _ => null,
        };

        private Classified.Failed Failed(Kind kind, string message, string? emsg, string? requestTime, object raw) =>
            new(kind switch
            {
                Kind.Authentication => new AuthenticationException(message, endpoint, status, emsg, requestTime, raw),
                Kind.RateLimit => new RateLimitException(message, endpoint, status, emsg, requestTime, raw, retryAfter),
                Kind.Server => new ServerException(message, endpoint, status, emsg, requestTime, raw),
                Kind.NotFound => new NotFoundException(message, endpoint, status, emsg, requestTime, raw),
                Kind.Rejected => new OrderRejectedException(message, endpoint, status, emsg, requestTime, raw),
                Kind.PriceBand => new PriceBandException(message, endpoint, status, emsg, requestTime, raw),
                _ => new ApiException(message, endpoint, status, emsg, requestTime, raw),
            });
    }
}
