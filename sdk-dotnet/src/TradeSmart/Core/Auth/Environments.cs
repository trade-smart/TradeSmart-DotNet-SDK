using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// Environments: production and the sandbox (TradeSmart's UAT server), contract §6.8.
/// </summary>
/// <remarks>
/// The effective environment is decided when a client or stream is built: the configuration's
/// <see cref="ClientConfig.Environment"/> when set; else, in <c>FromEnv</c> only, <c>TRADESMART_ENVIRONMENT</c>; else
/// production. In the sandbox every address left at its production default is replaced by the sandbox address, and the
/// production host is refused in the three other addresses. Each environment reads only its own variables and its own
/// token and key files.
/// </remarks>
internal static class Environments
{
    /// <summary>The production host (the sandbox refuses it in the REST, WebSocket and login addresses).</summary>
    public const string ProductionHost = "v2api.tradesmartonline.in";

    /// <summary>The variable that selects the environment for <c>FromEnv</c> and the login command.</summary>
    public const string Variable = "TRADESMART_ENVIRONMENT";

    /// <summary>
    /// Added to a sandbox <c>FromEnv</c> error, and printed by the login command, when <c>TRADESMART_ENVIRONMENT</c>
    /// (neither the configuration nor <c>--sandbox</c>) chose the sandbox (contract §6.6, §6.8, pinned).
    /// </summary>
    public const string VariableNote =
        "(selected by TRADESMART_ENVIRONMENT=sandbox; unset it, or set it to production, for your live account)";

    /// <summary>
    /// Added to the save and logout refusals while <c>TRADESMART_ENVIRONMENT</c> is set (not blank): the command they
    /// name is the other environment's and cannot run while it is set (contract §6.8, pinned).
    /// </summary>
    public const string UnsetVariableFirst = " (unset TRADESMART_ENVIRONMENT first)";

    /// <summary>The addresses the sandbox never lets name the production host (the script master is shared).</summary>
    private static readonly string[] Guarded = ["base_url", "ws_url", "authorize_url"];

    /// <summary>The sandbox host, derived from the published constant (never written on its own).</summary>
    private static readonly string SandboxHost = new Uri(ClientConfig.SandboxBaseUrl).Host;

    /// <summary>What decided a <c>FromEnv</c> environment (the notes of its errors depend on it, contract §6.8).</summary>
    public enum Source
    {
        /// <summary>Neither: production by default.</summary>
        Default,

        /// <summary>The configuration's <see cref="ClientConfig.Environment"/>.</summary>
        Config,

        /// <summary><c>TRADESMART_ENVIRONMENT</c>.</summary>
        Variable,
    }

    private static readonly EnvironmentVariables ProductionVariables = new(
        "TRADESMART_CLIENT_ID",
        "TRADESMART_ACCESS_TOKEN",
        "TRADESMART_APP_KEY",
        "TRADESMART_SECRET_KEY",
        "TRADESMART_TOKEN_FILE");

    private static readonly EnvironmentVariables SandboxVariables = new(
        "TRADESMART_SANDBOX_CLIENT_ID",
        "TRADESMART_SANDBOX_ACCESS_TOKEN",
        "TRADESMART_SANDBOX_APP_KEY",
        "TRADESMART_SANDBOX_SECRET_KEY",
        "TRADESMART_SANDBOX_TOKEN_FILE");

    /// <summary>The names of the variables one environment reads (and never the other's).</summary>
    /// <param name="ClientId">The client id.</param>
    /// <param name="AccessToken">The access token.</param>
    /// <param name="AppKey">The App Key.</param>
    /// <param name="SecretKey">The Secret Key.</param>
    /// <param name="TokenFile">The saved login file's path.</param>
    public sealed record EnvironmentVariables(string ClientId, string AccessToken, string AppKey, string SecretKey, string TokenFile);

    /// <summary>The variable names of <paramref name="environment"/>.</summary>
    /// <param name="environment">The environment.</param>
    /// <returns>Its names.</returns>
    public static EnvironmentVariables VariablesFor(TradeSmartEnvironment environment) =>
        environment == TradeSmartEnvironment.Sandbox ? SandboxVariables : ProductionVariables;

