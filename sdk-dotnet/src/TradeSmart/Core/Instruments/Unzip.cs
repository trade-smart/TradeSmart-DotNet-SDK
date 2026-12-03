using System.IO.Compression;
using System.Runtime.InteropServices;

namespace TradeSmartOnline.Sdk.Core.Instruments;

/// <summary>
/// The text member of a downloaded script-master zip (contract §8.1): the first <c>.txt</c> member whose base name starts
/// with the exchange code, else the first <c>.txt</c> member (both matched ignoring case; folders skipped). Member paths
/// are never used for writing: only the member's bytes are copied, to the caller's stream. The copy is refused once it
/// inflates past <see cref="MaxInflatedBytes"/> (a zip bomb: a small download that inflates to gigabytes).
/// </summary>
internal static class Unzip
{
    /// <summary>
    /// The most bytes the chosen member may inflate to: 512 MiB, many times the largest real file (an NFO master is tens
    /// of MB), the same limit as the Java SDK.
    /// </summary>
    public const long MaxInflatedBytes = 512L * 1024 * 1024;

    /// <summary>Inflated bytes copied at once.</summary>
    private const int Chunk = 1 << 16;

    /// <summary>The CRC-32 lookup table (polynomial <c>0xEDB88320</c>).</summary>
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Copies the chosen <c>.txt</c> member of <paramref name="zip"/> to <paramref name="output"/>.</summary>
    /// <param name="zip">The response body.</param>
    /// <param name="code">The exchange code, such as <c>NSE</c>.</param>
    /// <param name="output">Where the member's bytes go.</param>
    /// <param name="limit">The most bytes the member may inflate to (tests lower it).</param>
    /// <exception cref="Errors.ResponseParseException">
    /// The body is not a valid zip, holds no <c>.txt</c> member, or the member inflates past <paramref name="limit"/>.
    /// </exception>
    /// <exception cref="IOException"><paramref name="output"/> fails.</exception>
    public static void ExtractTextMember(ReadOnlyMemory<byte> zip, string code, Stream output, long limit = MaxInflatedBytes)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(output);
        using MemoryStream input = MemoryMarshal.TryGetArray(zip, out ArraySegment<byte> segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(zip.ToArray(), writable: false);
        ZipArchiveEntry chosen;
        try
        {
            // In read mode the constructor reads only the end record: the central directory is read by Entries, so
            // a damaged one surfaces there, inside this try.
            using var archive = new ZipArchive(input, ZipArchiveMode.Read);
            chosen = Choose(archive.Entries, code)
                ?? throw ScriptMaster.ParseError("script master zip contains no .txt file");
            Copy(chosen, output, limit);
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException)
        {
            // A damaged archive or member: bad central directory, bad deflate data, an unsupported method.
            throw NotAZip();
        }
    }

    /// <summary>The first <c>.txt</c> member whose base name starts with <paramref name="code"/>, else the first <c>.txt</c>.</summary>
    private static ZipArchiveEntry? Choose(IReadOnlyCollection<ZipArchiveEntry> entries, string code)
    {
        ZipArchiveEntry? first = null;
        foreach (ZipArchiveEntry entry in entries)
        {
            string name = BaseName(entry.FullName);
            if (name.Length == 0 || !name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                continue; // a folder, or not text
            }

            if (name.StartsWith(code, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }

            first ??= entry;
        }

        return first;
    }

    /// <summary>
    /// Inflates <paramref name="entry"/> into <paramref name="output"/>, counting the bytes against the limit and checking
    /// the member's CRC-32 at its end (the runtime does not; Python's <c>zipfile</c> does): a mismatch is a damaged zip.
    /// </summary>
    private static void Copy(ZipArchiveEntry entry, Stream output, long limit)
    {
        byte[] buffer = new byte[Chunk];
        long total = 0;
        uint crc = 0xFFFFFFFFu;
        using Stream member = entry.Open();
        int read;
        while ((read = member.Read(buffer)) > 0)
        {
            total += read;
            if (total > limit)
            {
                throw ScriptMaster.ParseError(
                    "script master zip is larger than the " + limit.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + "-byte limit once unzipped; nothing was saved");
            }

            crc = Crc32(crc, buffer.AsSpan(0, read));
            output.Write(buffer, 0, read);
        }

        if (~crc != entry.Crc32)
        {
            throw new InvalidDataException("CRC-32 mismatch");
        }
    }

    /// <summary>The running CRC-32 (IEEE 802.3, reflected) of <paramref name="data"/>, from the register <paramref name="crc"/>.</summary>
    private static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    /// <summary>The name after the last <c>/</c> or <c>\</c>.</summary>
    private static string BaseName(string name) => name[(name.LastIndexOfAny(['/', '\\']) + 1)..];

    private static Errors.ResponseParseException NotAZip() =>
        ScriptMaster.ParseError("script master response is not a valid zip file");
}
