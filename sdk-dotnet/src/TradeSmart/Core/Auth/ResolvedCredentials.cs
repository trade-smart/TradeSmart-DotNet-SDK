namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// What <c>FromEnv</c> builds a client or stream from (contract §6.4). At most one of <see cref="EnvToken"/> and
/// <see cref="SavedToken"/> is set. <see cref="object.ToString"/> masks every secret.
/// </summary>
/// <param name="ClientId">The client id.</param>
/// <param name="EnvToken">The token of <c>TRADESMART_ACCESS_TOKEN</c> (stripped), or <see langword="null"/>.</param>
/// <param name="SavedToken">The saved login's token (so the 06:00 IST check applies), or <see langword="null"/>.</param>
/// <param name="AppKey"><c>TRADESMART_APP_KEY</c>, or <see langword="null"/> (always for a stream).</param>
/// <param name="SecretKey"><c>TRADESMART_SECRET_KEY</c>, or <see langword="null"/> (always for a stream).</param>
/// <param name="TokenFile">
/// The token file in use; <see langword="null"/> only when it was not needed (the client id and the token both came
/// from the environment) and its location is unknown.
/// </param>
/// <param name="MissingTokenReason">Why there is no token (never secret), or <see langword="null"/> when there is one.</param>
/// <param name="MissingTokenTail">
/// What follows the reason in the error of the first call: <c>; &lt;login hint&gt;</c>, or nothing when the reason already
/// names the login command (contract §6.8).
/// </param>
/// <param name="MissingTokenNote">The note at the very end of that error (with its leading space), or nothing.</param>
internal sealed record ResolvedCredentials(
    string ClientId,
    Secret? EnvToken,
    AccessToken? SavedToken,
    Secret? AppKey,
    Secret? SecretKey,
    string? TokenFile,
    string? MissingTokenReason,
    string MissingTokenTail = "",
    string MissingTokenNote = "")
{
    /// <summary>Whether a token was found.</summary>
    public bool HasToken => EnvToken is not null || SavedToken is not null;

    /// <summary>Why there is no token, in the parts the first call's error is built from; <see langword="null"/> with a token.</summary>
    public MissingToken? Missing =>
        MissingTokenReason is null ? null : new MissingToken(MissingTokenReason, MissingTokenTail, MissingTokenNote);
}
