using System.Globalization;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk;

/// <summary>
/// An access token and when it expires (contract §6.3). Immutable. <see cref="ExpiresAt"/> is the first 06:00 IST
/// strictly after <see cref="IssuedAt"/>: TradeSmart tokens are valid until the next 06:00 IST, whatever the server's
/// <c>expires_in</c> says. <see cref="ToString"/> never shows the token.
/// </summary>
public sealed class AccessToken
{
    /// <summary>The endpoint whose success body <see cref="FromResponse"/> reads.</summary>
    private const string Endpoint = "GenAcsTok";

    private AccessToken(Secret value, DateTimeOffset issuedAt, DateTimeOffset expiresAt)
        : this(value, issuedAt, expiresAt, null, null, null, null, null, null, ModelSupport.EmptyMap)
    {
    }

    private AccessToken(
        Secret value,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        Secret? suserToken,
        Secret? refreshToken,
        string? expiresIn,
        string? userId,
        string? accountId,
        string? uname,
        IReadOnlyDictionary<string, object?> raw)
    {
        Value = value;
        IssuedAt = issuedAt;
        ExpiresAt = expiresAt;
        SuserToken = suserToken;
        RefreshToken = refreshToken;
        ExpiresIn = expiresIn;
        UserId = userId;
        AccountId = accountId;
        Uname = uname;
        Raw = raw;
    }

    /// <summary>The token, sent as <c>Authorization: Bearer &lt;token&gt;</c>.</summary>
    public Secret Value { get; }

    /// <summary>The session token (<c>susertoken</c>) of a <c>GenAcsTok</c> answer, or <see langword="null"/>.</summary>
    public Secret? SuserToken { get; }

    /// <summary>The refresh token (<c>refresh_token</c>) of a <c>GenAcsTok</c> answer, or <see langword="null"/>; no endpoint uses it.</summary>
    public Secret? RefreshToken { get; }

    /// <summary>
    /// The server's <c>expires_in</c> as text, or <see langword="null"/>; informative only (<see cref="ExpiresAt"/>
    /// follows the 06:00 IST rule).
    /// </summary>
    public string? ExpiresIn { get; }

    /// <summary>The user id (<c>uid</c>), or <see langword="null"/>.</summary>
    public string? UserId { get; }

    /// <summary>The account id (<c>actid</c>), or <see langword="null"/>.</summary>
    public string? AccountId { get; }

    /// <summary>The user name (<c>uname</c>), or <see langword="null"/>.</summary>
    public string? Uname { get; }

    /// <summary>
    /// The <c>GenAcsTok</c> answer as received, redacted (the token fields are <c>***</c>; a JSON number is its exact
    /// text); empty for a token built with <c>Of</c>.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Raw { get; }

    /// <summary>When the token was issued (the local clock at receipt).</summary>
    public DateTimeOffset IssuedAt { get; }

    /// <summary>When the token expires: the first 06:00 IST after <see cref="IssuedAt"/>, at <c>+05:30</c>.</summary>
    public DateTimeOffset ExpiresAt { get; }

    /// <summary>A token issued at <paramref name="issuedAt"/>; it expires at the first 06:00 IST strictly after it.</summary>
    /// <param name="token">The access token.</param>
    /// <param name="issuedAt">When it was issued.</param>
    /// <returns>The token.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="token"/> is <see langword="null"/>.</exception>
    public static AccessToken Of(string token, DateTimeOffset issuedAt) =>
        new(new Secret(token), issuedAt, Expiry.Next(issuedAt));

    /// <summary>A token with explicit times (for example a saved login).</summary>
    /// <param name="token">The access token.</param>
    /// <param name="issuedAt">When it was issued.</param>
    /// <param name="expiresAt">When it expires.</param>
    /// <returns>The token.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="token"/> is <see langword="null"/>.</exception>
    public static AccessToken Of(string token, DateTimeOffset issuedAt, DateTimeOffset expiresAt) =>
        new(new Secret(token), issuedAt, expiresAt);

    /// <summary>
    /// A token issued at <paramref name="issuedAt"/>, a <see cref="DateTime"/> of kind <see cref="DateTimeKind.Utc"/>;
    /// it expires at the first 06:00 IST strictly after it. A <see cref="DateTimeKind.Local"/> or
    /// <see cref="DateTimeKind.Unspecified"/> value is refused: its instant depends on the machine's time zone (pass a
    /// <see cref="DateTimeOffset"/> or <see cref="DateTime.UtcNow"/>).
    /// </summary>
    /// <param name="token">The access token.</param>
    /// <param name="issuedAt">When it was issued, in UTC.</param>
    /// <returns>The token.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="token"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="issuedAt"/> is not of kind <see cref="DateTimeKind.Utc"/>.</exception>
    public static AccessToken Of(string token, DateTime issuedAt) =>
        Of(token, Expiry.Utc(issuedAt, nameof(issuedAt)));

