using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// A client's client id, access token and keys (contract §2.2, §6.3), held privately: never shown, never logged.
/// Thread-safe: the token is one immutable value replaced as a whole.
/// </summary>
/// <remarks>
/// Token rules when a token is set (the constructor, <c>SetAccessToken</c>, <c>FromEnv</c>): a text token is stripped
/// of surrounding whitespace and a blank one counts as no token; the token (text, or the value of an
/// <see cref="AccessToken"/>) must then be visible ASCII only, else <see cref="ConfigurationException"/> at once (the
/// value is never shown) and the old token stays. A saved login's token was already refused by the token-file reader
/// when it is not visible ASCII (<see cref="TokenFile"/>), so every path refuses an unsendable token before a call.
/// Before every authenticated call: no token (or a blank one) is <see cref="AuthenticationException"/>; an expired
/// <see cref="AccessToken"/> too when <c>CheckTokenExpiry</c> is on; nothing is sent either way.
/// </remarks>
internal sealed class Credentials
{
    private readonly ClientConfig _config;
    private readonly TimeProvider _time;
    private readonly Secret? _appKey;
    private readonly Secret? _secretKey;
    private readonly MissingToken? _missingToken;
    private volatile object? _token;

    /// <summary>Holds the credentials; the token is checked as when it is set.</summary>
    /// <param name="clientId">The client id (non-empty).</param>
    /// <param name="token">A text token, an <see cref="AccessToken"/>, or <see langword="null"/>.</param>
    /// <param name="appKey">The App Key, or <see langword="null"/>.</param>
    /// <param name="secretKey">The Secret Key, or <see langword="null"/>.</param>
    /// <param name="config">The validated configuration (<c>CheckTokenExpiry</c>).</param>
    /// <param name="time">The clock of the expiry check.</param>
    /// <param name="missingToken">Why <c>FromEnv</c> found no token (never secret), or <see langword="null"/>.</param>
    /// <exception cref="ConfigurationException">The client id is empty, or the token is not visible ASCII.</exception>
    public Credentials(
        string clientId,
        object? token,
        Secret? appKey,
        Secret? secretKey,
        ClientConfig config,
        TimeProvider time,
        MissingToken? missingToken)
    {
        if (string.IsNullOrEmpty(clientId))
        {
            throw new ConfigurationException("client_id must not be empty");
        }

        ClientId = clientId;
        _config = config;
        _time = time;
        _appKey = appKey;
        _secretKey = secretKey;
        _missingToken = missingToken;
        _token = token switch
        {
            null => null,
            string text => Clean(text),
            AccessToken typed => Clean(typed),
            _ => throw new ConfigurationException("access_token must be a string or an AccessToken"),
        };
    }

    /// <summary>The client id (<c>uid</c> and <c>actid</c> on the wire).</summary>
    public string ClientId { get; }

    /// <summary>The token when it was set as an <see cref="AccessToken"/>, else <see langword="null"/>.</summary>
    public AccessToken? AccessToken => _token as AccessToken;

    /// <summary>Replaces the token with text: stripped; blank means no token.</summary>
    /// <exception cref="ConfigurationException">The token is not visible ASCII; the old token stays.</exception>
    public void Set(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        _token = Clean(token);
    }

    /// <summary>Replaces the token.</summary>
    /// <exception cref="ConfigurationException">Its value is not visible ASCII; the old token stays.</exception>
    public void Set(AccessToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        _token = Clean(token);
    }

    /// <summary>The token to send as <c>Authorization: Bearer &lt;token&gt;</c> (contract §6.3).</summary>
    /// <param name="endpoint">The endpoint of the call, named by the exception.</param>
    /// <returns>The token text.</returns>
    /// <exception cref="AuthenticationException">No token, a blank one, or an expired <see cref="AccessToken"/>.</exception>
    public string Bearer(string endpoint)
    {
        object? token = _token;
        TradeSmartEnvironment environment = Environments.Effective(_config);
        bool sandbox = environment == TradeSmartEnvironment.Sandbox;
        string hint = Environments.LoginHint(environment);
        string? text = token switch
        {
            string value => value,
            AccessToken typed => typed.Value.Reveal(),
            _ => null,
        };
        if (string.IsNullOrEmpty(text))
        {
            throw new AuthenticationException(
                _missingToken is { } missing
                    ? "No access token set: " + missing.Problem + missing.Tail + " or call GenerateSession()" + missing.Note
                    : "No access token set; call GenerateSession() or SetAccessToken(), or " + hint
                        + " and build the client with FromEnv()"
                        + (sandbox
                            ? " and ClientConfig.Environment = TradeSmartEnvironment.Sandbox (or TRADESMART_ENVIRONMENT=sandbox)"
                            : string.Empty),
                endpoint,
                null,
                null,
                null,
                null);
        }

        if (token is AccessToken expiring && _config.CheckTokenExpiry && expiring.IsExpired(_time))
        {
            throw new AuthenticationException(
                "Access token expired at " + TokenFile.FormatTimestamp(expiring.ExpiresAt)
                    + " (tokens are valid until 06:00 IST); log in again, e.g. " + hint,
                endpoint,
                null,
                null,
                null,
                null);
        }

        return text;
    }

    /// <summary>The App Key and the Secret Key, both required to exchange an authorisation code.</summary>
    /// <exception cref="ConfigurationException">Either is missing or empty.</exception>
    public (string AppKey, string SecretKey) RequireKeys()
    {
        string? app = _appKey?.Reveal();
        string? secret = _secretKey?.Reveal();
        if (string.IsNullOrEmpty(app) || string.IsNullOrEmpty(secret))
        {
            throw new ConfigurationException("app_key and secret_key are required to generate an access token");
        }

        return (app, secret);
    }

    /// <summary>The App Key, required to build the authorize URL.</summary>
    /// <exception cref="ConfigurationException">It is missing or empty.</exception>
    public string RequireAppKey()
    {
        string? app = _appKey?.Reveal();
        return string.IsNullOrEmpty(app)
            ? throw new ConfigurationException("app_key is required to build the authorize URL")
            : app;
    }

    /// <summary>The client id only.</summary>
    public override string ToString() => "Credentials(client_id=" + ClientId + ")";

    private static string? Clean(string token)
    {
        string value = Whitespace.Strip(token);
        if (value.Length == 0)
        {
            return null;
        }

        return TokenText.IsSendable(value) ? value : throw new ConfigurationException(TokenText.Unsendable);
    }

    private static AccessToken Clean(AccessToken token) =>
        TokenText.IsSendable(token.Value.Reveal()) ? token : throw new ConfigurationException(TokenText.Unsendable);
}
