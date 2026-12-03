using System.Text;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

public sealed class WriteOnceContentTests
{
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("jData={\"n\":1}");

    public enum Path
    {
        CopyTo,
        CopyToAsync,
        ReadAsStream,
        ReadAsStreamAsync,
    }

    [Theory]
    [InlineData(Path.CopyTo)]
    [InlineData(Path.CopyToAsync)]
    [InlineData(Path.ReadAsStream)]
    [InlineData(Path.ReadAsStreamAsync)]
    public async Task TheFirstSerializationWritesTheBody(Path path)
    {
        using var content = new WriteOnceContent(Body);

        Assert.Equal(Body, await ReadAsync(content, path));
    }

    [Theory]
    [InlineData(Path.CopyTo, Path.CopyTo)]
    [InlineData(Path.CopyToAsync, Path.CopyToAsync)]
    [InlineData(Path.CopyTo, Path.CopyToAsync)]
    [InlineData(Path.CopyToAsync, Path.CopyTo)]
    [InlineData(Path.ReadAsStream, Path.CopyTo)]
    [InlineData(Path.CopyToAsync, Path.ReadAsStream)]
    [InlineData(Path.ReadAsStreamAsync, Path.CopyToAsync)]
    [InlineData(Path.CopyTo, Path.ReadAsStreamAsync)]
    public async Task ASecondSerializationThrowsWithoutWritingAByte(Path first, Path second)
    {
        using var content = new WriteOnceContent(Body);
        await ReadAsync(content, first);
        using var target = new MemoryStream();

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CopyAsync(content, second, target));

        Assert.Equal("request body already sent", error.Message);
        Assert.Equal(0, target.Length);
    }

    [Theory]
    [InlineData(Path.CopyTo)]
    [InlineData(Path.CopyToAsync)]
    [InlineData(Path.ReadAsStream)]
    [InlineData(Path.ReadAsStreamAsync)]
    public async Task TakenTellsWhetherTheBodyWasEverHandedOut(Path path)
    {
        using var content = new WriteOnceContent(Body);
        Assert.False(content.Taken);
        Assert.Equal(Body.Length, content.Headers.ContentLength); // the handler asks for the length before the body
        Assert.False(content.Taken);

        await ReadAsync(content, path);

        Assert.True(content.Taken);
    }

    [Fact]
    public void TheLengthIsKnownBeforeSending()
    {
        using var content = new WriteOnceContent(Body);

        Assert.Equal(Body.Length, content.Headers.ContentLength);
    }

    [Fact]
    public void AnEmptyBodyHasLengthZero()
    {
        using var content = new WriteOnceContent([]);

        Assert.Equal(0, content.Headers.ContentLength);
    }

    [Fact]
    public void ANullBodyIsRefused()
    {
        Assert.Throws<ArgumentNullException>(() => new WriteOnceContent(null!));
    }

    /// <summary>
    /// Buffering or reading a request's content would take the write-once body before the handler sends it, and a
    /// re-send would then come from the buffer. The library reads only response content: every <c>ReadAs</c> call is on
    /// <c>response.Content</c>, and nothing calls <c>LoadIntoBuffer</c>.
    /// </summary>
    [Fact]
    public void TheLibraryNeverReadsOrBuffersARequestContent()
    {
        string library = System.IO.Path.Combine(RepoPaths.SdkRoot, "src", "TradeSmart");
        var offences = new List<string>();
        foreach (string file in Directory.EnumerateFiles(library, "*.cs", SearchOption.AllDirectories))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string code = line.TrimStart();
                if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith('*'))
                {
                    continue; // comments may name the forbidden calls
                }

                bool buffers = line.Contains("LoadIntoBuffer", StringComparison.Ordinal);
                // HttpContent's readers only (ReadAsStream, ReadAsByteArrayAsync, ReadAsStringAsync, ...), not
                // Stream.ReadAsync on a response stream already obtained from response.Content.
                bool readsOther = Regex.Matches(line, @"([\w.]*)\.ReadAs(?:Stream|ByteArray|String)\w*\(")
                    .Any(match => match.Groups[1].Value != "response.Content");
                if (buffers || readsOther)
                {
                    offences.Add($"{System.IO.Path.GetFileName(file)}:{i + 1}");
                }
            }
        }

        Assert.Empty(offences);
    }

    private static async Task<byte[]> ReadAsync(HttpContent content, Path path)
    {
        using var target = new MemoryStream();
        await CopyAsync(content, path, target);
        return target.ToArray();
    }

    /// <summary>Copies the content through one of its four paths; a synchronous path runs inline.</summary>
    private static async Task CopyAsync(HttpContent content, Path path, MemoryStream target)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        switch (path)
        {
            case Path.CopyTo:
                content.CopyTo(target, null, cancellationToken);
                break;
            case Path.CopyToAsync:
                await content.CopyToAsync(target, cancellationToken);
                break;
            case Path.ReadAsStream:
                content.ReadAsStream(cancellationToken).CopyTo(target);
                break;
            default:
                await (await content.ReadAsStreamAsync(cancellationToken)).CopyToAsync(target, cancellationToken);
                break;
        }
    }
}
