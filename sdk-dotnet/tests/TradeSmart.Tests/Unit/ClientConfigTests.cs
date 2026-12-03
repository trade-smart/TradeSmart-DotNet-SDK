using Microsoft.Extensions.Logging.Abstractions;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Tests.Unit;

public sealed class ClientConfigTests
{
    private static string Fails(ClientConfig config) =>
        Assert.Throws<ConfigurationException>(() => config.Validate()).Message;

    private static string FailsFrom(string name, object? value) =>
        Assert.Throws<ConfigurationException>(() => ClientConfig.FromDictionary(new Dictionary<string, object?> { [name] = value })).Message;

    [Fact]
    public void DefaultHasTheContractDefaults()
    {
        ClientConfig d = ClientConfig.Default;
        Assert.Equal("https://v2api.tradesmartonline.in/NorenWClientAPIv2", d.BaseUrl);
        Assert.Equal("wss://v2api.tradesmartonline.in/NorenWSAPI/", d.WsUrl);
        Assert.Equal(5.0, d.ConnectTimeout);
        Assert.Equal(2, d.MaxRetries);
        Assert.Equal("wait", d.RateLimitMode);
        Assert.Equal(20, d.ReconnectMaxAttempts);
        Assert.Null(d.AlgoId);
        Assert.Null(d.InstrumentsDir);
        Assert.Null(d.LoggerFactory);
        Assert.Equal("tradesmart-dotnet/" + SdkVersion.Version, d.UserAgent);
        Assert.Same(d, d.Validate());
        Assert.Equal(d, new ClientConfig());
    }

    [Fact]
    public void MaxConnectionsZeroIsRefused() =>
        Assert.Equal("max_connections must be an integer >= 1", Fails(new ClientConfig { MaxConnections = 0 }));

