using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>config_defaults.json</c> through <see cref="ClientConfig.FromDictionary"/>, so the untyped cases
/// (<c>2.0</c> or <c>true</c> for an integer setting, a string for a number) run as in Python and nothing is skipped.
/// Each case runs twice: with the SDK reader's values (<see cref="JsonNumber"/>) and with plain .NET values.
/// </summary>
public sealed class ConfigDefaultsVectorsTests
{
    private const string File = "config_defaults.json";

    /// <summary>The contract's setting names and the property that reads each one.</summary>
    private static readonly Dictionary<string, Func<ClientConfig, object?>> Fields = new(StringComparer.Ordinal)
    {
        ["base_url"] = c => c.BaseUrl,
        ["ws_url"] = c => c.WsUrl,
        ["authorize_url"] = c => c.AuthorizeUrl,
        ["script_master_base_url"] = c => c.ScriptMasterBaseUrl,
        ["connect_timeout"] = c => c.ConnectTimeout,
        ["read_timeout"] = c => c.ReadTimeout,
        ["max_retries"] = c => c.MaxRetries,
        ["backoff_base"] = c => c.BackoffBase,
        ["backoff_cap"] = c => c.BackoffCap,
        ["rate_limit_mode"] = c => c.RateLimitMode,
        ["order_rate_limit_max_wait"] = c => c.OrderRateLimitMaxWait,
        ["order_rate_limit_per_second"] = c => c.OrderRateLimitPerSecond,
        ["order_rate_limit_per_minute"] = c => c.OrderRateLimitPerMinute,
        ["algo_id"] = c => c.AlgoId,
        ["user_agent"] = c => c.UserAgent,
        ["log_payloads"] = c => c.LogPayloads,
        ["check_token_expiry"] = c => c.CheckTokenExpiry,
        ["heartbeat_interval"] = c => c.HeartbeatInterval,
        ["ws_auth_timeout"] = c => c.WsAuthTimeout,
        ["reconnect_max_attempts"] = c => c.ReconnectMaxAttempts,
        ["reconnect_backoff_base"] = c => c.ReconnectBackoffBase,
        ["reconnect_backoff_cap"] = c => c.ReconnectBackoffCap,
        ["keepalive_expiry"] = c => c.KeepaliveExpiry,
        ["max_connections"] = c => c.MaxConnections,
        ["max_keepalive_connections"] = c => c.MaxKeepaliveConnections,
        ["stream_backlog_limit"] = c => c.StreamBacklogLimit,
        ["script_master_refresh_time"] = c => c.ScriptMasterRefreshTime,
        ["script_master_recheck_minutes"] = c => c.ScriptMasterRecheckMinutes,
        ["instruments_dir"] = c => c.InstrumentsDir,
    };

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Fact]
    public void TheDefaultsCaseListsEverySettingTheTestReads()
    {
        VectorCase defaults = VectorFiles.Load(File).Cases.Single(c => c.Name == "defaults");
        Assert.Equal(
            Fields.Keys.Order(StringComparer.Ordinal),
            ((OrderedMap)defaults.Expected!).Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatchesWithReaderValues(string name) => Run(name, plain: false);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatchesWithPlainValues(string name) => Run(name, plain: true);

    private static void Run(string name, bool plain)
    {
        VectorFile file = VectorFiles.Load(File);
        VectorCase vector = file.Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;

        var overrides = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in (OrderedMap)input["overrides"]!)
        {
            overrides[key] = DotnetValue(value, plain);
        }

        if (expected.TryGetValue("error", out object? error))
        {
            Assert.Equal("ConfigurationError", error);
            ConfigurationException thrown = Assert.Throws<ConfigurationException>(() => ClientConfig.FromDictionary(overrides));
            Assert.Equal(typeof(ConfigurationException), thrown.GetType());
            Assert.Equal(DotnetWords((string)expected["message"]!), thrown.Message);
            return;
        }

        var config = ClientConfig.FromDictionary(overrides);
        if (input["fields"] is IReadOnlyList<object?> fields)
        {
            Assert.Equal(fields.Cast<string>().Order(StringComparer.Ordinal), expected.Keys.Order(StringComparer.Ordinal));
        }

        double tolerance = file.Tolerance?.Abs ?? 0;
        foreach (var (key, want) in expected)
        {
            Assert.True(Fields.TryGetValue(key, out var read), "no property for " + key);
            AssertSetting(key, read(config), want, tolerance);
        }
    }

    private static void AssertSetting(string key, object? actual, object? want, double tolerance)
    {
        if (want is JsonNumber number)
        {
            if (actual is double d)
            {
                Assert.InRange(d, Parse(number) - tolerance, Parse(number) + tolerance);
            }
            else
            {
                Assert.Equal(int.Parse(number.Text, CultureInfo.InvariantCulture), Assert.IsType<int>(actual));
            }
        }
        else if (key == "user_agent")
        {
            // README: compare as "<your-sdk-name>/<your-version>".
            Assert.Equal(((string)want!).Replace("tradesmart-python/<version>", "tradesmart-dotnet/" + SdkVersion.Version, StringComparison.Ordinal), actual);
        }
        else
        {
            Assert.Equal(want, actual);
        }
    }

    private static double Parse(JsonNumber number) => double.Parse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>
    /// A vector value as a caller would pass it. The strings <c>NaN</c>, <c>Infinity</c> and <c>-Infinity</c> are those
    /// doubles (README "File shape"). With <paramref name="plain"/>, an integral JSON number is an <c>int</c> and any
    /// other number (also <c>2.0</c>) a <c>double</c>; otherwise the reader's <see cref="JsonNumber"/> is kept.
    /// </summary>
    private static object? DotnetValue(object? value, bool plain) => value switch
    {
        "NaN" => double.NaN,
        "Infinity" => double.PositiveInfinity,
        "-Infinity" => double.NegativeInfinity,
        JsonNumber number when plain => number.Text.All(c => char.IsAsciiDigit(c) || c == '-')
            ? (object)int.Parse(number.Text, CultureInfo.InvariantCulture)
            : Parse(number),
        _ => value,
    };

    /// <summary>README: Python's <c>True</c> / <c>False</c> / <c>None</c> in a message are C#'s words.</summary>
    private static string DotnetWords(string message) =>
        message.Replace("True or False", "true or false", StringComparison.Ordinal)
            .Replace("or None", "or null", StringComparison.Ordinal);
}
