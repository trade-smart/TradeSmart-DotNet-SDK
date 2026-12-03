namespace TradeSmartOnline.Sdk.Core.Transport;

/// <summary>
/// A request ready to send, built in full before it is handed over (contract §5.2). A non-null <see cref="Body"/> is
/// sent as a <c>POST</c> of exactly these bytes (every REST call, §3.1); a <see langword="null"/> body is a <c>GET</c>
/// (the script-master download, §8.1). The transport sets the <c>User-Agent</c> itself, so one in
/// <see cref="Headers"/> is ignored. <see cref="ToString"/> shows no header value and no body: they hold the access
/// token and the payload (§13).
/// </summary>
/// <param name="Uri">The absolute <c>http(s)</c> URL.</param>
/// <param name="Headers">Header names and values (copied).</param>
/// <param name="Body">The body bytes of a POST (the caller must not change them afterwards), or <see langword="null"/> for a GET.</param>
internal sealed record PreparedRequest(Uri Uri, IReadOnlyDictionary<string, string> Headers, byte[]? Body)
{
    /// <summary>The absolute URL.</summary>
    public Uri Uri { get; } = Uri ?? throw new ArgumentNullException(nameof(Uri));

    /// <summary>The headers, copied so a later change to the caller's dictionary is not sent.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; } =
        new Dictionary<string, string>(Headers ?? throw new ArgumentNullException(nameof(Headers)), StringComparer.Ordinal);

    /// <summary>The HTTP method: <c>POST</c> with a body, <c>GET</c> without.</summary>
    public HttpMethod Method => Body is null ? HttpMethod.Get : HttpMethod.Post;

    /// <summary>The method, the path, the header names and the body length; never a header value or the body.</summary>
    public override string ToString() =>
        $"PreparedRequest[{Method} {Uri.AbsolutePath}, headers=[{string.Join(", ", Headers.Keys)}], body={Body?.Length ?? 0} bytes]";
}
