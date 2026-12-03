using System.Reflection;
using System.Runtime.CompilerServices;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Streaming;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The parameter records that carry prices, symbols or ids print only their type name and the names of the properties
/// that are set, never a value (as Java; contract §13), so a logged or interpolated params object leaks
/// nothing.
/// </summary>
public sealed class ParamsTextTests
{
    private const string Symbol = "SYMBOLSECRET-EQ";
    private const string Id = "26113099887766";
    private const decimal Price = 1234.55m;
    private const string Tag = "TAGSECRET";

    /// <summary>Text that must never appear in a printed params object.</summary>
    private static readonly string[] Values = [Symbol, Id, "1234.55", "1234,55", Tag, "987", "4321"];

    /// <summary>Every record that prints its set property names only.</summary>
    public static readonly Type[] Masked =
    [
        typeof(PlaceOrderParams), typeof(PlaceSlicedOrderParams), typeof(ModifyOrderParams), typeof(OrderMarginParams),
        typeof(PlaceGttParams), typeof(ModifyGttParams), typeof(PlaceOcoParams), typeof(ModifyOcoParams), typeof(OcoLeg),
        typeof(OptionChainParams), typeof(OptionGreeksParams),
    ];

    public static TheoryData<string, object> Populated() => new()
    {
        {
            "PlaceOrderParams { Exchange, Tradingsymbol, Quantity, TransactionType, Product, OrderType, Price, Validity, Tag, AlgoId }",
            new PlaceOrderParams
            {
                Exchange = Exchange.NSE, Tradingsymbol = Symbol, Quantity = 987, TransactionType = TransactionType.BUY,
                Product = Product.CNC, OrderType = OrderType.LIMIT, Price = Price, Validity = Validity.IOC, Tag = Tag,
                AlgoId = Id,
            }
        },
        {
            "PlaceSlicedOrderParams { Exchange, Tradingsymbol, Quantity, Price, Tag, MaxSliceQuantity }",
            new PlaceSlicedOrderParams
            {
                Exchange = Exchange.NFO, Tradingsymbol = Symbol, Quantity = 987, Price = Price, Tag = Tag,
                MaxSliceQuantity = 4321,
            }
        },
        {
            "ModifyOrderParams { Tradingsymbol, Quantity, Price, Tag }",
            new ModifyOrderParams { Tradingsymbol = Symbol, Quantity = 987, Price = Price, Tag = Tag }
        },
        {
            "OrderMarginParams { Tradingsymbol, Price, OrderId }",
            new OrderMarginParams { Tradingsymbol = Symbol, Price = Price, OrderId = Id }
        },
        {
            "PlaceGttParams { Tradingsymbol, TriggerValue, Quantity, Tag, Price }",
            new PlaceGttParams { Tradingsymbol = Symbol, TriggerValue = Price, Quantity = 987, Tag = Tag, Price = Price }
        },
        {
            "ModifyGttParams { Tradingsymbol, TriggerValue, Price }",
            new ModifyGttParams { Tradingsymbol = Symbol, TriggerValue = Price, Price = Price }
        },
        {
            "PlaceOcoParams { Tradingsymbol, Quantity, StopLoss, Target, Tag }",
            new PlaceOcoParams
            {
                Tradingsymbol = Symbol, Quantity = 987, Tag = Tag,
                StopLoss = new OcoLeg { TriggerValue = Price, Price = Price },
                Target = new OcoLeg { TriggerValue = Price, Price = Price },
            }
        },
        {
            "ModifyOcoParams { Tradingsymbol, StopLoss }",
            new ModifyOcoParams { Tradingsymbol = Symbol, StopLoss = new OcoLeg { TriggerValue = Price } }
        },
        { "OcoLeg { TriggerValue, Price, TriggerPrice }", new OcoLeg { TriggerValue = Price, Price = Price, TriggerPrice = Price } },
        {
            "OptionChainParams { Strike, Underlying }",
            new OptionChainParams { Strike = Price, Underlying = Symbol }
        },
        {
            "OptionGreeksParams { Rate, OptionPrice, UnderlyingPrice, ExpiryTime }",
            new OptionGreeksParams { Rate = 0.07, OptionPrice = Price, UnderlyingPrice = "4321", ExpiryTime = "15:30" }
        },
    };

    [Theory]
    [MemberData(nameof(Populated))]
    public void PrintsTheTypeAndTheSetPropertyNamesOnly(string expected, object value)
    {
        string text = value.ToString()!;

        Assert.Equal(expected, text);
        Assert.All(Values, secret => Assert.DoesNotContain(secret, text, StringComparison.Ordinal));
    }

    [Fact]
    public void AnEmptyRecordPrintsNoNames()
    {
        Assert.Equal("PlaceOrderParams { }", new PlaceOrderParams().ToString());
        Assert.Equal("OcoLeg { }", new OcoLeg().ToString());
    }

    [Fact]
    public void ADefaultValuedPropertyIsNotSet()
    {
        // Validity DAY, Amo false and MaxSlices 25 are the defaults; changing one marks it set.
        Assert.Equal("PlaceSlicedOrderParams { Amo, MaxSlices }", new PlaceSlicedOrderParams { Amo = true, MaxSlices = 3 }.ToString());
        Assert.Equal("OcoLeg { OrderType }", new OcoLeg { OrderType = OrderType.SL }.ToString());
    }

    [Fact]
    public void InterpolationUsesTheSameText()
    {
        var order = new PlaceOrderParams { Tradingsymbol = Symbol, Price = Price };

        Assert.Equal("order PlaceOrderParams { Tradingsymbol, Price }", $"order {order}");
    }

    [Theory]
    [MemberData(nameof(MaskedTypes))]
    public void EveryMaskedRecordDeclaresItsOwnToString(Type type)
    {
        MethodInfo method = type.GetMethod(nameof(ToString), Type.EmptyTypes)!;

        Assert.Equal(type, method.DeclaringType);
        Assert.Null(method.GetCustomAttribute<CompilerGeneratedAttribute>());
    }

    public static TheoryData<Type> MaskedTypes() => [.. Masked];

    /// <summary>
    /// Records of <c>Params</c> and <c>Streaming</c> with a text, price or leg property that keep the synthesized
    /// <c>ToString</c>, each with the reason: none of them holds a price, symbol, id or token.
    /// </summary>
    private static readonly Dictionary<Type, string> Exempt = new()
    {
        [typeof(HistoricalDataParams)] = "Interval is a candle size such as \"5\"",
        [typeof(DownloadInstrumentsParams)] = "DestDir is a local folder",
    };

    [Fact]
    public void EveryRecordWithTextOrAPriceIsMaskedOrExempt()
    {
        Type[] carriers = [.. typeof(TradeSmart).Assembly.GetExportedTypes()
            .Where(t => (t.Namespace == typeof(PlaceOrderParams).Namespace || t.Namespace == typeof(OptionChainParams).Namespace)
                && t.GetMethod("<Clone>$") is not null
                && t.GetProperties().Any(p => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) is var type
                    && (type == typeof(string) || type == typeof(PriceInput) || type == typeof(OcoLeg))))
            .OrderBy(t => t.Name, StringComparer.Ordinal)];

        Assert.Equal(
            [.. Masked.Concat(Exempt.Keys).Select(t => t.Name).Order(StringComparer.Ordinal)],
            carriers.Select(t => t.Name));
    }
}
