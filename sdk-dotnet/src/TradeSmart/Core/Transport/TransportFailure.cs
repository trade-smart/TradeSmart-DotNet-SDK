using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Transport;

/// <summary>
/// A failed send, as the transport reports it; never leaves the SDK (the client turns it into the SDK exception of
/// <see cref="ToException"/>). It keeps only the <see cref="Kind"/>, whether the request may have reached the server and
/// the underlying exception's type name: never its message or the exception itself, which can hold the URL, the request
/// headers or a raw body (contract §4.1, §13). An SDK exception raised while sending is kept, because a read passes it
/// through unchanged (§5.1).
/// </summary>
internal sealed class TransportFailure : Exception
{
    private TransportFailure(
        FailureKind kind, bool sendStarted, string typeName, TradeSmartException? sdkError, int? responseLimit = null)
        : base("transport failure: " + FailureKinds.Word(kind) + " (" + typeName + ")")
    {
        Kind = kind;
        SendStarted = sendStarted;
        TypeName = typeName;
        SdkError = sdkError;
        ResponseLimit = responseLimit;
    }

    /// <summary>What went wrong.</summary>
    public FailureKind Kind { get; }

    /// <summary>
    /// Whether the request may have reached the server: it was handed to the handler and the kind does not prove
    /// otherwise.
    /// </summary>
    public bool SendStarted { get; }

    /// <summary>The underlying exception's simple type name (the innermost of its chain); never a value.</summary>
    public string TypeName { get; }

    /// <summary>The SDK exception raised while sending, else <see langword="null"/>.</summary>
    public TradeSmartException? SdkError { get; }

    /// <summary>The <c>max_response_bytes</c> a response body passed, else <see langword="null"/>.</summary>
    public int? ResponseLimit { get; }

    /// <summary>
    /// Whether a read may be retried after this failure (as its kind says): not after a body longer than
    /// <c>max_response_bytes</c>, which the same request would get again.
    /// </summary>
    public bool Retryable => ResponseLimit is null;

    /// <summary>
    /// A response body longer than <paramref name="limit"/> bytes, abandoned while it was read: the request reached the
    /// server (a write's outcome is unknown), and a read is not retried.
    /// </summary>
    /// <param name="limit">The <c>max_response_bytes</c> that was passed.</param>
    public static TransportFailure TooLarge(int limit) =>
        new(FailureKind.Network, sendStarted: true, nameof(ResponseTooLargeException), null, limit);

    /// <summary>
    /// Classifies <paramref name="error"/> seen in <paramref name="phase"/> (<see cref="FailureKinds.Classify"/>). The
    /// caller's own cancellation never comes here (the transport rethrows it), so any other cancellation (the client
    /// disposed during the call) is a transport error. When <paramref name="bodyTaken"/>, the write-once body of a
    /// state-changing call was handed out, so a kind that would prove nothing was sent (a connect failure of a re-send
    /// by the handler) is a transport error that may have been sent.
    /// </summary>
    /// <param name="error">What the handler (or the SDK's own wait) raised.</param>
    /// <param name="phase">Where the transport was; <see cref="FailureKinds.Phase.Pool"/> means nothing was handed over.</param>
    /// <param name="bodyTaken">Whether the write-once body was ever handed out.</param>
    public static TransportFailure Of(Exception error, FailureKinds.Phase phase, bool bodyTaken = false)
    {
        ArgumentNullException.ThrowIfNull(error);
        FailureKind kind = FailureKinds.Classify(error, phase);
        if (kind == FailureKind.Cancelled || (bodyTaken && FailureKinds.ProvesNotSent(kind)))
        {
            kind = FailureKind.Network;
        }

        return new TransportFailure(
            kind,
            phase != FailureKinds.Phase.Pool && !FailureKinds.ProvesNotSent(kind),
            FailureKinds.TypeName(error),
            error as TradeSmartException);
    }

    /// <summary>
    /// The SDK exception for this failure (contract §5.1, §5.2; <c>transport_failures.json</c>). A read returns the SDK
    /// exception raised while sending unchanged.
    /// </summary>
    /// <param name="stateChanging">Whether the call is state-changing.</param>
    /// <param name="endpoint">The endpoint name, such as <c>PlaceOrder</c>.</param>
    public TradeSmartException ToException(bool stateChanging, string endpoint) =>
        ResponseLimit is int limit ? FailureKinds.TooLarge(stateChanging, endpoint, limit)
        : Kind == FailureKind.HookSdkError && !stateChanging && SdkError is not null ? SdkError
        : FailureKinds.ToException(Kind, stateChanging, endpoint, TypeName);
}
