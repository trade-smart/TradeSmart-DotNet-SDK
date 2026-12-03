using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>An argument C# cannot write (conformance README "Inexpressible cases"): the case is skipped with its reason.</summary>
internal sealed class InexpressibleArgumentException(string key)
    : Exception("the vector argument " + key + " has no C# form");

/// <summary>
/// Reads the Python-named arguments of an order vector (<c>order_validation.json</c>, <c>oco_requests.json</c>) as the
/// C# values of the parameter records: text stays text, a JSON integer is a <see cref="long"/>, a JSON decimal a
/// <see cref="double"/> (for a price, its <see cref="PriceInput"/> conversion); a JSON value of a type the parameter
/// cannot take (a boolean quantity, an integer id) throws <see cref="InexpressibleArgumentException"/>.
/// </summary>
internal sealed class VectorArguments(OrderedMap arguments)
{
    public bool Has(string key) => arguments.ContainsKey(key);

    /// <summary>A string argument; absent or <see langword="null"/> is <see langword="null"/>.</summary>
    public string? Text(string key) => Value(key) switch
    {
        null => null,
        string text => text,
        _ => throw new InexpressibleArgumentException(key),
    };

    /// <summary>A whole-number argument; absent or <see langword="null"/> is <see langword="null"/>.</summary>
    public long? Integer(string key) => Value(key) switch
    {
        null => null,
        JsonNumber number when IsInteger(number) =>
            long.Parse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
        _ => throw new InexpressibleArgumentException(key),
    };

    /// <summary>A boolean argument; absent is <see langword="false"/>.</summary>
    public bool Flag(string key) => Value(key) switch
    {
        null => false,
        bool flag => flag,
        _ => throw new InexpressibleArgumentException(key),
    };

    /// <summary>
    /// A price argument through the conversion its JSON form maps to: text → <see cref="string"/>, a JSON integer →
    /// <see cref="long"/>, a JSON decimal → <see cref="double"/>; absent or <see langword="null"/> is unset.
    /// </summary>
    public PriceInput? Price(string key) => Value(key) switch
    {
        null => null,
        string text => text,
        JsonNumber number when IsInteger(number) =>
            long.Parse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
        JsonNumber number => double.Parse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture),
        _ => throw new InexpressibleArgumentException(key),
    };

    /// <summary>A nested object argument (an OCO leg); absent or <see langword="null"/> is <see langword="null"/>.</summary>
    public VectorArguments? Object(string key) => Value(key) switch
    {
        null => null,
        OrderedMap map => new VectorArguments(map),
        _ => throw new InexpressibleArgumentException(key),
    };

    private static bool IsInteger(JsonNumber number) =>
        number.Text.AsSpan().TrimStart('-').IndexOfAnyExceptInRange('0', '9') < 0;

    private object? Value(string key) => arguments.TryGetValue(key, out object? value) ? value : null;
}
