using System.Globalization;
using System.Numerics;
using System.Text;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk;

/// <summary>
/// Immutable settings shared by every client and stream. Durations are seconds (<see cref="double"/>), counts are
/// <see cref="int"/>. Build one with an object initializer (<c>new ClientConfig { ReadTimeout = 5 }</c>) or from
/// the contract's snake_case names with <see cref="FromDictionary"/>. The client calls <see cref="Validate"/>; an
/// invalid value is a <see cref="ConfigurationException"/> whose message names the setting and never echoes the value.
/// </summary>
public sealed record ClientConfig
{
    /// <summary>What <see cref="ToString"/> shows for a set algo ID.</summary>
    private const string AlgoIdMask = "***";

    /// <summary>
    /// The sandbox REST base URL, used when <see cref="Environment"/> is <see cref="TradeSmartEnvironment.Sandbox"/>. Use the
    /// setting, never this address set by hand: set by hand, the client stays production.
    /// </summary>
    public const string SandboxBaseUrl = "https://kambala-uat.tradesmartonline.in/NorenWClientAPIV2";

    /// <summary>The sandbox WebSocket URL (see <see cref="SandboxBaseUrl"/>).</summary>
    public const string SandboxWsUrl = "wss://kambala-uat.tradesmartonline.in/NorenWSAPIExtra/";

    /// <summary>The sandbox OAuth authorize URL (see <see cref="SandboxBaseUrl"/>).</summary>
    public const string SandboxAuthorizeUrl = "https://kambala-uat.tradesmartonline.in/OAuthlogin/authorize/oauth";

    /// <summary>The sandbox's script-master base URL: the sandbox uses production's script master.</summary>
    public const string SandboxScriptMasterBaseUrl = "https://v2api.tradesmartonline.in";

    /// <summary>The default configuration (valid as it is).</summary>
    public static ClientConfig Default { get; } = new();

    private readonly string _baseUrl = "https://v2api.tradesmartonline.in/NorenWClientAPIv2";

    /// <summary>Whether the base URL as given (before its trailing <c>/</c> were removed) starts with an HTTP scheme.</summary>
    private readonly bool _baseUrlHasHttpScheme = true;

    /// <summary>The REST base URL (<c>http://</c> or <c>https://</c>); trailing <c>/</c> are removed when it is set.</summary>
    public string BaseUrl
    {
        get => _baseUrl;
        init
        {
            // The scheme is checked on the value as given (as the reference SDK does), so keep that answer.
            _baseUrlHasHttpScheme = value is not null && HasHttpScheme(value);
            _baseUrl = value?.TrimEnd('/')!;
        }
    }

    /// <summary>The WebSocket URL (<c>ws://</c> or <c>wss://</c>).</summary>
    public string WsUrl { get; init; } = "wss://v2api.tradesmartonline.in/NorenWSAPI/";

    /// <summary>The OAuth authorize URL of the login page (<c>http://</c> or <c>https://</c>).</summary>
    public string AuthorizeUrl { get; init; } = "https://v2api.tradesmartonline.in/OAuthlogin/authorize/oauth";

    /// <summary>The base URL of the script-master downloads (<c>http://</c> or <c>https://</c>).</summary>
    public string ScriptMasterBaseUrl { get; init; } = "https://v2api.tradesmartonline.in";

    /// <summary>The connect timeout in seconds (finite, &gt; 0).</summary>
    public double ConnectTimeout { get; init; } = 5.0;

    /// <summary>The read timeout in seconds (finite, &gt; 0).</summary>
    public double ReadTimeout { get; init; } = 10.0;

    /// <summary>How many times a read is retried (&gt;= 0). State-changing calls are never retried.</summary>
    public int MaxRetries { get; init; } = 2;

    /// <summary>The first retry back-off in seconds (finite, &gt; 0).</summary>
    public double BackoffBase { get; init; } = 0.5;

    /// <summary>The longest retry back-off in seconds (finite, &gt; 0).</summary>
    public double BackoffCap { get; init; } = 8.0;

    /// <summary>What the client-side rate limit does when full: <c>"wait"</c> or <c>"raise"</c>.</summary>
    public string RateLimitMode { get; init; } = "wait";

    /// <summary>The longest an order waits for the client-side rate limit in <c>wait</c> mode, seconds (finite, &gt;= 0).</summary>
    public double OrderRateLimitMaxWait { get; init; } = 1.0;

