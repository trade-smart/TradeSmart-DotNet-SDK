using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary><c>Secret</c>, <c>AccessToken</c>, the authorize URL and the injectable environment (contract §6.1-6.3).</summary>
public sealed class AuthTests
{
    private static readonly DateTimeOffset Issued = new(2026, 11, 10, 9, 15, 30, new TimeSpan(5, 30, 0));

    // ---- Secret ----------------------------------------------------------------------------------------

    [Fact]
    public void SecretNeverShowsItsValue()
    {
        var secret = new Secret("synthetic-secret");

        Assert.Equal("***", secret.ToString());
        Assert.Equal("value ***", $"value {secret}");
        Assert.Equal("synthetic-secret", secret.Reveal());
    }

    [Fact]
    public void SecretsAreEqualByValue()
    {
        var secret = new Secret("synthetic-secret");

        Assert.True(secret.Equals(new Secret("synthetic-secret")));
        Assert.True(secret.Equals((object)new Secret("synthetic-secret")));
        Assert.False(secret.Equals(new Secret("synthetic-secreT")));
        Assert.False(secret.Equals(new Secret("synthetic")));
        Assert.False(secret.Equals(null));
        Assert.False(secret.Equals("synthetic-secret"));
        Assert.Equal(secret.GetHashCode(), new Secret("synthetic-secret").GetHashCode());
    }

    [Fact]
    public void SecretRefusesNull() => Assert.Throws<ArgumentNullException>(() => new Secret(null!));

    // ---- AccessToken -----------------------------------------------------------------------------------

    [Fact]
    public void AccessTokenExpiresAtTheNextSixAmIst()
    {
        var token = AccessToken.Of("synthetic-token", Issued);

        Assert.Equal("synthetic-token", token.Value.Reveal());
        Assert.Equal(Issued, token.IssuedAt);
        Assert.Equal(new DateTimeOffset(2026, 11, 11, 6, 0, 0, new TimeSpan(5, 30, 0)), token.ExpiresAt);
    }

    [Fact]
    public void AccessTokenIsExpiredFromItsExpiryInstantOn()
    {
        var token = AccessToken.Of("synthetic-token", Issued);
        var clock = new FakeClock(token.ExpiresAt.AddTicks(-1));

        Assert.False(token.IsExpired(clock));
        clock.Advance(TimeSpan.FromTicks(1));
        Assert.True(token.IsExpired(clock));
    }

