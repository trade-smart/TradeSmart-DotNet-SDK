namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// A login in the shared token file (contract §6.5). <see cref="object.ToString"/> masks the token (<see cref="Secret"/>).
/// </summary>
/// <param name="ClientId">The client id, as the server spells it.</param>
/// <param name="AccessToken">The access token.</param>
/// <param name="IssuedAt">When the token was issued (written with its own offset).</param>
/// <param name="ExpiresAt">When it expires; read back capped at the first 06:00 IST after <paramref name="IssuedAt"/>.</param>
internal sealed record StoredLogin(string ClientId, Secret AccessToken, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt)
{
    /// <summary>The login as an <see cref="Sdk.AccessToken"/>, so the 06:00 IST check applies.</summary>
    /// <returns>The token with this login's times.</returns>
    public Sdk.AccessToken ToAccessToken() => Sdk.AccessToken.Of(AccessToken.Reveal(), IssuedAt, ExpiresAt);
}
