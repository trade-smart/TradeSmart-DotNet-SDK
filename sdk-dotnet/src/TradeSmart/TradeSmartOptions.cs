namespace TradeSmartOnline.Sdk;

/// <summary>
/// The optional settings of <see cref="TradeSmart(string, TradeSmartOptions?)"/>: the access token, the App Key and
/// Secret Key for the login, and the configuration. Immutable; set with an object initializer. The client checks the
/// values when it is created. <see cref="ToString"/> never shows a token or key.
/// </summary>
public sealed record TradeSmartOptions
{
    /// <summary>
    /// The access token as text (contract §6.3): stripped of surrounding whitespace (a blank one means no token); it must
    /// then be visible ASCII only. Not checked for expiry. Set this or <see cref="Token"/>, not both.
    /// </summary>
    public string? AccessToken { get; init; }

    /// <summary>
    /// The access token with its expiry (from <c>GenerateSession</c> or a saved login): with
    /// <see cref="ClientConfig.CheckTokenExpiry"/> on, an expired token fails every authenticated call before anything is
    /// sent. Set this or <see cref="AccessToken"/>, not both.
    /// </summary>
    public global::TradeSmartOnline.Sdk.AccessToken? Token { get; init; }

    /// <summary>The App Key (the API Dashboard's App ID), for <c>LoginUrl</c> and <c>GenerateSession</c>.</summary>
    public string? AppKey { get; init; }

    /// <summary>The Secret Key, for <c>GenerateSession</c>. Never log it.</summary>
    public string? SecretKey { get; init; }

    /// <summary>The configuration; <see langword="null"/> for <see cref="ClientConfig.Default"/>.</summary>
    public ClientConfig? Config { get; init; }

    /// <summary>Which values are set; never a token or key.</summary>
    /// <returns>For example <c>TradeSmartOptions(access_token=***, app_key=None, secret_key=None)</c>.</returns>
    public override string ToString() =>
        "TradeSmartOptions(access_token=" + Shown(AccessToken is not null || Token is not null)
        + ", app_key=" + Shown(AppKey is not null)
        + ", secret_key=" + Shown(SecretKey is not null) + ")";

    private static string Shown(bool set) => set ? "***" : "None";
}
