using TradeSmartOnline.Sdk.Core.Auth;

namespace TradeSmartOnline.Sdk.Core.Cli;

/// <summary>The environment of one command (contract §6.6, §6.8) and what decided it.</summary>
/// <param name="Environment">The environment.</param>
/// <param name="ByVariable">Whether <c>TRADESMART_ENVIRONMENT</c> decided it (no <c>--sandbox</c>).</param>
/// <param name="VariableSet">
/// Whether <c>TRADESMART_ENVIRONMENT</c> is set (not blank), with or without <c>--sandbox</c>: the save and logout
/// refusals then end with <c> (unset TRADESMART_ENVIRONMENT first)</c>.
/// </param>
internal sealed record EnvironmentChoice(TradeSmartEnvironment Environment, bool ByVariable, bool VariableSet)
{
    /// <summary>
    /// The note the commands print when the variable chose the sandbox (never after <c>--sandbox</c>), or
    /// <see langword="null"/>.
    /// </summary>
    public string? Note =>
        Environment == TradeSmartEnvironment.Sandbox && ByVariable ? Environments.VariableNote : null;
}
