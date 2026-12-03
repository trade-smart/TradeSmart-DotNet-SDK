using System.Security.Cryptography;
using System.Text;

namespace TradeSmartOnline.Sdk.Core.Testing;

/// <summary>One WebSocket frame as received (payload unmasked).</summary>
/// <param name="Fin">Whether it ends its message.</param>
/// <param name="Opcode">The opcode.</param>
/// <param name="Payload">The payload.</param>
internal sealed record WsFrame(bool Fin, int Opcode, byte[] Payload);

/// <summary>A client frame that breaks RFC 6455: the server closes the connection with <see cref="Code"/>.</summary>
internal sealed class WsProtocolException : IOException
{
    /// <summary>A protocol error with its close code.</summary>
    public WsProtocolException(int code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>The close code to send.</summary>
    public int Code { get; }
}

/// <summary>
/// The RFC 6455 pieces the offline broker's stream server needs: the opening handshake, reading a masked client frame and
/// writing an unmasked server frame. No extensions and no subprotocols. Not API.
/// </summary>
internal static class WsFrames
{
    /// <summary>A continuation frame.</summary>
    public const int Continuation = 0x0;

    /// <summary>A text frame.</summary>
    public const int Text = 0x1;

    /// <summary>A binary frame.</summary>
    public const int Binary = 0x2;

    /// <summary>A close frame.</summary>
    public const int Close = 0x8;

    /// <summary>A ping frame.</summary>
    public const int Ping = 0x9;

    /// <summary>A pong frame.</summary>
    public const int Pong = 0xA;

    /// <summary>Close code: a normal close.</summary>
    public const int Normal = 1000;

    /// <summary>Close code: a protocol error.</summary>
    public const int ProtocolError = 1002;

    /// <summary>Close code: a message too big to process.</summary>
    public const int TooBig = 1009;

    /// <summary>The largest frame or message accepted (the client's frames are a few hundred bytes), as the client's limit.</summary>
    public const int MaxPayload = 1024 * 1024;

    /// <summary>The largest opening handshake read.</summary>
    public const int MaxHandshake = 16 * 1024;

    private const string AcceptGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    /// <summary>Reads the opening handshake's request head, up to and including the empty line (Latin-1).</summary>
    /// <exception cref="EndOfStreamException">The connection ended first.</exception>
    /// <exception cref="IOException">The head is longer than <see cref="MaxHandshake"/>.</exception>
    public static string ReadHandshake(Stream stream)
    {
        var head = new List<byte>();
        int matched = 0;
        ReadOnlySpan<byte> end = "\r\n\r\n"u8;
        while (matched < 4)
        {
            int b = stream.ReadByte();
            if (b < 0)
            {
                throw new EndOfStreamException("handshake ended early");
            }

            head.Add((byte)b);
            matched = b == end[matched] ? matched + 1 : (b == '\r' ? 1 : 0);
            if (head.Count > MaxHandshake)
            {
                throw new IOException("handshake too long");
            }
        }

        return Encoding.Latin1.GetString([.. head]);
    }

    /// <summary>The first value of a header of a request head, any case; <see langword="null"/> when absent.</summary>
    public static string? Header(string head, string name)
    {
        string[] lines = head.Split("\r\n");
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && lines[i][..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return lines[i][(colon + 1)..].Trim();
            }
        }

        return null;
    }

    /// <summary>Whether <paramref name="head"/> is an opening handshake: a GET with <c>Upgrade: websocket</c> and a key.</summary>
    public static bool IsUpgrade(string head) =>
        head.StartsWith("GET ", StringComparison.Ordinal)
        && Header(head, "Upgrade") is { } upgrade
        && upgrade.Contains("websocket", StringComparison.OrdinalIgnoreCase)
        && Header(head, "Sec-WebSocket-Key") is not null;

    /// <summary>The <c>101</c> answer to an opening handshake.</summary>
    public static byte[] SwitchingProtocols(string key) =>
        Encoding.ASCII.GetBytes(
            "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "
            + Accept(key) + "\r\n\r\n");

    /// <summary>The answer to a request that is not an opening handshake.</summary>
    public static byte[] BadRequest() =>
        "HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray();

    /// <summary><c>Sec-WebSocket-Accept</c> for a key: base64(SHA-1(key + GUID)).</summary>
    public static string Accept(string key)
    {
#pragma warning disable CA5350 // SHA-1 is what RFC 6455 prescribes for the accept value; it protects nothing
        return Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + AcceptGuid)));
