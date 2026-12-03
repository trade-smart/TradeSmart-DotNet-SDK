using System.Globalization;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>Every case of <c>token_expiry.json</c> (the 06:00 IST rule and <c>IsExpired</c>, contract §6.3).</summary>
public sealed partial class TokenExpiryVectorsTests
{
    private const string File = "token_expiry.json";
    private static readonly TimeSpan Ist = new(5, 30, 0);

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        string function = (string)input["function"]!;

        switch (function)
        {
            case "next_expiry":
                NextExpiry((string)input["issued_at"]!, expected);
                break;
            case "is_expired":
                var token = AccessToken.Of(
                    "synthetic-token", Instant((string)input["issued_at"]!), Instant((string)input["expires_at"]!));
                var clock = new FakeClock(Instant((string)input["now"]!));
                Assert.Equal((bool)expected["expired"]!, token.IsExpired(clock));
                break;
            default:
                Assert.Fail("unknown function " + function);
                break;
        }
    }

    private static void NextExpiry(string issuedAt, OrderedMap expected)
    {
        if (expected.TryGetValue("error", out object? error))
        {
            // Python's ValueError is ArgumentException in .NET. A naive datetime is a DateTime of kind
            // Unspecified, refused by the public AccessToken.Of as by the expiry rule itself.
            Assert.Equal("ValueError", error);
            Assert.DoesNotMatch(HasOffset(), issuedAt);
            var naive = DateTime.Parse(issuedAt, CultureInfo.InvariantCulture, DateTimeStyles.None);
            Assert.Equal(DateTimeKind.Unspecified, naive.Kind);
            Assert.Throws<ArgumentException>(() => AccessToken.Of("synthetic-token", naive));
            Assert.Throws<ArgumentException>(() => Expiry.Next(naive));
            Assert.Throws<ArgumentException>(() => Expiry.Next(DateTime.SpecifyKind(naive, DateTimeKind.Local)));
            return;
        }

        DateTimeOffset issued = Instant(issuedAt);
        DateTimeOffset want = Instant((string)expected["expires_at"]!);

        DateTimeOffset actual = AccessToken.Of("synthetic-token", issued).ExpiresAt;
        Assert.Equal(want, actual);
        Assert.Equal(Ist, actual.Offset);
        Assert.Equal(issued, AccessToken.Of("synthetic-token", issued).IssuedAt);

        // The DateTime form of the same instant (kind Utc) gives the same expiry.
        Assert.Equal(want, Expiry.Next(issued.UtcDateTime));
        Assert.Equal(want, AccessToken.Of("synthetic-token", issued.UtcDateTime).ExpiresAt);
    }

    private static DateTimeOffset Instant(string text)
    {
        Assert.Matches(HasOffset(), text);
        return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"(Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex HasOffset();
}
