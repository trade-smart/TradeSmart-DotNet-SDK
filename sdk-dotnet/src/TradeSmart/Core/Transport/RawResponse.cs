using System.Text;

namespace TradeSmartOnline.Sdk.Core.Transport;

/// <summary>
/// An HTTP response as received, whatever its status (the body is always classified, contract §4.2). Immutable.
/// Header names compare ignoring case. <see cref="BodyBytes"/> are the bytes as received (the script-master zip,
/// §8.1); <see cref="BodyText"/> is the body decoded as UTF-8 with every invalid byte replaced by U+FFFD and a leading
/// byte-order mark kept (as the Python reference reads it), decoded on first use only. <see cref="ToString"/> shows no
/// header value and no body (§13).
/// </summary>
internal sealed class RawResponse
{
    private static readonly IReadOnlyList<string> NoValues = Array.AsReadOnly(Array.Empty<string>());

    private readonly ReadOnlyMemory<byte> _body;
    private string? _bodyText;

    /// <summary>A response whose bytes are the UTF-8 encoding of <paramref name="bodyText"/> (in-memory transports).</summary>
    /// <param name="status">The HTTP status code.</param>
    /// <param name="headers">The response headers (copied; names compare ignoring case).</param>
    /// <param name="bodyText">The body.</param>
    public RawResponse(int status, IReadOnlyDictionary<string, IReadOnlyList<string>> headers, string bodyText)
        : this(status, headers, Encoding.UTF8.GetBytes(bodyText ?? throw new ArgumentNullException(nameof(bodyText))))
    {
        _bodyText = bodyText;
    }

    private RawResponse(int status, IReadOnlyDictionary<string, IReadOnlyList<string>> headers, ReadOnlyMemory<byte> body)
    {
        ArgumentNullException.ThrowIfNull(headers);
        Status = status;
        var copy = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, IReadOnlyList<string> values) in headers)
        {
            copy[name] = copy.TryGetValue(name, out IReadOnlyList<string>? earlier)
                ? Array.AsReadOnly([.. earlier, .. values])
                : Array.AsReadOnly([.. values]);
        }

        Headers = copy.AsReadOnly();
        _body = body;
    }

    /// <summary>The HTTP status code.</summary>
    public int Status { get; }

    /// <summary>The response headers; names compare ignoring case.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Headers { get; }

    /// <summary>The body as received.</summary>
    public ReadOnlyMemory<byte> BodyBytes => _body;

    /// <summary>The body as text: UTF-8, each invalid byte replaced by U+FFFD, a leading byte-order mark kept.</summary>
    public string BodyText
    {
        get
        {
            // A racy single check: two threads decoding the same bytes get equal strings.
            string? text = Volatile.Read(ref _bodyText);
            if (text is null)
            {
                text = Encoding.UTF8.GetString(_body.Span);
                Volatile.Write(ref _bodyText, text);
            }

            return text;
        }
    }

    /// <summary>A response read from the wire; the text is decoded from the bytes when first asked for.</summary>
    /// <param name="status">The HTTP status code.</param>
    /// <param name="headers">The response headers (copied; names compare ignoring case).</param>
    /// <param name="body">The body bytes (kept, not copied).</param>
    public static RawResponse FromWire(int status, IReadOnlyDictionary<string, IReadOnlyList<string>> headers, ReadOnlyMemory<byte> body) =>
        new RawResponse(status, headers, body);

    /// <summary>The values of the header <paramref name="name"/>, or an empty list.</summary>
    public IReadOnlyList<string> Header(string name) =>
        Headers.TryGetValue(name, out IReadOnlyList<string>? values) ? values : NoValues;

    /// <summary>The status, the header names and the body length; never a header value or the body.</summary>
    public override string ToString() =>
        $"RawResponse[status={Status}, headers=[{string.Join(", ", Headers.Keys)}], body={_body.Length} bytes]";
}
