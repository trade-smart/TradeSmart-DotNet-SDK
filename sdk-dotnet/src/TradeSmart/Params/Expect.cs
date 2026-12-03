using System.Diagnostics.CodeAnalysis;

namespace TradeSmartOnline.Sdk.Params;

/// <summary>The JSON shape a call expects as its successful response (contract §2.5, §4.2).</summary>
public enum Expect
{
    /// <summary>A JSON object whose <c>stat</c> is the endpoint's success word (the default).</summary>
    [SuppressMessage(
        "Naming",
        "CA1720:Identifier contains type name",
        Justification = "The contract's word for a JSON object (expect=\"object\"), as every other SDK spells it.")]
    Object,

    /// <summary>A JSON array.</summary>
    List,
}
