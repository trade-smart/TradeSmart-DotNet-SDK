namespace TradeSmartOnline.Sdk.Core.Transport;

/// <summary>
/// A response body read into one array, at most <c>max_response_bytes</c> long. It starts small whatever the server
/// announces (16 KiB without a <c>Content-Length</c>; the announced length plus one byte, up to 64 KiB, with one: a
/// short reply is read into an exact buffer and never copied again) and doubles only as bytes arrive, never past the
/// announced length plus one (room for the read that finds the end) nor the limit plus one. A body longer than the limit
/// is refused as soon as the limit is passed (an announced longer length before anything is read), so no more than the
/// limit plus one byte is ever held, and a server that announces a large body and sends little costs little memory.
/// Not thread-safe: one reader.
/// </summary>
internal sealed class BodyBuffer
{
    private const int UnannouncedSize = 16 * 1024;
    private const int LargestFirstSize = 64 * 1024;

    private readonly int _limit;
    private readonly int _most;
    private byte[] _bytes;
    private int _length;

    /// <summary>A buffer for a body of at most <paramref name="limit"/> bytes.</summary>
    /// <param name="limit">The longest body accepted (1 to <see cref="Array.MaxLength"/> - 1, as configuration allows).</param>
    /// <param name="announced">The <c>Content-Length</c>, or <see langword="null"/> when none was sent.</param>
    /// <exception cref="ResponseTooLargeException"><paramref name="announced"/> is longer than <paramref name="limit"/>.</exception>
    public BodyBuffer(int limit, long? announced)
    {
        _limit = limit;
        if (announced > limit)
        {
            throw new ResponseTooLargeException(limit);
        }

        _most = (int)Math.Min((long)limit + 1, announced is long length ? length + 1 : long.MaxValue);
        _bytes = new byte[Math.Min(_most, announced is null ? UnannouncedSize : LargestFirstSize)];
    }

    /// <summary>The free part of the buffer for the next read; never empty (the buffer grows when it is full).</summary>
    /// <exception cref="ResponseTooLargeException">The buffer is full at its largest size (more than announced arrived).</exception>
    public Memory<byte> Free
    {
        get
        {
            if (_length == _bytes.Length)
            {
                if (_bytes.Length >= _most)
                {
                    throw new ResponseTooLargeException(_limit);
                }

                Array.Resize(ref _bytes, (int)Math.Min(2L * _bytes.Length, _most));
            }

            return _bytes.AsMemory(_length);
        }
    }

    /// <summary>The bytes read so far.</summary>
    public ReadOnlyMemory<byte> Bytes => _bytes.AsMemory(0, _length);

    /// <summary>Counts <paramref name="count"/> bytes just read into <see cref="Free"/>.</summary>
    /// <exception cref="ResponseTooLargeException">The body is now longer than the limit.</exception>
    public void Advance(int count)
    {
        _length += count;
        if (_length > _limit)
        {
            throw new ResponseTooLargeException(_limit);
        }
    }
}
