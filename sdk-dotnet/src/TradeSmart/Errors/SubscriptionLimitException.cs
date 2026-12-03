namespace TradeSmartOnline.Sdk.Errors;

/// <summary>More stream subscriptions than the server allows (1000). Nothing was sent.</summary>
public class SubscriptionLimitException : TradeSmartException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message; it is redacted.</param>
    public SubscriptionLimitException(string message)
        : base(message)
    {
    }
}
