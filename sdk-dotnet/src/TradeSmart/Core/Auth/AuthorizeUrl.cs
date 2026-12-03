using System.Text;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>The authorize URL the user opens in a browser (contract §6.1).</summary>
internal static class AuthorizeUrl
{
    private const string HexUpper = "0123456789ABCDEF";

    /// <summary>
    /// <c>&lt;authorize_url&gt;?client_id=&lt;app key&gt;</c>, the App Key percent-encoded: every byte of its UTF-8 form
    /// except the unreserved characters <c>A-Z a-z 0-9 - . _ ~</c>, with upper-case hex (Python's
    /// <c>quote(app_key, safe="")</c>).
    /// </summary>
    /// <param name="config">The configuration holding <see cref="ClientConfig.AuthorizeUrl"/>.</param>
    /// <param name="appKey">The App Key.</param>
    /// <returns>The URL.</returns>
    /// <exception cref="ConfigurationException">The App Key is null, empty or not valid text.</exception>
    public static string Build(ClientConfig config, string appKey)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrEmpty(appKey))
        {
            throw new ConfigurationException("app_key must not be empty");
        }

        byte[] bytes;
        try
        {
            bytes = Checksum.StrictUtf8.GetBytes(appKey);
        }
        catch (EncoderFallbackException)
        {
            throw new ConfigurationException("app_key must be valid text (a lone surrogate was found)");
        }

        var url = new StringBuilder(config.AuthorizeUrl).Append("?client_id=");
        foreach (byte b in bytes)
        {
            if (b is (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z') or (>= (byte)'0' and <= (byte)'9')
                or (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~')
            {
                url.Append((char)b);
            }
            else
            {
                url.Append('%').Append(HexUpper[b >> 4]).Append(HexUpper[b & 0xF]);
            }
        }

        return url.ToString();
    }
}
