using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Endpoints;

/// <summary>
/// The account reads <c>Limits</c>, <c>PositionBook</c> and <c>Holdings</c> (contract §2.3, §4.3; Python
/// <c>endpoints/portfolio.py</c>).
/// </summary>
internal static class PortfolioEndpoints
{
    private const string LimitsName = "Limits";
    private const string PositionBookName = "PositionBook";
    private const string HoldingsName = "Holdings";

    /// <summary><c>Margins()</c>: <c>uid</c>, <c>actid</c>.</summary>
    public static CallSpec<Limits> Margins(string uid, SdkLog log) => Reads.Read(
        LimitsName,
        Reads.Payload(("uid", uid), ("actid", uid)),
        Expect.Object,
        allowEmpty: false,
        Reads.Object(LimitsName, Reads.Context(log, LimitsName), Limits.Parse));

    /// <summary><c>Positions()</c>: <c>uid</c>, <c>actid</c>; "no data" is an empty list.</summary>
    public static CallSpec<IReadOnlyList<Position>> Positions(string uid, SdkLog log) => Reads.Read(
        PositionBookName,
        Reads.Payload(("uid", uid), ("actid", uid)),
        Expect.List,
        allowEmpty: true,
        Reads.List(PositionBookName, Reads.Context(log, PositionBookName), Position.Parse));

    /// <summary><c>Holdings(p)</c>: <c>uid</c>, <c>actid</c>, <c>prd</c> (CNC by default); "no data" is an empty list.</summary>
    /// <exception cref="RequestValidationException">Field <c>prd</c>: not one of <c>Product</c>'s members.</exception>
    public static CallSpec<IReadOnlyList<Holding>> Holdings(string uid, SdkLog log, HoldingsParams? parameters)
    {
        Enums.Product product = (parameters ?? new HoldingsParams()).Product;
        if (!product.IsKnown)
        {
            throw RequestValidationException.Of("prd", "enum", "unknown product");
        }

        return Reads.Read(
            HoldingsName,
            Reads.Payload(("uid", uid), ("actid", uid), ("prd", product.Wire)),
            Expect.List,
            allowEmpty: true,
            Reads.List(HoldingsName, Reads.Context(log, HoldingsName), Holding.Parse));
    }
}
