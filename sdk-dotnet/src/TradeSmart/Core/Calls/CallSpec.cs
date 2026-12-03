using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Calls;

/// <summary>The response a success was decoded from, for the messages and bodies of decoding errors.</summary>
/// <param name="HttpStatus">The HTTP status.</param>
/// <param name="BodyText">The body as text (unredacted: an exception built from it redacts it).</param>
internal sealed record ResponseInfo(int HttpStatus, string BodyText)
{
    /// <summary>The status and the body length; never the body.</summary>
    public override string ToString() => $"ResponseInfo[status={HttpStatus}, body={BodyText.Length} chars]";
}

/// <summary>
/// One REST call, described in full before anything is sent (contract §2.5, §4.2, §5): what <see cref="CallEngine"/>
/// runs for every client method. A typed method validates its parameters and builds the payload before it makes the
/// spec, so a <see cref="Errors.RequestValidationException"/> is raised before the logged block (no outcome line).
/// </summary>
/// <remarks>
/// The guards cannot be bypassed by a spec: the endpoint takes its documented spelling, a name the safety rules know is
/// state-changing whatever <c>stateChanging</c> says (as is an endpoint with its own success words, §4.2.1), and a name
/// with a rate group keeps it. The <see cref="Classifier"/> therefore always gets the canonical name and flag.
/// </remarks>
/// <typeparam name="T">The method's result.</typeparam>
internal sealed class CallSpec<T>
{
    private byte[]? _body;

    /// <summary>Describes a call.</summary>
    /// <param name="endpoint">The endpoint name; normalised by <see cref="RequestNames.Canonical"/>.</param>
    /// <param name="payload">
    /// The wire payload in wire key order: each value a string, or a nested object or list of such values (the OCO
    /// bodies, §2.9); copied at the top level.
    /// </param>
    /// <param name="decode">
    /// Turns a success (<see cref="Classified.Ok"/> or <see cref="Classified.Empty"/>) into the result. It may throw an
    /// SDK exception (an unusable order acknowledgement is <see cref="Errors.OrderStatusUnknownException"/>) or the
    /// internal <c>ModelParseException</c>, which the engine maps (a read: <see cref="Errors.ResponseParseException"/>;
    /// a state-changing call: <see cref="Errors.OrderStatusUnknownException"/>; never chained).
    /// </param>
    /// <param name="stateChanging">Never retried; an ambiguous outcome is <see cref="Errors.OrderStatusUnknownException"/>.</param>
    /// <param name="expect">The success shape.</param>
    /// <param name="allowEmpty">Whether a <c>Not_Ok</c> "no data" reply is the empty signal (§4.3).</param>
    /// <param name="rateGroup">The client-side rate group (§3.4); a name with a group of its own always keeps it.</param>
    /// <param name="authenticated">
    /// Whether <c>Authorization: Bearer &lt;token&gt;</c> is sent (false only for <c>GenAcsTok</c> through
    /// <c>GenerateSession</c>).
    /// </param>
    /// <param name="ackId">The result's order id (alert id for the GTT and OCO writes) for the outcome line, or <see langword="null"/>.</param>
    /// <exception cref="Errors.ConfigurationException">The endpoint is not ASCII letters after trimming.</exception>
    public CallSpec(
        string endpoint,
        IReadOnlyDictionary<string, object?> payload,
        Func<Classified, ResponseInfo, T> decode,
        bool stateChanging = false,
        Expect expect = Expect.Object,
        bool allowEmpty = false,
        string? rateGroup = null,
        bool authenticated = true,
        Func<T, string?>? ackId = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(decode);
        CanonicalName name = RequestNames.Canonical(endpoint);
        Endpoint = name.Endpoint;
        StateChanging = stateChanging || name.StateChanging || SuccessWords.HasOwnWords(name.Endpoint);
        RateGroup = name.RateGroup ?? rateGroup;
        var copy = new OrderedMap();
        foreach ((string key, object? value) in payload)
        {
            copy.Set(key, value);
        }

        Payload = copy;
        Decode = decode;
        Expect = expect;
        AllowEmpty = allowEmpty;
        Authenticated = authenticated;
        AckId = ackId ?? (static _ => null);
    }

    /// <summary>The endpoint name to send, in its documented spelling when the guards know it.</summary>
    public string Endpoint { get; }

    /// <summary>The wire payload, in wire key order.</summary>
    public IReadOnlyDictionary<string, object?> Payload { get; }

    /// <summary>Whether the call is state-changing (sent at most once, never retried).</summary>
    public bool StateChanging { get; }

    /// <summary>The success shape.</summary>
    public Expect Expect { get; }

    /// <summary>Whether a "no data" reply is the empty signal.</summary>
    public bool AllowEmpty { get; }

    /// <summary>The client-side rate group, or <see langword="null"/>.</summary>
    public string? RateGroup { get; }

    /// <summary>Whether the bearer token is sent.</summary>
    public bool Authenticated { get; }

    /// <summary>Turns a success into the result.</summary>
    public Func<Classified, ResponseInfo, T> Decode { get; }

    /// <summary>The acknowledged id of a result, for the outcome line.</summary>
    public Func<T, string?> AckId { get; }

    /// <summary>
    /// The <c>jData</c> body, encoded on first use and kept for later attempts (contract §3.2, §5.2: built before
    /// anything counts as sent).
    /// </summary>
    /// <exception cref="Errors.RequestValidationException">A string holds a lone surrogate.</exception>
    /// <exception cref="ArgumentException">A value is not a wire value (a programming error of the caller).</exception>
    public byte[] Body() => _body ??= JData.Encode(Payload);

    /// <summary>The endpoint and flags; never the payload.</summary>
    public override string ToString() =>
        $"CallSpec[{Endpoint}, stateChanging={StateChanging}, expect={Expect}, rateGroup={RateGroup ?? "none"}]";
}