#pragma warning restore CA5350
    }

    /// <summary>
    /// Reads one client frame. A frame within <see cref="MaxPayload"/> is read whole before it is checked, so a refused
    /// frame leaves nothing unread and the close that follows is a clean one. A frame announcing more than
    /// <see cref="MaxPayload"/> is refused at its header, before its payload is read: the payload stays unread, so a
    /// client that really sends it may see the connection reset instead of the <see cref="TooBig"/> close (the SDK's own
    /// frames are a few hundred bytes). A client frame must be masked (RFC 6455 §5.1), its reserved bits clear (no
    /// extension was agreed), and a control frame is never fragmented and carries at most 125 bytes.
    /// </summary>
    /// <exception cref="WsProtocolException">A frame that breaks those rules, or one larger than <see cref="MaxPayload"/>.</exception>
    /// <exception cref="EndOfStreamException">The connection ended.</exception>
    public static WsFrame Read(Stream stream)
    {
        int first = ReadByte(stream);
        int second = ReadByte(stream);
        bool fin = (first & 0x80) != 0;
        int opcode = first & 0x0F;
        bool masked = (second & 0x80) != 0;
        long length = second & 0x7F;
        if (length == 126)
        {
            length = (ReadByte(stream) << 8) | ReadByte(stream);
        }
        else if (length == 127)
        {
            length = 0;
            for (int i = 0; i < 8; i++)
            {
                length = (length << 8) | (uint)ReadByte(stream);
            }
        }

        if (length is < 0 or > MaxPayload)
        {
            throw new WsProtocolException(TooBig, "frame too large");
        }

        byte[] mask = new byte[4];
        if (masked)
        {
            stream.ReadExactly(mask);
        }

        byte[] payload = new byte[length];
        stream.ReadExactly(payload);
        if ((first & 0x70) != 0)
        {
            throw new WsProtocolException(ProtocolError, "reserved bits set");
        }

        if (!masked)
        {
            throw new WsProtocolException(ProtocolError, "unmasked client frame");
        }

        if ((opcode & 0x8) != 0 && (!fin || length > 125))
        {
            throw new WsProtocolException(ProtocolError, "bad control frame");
        }

        for (int i = 0; i < payload.Length; i++)
        {
            payload[i] ^= mask[i & 3];
        }

        return new WsFrame(fin, opcode, payload);
    }

    /// <summary>One unmasked server frame with FIN set.</summary>
    public static byte[] Frame(int opcode, ReadOnlySpan<byte> payload)
    {
        int length = payload.Length;
        int header = length < 126 ? 2 : length < 65536 ? 4 : 10;
        byte[] frame = new byte[header + length];
        frame[0] = (byte)(0x80 | opcode);
        if (length < 126)
        {
            frame[1] = (byte)length;
        }
        else if (length < 65536)
        {
            frame[1] = 126;
            frame[2] = (byte)(length >> 8);
            frame[3] = (byte)length;
        }
        else
        {
            frame[1] = 127;
            for (int i = 0; i < 8; i++)
            {
                frame[2 + i] = (byte)((long)length >> (56 - (8 * i)));
            }
        }

        payload.CopyTo(frame.AsSpan(header));
        return frame;
    }

    /// <summary>A text frame.</summary>
    public static byte[] TextFrame(string text) => Frame(Text, Encoding.UTF8.GetBytes(text));

    /// <summary>A close frame with a status code.</summary>
    public static byte[] CloseFrame(int code) => Frame(Close, [(byte)(code >> 8), (byte)code]);

    /// <summary>
    /// The answer to a client's close frame (RFC 6455 §5.5.1, §7.4): its code echoed when it is one a peer may send
    /// (1000-1003, 1007-1014, 3000-4999), <see cref="Normal"/> for an empty close, else <see cref="ProtocolError"/> (a
    /// one-byte payload, or a code that is reserved or never sent in a frame, such as 1005 or 1006).
    /// </summary>
    public static byte[] CloseReply(ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0)
        {
            return CloseFrame(Normal);
        }

        int code = payload.Length >= 2 ? (payload[0] << 8) | payload[1] : -1;
        return code is (>= 1000 and <= 1003) or (>= 1007 and <= 1014) or (>= 3000 and <= 4999)
            ? CloseFrame(code)
            : CloseFrame(ProtocolError);
    }

    private static int ReadByte(Stream stream)
    {
        int b = stream.ReadByte();
        return b >= 0 ? b : throw new EndOfStreamException("connection ended");
    }
}
