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
    /// How to log in to production. This SDK's login command comes first; every SDK's command saves the same login (contract §6.5), so
    /// any of them serves .NET.
    /// </summary>
    public static string LoginHint => Environments.LoginHint(TradeSmartEnvironment.Production);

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
    /// <see cref="TokenFile.Read(string, TimeProvider, Platform, TradeSmartEnvironment)"/>.
    /// </remarks>
    /// <param name="env">The environment.</param>
    /// <param name="timeProvider">This computer's clock.</param>
    /// <param name="kind">A client or a stream (a stream ignores the App Key and Secret Key).</param>
    /// <param name="checkTokenExpiry"><c>ClientConfig.CheckTokenExpiry</c>: an expired saved login is not used.</param>
    /// <param name="environment">
    /// The environment: it reads only its own variables and its own saved login (<c>TRADESMART_SANDBOX_*</c> in the
    /// sandbox), and its messages name only those and its own login command.
    /// </param>
    /// <param name="source">
    /// What decided the environment: when <c>TRADESMART_ENVIRONMENT</c> chose the sandbox every error ends with the
    /// variable note; in production, without a saved login, an existing default sandbox login is pointed at (naming only
    /// the configuration when it set production). The returned reason keeps the same tail and note.
    /// </param>
    /// <returns>The values.</returns>
    /// <exception cref="ConfigurationException">
    /// No usable token and no App Key; a token without a client id; or the token file is needed and its location is
    /// unknown.
    /// </exception>
    /// <exception cref="AuthenticationException">The saved login has expired and there is no App Key.</exception>
    public static ResolvedCredentials Resolve(
        IEnvironment env,
        TimeProvider timeProvider,
        Kind kind = Kind.Client,
        bool checkTokenExpiry = true,
        TradeSmartEnvironment environment = TradeSmartEnvironment.Production,
        Environments.Source source = Environments.Source.Default)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(timeProvider);
        bool client = kind == Kind.Client;
        Environments.EnvironmentVariables names = Environments.VariablesFor(environment);
        string hint = Environments.LoginHint(environment);
        // The variable note when the variable, not the configuration, chose the sandbox (contract §6.8); always last.
        string note = source == Environments.Source.Variable && environment == TradeSmartEnvironment.Sandbox
            ? " " + Environments.VariableNote
            : string.Empty;
        string? clientId = ProcessEnvironment.Value(env.Get, names.ClientId);
        string? envToken = ProcessEnvironment.Value(env.Get, names.AccessToken);
        string? appKey = client ? ProcessEnvironment.Value(env.Get, names.AppKey) : null;
        string? secretKey = client ? ProcessEnvironment.Value(env.Get, names.SecretKey) : null;

        if (envToken is not null && clientId is null)
        {
            // Never pair a token from the environment with the saved login's client id.
            throw new ConfigurationException(
                names.AccessToken + " is set but " + names.ClientId + " is not; set both, or unset"
                + " " + names.AccessToken + " and " + hint + " to use the saved login" + note);
        }

        if (clientId is not null && envToken is not null)
        {
            // Everything comes from the environment: the token file is not read, so its location is only
            // informative and an unknown home folder is not an error.
            return new ResolvedCredentials(
                clientId, new Secret(envToken), null, Wrap(appKey), Wrap(secretKey), LocationIfKnown(env, environment), null);
        }

        string tokenFile = TokenFile.ResolvePath(env, environment);

        StoredLogin? saved = null;
        string problem = "there is no saved login at " + tokenFile;
        // "; <hint>", or nothing when the problem already names the login command (contract §6.8).
        string tail = "; " + hint;
        try
        {
            saved = TokenFile.Read(tokenFile, timeProvider, env.Platform, environment);
            if (saved is null && environment == TradeSmartEnvironment.Production)
            {
                note = SandboxLoginNote(env, source == Environments.Source.Config);
            }
        }
        catch (OtherEnvironmentLoginException e)
        {
            problem = e.Message;
            tail = string.Empty;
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
                throw new ConfigurationException(names.ClientId + " is not set and " + problem + tail + note);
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
                    "No usable access token: " + problem + tail + note, string.Empty, null, null, null, null);
            }

            throw new ConfigurationException(
                "No access token: " + names.AccessToken + " is not set and " + problem + tail + note);
        }

        return new ResolvedCredentials(
            clientId,
            null,
            savedToken,
            Wrap(appKey),
            Wrap(secretKey),
            tokenFile,
            savedToken is null ? problem : null,
            savedToken is null ? tail : string.Empty,
            savedToken is null ? note : string.Empty);
    }

    /// <summary>
    /// For a production <c>FromEnv</c> that found no saved login: a pointer to the per-user default sandbox login when
    /// that file exists (existence only, never read; never a path from a <c>TRADESMART_SANDBOX_*</c> variable, which
    /// production does not read), else nothing. <paramref name="inConfig"/>: the configuration itself set production,
    /// where the variable would conflict, so the pointer names only the configuration.
    /// </summary>
    private static string SandboxLoginNote(IEnvironment env, bool inConfig)
    {
        string? path = TokenFile.DefaultPath(env, TradeSmartEnvironment.Sandbox);
        if (path is null || !(File.Exists(path) || Directory.Exists(path)))
        {
            return string.Empty;
        }

        return " (a sandbox login exists at " + path + "; for the sandbox set environment sandbox "
            + (inConfig ? "in the config" : "or " + Environments.Variable + "=sandbox") + ")";
    }

    private static Secret? Wrap(string? value) => value is null ? null : new Secret(value);

    /// <summary>The token file's location, or <see langword="null"/> when the home folder it needs is unknown.</summary>
    private static string? LocationIfKnown(IEnvironment env, TradeSmartEnvironment environment)
    {
        try
        {
            return TokenFile.ResolvePath(env, environment);
        }
        catch (ConfigurationException)
        {
            return null;
        }
    }
}
