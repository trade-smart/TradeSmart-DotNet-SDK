using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Options;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>contract_selection.json</c> (contract §10.4), exact (its tolerance is <c>{}</c>): the strike and
/// tick size compared as the <see cref="decimal"/>'s invariant text (trailing zeros kept), dates as
/// <c>yyyy-MM-dd</c>, booleans and text as they are. The contract's <c>ValueError</c> is
/// <see cref="ArgumentException"/>.
/// </summary>
public sealed class ContractSelectionVectorsTests
{
    private const string File = "contract_selection.json";

    private static readonly string[] OptionKeys =
        ["exchange", "expiry", "lot_size", "option_type", "strike", "symbol", "tick_size", "token", "tradingsymbol"];

    private static readonly string[] FutureKeys = ["expiry", "same_expiry", "token", "tradingsymbol"];

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        IReadOnlyList<IReadOnlyDictionary<string, string>> rows = Rows(input["rows"]);
        bool error = expected.TryGetValue("error", out object? word);
        if (error)
        {
            Assert.Equal("ValueError", word);
            Assert.Equal(["error"], expected.Keys);
        }

        switch ((string)input["function"]!)
        {
            case "find_option":
                string wanted = (string)input["tradingsymbol"]!;
                if (error)
                {
                    Assert.Throws<ArgumentException>(() => OptionContracts.FindOption(rows, wanted));
                    return;
                }

                Assert.Equal(OptionKeys, expected.Keys.Order(StringComparer.Ordinal));
                AssertOption(OptionContracts.FindOption(rows, wanted), expected);
                break;
            case "select_future":
                OptionContract option = Option((OrderedMap)input["option"]!);
                if (error)
                {
                    Assert.Throws<ArgumentException>(() => OptionContracts.SelectFuture(rows, option));
                    return;
                }

                Assert.Equal(FutureKeys, expected.Keys.Order(StringComparer.Ordinal));
                AssertFuture(OptionContracts.SelectFuture(rows, option), expected);
                break;
            default:
                Assert.Fail("unknown function in " + name);
                break;
        }
    }

    [Fact]
    public void FutureSymbolsAddTheFutFallbackOnlyForAnOptStem()
    {
        Assert.Equal(["BSXOPT", "BSXFUT"], OptionContracts.FutureSymbols(" bsxopt "));
        Assert.Equal(["NIFTY"], OptionContracts.FutureSymbols("NIFTY"));
        Assert.Equal(["OPT"], OptionContracts.FutureSymbols("OPT"));
        Assert.Equal(["NIFTYOPTX"], OptionContracts.FutureSymbols("NiftyOptX"));
    }

    [Fact]
    public void TheFallbackErrorNamesBothSymbolsTried()
    {
        var option = new OptionContract("BFO", "X", "t", "BSXOPT", new DateOnly(2026, 11, 19), "CE", 1m, null, null);

        ArgumentException e = Assert.Throws<ArgumentException>(() => OptionContracts.SelectFuture([], option));

        Assert.Equal("rows", e.ParamName);
        Assert.Contains("BSXOPT", e.Message, StringComparison.Ordinal);
        Assert.Contains("BSXFUT", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutAFallbackTheErrorNamesTheOneSymbol()
    {
        var option = new OptionContract("NFO", "X", "t", "NIFTY", new DateOnly(2026, 11, 26), "CE", 1m, null, null);

        ArgumentException e = Assert.Throws<ArgumentException>(() => OptionContracts.SelectFuture([], option));

        Assert.Equal("no underlying future found for symbol NIFTY (Parameter 'rows')", e.Message);
    }

    [Fact]
    public void ABlankOptionSymbolNamesTheOptionParameter()
    {
        var option = new OptionContract("NFO", "X", "t", " ", new DateOnly(2026, 11, 26), "CE", 1m, null, null);

        Assert.Equal("option", Assert.Throws<ArgumentException>(() => OptionContracts.SelectFuture([], option)).ParamName);
    }

    [Fact]
    public void FindOptionMessagesNameNoTradingSymbolButTheParameter()
    {
        var malformed = new Dictionary<string, string>
        {
            ["TradingSymbol"] = "SECRETSYM26NOV",
            ["Instrument"] = "OPTIDX",
            ["Symbol"] = "",
        };

        ArgumentException bad = Assert.Throws<ArgumentException>(() => OptionContracts.FindOption([malformed], "SECRETSYM26NOV"));
        ArgumentException missing = Assert.Throws<ArgumentException>(() => OptionContracts.FindOption([], "SECRETSYM26NOV"));
        ArgumentException blank = Assert.Throws<ArgumentException>(() => OptionContracts.FindOption([], " \t"));

        Assert.DoesNotContain("SECRETSYM", bad.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETSYM", missing.Message, StringComparison.Ordinal);
        Assert.Equal("rows", bad.ParamName);
        Assert.Equal("tradingSymbol", missing.ParamName);
        Assert.Equal("tradingSymbol", blank.ParamName);
    }

    [Theory]
    [InlineData("1e30")] // beyond decimal
    [InlineData("3000000000")] // beyond int
    [InlineData("-3000000000.5")]
    [InlineData("Infinity")]
    public void ALotSizeThatIsNotAnIntIsMalformed(string lotSize)
    {
        Dictionary<string, string> row = Row();
        row["LotSize"] = lotSize;

        Assert.Equal("rows", Assert.Throws<ArgumentException>(() => OptionContracts.FindOption([row], "A")).ParamName);
    }

    [Fact]
    public void ANegativeFractionalLotSizeTruncatesTowardZero()
    {
        Dictionary<string, string> row = Row();
        row["LotSize"] = "-75.9";

        Assert.Equal(-75, OptionContracts.FindOption([row], "A").LotSize);
    }

    /// <summary>Python's <c>strptime</c> has no year 0 (<c>date.min</c> is year 1).</summary>
    [Fact]
    public void AnExpiryInYearZeroIsMalformedAndYearOneIsKept()
    {
        Dictionary<string, string> row = Row();
        row["Expiry"] = "26-Nov-0000";
        Assert.Throws<ArgumentException>(() => OptionContracts.FindOption([row], "A"));

        row["Expiry"] = "26-Nov-0001";
        Assert.Equal(new DateOnly(1, 11, 26), OptionContracts.FindOption([row], "A").Expiry);
    }

    [Theory]
    [InlineData("26-NOV-2026", 2026, 11, 26)]
    [InlineData(" 6-nOv-2026 ", 2026, 11, 6)]
    [InlineData("06-Nov-2026", 2026, 11, 6)]
    public void TheExpiryIsReadInAnyLetterCaseAfterTrimming(string text, int year, int month, int day)
    {
        Dictionary<string, string> row = Row();
        row["Expiry"] = text;

        Assert.Equal(new DateOnly(year, month, day), OptionContracts.FindOption([row], "A").Expiry);
    }

    [Theory]
    [InlineData("31-Nov-2026")]
    [InlineData("26-11-2026")]
    [InlineData("26-November-2026")]
    [InlineData("26-Nov-26")]
    [InlineData("2026-11-26")]
    public void AnUnparseableExpiryIsMalformed(string text)
    {
        Dictionary<string, string> row = Row();
        row["Expiry"] = text;

        Assert.Throws<ArgumentException>(() => OptionContracts.FindOption([row], "A"));
    }

    [Fact]
    public void TheResultIsTheSameUnderEveryMachineCulture()
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            Dictionary<string, string> row = Row();
            row["Expiry"] = "26-nov-2026";
            row["StrikePrice"] = "24000.50";
            OptionContract invariant = OptionContracts.FindOption([row], "a");
            foreach (string culture in new[] { "de-DE", "hi-IN", "ar-SA", "tr-TR" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Assert.Equal(invariant, OptionContracts.FindOption([row], "a"));
            }

            Assert.Equal(new DateOnly(2026, 11, 26), invariant.Expiry);
            Assert.Equal("24000.50", Decimals.Plain(invariant.Strike));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void FindOptionAndSelectFutureRefuseNullArguments()
    {
        var option = new OptionContract("NFO", "X", "t", "NIFTY", new DateOnly(2026, 11, 26), "CE", 1m, null, null);

        Assert.Throws<ArgumentNullException>(() => OptionContracts.FindOption(null!, "A"));
        Assert.Throws<ArgumentNullException>(() => OptionContracts.FindOption([], null!));
        Assert.Throws<ArgumentNullException>(() => OptionContracts.SelectFuture(null!, option));
        Assert.Throws<ArgumentNullException>(() => OptionContracts.SelectFuture([], null!));
        Assert.Throws<ArgumentNullException>(() => OptionContracts.FutureSymbols(null!));
    }

    private static Dictionary<string, string> Row() => new(StringComparer.Ordinal)
    {
        ["TradingSymbol"] = "A",
        ["Instrument"] = "OPTSTK",
        ["Symbol"] = "A",
        ["OptionType"] = "CE",
        ["Expiry"] = "26-Nov-2026",
        ["StrikePrice"] = "10",
    };

    private static void AssertOption(OptionContract actual, OrderedMap expected)
    {
        Assert.Equal(expected["exchange"], actual.Exchange);
        Assert.Equal(expected["tradingsymbol"], actual.Tradingsymbol);
        Assert.Equal(expected["token"], actual.Token);
        Assert.Equal(expected["symbol"], actual.Symbol);
        Assert.Equal(expected["expiry"], Date(actual.Expiry));
        Assert.Equal(expected["option_type"], actual.OptionType);
        Assert.Equal(expected["strike"], Decimals.Plain(actual.Strike));
        Assert.Equal(expected["tick_size"], actual.TickSize is { } tick ? Decimals.Plain(tick) : null);
        int? lot = expected["lot_size"] is JsonNumber number
            ? int.Parse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
            : null;
        Assert.Equal(lot, actual.LotSize);
    }

    private static void AssertFuture(UnderlyingFuture actual, OrderedMap expected)
    {
        Assert.Equal(expected["tradingsymbol"], actual.Tradingsymbol);
        Assert.Equal(expected["token"], actual.Token);
        Assert.Equal(expected["expiry"], Date(actual.Expiry));
        Assert.Equal(expected["same_expiry"], actual.SameExpiry);
    }

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The case's option: only the fields <c>select_future</c> reads are in the vector.</summary>
    private static OptionContract Option(OrderedMap option) => new(
        (string)option["exchange"]!,
        (string)option["tradingsymbol"]!,
        "",
        (string)option["symbol"]!,
        DateOnly.ParseExact((string)option["expiry"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
        "CE",
        0m,
        null,
        null);

    private static IReadOnlyList<IReadOnlyDictionary<string, string>> Rows(object? value) =>
        [.. ((IReadOnlyList<object?>)value!).Select(item => (IReadOnlyDictionary<string, string>)((OrderedMap)item!)
            .ToDictionary(pair => pair.Key, pair => (string)pair.Value!, StringComparer.Ordinal))];
}
