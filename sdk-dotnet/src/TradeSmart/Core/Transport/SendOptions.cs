namespace TradeSmartOnline.Sdk.Core.Transport;

/// <summary>How to send one request through an <see cref="ITransport"/>.</summary>
/// <param name="StateChanging">
/// Whether the call is state-changing (contract §5.2): its pool wait is the connect timeout instead of the read timeout
/// (§3.3), and its body can be written only once.
/// </param>
/// <param name="OnSent">
/// Runs once, at the moment the request is handed to the HTTP handler, and never when a failure proves nothing was handed
/// over: a closed transport, a request that cannot be built, the pool-wait timeout, or the caller's cancellation while
/// waiting for a connection permit. Must not throw.
/// </param>
/// <param name="IdleBodyTimeout">
/// Whether the read timeout is the longest wait for the next part of the response body (the script-master download, as
/// the Python and Java SDKs read it: a large zip on a slow link may take longer than the read timeout in all) instead of
/// a deadline for the whole response (every REST call). The wait for the response headers is the read timeout either
/// way.
/// </param>
internal sealed record SendOptions(bool StateChanging, Action OnSent, bool IdleBodyTimeout = false);
