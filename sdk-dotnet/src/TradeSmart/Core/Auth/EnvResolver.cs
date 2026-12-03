using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// The <c>FromEnv</c> resolution (contract §6.4): the client id, token, keys and token file from the
/// <c>TRADESMART_*</c> variables and the saved login. Every value is stripped of surrounding whitespace and a blank one
/// counts as unset. Errors name the problem and the login command, never a token, a key or the token file's contents.
/// </summary>
internal static class EnvResolver
{
    /// <summary>
    /// How to log in. This SDK's login command comes first; every SDK's command saves the same login (contract §6.5), so
    /// any of them serves .NET.
    /// </summary>
    public const string LoginHint =
        "log in with a TradeSmart SDK's login command (all save the same login): this SDK's `dnx TradeSmart.Tool"
        + " login`, the Python SDK's `python -m tradesmart login`, the JavaScript SDK's `npx tradesmart login` or the"
        + " Java SDK's `java -jar tradesmart-<version>.jar login`";

    /// <summary>Who the values are for: a client reads the App Key and Secret Key, a stream does not.</summary>
    public enum Kind
    {
        /// <summary>The <c>TradeSmart</c> client.</summary>
        Client,

        /// <summary>The stream (it ignores the App Key and Secret Key).</summary>
        Stream,
    }

    /// <summary>
    /// Resolves as contract §6.4 says: the client id from <c>TRADESMART_CLIENT_ID</c>, else the saved login's; the
    /// token from <c>TRADESMART_ACCESS_TOKEN</c> (only with <c>TRADESMART_CLIENT_ID</c>), else the saved login when its
    /// client id matches (ignoring case) and, with <paramref name="checkTokenExpiry"/>, it has not expired. Without a
    /// token and without an App Key this fails; with an App Key the reason is returned for the first authenticated
    /// call. The token file is read only when a value is still missing.
    /// </summary>
    /// <remarks>
    /// The characters of <c>TRADESMART_ACCESS_TOKEN</c> are not checked here: the client checks a token when it is set
    /// (contract §6.3) and the stream does not apply that check. A saved token is checked by
    /// <see cref="TokenFile.Read(string, TimeProvider, Platform)"/>.
    /// </remarks>
    /// <param name="env">The environment.</param>
    /// <param name="timeProvider">This computer's clock.</param>
    /// <param name="kind">A client or a stream (a stream ignores the App Key and Secret Key).</param>
    /// <param name="checkTokenExpiry"><c>ClientConfig.CheckTokenExpiry</c>: an expired saved login is not used.</param>
    /// <returns>The values.</returns>
    /// <exception cref="ConfigurationException">
    /// No usable token and no App Key; a token without a client id; or the token file is needed and its location is
    /// unknown.
    /// </exception>
    /// <exception cref="AuthenticationException">The saved login has expired and there is no App Key.</exception>
    public static ResolvedCredentials Resolve(
        IEnvironment env, TimeProvider timeProvider, Kind kind = Kind.Client, bool checkTokenExpiry = true)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(timeProvider);
        bool client = kind == Kind.Client;
        string? clientId = ProcessEnvironment.Value(env.Get, "TRADESMART_CLIENT_ID");
        string? envToken = ProcessEnvironment.Value(env.Get, "TRADESMART_ACCESS_TOKEN");
        string? appKey = client ? ProcessEnvironment.Value(env.Get, "TRADESMART_APP_KEY") : null;
        string? secretKey = client ? ProcessEnvironment.Value(env.Get, "TRADESMART_SECRET_KEY") : null;

        if (envToken is not null && clientId is null)
        {
            // Never pair a token from the environment with the saved login's client id.
            throw new ConfigurationException(
                "TRADESMART_ACCESS_TOKEN is set but TRADESMART_CLIENT_ID is not; set both, or unset"
                + " TRADESMART_ACCESS_TOKEN and " + LoginHint + " to use the saved login");
        }

        if (clientId is not null && envToken is not null)
        {
            // Everything comes from the environment: the token file is not read, so its location is only
            // informative and an unknown home folder is not an error.
            return new ResolvedCredentials(
                clientId, new Secret(envToken), null, Wrap(appKey), Wrap(secretKey), LocationIfKnown(env), null);
        }

        string tokenFile = TokenFile.ResolvePath(env);
        StoredLogin? saved = null;
        string problem = "there is no saved login at " + tokenFile;
        try
        {
            saved = TokenFile.Read(tokenFile, timeProvider, env.Platform);
        }
        catch (ConfigurationException e)
        {
            // The token file's own message: it names the file and the problem, never the contents.
            problem = e.Message;
        }

        if (clientId is null)
        {
            if (saved is null)
            {
                throw new ConfigurationException("TRADESMART_CLIENT_ID is not set and " + problem + "; " + LoginHint);
            }

            clientId = saved.ClientId;
        }

        AccessToken? savedToken = null;
        bool expired = false;
        if (saved is not null)
        {
            var candidate = saved.ToAccessToken();
            if (!string.Equals(saved.ClientId, clientId, StringComparison.OrdinalIgnoreCase))
            {
                problem = "the saved login at " + tokenFile + " is for a different client id";
            }
            else if (checkTokenExpiry && candidate.IsExpired(timeProvider))
            {
                expired = true;
                problem = "the saved login at " + tokenFile + " expired at "
                    + TokenFile.FormatTimestamp(candidate.ExpiresAt) + " (tokens are valid until 06:00 IST)";
            }
            else
            {
                savedToken = candidate;
            }
        }

        if (savedToken is null && appKey is null)
        {
            if (expired)
            {
                throw new AuthenticationException(
                    "No usable access token: " + problem + "; " + LoginHint, string.Empty, null, null, null, null);
            }

            throw new ConfigurationException(
                "No access token: TRADESMART_ACCESS_TOKEN is not set and " + problem + "; " + LoginHint);
        }

        return new ResolvedCredentials(
            clientId, null, savedToken, Wrap(appKey), Wrap(secretKey), tokenFile, savedToken is null ? problem : null);
    }

    private static Secret? Wrap(string? value) => value is null ? null : new Secret(value);

    /// <summary>The token file's location, or <see langword="null"/> when the home folder it needs is unknown.</summary>
    private static string? LocationIfKnown(IEnvironment env)
    {
        try
        {
            return TokenFile.ResolvePath(env);
        }
        catch (ConfigurationException)
        {
            return null;
        }
    }
}
