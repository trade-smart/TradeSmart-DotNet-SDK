using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// The token file holds the other environment's login (contract §6.8). Its message already names the login command of
/// the reader's environment, so <c>FromEnv</c> adds no second login hint.
/// </summary>
internal sealed class OtherEnvironmentLoginException : ConfigurationException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message (it names the file and the login command, never the contents).</param>
    public OtherEnvironmentLoginException(string message)
        : base(message)
    {
    }
}
