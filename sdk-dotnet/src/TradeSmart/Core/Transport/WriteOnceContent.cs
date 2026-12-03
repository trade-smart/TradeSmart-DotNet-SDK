using System.Net;

namespace TradeSmartOnline.Sdk.Core.Transport;

/// <summary>
/// A request body that can be written only once. State-changing calls send their <c>jData</c> body
/// through it: if the HTTP handler tries to send the request a second time on its own (for example
/// after a pooled connection failed before any response byte arrived), the second write throws before
/// a single byte goes out, so the call fails instead of reaching the server twice.
/// </summary>
/// <remarks>
/// Only the handler may take the body, by sending it. SDK code must never read or buffer this content
/// (no <c>ReadAs*</c>, no <c>LoadIntoBuffer*</c>): that would take the one write itself, and a later
/// re-send by the handler would be served from the buffer, so the guard would be lost. A source scan in
/// the tests enforces it.
/// </remarks>
internal sealed class WriteOnceContent : HttpContent
{
    private const string AlreadySent = "request body already sent";

    private readonly byte[] _body;
    private int _written;

    /// <param name="body">The encoded body; the caller must not change it afterwards.</param>
    public WriteOnceContent(byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        _body = body;
    }

    /// <summary>
    /// Whether the body was ever handed out to be written. While it was not, not one body byte has left: the server
    /// cannot have the <c>jData</c> payload, so the request cannot have been executed.
    /// </summary>
    public bool Taken => Volatile.Read(ref _written) != 0;

    protected override void SerializeToStream(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        Claim();
        stream.Write(_body);
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override Task SerializeToStreamAsync(
        Stream stream,
        TransportContext? context,
        CancellationToken cancellationToken)
    {
        Claim();
        return stream.WriteAsync(_body, cancellationToken).AsTask();
    }

    protected override Stream CreateContentReadStream(CancellationToken cancellationToken)
    {
        Claim();
        return new MemoryStream(_body, writable: false);
    }

    protected override Task<Stream> CreateContentReadStreamAsync() =>
        CreateContentReadStreamAsync(CancellationToken.None);

    protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CreateContentReadStream(cancellationToken));

    protected override bool TryComputeLength(out long length)
    {
        length = _body.Length;
        return true;
    }

    private void Claim()
    {
        if (Interlocked.Exchange(ref _written, 1) != 0)
        {
            throw new InvalidOperationException(AlreadySent);
        }
    }
}