    /// <summary>Order calls (place, modify, cancel, exit) per second, 1 to 30; above 10 only with <see cref="AlgoId"/> set.</summary>
    public int OrderRateLimitPerSecond { get; init; } = 10;

    /// <summary>Order calls (place, modify, cancel, exit) per rolling 60 seconds, 1 to 600 (default 600, the vendor limit since 2026-12-05), at least <see cref="OrderRateLimitPerSecond"/>.</summary>
    public int OrderRateLimitPerMinute { get; init; } = 600;

    /// <summary>
    /// The exchange-approved algo ID (non-blank), sent as <c>algo_id</c> on every PlaceOrder and ModifyOrder unless the
    /// call passes its own; <see langword="null"/> for none. <see cref="ToString"/> never shows it.
    /// </summary>
    public string? AlgoId { get; init; }

    /// <summary>The <c>User-Agent</c> text (printable ASCII only).</summary>
    public string UserAgent { get; init; } = "tradesmart-dotnet/" + SdkVersion.Version;

    /// <summary>Whether each request payload is logged (redacted) at debug level; response bodies are never logged.</summary>
    public bool LogPayloads { get; init; }

    /// <summary>Whether an expired access token is refused before anything is sent.</summary>
    public bool CheckTokenExpiry { get; init; } = true;

    /// <summary>The stream heartbeat interval in seconds (finite, &gt; 0).</summary>
    public double HeartbeatInterval { get; init; } = 30.0;

    /// <summary>How long the stream waits for its connect acknowledgement, seconds (finite, &gt; 0).</summary>
    public double WsAuthTimeout { get; init; } = 10.0;

    /// <summary>The stream's reconnect budget (&gt;= 0), or <see langword="null"/> for unlimited.</summary>
    public int? ReconnectMaxAttempts { get; init; } = 20;

    /// <summary>The first reconnect back-off in seconds (finite, &gt; 0).</summary>
    public double ReconnectBackoffBase { get; init; } = 1.0;

    /// <summary>The longest reconnect back-off in seconds (finite, &gt; 0).</summary>
    public double ReconnectBackoffCap { get; init; } = 60.0;

    /// <summary>How long an idle connection is kept, seconds (finite, &gt; 0).</summary>
    public double KeepaliveExpiry { get; init; } = 50.0;

    /// <summary>The most connections open at once (&gt;= 1).</summary>
    public int MaxConnections { get; init; } = 10;

    /// <summary>The most idle connections kept (&gt;= 1, at most <see cref="MaxConnections"/>).</summary>
    public int MaxKeepaliveConnections { get; init; } = 5;

    /// <summary>
    /// The longest response body read, in bytes (1 to 2,147,483,590, the largest array size less one; default 64 MiB):
    /// REST replies and script-master downloads. A longer body is abandoned while it is read (an announced longer
    /// <c>Content-Length</c> before any of it) and its connection closed: a read throws <see cref="NetworkException"/>
    /// and is not retried, a state-changing call throws <see cref="OrderStatusUnknownException"/>. Not a contract
    /// setting (Python has no limit); its <see cref="FromDictionary"/> name is <c>max_response_bytes</c>.
    /// </summary>
    public int MaxResponseBytes { get; init; } = 64 * 1024 * 1024;

    /// <summary>The most stream messages queued per consumer before the backlog merge rule applies (&gt;= 1).</summary>
    public int StreamBacklogLimit { get; init; } = 1000;

    /// <summary>The daily script-master refresh time, <c>HH:MM</c> (24-hour, IST).</summary>
    public string ScriptMasterRefreshTime { get; init; } = "07:00";

    /// <summary>How often an unchanged cached script master is re-checked, in minutes (&gt;= 1).</summary>
    public int ScriptMasterRecheckMinutes { get; init; } = 15;

    /// <summary>
    /// The script-master folder (a non-empty path; a leading <c>~</c> is expanded where it is used), or
    /// <see langword="null"/> for the user cache folder.
    /// </summary>
    public string? InstrumentsDir { get; init; }

