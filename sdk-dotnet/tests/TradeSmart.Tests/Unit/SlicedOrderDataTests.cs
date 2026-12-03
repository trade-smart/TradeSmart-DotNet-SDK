using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The <see cref="Exception.Data"/> keys a cancelled sliced order carries are public constants with fixed values (the
/// integration tests read the same entries by these literal values).
/// </summary>
public sealed class SlicedOrderDataTests
{
    [Fact]
    public void TheKeysAreTheDocumentedStrings()
    {
        Assert.Equal("TradeSmart.Note", SlicedOrderData.NoteKey);
        Assert.Equal("TradeSmart.SlicedResult", SlicedOrderData.SlicedResultKey);
    }
}
