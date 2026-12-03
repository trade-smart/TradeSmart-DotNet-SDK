namespace TradeSmartOnline.Sdk.Errors;

/// <summary>
/// The saved-keys file of the login command (<c>credentials.json</c>, contract §6.7) exists but cannot be used: it
/// cannot be read, is not a saved-keys file of this format, or (on Linux and macOS) is open to group or others. The
/// message names the file and the problem, never its contents; the file is never overwritten.
/// </summary>
public sealed class KeyFileException : ConfigurationException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    public KeyFileException(string message)
        : base(message)
    {
    }
}
