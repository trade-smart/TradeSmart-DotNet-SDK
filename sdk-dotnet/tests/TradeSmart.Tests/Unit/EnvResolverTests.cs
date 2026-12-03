using System.Runtime.Versioning;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>Every row of the <c>FromEnv</c> precedence (contract §6.4).</summary>
public sealed class EnvResolverTests : IDisposable
{
    private const string IssuedAt = "2026-11-10T09:15:30+05:30";
    private const string ExpiresAt = "2026-11-11T06:00:00+05:30";

    /// <summary>Before the saved login's expiry.</summary>
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    /// <summary>At the saved login's expiry (06:00 IST = 00:30Z).</summary>
    private static readonly DateTimeOffset AtExpiry = new(2026, 11, 11, 0, 30, 0, TimeSpan.Zero);

    private readonly List<TestEnvironment> _environments = [];

    public void Dispose()
    {
        foreach (TestEnvironment environment in _environments)
        {
            environment.Dispose();
        }
    }

    private TestEnvironment Env(params (string Name, string? Value)[] variables)
    {
        var environment =
            TestEnvironment.Create(variables.ToDictionary(v => v.Name, v => v.Value), Platform.Posix);
        _environments.Add(environment);
        return environment;
    }

    private static string SaveLogin(TestEnvironment env, string clientId = TokenFiles.ClientId)
    {
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFiles.WriteLogin(path, IssuedAt, ExpiresAt, clientId);
        return path;
    }

    // ---- client id and token from the environment ---------------------------------------------------

    [Fact]
    public void ClientIdAndTokenFromTheEnvironmentDoNotReadTheTokenFile()
    {
        TestEnvironment env = Env(("TRADESMART_CLIENT_ID", "ENV01"), ("TRADESMART_ACCESS_TOKEN", "env-token"));
        TokenFiles.WriteText(env.Get("TRADESMART_TOKEN_FILE")!, "{not json");

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(Now));