    /// <summary>
    /// The environment (contract §6.8): <see langword="null"/> (not set) is production, or, for <c>FromEnv</c> only,
    /// whatever <c>TRADESMART_ENVIRONMENT</c> names. <see cref="TradeSmartEnvironment.Sandbox"/> replaces every address
    /// left at its production default with the sandbox's when the client or stream is built, and refuses the production
    /// host in <see cref="BaseUrl"/>, <see cref="WsUrl"/> and <see cref="AuthorizeUrl"/>. A client or stream keeps a
    /// resolved copy (<c>Config</c>) whose environment is set; <see cref="Default"/> itself leaves it unset.
    /// </summary>
    public TradeSmartEnvironment? Environment { get; init; }

    /// <summary>
    /// The application's logger factory; <see langword="null"/> logs nothing. The SDK never configures logging. Not a
    /// contract setting, so not part of <see cref="FromDictionary"/>.
    /// </summary>
    public ILoggerFactory? LoggerFactory { get; init; }

    /// <summary>Checks every setting against the contract.</summary>
    /// <returns>This configuration.</returns>
    /// <exception cref="ConfigurationException">A setting is invalid; the message names it and never echoes the value.</exception>
    public ClientConfig Validate() => ValidateCore(null);

    /// <summary>
    /// Builds a validated configuration from the contract's setting names (snake_case, for example
    /// <c>read_timeout</c>) and untyped values, checked as the reference SDK does: a number setting takes an integer
    /// or floating-point value (never a <see cref="bool"/>, a <see cref="string"/> or <see langword="null"/>; a
    /// <see cref="float"/> is taken as its shortest text, so <c>0.1f</c> is <c>0.1</c>); an integer setting takes only an
    /// integer type (so <c>2.0</c> and <see langword="true"/> are refused); a text setting takes a <see cref="string"/>;
    /// the two flags take a <see cref="bool"/>. A setting not in <paramref name="values"/> keeps its default.
    /// Differences from the reference SDK: a <see cref="decimal"/> is accepted for a number setting, an integer setting
    /// is limited to the <see cref="int"/> range, and <c>HH:MM</c> takes ASCII digits only.
    /// </summary>
    /// <param name="values">The settings to change, by their contract names.</param>
    /// <returns>The validated configuration.</returns>
    /// <exception cref="ConfigurationException">An unknown name or an invalid value.</exception>
    public static ClientConfig FromDictionary(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        ClientConfig config = new();
        var badTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            config = config.With(name, value, badTypes);
        }

