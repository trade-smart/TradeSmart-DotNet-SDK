using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Streaming;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>scrip_keys.json</c> (contract §9.2): one <c>"EXCH|TOKEN"</c> string or a list of strings and
/// <c>[exchange, token]</c> pairs. A pair of two strings is a <see cref="ScripKey"/> (the .NET form of the pair, design
/// §7.10); a pair with a non-string item stays a list, which is not an instrument.
/// </summary>
public sealed class ScripKeysVectorsTests
{
    private const string File = "scrip_keys.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        object? instruments = ((OrderedMap)vector.Input!)["instruments"];
        var expected = (OrderedMap)vector.Expected!;

        if (expected.TryGetValue("error", out object? error))
        {
            Assert.Equal("RequestValidationError", error);
            RequestValidationException e = Assert.Throws<RequestValidationException>(() => ScripKeys.Parse(Argument(instruments)));
            Assert.StartsWith("Invalid request parameters: instruments.", e.Message, StringComparison.Ordinal);
            FieldError entry = Assert.Single(e.Errors);
            Assert.Equal("instruments", entry.Loc[0]);
            Assert.Equal("value_error", entry.Type);
            return;
        }

        IReadOnlyList<ScripKey> keys = ScripKeys.Parse(Argument(instruments));
        string[] want = [.. ((IReadOnlyList<object?>)expected["keys"]!).Cast<string>()];
        Assert.Equal(want, keys.Select(key => key.ToString()));
    }

    /// <summary>The vector's argument in .NET form: a string, or a list whose string pairs are <see cref="ScripKey"/>s.</summary>
    private static object? Argument(object? instruments) => instruments switch
    {
        IReadOnlyList<object?> items => items.Select(Item).ToList(),
        _ => instruments,
    };

    private static object? Item(object? item) =>
        item is IReadOnlyList<object?> { Count: 2 } pair && pair[0] is string exchange && pair[1] is string token
            ? new ScripKey(exchange, token)
            : item;
}