    [Fact]
    public void AccessTokenToStringShowsTheExpiryNotTheToken()
    {
        string text = AccessToken.Of("synthetic-token", Issued).ToString();

        Assert.DoesNotContain("synthetic-token", text, StringComparison.Ordinal);
        Assert.Contains("2026-11-11T06:00:00+05:30", text, StringComparison.Ordinal);
        Assert.Contains("***", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AccessTokenRefusesNulls()
    {
        Assert.Throws<ArgumentNullException>(() => AccessToken.Of(null!, Issued));
        Assert.Throws<ArgumentNullException>(() => AccessToken.Of("synthetic-token", Issued).IsExpired(null!));
    }

    [Fact]
    public void AccessTokenRefusesALocalOrUnspecifiedDateTime()
    {
        // Without the DateTime overloads these would convert implicitly, an Unspecified value as machine-local time.
        ArgumentException local = Assert.Throws<ArgumentException>(() => AccessToken.Of("t", DateTime.Now));
        ArgumentException naive =
            Assert.Throws<ArgumentException>(() => AccessToken.Of("t", new DateTime(2026, 11, 30, 1, 0, 0)));

        Assert.Equal("issuedAt", local.ParamName);
        Assert.Equal("issuedAt", naive.ParamName);
        Assert.Contains("timezone-aware", naive.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AccessTokenAcceptsAUtcDateTime()
    {
        DateTime now = DateTime.UtcNow;

        var token = AccessToken.Of("t", now);

        Assert.Equal(new DateTimeOffset(now), token.IssuedAt);
        Assert.Equal(AccessToken.Of("t", new DateTimeOffset(now)).ExpiresAt, token.ExpiresAt);
    }

    [Fact]
    public void AccessTokenWithExplicitDateTimesTakesUtcOnly()
    {
        var issued = new DateTime(2026, 11, 10, 3, 45, 30, DateTimeKind.Utc);
        var expires = new DateTime(2026, 11, 11, 0, 30, 0, DateTimeKind.Utc);

        var token = AccessToken.Of("t", issued, expires);

        Assert.Equal(new DateTimeOffset(issued), token.IssuedAt);
        Assert.Equal(new DateTimeOffset(expires), token.ExpiresAt);
        Assert.Equal(
            "issuedAt",
            Assert.Throws<ArgumentException>(() => AccessToken.Of("t", DateTime.SpecifyKind(issued, DateTimeKind.Unspecified), expires)).ParamName);
        Assert.Equal(
            "expiresAt",
            Assert.Throws<ArgumentException>(() => AccessToken.Of("t", issued, DateTime.SpecifyKind(expires, DateTimeKind.Local))).ParamName);
    }

    // ---- authorize URL ---------------------------------------------------------------------------------

    [Fact]
    public void AuthorizeUrlPercentEncodesTheAppKey()
    {
        Assert.Equal(
            "https://v2api.tradesmartonline.in/OAuthlogin/authorize/oauth?client_id=APPKEY-SYNTH-001",
            AuthorizeUrl.Build(ClientConfig.Default, "APPKEY-SYNTH-001"));
        Assert.Equal(
            "https://v2api.tradesmartonline.in/OAuthlogin/authorize/oauth?client_id=a%2Fb%3Fc%26d%3De%20f%2Bg%25h%C3%A9-._~",
            AuthorizeUrl.Build(ClientConfig.Default, "a/b?c&d=e f+g%hé-._~"));
    }

    [Fact]
    public void AuthorizeUrlUsesTheConfiguredAddress()
    {
        var config = new ClientConfig { AuthorizeUrl = "http://127.0.0.1:9/authorize" };

        Assert.Equal("http://127.0.0.1:9/authorize?client_id=K", AuthorizeUrl.Build(config, "K"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void AuthorizeUrlRefusesAnEmptyAppKey(string? appKey)
    {
        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => AuthorizeUrl.Build(ClientConfig.Default, appKey!));

        Assert.Contains("app_key", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AuthorizeUrlRefusesALoneSurrogate() =>
        Assert.Throws<ConfigurationException>(() => AuthorizeUrl.Build(ClientConfig.Default, "key\ud800"));

    // ---- checksum edge cases beyond the vectors --------------------------------------------------------

    [Fact]
    public void ChecksumRefusesNullAndLoneSurrogates()
    {
        Assert.Throws<ConfigurationException>(() => Checksum.Compute(null!, "s", "c"));
        Assert.Throws<ConfigurationException>(() => Checksum.Compute("a", "s\ud800", "c"));
    }

    // ---- the injectable environment --------------------------------------------------------------------

    [Fact]
    public void ProcessEnvironmentReadsThisProcess()
    {
        var env = new ProcessEnvironment();

        Assert.Equal(Environment.GetEnvironmentVariable("PATH"), env.Get("PATH"));
        Assert.Equal(OperatingSystem.IsWindows() ? Platform.Windows : Platform.Posix, env.Platform);
        Assert.Equal(Environment.CurrentDirectory, env.CurrentDirectory);
        Assert.False(string.IsNullOrEmpty(env.HomeFolder));
    }

    [Fact]
    public void HomeFolderIsEmptyWhenItsVariablesAreUnset()
    {
        Assert.Equal(string.Empty, ProcessEnvironment.HomeFrom(_ => null, Platform.Posix));
        Assert.Equal(string.Empty, ProcessEnvironment.HomeFrom(_ => " ", Platform.Windows));
        Assert.Equal("/h", ProcessEnvironment.HomeFrom(n => n == "HOME" ? " /h\n" : null, Platform.Posix));
    }

    [Fact]
    public void TestEnvironmentForWindowsIgnoresTheLetterCaseOfNames()
    {
        using var windows = TestEnvironment.Create(null, Platform.Windows);
        using var posix = TestEnvironment.Create(null, Platform.Posix);

        Assert.Equal(windows.Get("APPDATA"), windows.Get("appdata"));
        Assert.Null(posix.Get("appdata"));
        Assert.Equal(windows.Get("USERPROFILE"), windows.HomeFolder);
        Assert.Equal(posix.Get("HOME"), posix.HomeFolder);
    }
}