    /// <summary>The wire value (<c>production</c> or <c>sandbox</c>).</summary>
    /// <param name="environment">The environment.</param>
    /// <returns>The lower-case name.</returns>
    public static string Wire(TradeSmartEnvironment environment) =>
        environment == TradeSmartEnvironment.Sandbox ? "sandbox" : "production";

    /// <summary>
    /// The login command of <paramref name="environment"/>: this SDK's, with <c>--sandbox</c> for the sandbox.
    /// </summary>
    /// <param name="environment">The environment.</param>
    /// <returns>The command.</returns>
    public static string LoginCommand(TradeSmartEnvironment environment) =>
        environment == TradeSmartEnvironment.Sandbox ? Cli.Cli.Prog + " login --sandbox" : Cli.Cli.Prog + " login";

    /// <summary>The logout command of <paramref name="environment"/>, built like <see cref="LoginCommand"/>.</summary>
    /// <param name="environment">The environment.</param>
    /// <returns>The command.</returns>
    public static string LogoutCommand(TradeSmartEnvironment environment) =>
        environment == TradeSmartEnvironment.Sandbox ? Cli.Cli.Prog + " logout --sandbox" : Cli.Cli.Prog + " logout";

    /// <summary>What decided the environment of a <c>FromEnv</c> built with <paramref name="config"/> (unresolved).</summary>
    /// <param name="config">The configuration as given.</param>
    /// <param name="env">Where <c>TRADESMART_ENVIRONMENT</c> is read.</param>
    /// <returns>The source.</returns>
    /// <exception cref="ConfigurationException">A bad variable (as <see cref="Resolve"/> already reports it).</exception>
    public static Source SourceOf(ClientConfig config, IEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Environment is not null)
        {
            return Source.Config;
        }