    [Fact]
    public void MaxResponseBytesIs64MiBByDefaultAndAtLeastOne()
    {
        Assert.Equal(64 * 1024 * 1024, ClientConfig.Default.MaxResponseBytes);
        Assert.Equal("max_response_bytes must be an integer from 1 to 2147483590", Fails(new ClientConfig { MaxResponseBytes = 0 }));
        Assert.Equal("max_response_bytes must be an integer from 1 to 2147483590", Fails(new ClientConfig { MaxResponseBytes = int.MaxValue }));
        Assert.Equal(2_147_483_590, new ClientConfig { MaxResponseBytes = 2_147_483_590 }.Validate().MaxResponseBytes);
        Assert.Equal(1, new ClientConfig { MaxResponseBytes = 1 }.Validate().MaxResponseBytes);
        Assert.Equal(4096, ClientConfig.FromDictionary(new Dictionary<string, object?> { ["max_response_bytes"] = 4096 }).MaxResponseBytes);
        Assert.Equal("max_response_bytes must be an integer from 1 to 2147483590", FailsFrom("max_response_bytes", 2.0));
        Assert.Contains("MaxResponseBytes = 67108864", ClientConfig.Default.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void MoreThanTenOrdersPerSecondNeedAnAlgoId()
    {
        Assert.Equal(
            "order_rate_limit_per_second above 10 needs algo_id (TradeSmart requires an algo ID for more than 10 orders per second)",
            Fails(new ClientConfig { OrderRateLimitPerSecond = 11 }));
        Assert.Equal(11, new ClientConfig { OrderRateLimitPerSecond = 11, AlgoId = "153763" }.Validate().OrderRateLimitPerSecond);
    }

    [Fact]
    public void BaseUrlTrailingSlashIsStripped()
    {
        Assert.Equal("https://x", new ClientConfig { BaseUrl = "https://x/" }.BaseUrl);
        Assert.Equal("https://x", new ClientConfig { BaseUrl = "https://x///" }.BaseUrl);
        var config = new ClientConfig { BaseUrl = "https://x/" };
        Assert.Same(config, config.Validate());
        Assert.Equal(new ClientConfig { BaseUrl = "https://x" }, config);
    }

    [Fact]
    public void BaseUrlSchemeIsCheckedBeforeTheSlashIsStripped()
    {
        // Python checks the scheme on the raw value: "https:///" passes, then strips to "https:".
        var config = new ClientConfig { BaseUrl = "https:///" };
        Assert.Equal("https:", config.BaseUrl);
        Assert.Same(config, config.Validate());
        Assert.Equal("base_url must start with http:// or https://", Fails(new ClientConfig { BaseUrl = "https:" }));
    }

    [Fact]
    public void FromDictionaryTakesAFloatAsItsShortestText() =>
        Assert.Equal(0.1, ClientConfig.FromDictionary(new Dictionary<string, object?> { ["connect_timeout"] = 0.1f }).ConnectTimeout);

    [Fact]
    public void ToStringHidesTheAlgoId()
    {
        string text = new ClientConfig { AlgoId = "algo-7731" }.ToString();
        Assert.DoesNotContain("algo-7731", text, StringComparison.Ordinal);
        Assert.Contains("AlgoId = ***", text, StringComparison.Ordinal);
        Assert.Contains("BaseUrl = https://v2api.tradesmartonline.in/NorenWClientAPIv2", text, StringComparison.Ordinal);
        Assert.Contains("AlgoId = null", ClientConfig.Default.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TypedValuesAreValidated()
    {
        Assert.Equal("connect_timeout must be a finite positive number", Fails(new ClientConfig { ConnectTimeout = double.NaN }));
        Assert.Equal("keepalive_expiry must be a finite positive number", Fails(new ClientConfig { KeepaliveExpiry = double.PositiveInfinity }));
        Assert.Equal("order_rate_limit_max_wait must be a finite number >= 0", Fails(new ClientConfig { OrderRateLimitMaxWait = -0.5 }));
        Assert.Equal("base_url must be a string", Fails(new ClientConfig { BaseUrl = null! }));
        Assert.Equal("rate_limit_mode must be 'wait' or 'raise'", Fails(new ClientConfig { RateLimitMode = null! }));
        Assert.Equal("reconnect_max_attempts must be an integer >= 0 or null", Fails(new ClientConfig { ReconnectMaxAttempts = -1 }));
        Assert.Equal("algo_id must be a non-blank string or null", Fails(new ClientConfig { AlgoId = " " }));
        Assert.Equal("instruments_dir must be a non-empty path or null", Fails(new ClientConfig { InstrumentsDir = "\t" }));
        Assert.Equal(
            "user_agent must contain only printable ASCII characters (no control characters)",
            Fails(new ClientConfig { UserAgent = "app\u007f" }));
        Assert.Equal("script_master_refresh_time must be HH:MM (24-hour, IST)", Fails(new ClientConfig { ScriptMasterRefreshTime = "24:00" }));
        Assert.Null(new ClientConfig { ReconnectMaxAttempts = null }.Validate().ReconnectMaxAttempts);
    }

    [Fact]
    public void FromDictionaryAcceptsPlainDotnetNumbers()
    {
        var c = ClientConfig.FromDictionary(new Dictionary<string, object?>
        {
            ["connect_timeout"] = 2.5m,
            ["read_timeout"] = 7L,
            ["backoff_base"] = 0.25f,
            ["max_retries"] = 3L,
            ["max_connections"] = (short)4,
            ["max_keepalive_connections"] = (byte)2,
            ["reconnect_max_attempts"] = null,
            ["algo_id"] = "153763",
            ["order_rate_limit_per_second"] = 12,
            ["log_payloads"] = true,
            ["instruments_dir"] = "cache",
        });
        Assert.Equal(2.5, c.ConnectTimeout);
        Assert.Equal(7.0, c.ReadTimeout);
        Assert.Equal(0.25, c.BackoffBase);
        Assert.Equal(3, c.MaxRetries);
        Assert.Equal(4, c.MaxConnections);
        Assert.Equal(2, c.MaxKeepaliveConnections);
        Assert.Null(c.ReconnectMaxAttempts);
        Assert.Equal(12, c.OrderRateLimitPerSecond);
        Assert.True(c.LogPayloads);
        Assert.Equal("cache", c.InstrumentsDir);
    }

    [Fact]
    public void FromDictionaryRefusesWrongTypes()
    {
        Assert.Equal("max_retries must be an integer >= 0", FailsFrom("max_retries", 2m));
        Assert.Equal("max_retries must be an integer >= 0", FailsFrom("max_retries", 2.0));
        Assert.Equal("max_retries must be an integer >= 0", FailsFrom("max_retries", (long)int.MaxValue + 1));
        Assert.Equal("max_retries must be an integer >= 0", FailsFrom("max_retries", new JsonNumber("1e2")));
        Assert.Equal("max_retries must be an integer >= 0", FailsFrom("max_retries", new JsonNumber("99999999999")));
        Assert.Equal("connect_timeout must be a finite positive number", FailsFrom("connect_timeout", new JsonNumber("1e400")));
        Assert.Equal("connect_timeout must be a finite positive number", FailsFrom("connect_timeout", 'x'));
        Assert.Equal("log_payloads must be true or false", FailsFrom("log_payloads", null));
        Assert.Equal("user_agent must be a string", FailsFrom("user_agent", null));
        Assert.Equal("instruments_dir must be a non-empty path or null", FailsFrom("instruments_dir", 5));
        Assert.Equal("rate_limit_mode must be 'wait' or 'raise'", FailsFrom("rate_limit_mode", 1));
    }

    [Fact]
    public void FromDictionaryReportsErrorsInTheContractOrder()
    {
        // A wrong type on a later setting does not hide a range error on an earlier one (Python's order).
        string message = Assert.Throws<ConfigurationException>(() => ClientConfig.FromDictionary(new Dictionary<string, object?>
        {
            ["max_retries"] = "2",
            ["connect_timeout"] = 0,
        })).Message;
        Assert.Equal("connect_timeout must be a finite positive number", message);
    }

    [Fact]
    public void FromDictionaryRefusesAnUnknownName()
    {
        Assert.Equal("unknown setting logger_factory", FailsFrom("logger_factory", NullLoggerFactory.Instance));
        Assert.Equal("unknown setting BaseUrl", FailsFrom("BaseUrl", "https://x"));
    }

    [Fact]
    public void FromDictionaryWithNothingIsTheDefault() =>
        Assert.Equal(ClientConfig.Default, ClientConfig.FromDictionary(new Dictionary<string, object?>()));

    [Fact]
    public void FromDictionaryStripsTheBaseUrlSlash() =>
        Assert.Equal("https://x.example/api", ClientConfig.FromDictionary(new Dictionary<string, object?> { ["base_url"] = "https://x.example/api/" }).BaseUrl);

    [Fact]
    public void LoggerFactoryIsKept()
    {
        var factory = NullLoggerFactory.Instance;
        Assert.Same(factory, new ClientConfig { LoggerFactory = factory }.Validate().LoggerFactory);
    }
}
