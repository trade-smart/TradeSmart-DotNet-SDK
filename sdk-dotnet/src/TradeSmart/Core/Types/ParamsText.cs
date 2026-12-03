using System.Text;

namespace TradeSmartOnline.Sdk.Core.Types;

/// <summary>
/// The text of a parameter record that carries prices, symbols or ids (as Java): its type name and the
/// names of the properties that are set, never a value (contract §13), such as <c>PlaceOrderParams { Exchange, Price }</c>.
/// </summary>
internal static class ParamsText
{
    /// <summary>The text for <paramref name="type"/> with the names of the <paramref name="fields"/> that are set.</summary>
    public static string Of(string type, params ReadOnlySpan<(string Name, bool Set)> fields)
    {
        var text = new StringBuilder(type).Append(" {");
        bool first = true;
        foreach ((string name, bool set) in fields)
        {
            if (set)
            {
                text.Append(first ? " " : ", ").Append(name);
                first = false;
            }
        }

        return text.Append(" }").ToString();
    }
}
