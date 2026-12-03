namespace TradeSmartOnline.Sdk.Errors;

/// <summary>Bad configuration, missing keys, a closed client or a bad <c>Request()</c> name. Nothing was sent.</summary>
public class ConfigurationException : TradeSmartException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    public ConfigurationException(string message)
        : base(message)
    {
    }
}