    /// <summary>
    /// A token with explicit times given as <see cref="DateTime"/> values of kind <see cref="DateTimeKind.Utc"/>; a
    /// <see cref="DateTimeKind.Local"/> or <see cref="DateTimeKind.Unspecified"/> value is refused.
    /// </summary>
    /// <param name="token">The access token.</param>
    /// <param name="issuedAt">When it was issued, in UTC.</param>
    /// <param name="expiresAt">When it expires, in UTC.</param>
    /// <returns>The token.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="token"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A time is not of kind <see cref="DateTimeKind.Utc"/>.</exception>
    public static AccessToken Of(string token, DateTime issuedAt, DateTime expiresAt) =>
        Of(token, Expiry.Utc(issuedAt, nameof(issuedAt)), Expiry.Utc(expiresAt, nameof(expiresAt)));

    /// <summary>
    /// The token of a <c>GenAcsTok</c> success body (contract §6.3): <c>access_token</c> (a string, required),
    /// <c>susertoken</c> and <c>refresh_token</c> (strings), <c>expires_in</c>, <c>uid</c>, <c>actid</c> and
    /// <c>uname</c> (text; a number keeps its digits); it expires at the first 06:00 IST after
    /// <paramref name="issuedAt"/>.
    /// </summary>
    /// <param name="wire">The success body.</param>
    /// <param name="issuedAt">The local clock at receipt.</param>
    /// <exception cref="ModelParseException">A field has the wrong type, or <c>access_token</c> is missing, empty or not
    /// printable ASCII without spaces (it could never be sent); the message names the fields only.</exception>
    internal static AccessToken FromResponse(IReadOnlyDictionary<string, object?> wire, DateTimeOffset issuedAt)
    {
        ArgumentNullException.ThrowIfNull(wire);
        var failed = new SortedSet<string>(StringComparer.Ordinal);
        string? token = wire.TryGetValue("access_token", out object? value) && value is string text ? text : null;
        if (token is null || token.Length == 0 || !TokenText.IsSendable(token))
        {
            failed.Add("access_token"); // missing, not a string, empty, or not sendable as a bearer token
        }

        Secret? suserToken = SecretOf(wire, "susertoken", failed);
        Secret? refreshToken = SecretOf(wire, "refresh_token", failed);
        string? expiresIn = TextOf(wire, "expires_in", failed);
        string? userId = TextOf(wire, "uid", failed);
        string? accountId = TextOf(wire, "actid", failed);
        string? uname = TextOf(wire, "uname", failed);
        if (token is null || failed.Count > 0)
        {
            throw new ModelParseException(nameof(AccessToken), Endpoint, [.. failed], protectedKey: false);
        }

        return new AccessToken(
            new Secret(token),
            issuedAt,
            Expiry.Next(issuedAt),
            suserToken,
            refreshToken,
            expiresIn,
            userId,
            accountId,
            uname,
            ModelSupport.Raw(wire));
    }

    /// <summary>Whether the token has expired at <paramref name="timeProvider"/>'s current instant: now &gt;= <see cref="ExpiresAt"/>.</summary>
    /// <param name="timeProvider">The clock to read (<see cref="TimeProvider.System"/> for the system clock).</param>
    /// <returns><see langword="true"/> from the expiry instant on.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="timeProvider"/> is <see langword="null"/>.</exception>
    public bool IsExpired(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return timeProvider.GetUtcNow() >= ExpiresAt;
    }

    /// <summary>The expiry; the token is masked.</summary>
    /// <returns>For example <c>AccessToken(expires_at=2026-11-11T06:00:00+05:30, access_token=***)</c>.</returns>
    public override string ToString() =>
        "AccessToken(expires_at="
        + ExpiresAt.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)
        + ", access_token=***)";

    /// <summary>A secret field: a string, absent or <see langword="null"/>; any other value fails the record.</summary>
    private static Secret? SecretOf(IReadOnlyDictionary<string, object?> wire, string key, SortedSet<string> failed)
    {
        if (!wire.TryGetValue(key, out object? value) || value is null)
        {
            return null;
        }

        if (value is string text)
        {
            return new Secret(text);
        }

        failed.Add(key);
        return null;
    }

    /// <summary>A text field (the <c>str</c> field type: a number keeps its digits); a bool or container fails.</summary>
    private static string? TextOf(IReadOnlyDictionary<string, object?> wire, string key, SortedSet<string> failed)
    {
        if (!wire.TryGetValue(key, out object? value))
        {
            return null;
        }

        try
        {
            return FieldTypes.Str(value);
        }
        catch (FieldParseException)
        {
            failed.Add(key);
            return null;
        }
    }
}
