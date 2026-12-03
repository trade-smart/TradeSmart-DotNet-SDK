using System.Globalization;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>token_file.json</c> (the shared token file, contract §6.5): the writer's timestamp texts, the
/// forms the reader accepts and refuses, the expiry cap and the future <c>issued_at</c> refusal.
/// </summary>
public sealed class TokenFileVectorsTests : IDisposable
{
    private const string File = "token_file.json";

    /// <summary>The reader's clock: after every 2026 case, long before the 2099 one.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly TestEnvironment _environment = TestEnvironment.Create();

    public void Dispose() => _environment.Dispose();

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        string path = Path.Combine(_environment.Root, "vectors", name, "token.json");
        string function = (string)input["function"]!;

        switch (function)
        {
            case "write":
                Write(path, (string)input["issued_at"]!, expected);
                break;
            case "read":
                Read(path, (string)input["issued_at"]!, (string)input["expires_at"]!, expected);
                break;
            default:
                Assert.Fail("unknown function " + function);
                break;
        }
    }

    private static void Write(string path, string issuedAt, OrderedMap expected)
    {
        var token = AccessToken.Of(TokenFiles.Token, DateTimeOffset.Parse(issuedAt, CultureInfo.InvariantCulture));
        TokenFile.Write(path, new StoredLogin(TokenFiles.ClientId, token.Value, token.IssuedAt, token.ExpiresAt));

        var written = (OrderedMap)JsonReader.Parse(System.IO.File.ReadAllBytes(path))!;
        Assert.Equal((string)expected["issued_at"]!, written["issued_at"]);
        Assert.Equal((string)expected["expires_at"]!, written["expires_at"]);
        Assert.Equal(TokenFiles.ClientId, written["client_id"]);
        Assert.Equal(TokenFiles.Token, written["access_token"]);
    }

    private static void Read(string path, string issuedAt, string expiresAt, OrderedMap expected)
    {
        TokenFiles.WriteLogin(path, issuedAt, expiresAt);
        var clock = new FakeClock(Now);

        if (expected.TryGetValue("error", out object? error))
        {
            Assert.Equal("invalid", error);
            ConfigurationException thrown = Assert.Throws<ConfigurationException>(() => TokenFile.Read(path, clock));
            Assert.Contains(path, thrown.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(TokenFiles.Token, thrown.Message, StringComparison.Ordinal);
            return;
        }

        StoredLogin? login = TokenFile.Read(path, clock);
        Assert.NotNull(login);
        Assert.Equal(Instant((string)expected["issued_at"]!), login.IssuedAt);
        Assert.Equal(Instant((string)expected["expires_at"]!), login.ExpiresAt);
        Assert.Equal(TokenFiles.ClientId, login.ClientId);
        Assert.Equal(TokenFiles.Token, login.AccessToken.Reveal());
    }

    private static DateTimeOffset Instant(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
}
