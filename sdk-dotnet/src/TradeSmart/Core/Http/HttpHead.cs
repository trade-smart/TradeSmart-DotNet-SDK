using System.Text;

namespace TradeSmartOnline.Sdk.Core.Http;

/// <summary>
/// The one HTTP/1.1 request-head reader of the package: the offline broker's server (<c>Core.Testing.HttpServer</c>) and
/// the login command's callback server (<c>Core.Cli.CallbackServer</c>) both read their requests with it. It reads up to
/// the first blank line (blocking or async), keeps the bytes read after it, refuses a head longer than the caller's
/// limit, and parses the request line and the headers. Not API; it depends on neither of its users.
/// </summary>
internal static class HttpHead
{
    private static ReadOnlySpan<byte> BlankLine => "\r\n\r\n"u8;

    /// <summary>How a head read ended.</summary>
    public enum Outcome
    {
        /// <summary>The head was read up to its blank line.</summary>
        Read,

        /// <summary>No blank line within the limit: the head is too long.</summary>
        TooLong,

        /// <summary>The connection ended before the blank line.</summary>
        Ended,
    }

    /// <summary>Reads the head, blocking.</summary>
    /// <param name="stream">The connection.</param>
    /// <param name="maxHead">The longest head accepted (request line and headers, without the blank line).</param>
    /// <returns>The head, or why there is none.</returns>
    public static Result Read(Stream stream, int maxHead)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] buffer = new byte[maxHead + BlankLine.Length];
        int filled = 0;
        while (filled < buffer.Length)
        {
            int read = stream.Read(buffer, filled, buffer.Length - filled);
            if (read == 0)
            {
                return Result.EndedEarly;
            }

            filled += read;
            if (Found(buffer, filled - read, filled) is { } found)
            {
                return found;
            }
        }

        return Result.Long;
    }

    /// <summary>Reads the head; <paramref name="cancellationToken"/> ends the wait (an idle timeout, a stop).</summary>
    /// <param name="stream">The connection.</param>
    /// <param name="maxHead">The longest head accepted (request line and headers, without the blank line).</param>
    /// <param name="cancellationToken">Ends the wait with <see cref="OperationCanceledException"/>.</param>
    /// <param name="lineEnded">Called once, as soon as the request line has ended (its line feed arrived).</param>
    /// <returns>The head, or why there is none.</returns>
    public static async ValueTask<Result> ReadAsync(
        Stream stream, int maxHead, CancellationToken cancellationToken, Action? lineEnded = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] buffer = new byte[maxHead + BlankLine.Length];
        int filled = 0;
        bool lineSeen = false;
        while (filled < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(filled), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return Result.EndedEarly;
            }

            filled += read;
            if (!lineSeen && buffer.AsSpan(filled - read, read).Contains((byte)'\n'))
            {
                lineSeen = true;
                lineEnded?.Invoke();
            }

            if (Found(buffer, filled - read, filled) is { } found)
            {
                return found;
            }
        }

        return Result.Long;
    }

    /// <summary>
    /// The request line (<c>METHOD target HTTP/1.x</c>, single spaces) and the headers of a head; <see langword="null"/>
    /// when it is malformed (a header line without a name and a colon included).
    /// </summary>
    /// <param name="head">The head, without its blank line (Latin-1).</param>
    /// <returns>The request, or <see langword="null"/>.</returns>
    public static Request? Parse(byte[] head)
    {
        ArgumentNullException.ThrowIfNull(head);
        string[] lines = Encoding.Latin1.GetString(head).Split("\r\n");
        string[] requestLine = lines[0].Split(' ');
        if (requestLine.Length != 3 || !requestLine[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            return null;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1).Where(line => line.Length > 0))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                return null;
            }

            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        return new Request(requestLine[0], requestLine[1], headers);
    }

    /// <summary>The result when the blank line ends within <c>buffer[..filled]</c> (searching from just before <paramref name="from"/>).</summary>
    private static Result? Found(byte[] buffer, int from, int filled)
    {
        int start = Math.Max(0, from - (BlankLine.Length - 1));
        int end = buffer.AsSpan(start, filled - start).IndexOf(BlankLine);
        if (end < 0)
        {
            return null;
        }

        end += start;
        return new Result(Outcome.Read, buffer[..end], buffer[(end + BlankLine.Length)..filled]);
    }

    /// <summary>A head read: how it ended, the head (without the blank line) and the bytes read after it.</summary>
    /// <param name="What">How the read ended.</param>
    /// <param name="Head">The head when <see cref="Outcome.Read"/>, else empty.</param>
    /// <param name="Rest">The bytes read after the blank line (the start of a body), else empty.</param>
    internal sealed record Result(Outcome What, byte[] Head, byte[] Rest)
    {
        /// <summary>The connection ended first.</summary>
        public static Result EndedEarly { get; } = new(Outcome.Ended, [], []);

        /// <summary>The head is too long.</summary>
        public static Result Long { get; } = new(Outcome.TooLong, [], []);
    }

    /// <summary>A parsed request head.</summary>
    /// <param name="Method">The method, such as <c>GET</c>.</param>
    /// <param name="Target">The request target as sent (path and query).</param>
    /// <param name="Headers">The headers; names compare ignoring case; a repeated header keeps its last value.</param>
    internal sealed record Request(string Method, string Target, IReadOnlyDictionary<string, string> Headers);
}
