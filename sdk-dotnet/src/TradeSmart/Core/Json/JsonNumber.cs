namespace TradeSmartOnline.Sdk.Core.Json;

/// <summary>
/// A JSON number kept as its exact source text (<c>1.10</c> stays <c>1.10</c>, <c>26111500000123456</c> keeps every
/// digit): no number passes through binary floating point before a field type converts it.
/// </summary>
/// <param name="Text">The number's text exactly as it appeared in the document (RFC 8259 grammar).</param>
internal readonly record struct JsonNumber(string Text)
{
    /// <summary>The number's source text.</summary>
    public override string ToString() => Text;
}
