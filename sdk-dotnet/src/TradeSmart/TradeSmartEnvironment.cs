namespace TradeSmartOnline.Sdk;

/// <summary>
/// Which TradeSmart environment a client or stream talks to (contract §6.8): the live <see cref="Production"/> account,
/// or the <see cref="Sandbox"/>, TradeSmart's test environment with its own addresses, login and user id. Set it with
/// <see cref="ClientConfig.Environment"/> (or <c>TRADESMART_ENVIRONMENT</c> for <c>FromEnv</c>); never type the sandbox
/// addresses by hand. The wire value (the config key's value and the variable's) is the lower-case name.
/// </summary>
public enum TradeSmartEnvironment
{
    /// <summary>The live account: the default.</summary>
    Production = 0,

    /// <summary>The sandbox (TradeSmart's test environment); see the sandbox guide.</summary>
    Sandbox = 1,
}