        return SelectedByVariable(env) is null ? Source.Default : Source.Variable;
    }

    /// <summary>
    /// How to log in to <paramref name="environment"/>: this SDK's command first; every SDK's command saves the same
    /// login (contract §6.5), so any of them serves .NET.
    /// </summary>
    /// <param name="environment">The environment.</param>
    /// <returns>The hint.</returns>
    public static string LoginHint(TradeSmartEnvironment environment)
    {
        string suffix = environment == TradeSmartEnvironment.Sandbox ? " --sandbox" : string.Empty;
        return "log in with a TradeSmart SDK's login command (all save the same login): this SDK's `"
            + LoginCommand(environment) + "`, the Python SDK's `python -m tradesmart login" + suffix
            + "`, the JavaScript SDK's `npx tradesmart login" + suffix
            + "` or the Java SDK's `java -jar tradesmart-<version>.jar login" + suffix + "`";
    }

    /// <summary><c>the sandbox</c> or <c>production</c>, as the token-file refusals name an environment.</summary>
    /// <param name="environment">The environment.</param>
    /// <returns>The words.</returns>
    public static string Describe(TradeSmartEnvironment environment) =>
        environment == TradeSmartEnvironment.Sandbox ? "the sandbox" : "production";

    /// <summary>The environment a wire value names (exactly, lower case), or <see langword="null"/>.</summary>
    /// <param name="value">The text.</param>
    /// <returns>The environment, or <see langword="null"/>.</returns>
    public static TradeSmartEnvironment? Parse(string value) => value switch
    {
        "production" => TradeSmartEnvironment.Production,
        "sandbox" => TradeSmartEnvironment.Sandbox,
        _ => null,
    };

    /// <summary>
    /// <c>TRADESMART_ENVIRONMENT</c>: stripped, ASCII letter case ignored, blank is unset.
    /// </summary>
    /// <param name="env">The environment variables.</param>
    /// <returns>The environment it names, or <see langword="null"/> when it is unset or blank.</returns>
    /// <exception cref="ConfigurationException">Any other value (never a fall-back to production).</exception>
    public static TradeSmartEnvironment? SelectedByVariable(IEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        string? value = ProcessEnvironment.Value(env.Get, Variable);
        if (value is null)
        {
            return null;
        }

        // ASCII-only case folding: a look-alike such as U+017F (long s) is refused, never folded.
        string folded = value.All(c => c < 0x80) ? value.ToLowerInvariant() : value;
        return Parse(folded) ?? throw new ConfigurationException(Variable + " must be 'production' or 'sandbox'");
    }

    /// <summary>
    /// <paramref name="config"/> with its effective environment set and its final addresses. <c>FromEnv</c> passes the
    /// environment so <c>TRADESMART_ENVIRONMENT</c> is read (validated even when the configuration sets the environment; a
    /// value naming the other environment is a conflict); the plain constructors pass <see langword="null"/> and never
    /// read it. Returns <paramref name="config"/> itself when nothing changes, so a resolved configuration resolves to
    /// itself.
    /// </summary>
    /// <param name="config">The validated configuration.</param>
    /// <param name="variables">Where <c>TRADESMART_ENVIRONMENT</c> is read, or <see langword="null"/> to not read it.</param>
    /// <returns>The resolved configuration; its <see cref="ClientConfig.Environment"/> is never <see langword="null"/>.</returns>
    /// <exception cref="ConfigurationException">A bad variable, a conflict, or an address the sandbox refuses.</exception>
    public static ClientConfig Resolve(ClientConfig config, IEnvironment? variables)
    {
        ArgumentNullException.ThrowIfNull(config);
        TradeSmartEnvironment? variable = variables is null ? null : SelectedByVariable(variables);
        TradeSmartEnvironment environment;
        if (config.Environment is { } set)
        {
            environment = set;
            if (variable is { } named && named != set)
            {
                throw new ConfigurationException(
                    Variable + "=" + Wire(named) + " conflicts with the config's environment '" + Wire(set)
                    + "'; remove one");
            }
        }
        else
        {
            environment = variable ?? TradeSmartEnvironment.Production;
        }

        ClientConfig result = config;
        if (environment == TradeSmartEnvironment.Sandbox)
        {
            ClientConfig defaults = ClientConfig.Default;
            if (config.BaseUrl == defaults.BaseUrl)
            {
                result = result with { BaseUrl = ClientConfig.SandboxBaseUrl };
            }

            if (config.WsUrl == defaults.WsUrl)
            {
                result = result with { WsUrl = ClientConfig.SandboxWsUrl };
            }

            if (config.AuthorizeUrl == defaults.AuthorizeUrl)
            {
                result = result with { AuthorizeUrl = ClientConfig.SandboxAuthorizeUrl };
            }

            if (config.ScriptMasterBaseUrl == defaults.ScriptMasterBaseUrl
                && config.ScriptMasterBaseUrl != ClientConfig.SandboxScriptMasterBaseUrl)
            {
                result = result with { ScriptMasterBaseUrl = ClientConfig.SandboxScriptMasterBaseUrl };
            }

            string[] finals = [result.BaseUrl, result.WsUrl, result.AuthorizeUrl];
            for (int i = 0; i < finals.Length; i++)
            {
                // Every field's non-ASCII test comes first: a look-alike full stop must not hide the host.
                if (HasNonAsciiHost(finals[i]))
                {
                    throw new ConfigurationException(
                        "environment 'sandbox' cannot use a non-ASCII host in " + Guarded[i]);
                }
            }

            // Then every field's encoded-host test: a browser decodes "%2E" and reads "\" as "/".
            for (int i = 0; i < finals.Length; i++)
            {
                if (HasEncodedHost(finals[i]))
                {
                    throw new ConfigurationException(
                        "environment 'sandbox' cannot use an encoded host in " + Guarded[i]);
                }
            }

            for (int i = 0; i < finals.Length; i++)
            {
                if (IsProductionHost(finals[i]))
                {
                    throw new ConfigurationException(
                        "environment 'sandbox' cannot use the production host in " + Guarded[i]);
                }
            }
        }

        return config.Environment == environment && ReferenceEquals(result, config)
            ? config
            : result with { Environment = environment };
    }

    /// <summary>The environment of a resolved <paramref name="config"/> (production when, unresolved, it is unset).</summary>
    /// <param name="config">The configuration.</param>
    /// <returns>The environment.</returns>
    public static TradeSmartEnvironment Effective(ClientConfig config) =>
        config.Environment ?? TradeSmartEnvironment.Production;

    /// <summary>
    /// Logs what a client or stream built from the resolved <paramref name="config"/> says once: in the sandbox one
    /// INFO line; in production one WARNING per address on the sandbox host (a sandbox client's config reused for
    /// production keeps the sandbox addresses), in the order <c>base_url</c>, <c>ws_url</c>, <c>authorize_url</c>.
    /// </summary>
    /// <param name="config">The resolved configuration.</param>
    /// <param name="log">The loggers.</param>
    public static void Announce(ClientConfig config, SdkLog log)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(log);
        if (config.Environment == TradeSmartEnvironment.Sandbox)
        {
            log.Write(LogCategory.Root, LogLevel.Information, "sandbox environment: REST host " + RestHost(config.BaseUrl));
            return;
        }

        string[] addresses = [config.BaseUrl, config.WsUrl, config.AuthorizeUrl];
        for (int i = 0; i < addresses.Length; i++)
        {
            if (IsHost(addresses[i], SandboxHost))
            {
                log.Write(
                    LogCategory.Root,
                    LogLevel.Warning,
                    "environment 'production' uses the sandbox host in " + Guarded[i] + "; for the sandbox set environment"
                    + " sandbox; for production build the client from a default config, not from a sandbox client's config");
            }
        }
    }

    /// <summary>
    /// <c> (this client: &lt;environment&gt;, &lt;REST host&gt;)</c>, or for a stream
    /// <c> (this stream: &lt;environment&gt;, &lt;WebSocket host&gt;)</c>: added to an authentication refusal the server
    /// sent (contract §4.2).
    /// </summary>
    /// <param name="config">The resolved configuration of the client or stream.</param>
    /// <param name="stream">Whether it is a stream's.</param>
    /// <returns>The note, with its leading space.</returns>
    public static string AuthNote(ClientConfig config, bool stream)
    {
        ArgumentNullException.ThrowIfNull(config);
        return " (this " + (stream ? "stream" : "client") + ": " + Wire(Effective(config)) + ", "
            + DisplayHost(stream ? config.WsUrl : config.BaseUrl) + ")";
    }

    /// <summary>
    /// The host of <paramref name="url"/> as the authentication note names it: lower case, without scheme, user
    /// information, path, query or fragment; <c>:&lt;port&gt;</c> only when the URL names a port other than its scheme's
    /// default (443 for <c>https</c> and <c>wss</c>, 80 for <c>http</c> and <c>ws</c>); an IPv6 address in brackets.
    /// </summary>
    /// <param name="url">The address.</param>
    /// <returns>The host.</returns>
    public static string DisplayHost(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) || parsed.Host.Length == 0)
        {
            return RestHost(url);
        }

        string host = parsed.Host.ToLowerInvariant(); // an IPv6 address keeps its brackets
        int standard = parsed.Scheme.ToLowerInvariant() switch
        {
            "https" or "wss" => 443,
            "http" or "ws" => 80,
            _ => -1,
        };
        return parsed.Port >= 0 && parsed.Port != standard
            ? host + ":" + parsed.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : host;
    }

    /// <summary>Why the login command does not save over <paramref name="path"/>, a login of <paramref name="fileEnvironment"/>.</summary>
    /// <param name="path">The token file.</param>
    /// <param name="fileEnvironment">The environment the file holds.</param>
    /// <param name="pathArg">
    /// <paramref name="path"/> as one command-line argument, as the login command quotes it (with <c> (PowerShell)</c>
    /// after it when that quoting works only in PowerShell).
    /// </param>
    /// <param name="variableSet">Whether <c>TRADESMART_ENVIRONMENT</c> is set (not blank), with or without <c>--sandbox</c>.</param>
    /// <returns>The message.</returns>
    public static string SaveRefusal(string path, TradeSmartEnvironment fileEnvironment, string pathArg, bool variableSet) =>
        path + " holds a " + Wire(fileEnvironment) + " login; use another --token-file, or remove it with: "
        + LogoutCommand(fileEnvironment) + " --token-file " + pathArg + (variableSet ? UnsetVariableFirst : string.Empty);

    /// <summary>Why <c>logout</c> does not remove <paramref name="path"/>, a login of <paramref name="fileEnvironment"/>.</summary>
    /// <param name="path">The token file.</param>
    /// <param name="fileEnvironment">The environment the file holds.</param>
    /// <param name="pathArg">As for <see cref="SaveRefusal"/>.</param>
    /// <param name="variableSet">As for <see cref="SaveRefusal"/>.</param>
    /// <returns>The message.</returns>
    public static string LogoutRefusal(string path, TradeSmartEnvironment fileEnvironment, string pathArg, bool variableSet) =>
        path + " holds a " + Wire(fileEnvironment) + " login; not removed; remove it with: "
        + LogoutCommand(fileEnvironment) + " --token-file " + pathArg + (variableSet ? UnsetVariableFirst : string.Empty);

    /// <summary>
    /// The host of <paramref name="url"/> as written: the text between <c>://</c> and the next <c>/</c>, <c>\</c>,
    /// <c>?</c> or <c>#</c>, without user information, port and the brackets of an IPv6 address. Read from the text,
    /// not through <see cref="Uri"/>, which refuses some hosts, so the non-ASCII test still sees them. Not lower-cased.
    /// </summary>
    private static string? RawHost(string url)
    {
        int at = url.IndexOf("://", StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        string authority = url[(at + 3)..];
        int end = authority.IndexOfAny(['/', '\\', '?', '#']);
        if (end >= 0)
        {
            authority = authority[..end];
        }

        authority = authority[(authority.LastIndexOf('@') + 1)..];
        string host;
        int close = authority.IndexOf(']', StringComparison.Ordinal);
        if (authority.StartsWith('[') && close > 0)
        {
            host = authority[1..close];
        }
        else
        {
            int colon = authority.IndexOf(':', StringComparison.Ordinal);
            host = colon >= 0 ? authority[..colon] : authority;
        }

        return host.Length == 0 ? null : host;
    }

    private static bool HasNonAsciiHost(string url) => RawHost(url) is { } host && host.Any(c => c >= 0x80);

    /// <summary>
    /// Whether the authority of <paramref name="url"/> (the raw text between the first <c>//</c> and the next
    /// <c>/</c>, <c>?</c> or <c>#</c>; the whole value without <c>//</c>) holds a <c>%</c> or a <c>\</c>.
    /// </summary>
    private static bool HasEncodedHost(string url)
    {
        int start = url.IndexOf("//", StringComparison.Ordinal);
        string authority = start < 0 ? url : url[(start + 2)..];
        int end = authority.IndexOfAny(['/', '?', '#']);
        if (end >= 0)
        {
            authority = authority[..end];
        }

        return authority.Contains('%', StringComparison.Ordinal) || authority.Contains('\\', StringComparison.Ordinal);
    }

    private static string StripDot(string host)
    {
        string lower = host.ToLowerInvariant();
        return lower.EndsWith('.') ? lower[..^1] : lower;
    }

    /// <summary>Whether the host of <paramref name="url"/> is the production host (case and one trailing dot ignored).</summary>
    private static bool IsProductionHost(string url) => IsHost(url, ProductionHost);

    /// <summary>Whether the host of <paramref name="url"/> is <paramref name="expected"/> (case and one trailing dot ignored).</summary>
    private static bool IsHost(string url, string expected)
    {
        if (RawHost(url) is { } host && StripDot(host) == expected)
        {
            return true;
        }

        // Fail safe: what the framework's own parser connects to.
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed)
            && parsed.Host.Length > 0
            && StripDot(parsed.Host) == expected;
    }

    /// <summary>The lower-case host of the REST address, for the INFO line (no port, no user).</summary>
    private static string RestHost(string url) => RawHost(url)?.ToLowerInvariant() ?? string.Empty;
}