        return config.ValidateCore(badTypes);
    }

    /// <summary>Every setting, with the algo ID shown as <c>***</c> when set.</summary>
    /// <returns>The settings as text.</returns>
    public override string ToString()
    {
        var text = new StringBuilder("ClientConfig { ");
        Append(text, nameof(BaseUrl), BaseUrl);
        Append(text, nameof(WsUrl), WsUrl);
        Append(text, nameof(AuthorizeUrl), AuthorizeUrl);
        Append(text, nameof(ScriptMasterBaseUrl), ScriptMasterBaseUrl);
        Append(text, nameof(ConnectTimeout), ConnectTimeout);
        Append(text, nameof(ReadTimeout), ReadTimeout);
        Append(text, nameof(MaxRetries), MaxRetries);
        Append(text, nameof(BackoffBase), BackoffBase);
        Append(text, nameof(BackoffCap), BackoffCap);
        Append(text, nameof(RateLimitMode), RateLimitMode);
        Append(text, nameof(OrderRateLimitMaxWait), OrderRateLimitMaxWait);
        Append(text, nameof(OrderRateLimitPerSecond), OrderRateLimitPerSecond);
        Append(text, nameof(OrderRateLimitPerMinute), OrderRateLimitPerMinute);
        Append(text, nameof(AlgoId), AlgoId is null ? null : AlgoIdMask);
        Append(text, nameof(UserAgent), UserAgent);
        Append(text, nameof(LogPayloads), LogPayloads);
        Append(text, nameof(CheckTokenExpiry), CheckTokenExpiry);
        Append(text, nameof(HeartbeatInterval), HeartbeatInterval);
        Append(text, nameof(WsAuthTimeout), WsAuthTimeout);
        Append(text, nameof(ReconnectMaxAttempts), ReconnectMaxAttempts);
        Append(text, nameof(ReconnectBackoffBase), ReconnectBackoffBase);
        Append(text, nameof(ReconnectBackoffCap), ReconnectBackoffCap);
        Append(text, nameof(KeepaliveExpiry), KeepaliveExpiry);
        Append(text, nameof(MaxConnections), MaxConnections);
        Append(text, nameof(MaxKeepaliveConnections), MaxKeepaliveConnections);
        Append(text, nameof(StreamBacklogLimit), StreamBacklogLimit);
        Append(text, nameof(MaxResponseBytes), MaxResponseBytes);
        Append(text, nameof(ScriptMasterRefreshTime), ScriptMasterRefreshTime);
        Append(text, nameof(ScriptMasterRecheckMinutes), ScriptMasterRecheckMinutes);
        Append(text, nameof(InstrumentsDir), InstrumentsDir);
        Append(text, nameof(Environment), Environment is null ? null : Environments.Wire(Environment.Value));
        text.Append(nameof(LoggerFactory)).Append(" = ").Append(LoggerFactory is null ? "null" : LoggerFactory.GetType().Name);
        return text.Append(" }").ToString();
    }

    private static void Append(StringBuilder text, string name, object? value) =>
        text.Append(name).Append(" = ").Append(value switch
        {
            null => "null",
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        }).Append(", ");

    /// <summary>
    /// The checks of contract §12 in the reference SDK's order. A setting in <paramref name="badTypes"/> came from
    /// <see cref="FromDictionary"/> with a value of the wrong type and fails at its own check.
    /// </summary>
    private ClientConfig ValidateCore(HashSet<string>? badTypes)
    {
        bool Bad(string name) => badTypes?.Contains(name) == true;

        foreach (var (name, value) in new[]
        {
            ("base_url", BaseUrl), ("ws_url", WsUrl), ("authorize_url", AuthorizeUrl),
            ("script_master_base_url", ScriptMasterBaseUrl), ("user_agent", UserAgent),
            ("script_master_refresh_time", ScriptMasterRefreshTime),
        })
        {
            if (Bad(name) || value is null)
            {
                throw Fail(name + " must be a string");
            }
        }

        foreach (string name in (string[])["log_payloads", "check_token_expiry"])
        {
            if (Bad(name))
            {
                throw Fail(name + " must be true or false");
            }
        }

        foreach (var (name, ok) in new[]
        {
            ("base_url", _baseUrlHasHttpScheme), ("authorize_url", HasHttpScheme(AuthorizeUrl)),
            ("script_master_base_url", HasHttpScheme(ScriptMasterBaseUrl)),
        })
        {
            if (!ok)
            {
                throw Fail(name + " must start with http:// or https://");
            }
        }

        if (!WsUrl.StartsWith("ws://", StringComparison.Ordinal) && !WsUrl.StartsWith("wss://", StringComparison.Ordinal))
        {
            throw Fail("ws_url must start with ws:// or wss://");
        }

        foreach (var (name, value) in new[]
        {
            ("connect_timeout", ConnectTimeout), ("read_timeout", ReadTimeout), ("backoff_base", BackoffBase),
            ("backoff_cap", BackoffCap), ("heartbeat_interval", HeartbeatInterval), ("ws_auth_timeout", WsAuthTimeout),
            ("reconnect_backoff_base", ReconnectBackoffBase), ("reconnect_backoff_cap", ReconnectBackoffCap),
            ("keepalive_expiry", KeepaliveExpiry),
        })
        {
            if (Bad(name) || !double.IsFinite(value) || value <= 0)
            {
                throw Fail(name + " must be a finite positive number");
            }
        }

        foreach (var (name, value, minimum) in new[]
        {
            ("max_connections", MaxConnections, 1), ("max_keepalive_connections", MaxKeepaliveConnections, 1),
            ("stream_backlog_limit", StreamBacklogLimit, 1), ("script_master_recheck_minutes", ScriptMasterRecheckMinutes, 1),
            ("max_retries", MaxRetries, 0),
        })
        {
            if (Bad(name) || value < minimum)
            {
                throw Fail(name + " must be an integer >= " + minimum.ToString(CultureInfo.InvariantCulture));
            }
        }

        // One byte more than the limit must fit an array (the reader holds the limit plus one byte at most).
        if (Bad("max_response_bytes") || MaxResponseBytes < 1 || MaxResponseBytes > Array.MaxLength - 1)
        {
            throw Fail("max_response_bytes must be an integer from 1 to "
                + (Array.MaxLength - 1).ToString(CultureInfo.InvariantCulture));
        }

        if (Bad("reconnect_max_attempts") || ReconnectMaxAttempts < 0)
        {
            throw Fail("reconnect_max_attempts must be an integer >= 0 or null");
        }

        if (MaxKeepaliveConnections > MaxConnections)
        {
            throw Fail("max_keepalive_connections must be <= max_connections");
        }

        if (!UserAgent.All(c => c is >= ' ' and <= '~'))
        {
            // Never echo the value: it may be an attempted header injection.
            throw Fail("user_agent must contain only printable ASCII characters (no control characters)");
        }

        if (!IsHourMinute(ScriptMasterRefreshTime))
        {
            throw Fail("script_master_refresh_time must be HH:MM (24-hour, IST)");
        }

        if (Bad("order_rate_limit_max_wait") || !double.IsFinite(OrderRateLimitMaxWait) || OrderRateLimitMaxWait < 0)
        {
            throw Fail("order_rate_limit_max_wait must be a finite number >= 0");
        }

        if (Bad("order_rate_limit_per_second") || OrderRateLimitPerSecond is < 1 or > 30)
        {
            throw Fail("order_rate_limit_per_second must be an integer from 1 to 30");
        }

        if (Bad("order_rate_limit_per_minute") || OrderRateLimitPerMinute is < 1 or > 600)
        {
            throw Fail("order_rate_limit_per_minute must be an integer from 1 to 600");
        }

        if (OrderRateLimitPerMinute < OrderRateLimitPerSecond)
        {
            throw Fail("order_rate_limit_per_minute must be at least order_rate_limit_per_second");
        }

        if (Bad("algo_id") || (AlgoId is not null && Whitespace.IsBlank(AlgoId)))
        {
            throw Fail("algo_id must be a non-blank string or null");
        }

        if (OrderRateLimitPerSecond > 10 && AlgoId is null)
        {
            throw Fail("order_rate_limit_per_second above 10 needs algo_id (TradeSmart requires an algo ID for more than 10 orders per second)");
        }

        if (Bad("rate_limit_mode") || RateLimitMode is not ("wait" or "raise"))
        {
            throw Fail("rate_limit_mode must be 'wait' or 'raise'");
        }

        if (Bad("instruments_dir") || (InstrumentsDir is not null && Whitespace.IsBlank(InstrumentsDir)))
        {
            throw Fail("instruments_dir must be a non-empty path or null");
        }

        if (Bad("environment") || (Environment is { } environment && !Enum.IsDefined(environment)))
        {
            throw Fail("environment must be 'production' or 'sandbox'");
        }

        return this;
    }

    private static ConfigurationException Fail(string message) => new(message);

    private static bool HasHttpScheme(string url) =>
        url.StartsWith("http://", StringComparison.Ordinal) || url.StartsWith("https://", StringComparison.Ordinal);

    private static bool IsHourMinute(string text) =>
        text.Length == 5
        && text[2] == ':'
        && ((text[0] is '0' or '1' && char.IsAsciiDigit(text[1])) || (text[0] == '2' && text[1] is >= '0' and <= '3'))
        && text[3] is >= '0' and <= '5'
        && char.IsAsciiDigit(text[4]);

    /// <summary>A copy with setting <paramref name="name"/> set from an untyped value, or noted in <paramref name="badTypes"/>.</summary>
    private ClientConfig With(string name, object? value, HashSet<string> badTypes)
    {
        ClientConfig? next = name switch
        {
            "base_url" => value is string s ? this with { BaseUrl = s } : null,
            "ws_url" => value is string s ? this with { WsUrl = s } : null,
            "authorize_url" => value is string s ? this with { AuthorizeUrl = s } : null,
            "script_master_base_url" => value is string s ? this with { ScriptMasterBaseUrl = s } : null,
            "user_agent" => value is string s ? this with { UserAgent = s } : null,
            "script_master_refresh_time" => value is string s ? this with { ScriptMasterRefreshTime = s } : null,
            "rate_limit_mode" => value is string s ? this with { RateLimitMode = s } : null,
            "algo_id" => value is null or string ? this with { AlgoId = (string?)value } : null,
            "instruments_dir" => value is null or string ? this with { InstrumentsDir = (string?)value } : null,
            "environment" => value switch
            {
                null => this with { Environment = null },
                TradeSmartEnvironment typed => this with { Environment = typed },
                "production" => this with { Environment = TradeSmartEnvironment.Production },
                "sandbox" => this with { Environment = TradeSmartEnvironment.Sandbox },
                _ => null,
            },
            "log_payloads" => value is bool b ? this with { LogPayloads = b } : null,
            "check_token_expiry" => value is bool b ? this with { CheckTokenExpiry = b } : null,
            "connect_timeout" => Number(value) is double d ? this with { ConnectTimeout = d } : null,
            "read_timeout" => Number(value) is double d ? this with { ReadTimeout = d } : null,
            "backoff_base" => Number(value) is double d ? this with { BackoffBase = d } : null,
            "backoff_cap" => Number(value) is double d ? this with { BackoffCap = d } : null,
            "order_rate_limit_max_wait" => Number(value) is double d ? this with { OrderRateLimitMaxWait = d } : null,
            "heartbeat_interval" => Number(value) is double d ? this with { HeartbeatInterval = d } : null,
            "ws_auth_timeout" => Number(value) is double d ? this with { WsAuthTimeout = d } : null,
            "reconnect_backoff_base" => Number(value) is double d ? this with { ReconnectBackoffBase = d } : null,
            "reconnect_backoff_cap" => Number(value) is double d ? this with { ReconnectBackoffCap = d } : null,
            "keepalive_expiry" => Number(value) is double d ? this with { KeepaliveExpiry = d } : null,
            "max_retries" => Integer(value) is int i ? this with { MaxRetries = i } : null,
            "order_rate_limit_per_second" => Integer(value) is int i ? this with { OrderRateLimitPerSecond = i } : null,
            "order_rate_limit_per_minute" => Integer(value) is int i ? this with { OrderRateLimitPerMinute = i } : null,
            "max_connections" => Integer(value) is int i ? this with { MaxConnections = i } : null,
            "max_keepalive_connections" => Integer(value) is int i ? this with { MaxKeepaliveConnections = i } : null,
            "stream_backlog_limit" => Integer(value) is int i ? this with { StreamBacklogLimit = i } : null,
            "max_response_bytes" => Integer(value) is int i ? this with { MaxResponseBytes = i } : null,
            "script_master_recheck_minutes" => Integer(value) is int i ? this with { ScriptMasterRecheckMinutes = i } : null,
            "reconnect_max_attempts" => value is null
                ? this with { ReconnectMaxAttempts = null }
                : Integer(value) is int i ? this with { ReconnectMaxAttempts = i } : null,
            _ => throw new ConfigurationException("unknown setting " + name),
        };

        if (next is null)
        {
            badTypes.Add(name);
            return this;
        }

        return next;
    }

    /// <summary>
    /// Python's <c>int</c> or <c>float</c> as a <see cref="double"/>: a JSON number or a .NET integer or floating-point
    /// value; <see langword="null"/> for anything else (a <see cref="bool"/>, a <see cref="string"/>, <see langword="null"/>).
    /// </summary>
    private static double? Number(object? value) => value switch
    {
        JsonNumber n => double.Parse(n.Text, NumberStyles.Float, CultureInfo.InvariantCulture),
        double d => d,
        float f => double.Parse(f.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture),
        decimal m => (double)m,
        _ => IntegerValue(value) is BigInteger big ? (double)big : null,
    };

    /// <summary>Python's <c>int</c> that fits an <see cref="int"/>; <see langword="null"/> for anything else.</summary>
    private static int? Integer(object? value) =>
        IntegerValue(value) is BigInteger big && big >= int.MinValue && big <= int.MaxValue ? (int)big : null;

    /// <summary>
    /// The value of an integer-typed input (a JSON number without fraction or exponent, or a .NET integer type);
    /// <see langword="null"/> for anything else, so <c>2.0</c>, a <see cref="decimal"/> and a <see cref="bool"/> are
    /// not integers.
    /// </summary>
    private static BigInteger? IntegerValue(object? value) => value switch
    {
        JsonNumber n when IsIntegerText(n.Text) => BigInteger.Parse(n.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
        int i => i,
        long l => l,
        short s => s,
        sbyte sb => sb,
        byte b => b,
        ushort us => us,
        uint ui => ui,
        ulong ul => ul,
        BigInteger big => big,
        _ => null,
    };

    private static bool IsIntegerText(string text)
    {
        int start = text.StartsWith('-') ? 1 : 0;
        return text.Length > start && text.AsSpan(start).IndexOfAnyExceptInRange('0', '9') < 0;
    }
}
