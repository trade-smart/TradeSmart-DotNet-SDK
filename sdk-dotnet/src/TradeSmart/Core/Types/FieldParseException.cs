namespace TradeSmartOnline.Sdk.Core.Types;

/// <summary>
/// A response field value its field type cannot read (a non-numeric price, a fractional quantity, a number outside
/// <see cref="decimal"/>'s range). The message names the field type only, never the value.
/// </summary>
/// <remarks>Internal: the model parsers catch it and name the field (<c>ModelParseException</c>); it never
/// leaves the SDK.</remarks>
internal sealed class FieldParseException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="reason">What was expected, such as <c>price</c> or <c>quantity</c>; never the value.</param>
    public FieldParseException(string reason)
        : base("invalid " + reason)
    {
        Reason = reason;
    }

    /// <summary>What was expected, such as <c>price</c> or <c>quantity</c>.</summary>
    public string Reason { get; }
}
