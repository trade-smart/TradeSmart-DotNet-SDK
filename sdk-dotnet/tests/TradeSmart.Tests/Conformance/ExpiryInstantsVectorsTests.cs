using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Streaming.Chain;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>expiry_instants.json</c> (contract §10.2): the expiry instant at the exchange close in IST (or an
/// <c>expiry_time</c> override) and whether an option has expired at a given instant. The live option chain's default
/// expiry (§9.9) is the nearest one whose instant is after now. The contract's <c>ValueError</c> is
/// <see cref="ArgumentException"/>.
/// </summary>
public sealed class ExpiryInstantsVectorsTests
{
    private const string File = "expiry_instants.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        string exchange = (string)input["exchange"]!;
        var date = DateOnly.ParseExact((string)input["date"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var expiryTime = input["expiry_time"] is string text
            ? TimeOnly.ParseExact(text, "HH:mm", CultureInfo.InvariantCulture)
            : (TimeOnly?)null;

        switch ((string)input["function"]!)
        {
            case "expiry_instant":
                if (expected.TryGetValue("error", out object? error))
                {
                    Assert.Equal("ValueError", error);
                    Assert.Throws<ArgumentException>(() => ExpiryInstants.Instant(exchange, date, expiryTime));
                    return;
                }

                DateTimeOffset instant = ExpiryInstants.Instant(exchange, date, expiryTime);
                DateTimeOffset want = Instant(expected["instant"]);
                Assert.Equal(want, instant);
                Assert.Equal(want.Offset, instant.Offset);
                break;
            case "option_has_expired":
                Assert.Equal(
                    (bool)expected["expired"]!,
                    ExpiryInstants.HasExpired(exchange, date, expiryTime, Instant(input["now"])));
                break;
            default:
                Assert.Fail("unknown function in " + name);
                break;
        }
    }

    [Fact]
    public void AnUnknownExchangeNamesTheDotNetSettingToPass()
    {
        // The .NET setting is ExpiryTime (OptionGreeksParams, OptionChainParams), not the contract's expiry_time.
        ArgumentException error = Assert.Throws<ArgumentException>(
            () => ExpiryInstants.Instant("XYZ", new DateOnly(2026, 11, 26)));

        Assert.StartsWith("unknown exchange for an expiry close: pass ExpiryTime explicitly", error.Message, StringComparison.Ordinal);
        Assert.Equal("exchange", error.ParamName);
    }

    private static DateTimeOffset Instant(object? value) =>
        DateTimeOffset.ParseExact((string)value!, "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
}
