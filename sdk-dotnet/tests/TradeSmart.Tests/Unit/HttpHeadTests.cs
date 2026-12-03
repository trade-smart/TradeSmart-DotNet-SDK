using System.Text;
using TradeSmartOnline.Sdk.Core.Http;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The one HTTP/1.1 request-head reader the offline broker's server and the login command's callback server share:
/// the head up to the blank line (blocking and async, bytes after it kept), a head too long, a connection that ends first,
/// and the request line and headers.
/// </summary>
public sealed class HttpHeadTests
{
    public static TheoryData<bool> BothForms() => [false, true];

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task TheHeadEndsAtTheBlankLineAndTheBytesAfterItAreKept(bool useAsync)
    {
        HttpHead.Result result = await Read("GET /a?b=1 HTTP/1.1\r\nHost: x\r\n\r\nbody", 64, useAsync);

        Assert.Equal(HttpHead.Outcome.Read, result.What);
        Assert.Equal("GET /a?b=1 HTTP/1.1\r\nHost: x", Encoding.Latin1.GetString(result.Head));
        Assert.Equal("body", Encoding.Latin1.GetString(result.Rest));
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AHeadArrivingInSmallPiecesIsFound(bool useAsync)
    {
        HttpHead.Result result = await Read("GET / HTTP/1.1\r\n\r\n", 64, useAsync, chunk: 1);

        Assert.Equal(HttpHead.Outcome.Read, result.What);
        Assert.Equal("GET / HTTP/1.1", Encoding.Latin1.GetString(result.Head));
        Assert.Empty(result.Rest);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AHeadOfExactlyTheLimitIsReadAndOneByteMoreIsTooLong(bool useAsync)
    {
        string fits = "GET / HTTP/1.1\r\nX: " + new string('a', 64 - 19);
        Assert.Equal(64, fits.Length);

        Assert.Equal(HttpHead.Outcome.Read, (await Read(fits + "\r\n\r\n", 64, useAsync)).What);
        Assert.Equal(HttpHead.Outcome.TooLong, (await Read(fits + "a\r\n\r\n", 64, useAsync)).What);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public async Task AConnectionThatEndsBeforeTheBlankLineEnded(bool useAsync)
    {
        Assert.Equal(HttpHead.Outcome.Ended, (await Read("GET / HTTP/1.1\r\nHost: x\r\n", 64, useAsync)).What);
        Assert.Equal(HttpHead.Outcome.Ended, (await Read("", 64, useAsync)).What);
    }

    [Fact]
    public void TheRequestLineAndHeadersAreParsed()
    {
        HttpHead.Request? request = HttpHead.Parse(Encoding.Latin1.GetBytes("POST /x?y HTTP/1.1\r\nHost: a\r\ncontent-length:  3 \r\nHost: b"));

        Assert.NotNull(request);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/x?y", request.Target);
        Assert.Equal("3", request.Headers["Content-Length"]);
        Assert.Equal("b", request.Headers["HOST"]); // a repeated header keeps its last value
    }

    [Theory]
    [InlineData("GET /")]
    [InlineData("GET / HTTP/2")]
    [InlineData("GET  / HTTP/1.1")]
    [InlineData("GET / HTTP/1.1\r\nno colon")]
    [InlineData("GET / HTTP/1.1\r\n: empty name")]
    public void AMalformedHeadIsRefused(string head)
    {
        Assert.Null(HttpHead.Parse(Encoding.Latin1.GetBytes(head)));
    }

    /// <summary>
    /// The reader lives in a neutral namespace: neither it nor the login command (<c>Core/Cli</c>) uses the offline
    /// broker's <c>Core.Testing</c> namespace.
    /// </summary>
    [Fact]
    public void NeitherTheReaderNorTheLoginCommandUsesTheTestingNamespace()
    {
        string core = Path.Combine(Support.RepoPaths.SdkRoot, "src", "TradeSmart", "Core");
        string[] files = [Path.Combine(core, "Http", "HttpHead.cs"), .. Directory.GetFiles(Path.Combine(core, "Cli"), "*.cs")];

        Assert.All(files, file => Assert.DoesNotContain("Sdk.Core.Testing", File.ReadAllText(file), StringComparison.Ordinal));
        Assert.Equal("TradeSmartOnline.Sdk.Core.Http", typeof(HttpHead).Namespace);
    }

    private static async Task<HttpHead.Result> Read(string text, int maxHead, bool useAsync, int chunk = int.MaxValue)
    {
        using var stream = new ChunkedStream(Encoding.Latin1.GetBytes(text), chunk);
        return useAsync
            ? await HttpHead.ReadAsync(stream, maxHead, TestContext.Current.CancellationToken)
            : HttpHead.Read(stream, maxHead);
    }

    /// <summary>A read-only stream that hands out at most <c>chunk</c> bytes per read.</summary>
    private sealed class ChunkedStream(byte[] data, int chunk) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, chunk));

        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, chunk)]);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, chunk)], cancellationToken);
    }
}
