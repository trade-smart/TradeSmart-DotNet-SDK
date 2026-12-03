using TradeSmartOnline.Sdk.Core.Transport;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The response body buffer: it starts small whatever length the server announces, grows only as bytes arrive (never
/// past the announced length plus one, nor the limit plus one), and keeps every byte in order.
/// </summary>
public sealed class BodyBufferTests
{
    private const int MiB = 1024 * 1024;

    [Fact]
    public void ALargeAnnouncedLengthIsNotAllocatedBeforeTheBytesArrive()
    {
        var buffer = new BodyBuffer(64 * MiB, 60L * MiB);

        Assert.Equal(64 * 1024, buffer.Free.Length);
    }

    [Fact]
    public void ASmallAnnouncedLengthIsReadIntoOneExactBuffer()
    {
        var buffer = new BodyBuffer(64 * MiB, 10);

        Assert.Equal(11, buffer.Free.Length);
    }

    [Fact]
    public void WithoutALengthTheBufferStartsAt16KiB() =>
        Assert.Equal(16 * 1024, new BodyBuffer(64 * MiB, null).Free.Length);

    [Theory]
    [InlineData(300_000L)]
    [InlineData(null)]
    public void ALongBodyGrowsAsItArrivesAndKeepsEveryByte(long? announced)
    {
        var buffer = new BodyBuffer(64 * MiB, announced);
        byte[] body = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i % 251))];
        int written = 0;
        int largest = 0;
        while (written < body.Length)
        {
            Memory<byte> free = buffer.Free;
            largest = Math.Max(largest, free.Length);
            int count = Math.Min(free.Length, Math.Min(7_000, body.Length - written));
            body.AsSpan(written, count).CopyTo(free.Span);
            buffer.Advance(count);
            written += count;
        }

        Assert.Equal(body, buffer.Bytes.ToArray());
        if (announced is not null)
        {
            Assert.True(buffer.Free.Length >= 1); // room for the read that finds the end
            Assert.True(largest <= 300_001, $"the buffer offered {largest} bytes for a 300000-byte body");
        }
    }

    [Fact]
    public void PassingTheLimitThrows()
    {
        var buffer = new BodyBuffer(100, null);
        buffer.Advance(Math.Min(100, buffer.Free.Length));

        Assert.Throws<ResponseTooLargeException>(() => buffer.Advance(1));
    }
}
