using System.Security.Cryptography;
using System.Text;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>The <c>GenAcsTok</c> checksum (contract §6.2; vectors <c>checksum.json</c>).</summary>
internal static class Checksum
{
    /// <summary>UTF-8 that refuses a lone surrogate instead of replacing it (Python's <c>str.encode</c> raises too).</summary>
    internal static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// The lowercase hex SHA-256 of the UTF-8 bytes of <c>appKey + secretKey + code</c> (plain concatenation, no
    /// separators).
    /// </summary>
    /// <param name="appKey">The App Key (the API Dashboard's App ID).</param>
    /// <param name="secretKey">The Secret Key.</param>
    /// <param name="code">The single-use authorisation code.</param>
    /// <returns>The checksum.</returns>
    /// <exception cref="ConfigurationException">A part is null or empty, or not valid text; the message shows no value.</exception>
    public static string Compute(string appKey, string secretKey, string code)
    {
        if (string.IsNullOrEmpty(appKey) || string.IsNullOrEmpty(secretKey) || string.IsNullOrEmpty(code))
        {
            throw new ConfigurationException("app_key, secret_key and code must all be non-empty");
        }

        byte[] bytes;
        try
        {
            bytes = StrictUtf8.GetBytes(appKey + secretKey + code);
        }
        catch (EncoderFallbackException)
        {
            throw new ConfigurationException("app_key, secret_key and code must be valid text (a lone surrogate was found)");
        }

        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
