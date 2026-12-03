namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// The operating-system family whose file rules apply (contract §6.5). Injected wherever a location is computed or a
/// permission is checked, so the Windows rules are tested on a Linux host.
/// </summary>
internal enum Platform
{
    /// <summary>Windows: <c>%APPDATA%</c> and <c>%USERPROFILE%</c>, no mode bits, names ignore letter case.</summary>
    Windows,

    /// <summary>Everything else: <c>$XDG_CONFIG_HOME</c> and <c>$HOME</c>, owner-only modes.</summary>
    Posix,
}
