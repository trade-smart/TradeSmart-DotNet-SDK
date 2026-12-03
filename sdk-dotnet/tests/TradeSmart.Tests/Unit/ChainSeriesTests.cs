using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Core.Streaming.Chain;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// A live option chain's contracts from the script master (contract §9.9 "Contracts"): the series of one symbol and
/// expiry, the default expiry (the nearest whose §10.2 instant is after now), unusable rows skipped, the BFO strike
/// column, and the no-match message.
/// </summary>
public sealed class ChainSeriesTests
{
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);

    private static readonly string[] SixSymbols = ["AF", "AE", "AD", "AC", "AB", "AA"];

    [Fact]
    public void TheNearestUnexpiredExpiryIsChosen()
    {
        RowCache.Index index = Index(
            Option("NFO", "NIFTY", "03-DEC-2026", "CE", "25000", "1"),
            Option("NFO", "NIFTY", "26-NOV-2026", "CE", "25000", "2"),
            Option("NFO", "NIFTY", "10-DEC-2026", "CE", "25000", "3"));

        ChainSeries series = ChainWindow.SeriesContracts(
            index, "NFO", "NIFTY", null, new DateTimeOffset(2026, 11, 26, 15, 30, 1, Ist));

        Assert.Equal(new DateOnly(2026, 12, 3), series.Expiry);
        Assert.Equal(["1"], series.Contracts.Select(c => c.Token));
    }

    [Fact]
    public void AnExpiryAtItsCloseIsExpired()
    {
        RowCache.Index index = Index(
            Option("NFO", "NIFTY", "26-NOV-2026", "CE", "25000", "1"),
            Option("NFO", "NIFTY", "03-DEC-2026", "CE", "25000", "2"));

        Assert.Equal(
            new DateOnly(2026, 11, 26),
            ChainWindow.SeriesContracts(index, "NFO", "NIFTY", null, new DateTimeOffset(2026, 11, 26, 15, 29, 59, Ist)).Expiry);
        Assert.Equal(
            new DateOnly(2026, 12, 3),
            ChainWindow.SeriesContracts(index, "NFO", "NIFTY", null, new DateTimeOffset(2026, 11, 26, 15, 30, 0, Ist)).Expiry);
    }

    [Fact]
    public void ContractsAreSortedByStrikeThenCeBeforePeAndCarryTheirKey()
    {
        RowCache.Index index = Index(
            Option("NFO", "NIFTY", "03-DEC-2026", "PE", "25050", "4"),
            Option("NFO", "NIFTY", "03-dec-2026", "CE", "25050", "3"),
            Option("NFO", "NIFTY", "03-Dec-2026", "PE", "25000", "2"),
            Option("NFO", "NIFTY", "3-DEC-2026", "CE", "25000.00", "1"));

        ChainSeries series = ChainWindow.SeriesContracts(index, "NFO", "NIFTY", new DateOnly(2026, 12, 3), Now());

        Assert.Equal(["1", "2", "3", "4"], series.Contracts.Select(c => c.Token));
        Assert.Equal(["NFO|1", "NFO|2", "NFO|3", "NFO|4"], series.Contracts.Select(c => c.Key));
        Assert.Equal([25000m, 25000m, 25050m, 25050m], series.Contracts.Select(c => c.Strike));
        Assert.Equal("NIFTY03DEC2625050CE", series.Contracts[2].TradingSymbol);
        Assert.Equal(["CE", "PE", "CE", "PE"], series.Contracts.Select(c => c.OptionType));
    }

    [Fact]
    public void UnusableRowsAreSkippedNeverThrown()
    {
        RowCache.Index index = Index(
            Option("NFO", "NIFTY", "03-DEC-2026", "CE", "25000", "1"),
            Option("NFO", "NIFTY", "not a date", "CE", "25000", "2"),
            Option("NFO", "NIFTY", "03-DEC-2026", "CE", "x", "3"),
            Option("NFO", "NIFTY", "03-DEC-2026", "FUT", "25000", "4"),
            Option("NFO", "NIFTY", "03-DEC-2026", "PE", "25000", " "),
            Option("NFO", "NIFTY", "03-DEC-2026", "PE", "NaN", "6"));

        ChainSeries series = ChainWindow.SeriesContracts(index, "NFO", "NIFTY", null, Now());

        Assert.Equal(["1"], series.Contracts.Select(c => c.Token));
    }

    [Fact]
    public void TheSymbolIsMatchedTrimmedAndIgnoringCase()
    {
        RowCache.Index index = Index(Option("NFO", "NIFTY", "03-DEC-2026", "CE", "25000", "1"));

        Assert.Single(ChainWindow.SeriesContracts(index, "nfo", " nifty ", null, Now()).Contracts);
    }

    [Fact]
    public void OnBfoTheStrikeComesFromTheStrikeColumn()
    {
        var row = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Exchange"] = "BFO",
            ["Token"] = "8",
            ["Symbol"] = "BSXOPT",
            ["TradingSymbol"] = "SENSEX26D0382000CE",
            ["Expiry"] = "03-DEC-2026",
            ["Instrument"] = "OPTIDX",
            ["OptionType"] = "CE",
            ["Strike"] = "82000",
        };

        ChainSeries series = ChainWindow.SeriesContracts(RowCache.Build([row]), "BFO", "BSXOPT", null, Now());

        Assert.Equal(82000m, Assert.Single(series.Contracts).Strike);
        Assert.Equal("BFO|8", series.Contracts[0].Key);
    }

    [Fact]
    public void NoMatchNamesTheSymbolAndListsSimilarOnes()
    {
        RowCache.Index index = Index(
            Option("NFO", "NIFTY", "03-DEC-2026", "CE", "25000", "1"),
            Option("NFO", "NIFTYNXT50", "03-DEC-2026", "CE", "70000", "2"),
            Option("NFO", "BANKNIFTY", "03-DEC-2026", "CE", "52000", "3"));

        ArgumentException e = Assert.Throws<ArgumentException>(
            () => ChainWindow.SeriesContracts(index, "NFO", "nifti", null, Now()));

        Assert.Equal(
            "no option contracts for symbol \"NIFTI\" on NFO expiring the nearest unexpired expiry"
                + "; option symbols of NFO starting with \"N\": NIFTY, NIFTYNXT50",
            e.Message);
    }

    [Fact]
    public void NoMatchForAGivenExpiryNamesIt()
    {
        RowCache.Index index = Index(Option("NFO", "NIFTY", "03-DEC-2026", "CE", "25000", "1"));

        ArgumentException e = Assert.Throws<ArgumentException>(
            () => ChainWindow.SeriesContracts(index, "NFO", "NIFTY", new DateOnly(2026, 12, 10), Now()));

        Assert.Equal(
            "no option contracts for symbol \"NIFTY\" on NFO expiring 2026-12-10"
                + "; option symbols of NFO starting with \"N\": NIFTY",
            e.Message);
    }

    [Fact]
    public void OnBfoTheMessagePointsAtBsxopt()
    {
        RowCache.Index index = Index(
            Option("BFO", "BSXOPT", "03-DEC-2026", "CE", "82000", "1"),
            Option("BFO", "BANKEX", "03-DEC-2026", "CE", "60000", "2"));

        ArgumentException e = Assert.Throws<ArgumentException>(
            () => ChainWindow.SeriesContracts(index, "BFO", "SENSEX", null, Now()));

        Assert.Equal(
            "no option contracts for symbol \"SENSEX\" on BFO expiring the nearest unexpired expiry"
                + "; no option symbol of BFO starts with \"S\"; on BFO the SENSEX options are filed under Symbol BSXOPT",
            e.Message);
    }

    [Fact]
    public void AtMostFiveSimilarSymbolsAreListedSorted()
    {
        RowCache.Index index = Index(
            [.. SixSymbols.Select((s, i) => Option("NFO", s, "03-DEC-2026", "CE", "1", i.ToString(System.Globalization.CultureInfo.InvariantCulture)))]);

        ArgumentException e = Assert.Throws<ArgumentException>(
            () => ChainWindow.SeriesContracts(index, "NFO", "AZ", null, Now()));

        Assert.EndsWith("; option symbols of NFO starting with \"A\": AA, AB, AC, AD, AE", e.Message, StringComparison.Ordinal);
    }

    private static DateTimeOffset Now() => new(2026, 11, 30, 10, 0, 0, Ist);

    private static RowCache.Index Index(params IReadOnlyDictionary<string, string>[] rows) => RowCache.Build(rows);

    private static Dictionary<string, string> Option(
        string exchange, string symbol, string expiry, string type, string strike, string token) =>
        new(StringComparer.Ordinal)
        {
            ["Exchange"] = exchange,
            ["Token"] = token,
            ["LotSize"] = "75",
            ["Symbol"] = symbol,
            ["TradingSymbol"] = symbol + "03DEC26" + strike + type,
            ["Expiry"] = expiry,
            ["Instrument"] = "OPTIDX",
            ["OptionType"] = type,
            ["StrikePrice"] = strike,
            ["TickSize"] = "0.05",
        };
}