        Assert.Equal("ENV01", resolved.ClientId);
        Assert.Equal("env-token", resolved.EnvToken?.Reveal());
        Assert.Null(resolved.SavedToken);
        Assert.True(resolved.HasToken);
        Assert.Null(resolved.MissingTokenReason);
        Assert.Equal(env.Get("TRADESMART_TOKEN_FILE"), resolved.TokenFile);
    }

    [Fact]
    public void EnvironmentTokenWinsOverASavedLogin()
    {
        TestEnvironment env = Env(("TRADESMART_CLIENT_ID", TokenFiles.ClientId), ("TRADESMART_ACCESS_TOKEN", "env-token"));
        SaveLogin(env);

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(Now));

        Assert.Equal("env-token", resolved.EnvToken?.Reveal());
        Assert.Null(resolved.SavedToken);
    }

    [Fact]
    public void EnvironmentTokenWithoutClientIdIsAConfigurationError()
    {
        TestEnvironment env = Env(("TRADESMART_ACCESS_TOKEN", "env-token"));
        SaveLogin(env);

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => EnvResolver.Resolve(env, new FakeClock(Now)));

        Assert.Contains("TRADESMART_ACCESS_TOKEN", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("TRADESMART_CLIENT_ID", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("env-token", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValuesAreStrippedAndBlankCountsAsUnset()
    {
        TestEnvironment env = Env(
            ("TRADESMART_CLIENT_ID", " ENV01\t"),
            ("TRADESMART_ACCESS_TOKEN", "env-token\n"),
            ("TRADESMART_APP_KEY", " APPKEY-SYNTH-001 "),
            ("TRADESMART_SECRET_KEY", "\tSECRET-SYNTH-001\r\n"));

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(Now));

        Assert.Equal("ENV01", resolved.ClientId);
        Assert.Equal("env-token", resolved.EnvToken?.Reveal());
        Assert.Equal("APPKEY-SYNTH-001", resolved.AppKey?.Reveal());
        Assert.Equal("SECRET-SYNTH-001", resolved.SecretKey?.Reveal());
    }

    [Fact]
    public void BlankTokenIsUnsetSoTheSavedLoginIsUsed()
    {
        TestEnvironment env = Env(("TRADESMART_CLIENT_ID", TokenFiles.ClientId), ("TRADESMART_ACCESS_TOKEN", " \n"));
        SaveLogin(env);

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(Now));

        Assert.Null(resolved.EnvToken);
        Assert.Equal(TokenFiles.Token, resolved.SavedToken?.Value.Reveal());
    }

    [Fact]
    public void BlankClientIdWithATokenIsTheMissingClientIdError()
    {
        TestEnvironment env = Env(("TRADESMART_CLIENT_ID", "  "), ("TRADESMART_ACCESS_TOKEN", "env-token"));

        Assert.Throws<ConfigurationException>(() => EnvResolver.Resolve(env, new FakeClock(Now)));
    }

    // ---- the saved login -------------------------------------------------------------------------------

    [Fact]
    public void WithoutClientIdTheSavedLoginGivesBoth()
    {
        TestEnvironment env = Env();
        string path = SaveLogin(env);

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(Now));

        Assert.Equal(TokenFiles.ClientId, resolved.ClientId);
        Assert.Null(resolved.EnvToken);
        AccessToken token = Assert.IsType<AccessToken>(resolved.SavedToken);
        Assert.Equal(TokenFiles.Token, token.Value.Reveal());
        Assert.Equal(AtExpiry, token.ExpiresAt);
        Assert.Equal(path, resolved.TokenFile);
        Assert.Null(resolved.MissingTokenReason);
    }

    [Fact]
    public void SavedLoginMatchesTheClientIdIgnoringCaseAndSpaces()
    {
        TestEnvironment env = Env(("TRADESMART_CLIENT_ID", "synth01 "));
        SaveLogin(env);

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(Now));

        Assert.Equal("synth01", resolved.ClientId);
        Assert.Equal(TokenFiles.Token, resolved.SavedToken?.Value.Reveal());
    }

    [Fact]
    public void SavedLoginForAnotherClientIdIsNotUsed()
    {
        TestEnvironment env = Env(("TRADESMART_CLIENT_ID", "OTHER01"));
        string path = SaveLogin(env);

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => EnvResolver.Resolve(env, new FakeClock(Now)));

        Assert.Contains("different client id", thrown.Message, StringComparison.Ordinal);
        Assert.Contains(path, thrown.Message, StringComparison.Ordinal);
        Assert.Contains("login", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SavedLoginForAnotherClientIdWithAnAppKeyLeavesNoTokenAndTheReason()
    {
        TestEnvironment env = Env(("TRADESMART_CLIENT_ID", "OTHER01"), ("TRADESMART_APP_KEY", "APPKEY-SYNTH-001"));
        SaveLogin(env);

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(Now));

        Assert.Equal("OTHER01", resolved.ClientId);
        Assert.False(resolved.HasToken);
        Assert.Contains("different client id", resolved.MissingTokenReason, StringComparison.Ordinal);
    }

    [Fact]
    public void ExpiredSavedLoginWithoutAnAppKeyIsAnAuthenticationError()
    {
        TestEnvironment env = Env();
        SaveLogin(env);

        AuthenticationException thrown =
            Assert.Throws<AuthenticationException>(() => EnvResolver.Resolve(env, new FakeClock(AtExpiry)));

        Assert.Contains("expired at 2026-11-11T06:00:00+05:30", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("06:00 IST", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("login", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TokenFiles.Token, thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExpiredSavedLoginWithAnAppKeyLeavesNoTokenAndTheReason()
    {
        TestEnvironment env = Env(("TRADESMART_APP_KEY", "APPKEY-SYNTH-001"));
        SaveLogin(env);

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(AtExpiry));

        Assert.Equal(TokenFiles.ClientId, resolved.ClientId);
        Assert.False(resolved.HasToken);
        Assert.Contains("expired", resolved.MissingTokenReason, StringComparison.Ordinal);
    }

    [Fact]
    public void ExpiredSavedLoginIsUsedWhenExpiryChecksAreOff()
    {
        TestEnvironment env = Env();
        SaveLogin(env);

        ResolvedCredentials resolved =
            EnvResolver.Resolve(env, new FakeClock(AtExpiry), EnvResolver.Kind.Client, checkTokenExpiry: false);

        Assert.Equal(TokenFiles.Token, resolved.SavedToken?.Value.Reveal());
    }

    [Fact]
    public void NoClientIdAndNoSavedLoginIsAConfigurationErrorNamingTheLoginCommand()
    {
        TestEnvironment env = Env(("TRADESMART_APP_KEY", "APPKEY-SYNTH-001"));

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => EnvResolver.Resolve(env, new FakeClock(Now)));

        Assert.Contains("TRADESMART_CLIENT_ID", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("no saved login at " + env.Get("TRADESMART_TOKEN_FILE"), thrown.Message, StringComparison.Ordinal);
        Assert.Contains(EnvResolver.LoginHint, thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ClientIdWithoutAnyTokenOrAppKeyIsAConfigurationError()
    {
        TestEnvironment env = Env(("TRADESMART_CLIENT_ID", "ENV01"));

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => EnvResolver.Resolve(env, new FakeClock(Now)));

        Assert.Contains("TRADESMART_ACCESS_TOKEN", thrown.Message, StringComparison.Ordinal);
        Assert.Contains(EnvResolver.LoginHint, thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ClientIdWithAnAppKeyAndNoTokenIsBuiltWithoutAToken()
    {
        TestEnvironment env = Env(
            ("TRADESMART_CLIENT_ID", "ENV01"),
            ("TRADESMART_APP_KEY", "APPKEY-SYNTH-001"),
            ("TRADESMART_SECRET_KEY", "SECRET-SYNTH-001"));

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(Now));

        Assert.Equal("ENV01", resolved.ClientId);
        Assert.False(resolved.HasToken);
        Assert.Equal("APPKEY-SYNTH-001", resolved.AppKey?.Reveal());
        Assert.Equal("SECRET-SYNTH-001", resolved.SecretKey?.Reveal());
        Assert.Contains("no saved login", resolved.MissingTokenReason, StringComparison.Ordinal);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void UnsafeTokenFileIsTheReasonWithoutItsContents()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        TestEnvironment env = Env(("TRADESMART_CLIENT_ID", TokenFiles.ClientId));
        string path = SaveLogin(env);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => EnvResolver.Resolve(env, new FakeClock(Now)));

        Assert.Contains("unsafe permissions", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TokenFiles.Token, thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnusableTokenFileWithoutAClientIdIsAConfigurationError()
    {
        TestEnvironment env = Env();
        TokenFiles.WriteText(env.Get("TRADESMART_TOKEN_FILE")!, "{not json");

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => EnvResolver.Resolve(env, new FakeClock(Now)));

        Assert.Contains("is not valid JSON", thrown.Message, StringComparison.Ordinal);
    }

    // ---- keys and streams ----------------------------------------------------------------------------

    [Fact]
    public void StreamIgnoresTheAppAndSecretKeys()
    {
        TestEnvironment env = Env(
            ("TRADESMART_CLIENT_ID", "ENV01"),
            ("TRADESMART_ACCESS_TOKEN", "env-token"),
            ("TRADESMART_APP_KEY", "APPKEY-SYNTH-001"),
            ("TRADESMART_SECRET_KEY", "SECRET-SYNTH-001"));

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(Now), EnvResolver.Kind.Stream);

        Assert.Null(resolved.AppKey);
        Assert.Null(resolved.SecretKey);
    }

    [Fact]
    public void StreamWithAnExpiredSavedLoginFailsEvenWithAnAppKey()
    {
        TestEnvironment env = Env(("TRADESMART_APP_KEY", "APPKEY-SYNTH-001"));
        SaveLogin(env);

        Assert.Throws<AuthenticationException>(
            () => EnvResolver.Resolve(env, new FakeClock(AtExpiry), EnvResolver.Kind.Stream));
    }

    // ---- token file location ----------------------------------------------------------------------

    [Fact]
    public void DefaultTokenFileIsUsedWithoutTheVariable()
    {
        TestEnvironment env = Env(("TRADESMART_TOKEN_FILE", null));
        string path = Path.Join(env.Get("XDG_CONFIG_HOME"), "tradesmart", "token.json");
        TokenFiles.WriteLogin(path, IssuedAt, ExpiresAt);

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(Now));

        Assert.Equal(path, resolved.TokenFile);
        Assert.Equal(TokenFiles.Token, resolved.SavedToken?.Value.Reveal());
    }

    [Fact]
    public void UnknownHomeIsNoErrorWhenEverythingComesFromTheEnvironment()
    {
        TestEnvironment env = Env(
            ("TRADESMART_TOKEN_FILE", null),
            ("XDG_CONFIG_HOME", null),
            ("HOME", null),
            ("TRADESMART_CLIENT_ID", "ENV01"),
            ("TRADESMART_ACCESS_TOKEN", "env-token"));

        ResolvedCredentials resolved = EnvResolver.Resolve(env, new FakeClock(Now));

        Assert.Null(resolved.TokenFile);
        Assert.True(resolved.HasToken);
    }

    [Fact]
    public void UnknownHomeIsAConfigurationErrorWhenTheTokenFileIsNeeded()
    {
        TestEnvironment env = Env(("TRADESMART_TOKEN_FILE", null), ("XDG_CONFIG_HOME", null), ("HOME", null));

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => EnvResolver.Resolve(env, new FakeClock(Now)));

        Assert.Contains("HOME", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToStringMasksEverySecret()
    {
        TestEnvironment env = Env(
            ("TRADESMART_CLIENT_ID", "ENV01"),
            ("TRADESMART_ACCESS_TOKEN", "env-token"),
            ("TRADESMART_APP_KEY", "APPKEY-SYNTH-001"),
            ("TRADESMART_SECRET_KEY", "SECRET-SYNTH-001"));

        string text = EnvResolver.Resolve(env, new FakeClock(Now)).ToString();

        Assert.Contains("ENV01", text, StringComparison.Ordinal);
        Assert.DoesNotContain("env-token", text, StringComparison.Ordinal);
        Assert.DoesNotContain("APPKEY", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-SYNTH", text, StringComparison.Ordinal);
    }
}
