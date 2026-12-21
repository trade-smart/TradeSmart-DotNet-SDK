namespace TradeSmartOnline.Sdk.Core.Cli;

/// <summary>
/// A command the login and logout commands print, and whether an argument in it is quoted for PowerShell only (Windows:
/// a path holding <c>$</c>, a backtick, <c>%</c> or a quote), so the printed text gets <c> (PowerShell)</c> after it
/// (contract §6.8).
/// </summary>
/// <param name="Text">The command.</param>
/// <param name="PowerShellOnly">Whether its quoting works only in PowerShell.</param>
internal sealed record PrintedCommand(string Text, bool PowerShellOnly)
{
    /// <summary>The mark after a printed command whose quoting works only in PowerShell.</summary>
    public const string PowerShellMark = " (PowerShell)";

    /// <summary>
    /// <c>`&lt;command&gt; [--client-id &lt;id&gt;]`</c>, with <see cref="PowerShellMark"/> after the closing backtick when
    /// an argument in it is quoted for PowerShell only.
    /// </summary>
    /// <param name="clientId">The client id to add, or <see langword="null"/>.</param>
    /// <param name="platform">The platform the arguments are quoted for.</param>
    /// <returns>The text to print.</returns>
    public string Backticked(string? clientId, Auth.Platform platform)
    {
        string text = Text;
        bool powerShellOnly = PowerShellOnly;
        if (clientId is not null)
        {
            text += " --client-id " + Login.QuotedArg(clientId, platform);
            powerShellOnly |= !Login.IsPlainArg(clientId) && Login.PowerShellOnly(clientId, platform);
        }

        return "`" + text + "`" + (powerShellOnly ? PowerShellMark : string.Empty);
    }

    /// <summary>The command only.</summary>
    /// <returns><see cref="Text"/>.</returns>
    public override string ToString() => Text;
}
