using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Transport;

/// <summary>
/// The seam between the sans-IO core and the HTTP handler: <see cref="HandlerTransport"/> in production,
/// an in-memory transport in the conformance tests. Every implementation keeps these rules:
/// <list type="bullet">
/// <item>A request is sent at most once; nothing here retries (read retries are the caller's, §5.1). Redirects are
/// never followed: a 3xx is returned like any other status (§3.1).</item>
/// <item>A closed transport refuses with <see cref="ConfigurationException"/> (<c>client is closed; create a new
/// client</c>); nothing is sent.</item>
/// <item>A request that cannot be built (a header that cannot be sent) is a <see cref="ConfigurationException"/>
/// before anything is sent (§5.2 "build before send").</item>
/// <item>A failure while sending is a <see cref="TransportFailure"/> (its kind per <see cref="FailureKinds"/>).</item>
/// <item>The caller's cancellation passes through as <see cref="OperationCanceledException"/> carrying the caller's
/// token, whether it came while waiting for a connection permit (nothing sent, <see cref="SendOptions.OnSent"/> not
/// run) or after handing over; whether anything was sent is told by <see cref="SendOptions.OnSent"/> alone.</item>
/// </list>
/// </summary>
internal interface ITransport : IDisposable
{
    /// <summary>Sends <paramref name="request"/> once and waits (blocking, never on a task) for the whole response.</summary>
    /// <param name="request">The built request.</param>
    /// <param name="options">How to send it.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The response, whatever its status.</returns>
    RawResponse Send(PreparedRequest request, SendOptions options, CancellationToken cancellationToken);

    /// <summary>Sends <paramref name="request"/> once without blocking; fails as <see cref="Send"/> throws.</summary>
    /// <param name="request">The built request.</param>
    /// <param name="options">How to send it.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The response, whatever its status.</returns>
    Task<RawResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken cancellationToken);
}
