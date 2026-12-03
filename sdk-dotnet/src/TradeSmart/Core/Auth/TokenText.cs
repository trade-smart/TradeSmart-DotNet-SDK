namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// The token rule of contract §6.3 and §13: a token goes into the <c>Authorization</c> header, so it must be visible
/// ASCII only (U+0021 to U+007E: no space, no control character, nothing non-ASCII).
/// </summary>
internal static class TokenText
{
    /// <summary>The message of a refused token (contract §6.3); it never shows the value.</summary>
    public const string Unsendable =
        "access_token must contain only printable ASCII characters (no spaces, line breaks or other control"
        + " characters); check how the token was copied or read";

    /// <summary>Whether every character of <paramref name="token"/> is visible ASCII.</summary>
    /// <param name="token">The token, as it is (not stripped).</param>
    /// <returns><see langword="true"/> when the token can be sent in a header.</returns>
    public static bool IsSendable(string token)
    {
        foreach (char c in token)
        {
            if (c is < '!' or > '~')
            {
                return false;
            }
        }

        return true;
    }
}
