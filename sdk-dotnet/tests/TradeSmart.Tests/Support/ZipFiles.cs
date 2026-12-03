using System.IO.Compression;
using System.Text;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>Builds zip archives in memory, as the script-master server sends them.</summary>
internal static class ZipFiles
{
    /// <summary>A zip holding one member per (name, UTF-8 text), in order.</summary>
    public static byte[] Of(params (string Name, string Text)[] members) =>
        OfBytes([.. members.Select(m => (m.Name, Encoding.UTF8.GetBytes(m.Text)))]);

    /// <summary>A zip holding one member per (name, bytes), in order; a name ending in <c>/</c> is a folder.</summary>
    public static byte[] OfBytes(params (string Name, byte[] Bytes)[] members)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] bytes) in members)
            {
                ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                if (!name.EndsWith('/'))
                {
                    using Stream stream = entry.Open();
                    stream.Write(bytes);
                }
            }
        }

        return buffer.ToArray();
    }
}
