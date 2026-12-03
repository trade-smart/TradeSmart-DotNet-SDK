using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Models;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// Generated records compare by content (as Python and Java): two parses of the same wire are equal with
/// equal hash codes, lists compare item by item, <c>Raw</c> and <c>Extra</c> key by key with JSON numbers by text, and
/// a changed field or a changed raw value makes them unequal.
/// </summary>
public sealed class ModelEqualityTests
{
    private static readonly string FixtureFolder =
        Path.Combine(RepoPaths.SdkRoot, "..", "specifications", "test-fixtures");

    private static OrderedMap FirstRow(string fixture) =>
        (OrderedMap)((IReadOnlyList<object?>)JsonReader.Parse(File.ReadAllText(Path.Combine(FixtureFolder, fixture)))!)[0]!;

    private static OrderedMap Object(string json) => (OrderedMap)JsonReader.Parse(json)!;

    /// <summary>Every generated record of <c>Models</c> (the hand-written <see cref="StreamMessage"/> base aside).</summary>
    public static TheoryData<Type> GeneratedRecords() =>
    [
        .. typeof(Order).Assembly.GetExportedTypes()
            .Where(t => t.Namespace == typeof(Order).Namespace && t.IsSealed && t.GetMethod("<Clone>$") is not null)
            .OrderBy(t => t.Name, StringComparer.Ordinal),
    ];

    /// <summary>A record with every field at its default: the parameterless constructor, or empty lists for a plain record.</summary>
    private static object Blank(Type type)
    {
        if (type.GetConstructor(Type.EmptyTypes) is { } empty)
        {
            return empty.Invoke(null);
        }

        System.Reflection.ConstructorInfo constructor = type.GetConstructors().Single();
        object?[] arguments = [.. constructor.GetParameters().Select(p =>
            p.ParameterType.IsGenericType && p.ParameterType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                ? Array.CreateInstance(p.ParameterType.GetGenericArguments()[0], 0)
                : p.ParameterType == typeof(string) ? "" : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : p.ParameterType.GetMethod("<Clone>$") is not null ? Blank(p.ParameterType) : null)];
        return constructor.Invoke(arguments);
    }

    [Theory]
    [MemberData(nameof(GeneratedRecords))]
    public void EveryGeneratedRecordDeclaresContentEquality(Type type)
    {
        System.Reflection.MethodInfo equals = type.GetMethod(nameof(Equals), [type])!;
        Assert.Null(equals.GetCustomAttributes(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false).FirstOrDefault());

        object a = Blank(type);
        object b = Blank(type);
        Assert.NotSame(a, b);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.False(a.Equals(null));
    }

    [Theory]
    [MemberData(nameof(GeneratedRecords))]
    public void EveryTextNumberAndQuantityFieldTakesPartInEquality(Type type)
    {
        object blank = Blank(type);
        var clone = type.GetMethod("<Clone>$")!;
        foreach (System.Reflection.PropertyInfo property in type.GetProperties().Where(p => p.SetMethod is not null))
        {
            object? changed = property.PropertyType switch
            {
                Type t when t == typeof(string) => "changed",
                Type t when t == typeof(decimal?) || t == typeof(decimal) => 7.5m,
                Type t when t == typeof(long?) || t == typeof(long) => 7L,
                _ => null,
            };
            if (changed is null)
            {
                continue;
            }

            object copy = clone.Invoke(blank, null)!;
            property.SetValue(copy, changed);
            Assert.False(blank.Equals(copy), type.Name + "." + property.Name + " does not take part in Equals");
        }
    }

    [Fact]
    public void TwoParsesOfTheSameOrderRowAreEqual()
    {
        var first = Order.Parse(FirstRow("order_book_success.json"), ParseContext.Default);
        var second = Order.Parse(FirstRow("order_book_success.json"), ParseContext.Default);

        Assert.NotSame(first.Raw, second.Raw);
        Assert.Equal(first, second);
        Assert.True(first == second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void AChangedFieldIsNotEqual()
    {
        var order = Order.Parse(FirstRow("order_book_success.json"), ParseContext.Default);

        Assert.NotEqual(order, order with { Tag = "another" });
        Assert.NotEqual(order, order with { Quantity = (order.Quantity ?? 0) + 1 });
    }

    [Fact]
    public void ADifferentRawValueIsNotEqual()
    {
        var a = Order.Parse(Object("{\"norenordno\":\"1\",\"extra\":\"x\"}"), ParseContext.Default);
        var b = Order.Parse(Object("{\"norenordno\":\"1\",\"extra\":\"y\"}"), ParseContext.Default);
        var c = Order.Parse(Object("{\"norenordno\":\"1\",\"extra\":\"x\"}"), ParseContext.Default);

        Assert.NotEqual(a, b);
        Assert.Equal(a, c);
    }

    [Fact]
    public void NestedObjectsListsAndNumbersInRawCompareByContent()
    {
        const string Wire = "{\"norenordno\":\"1\",\"deep\":{\"a\":[1,2.50,{\"b\":null}],\"c\":true}}";
        var a = Order.Parse(Object(Wire), ParseContext.Default);
        var b = Order.Parse(Object(Wire), ParseContext.Default);
        var otherText = Order.Parse(Object(Wire.Replace("2.50", "2.5", StringComparison.Ordinal)), ParseContext.Default);
        var otherOrder = Order.Parse(
            Object(Wire.Replace("[1,2.50", "[2.50,1", StringComparison.Ordinal)), ParseContext.Default);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, otherText);
        Assert.NotEqual(a, otherOrder);
    }

    [Fact]
    public void RawKeysCompareRegardlessOfOrder()
    {
        var a = Order.Parse(Object("{\"norenordno\":\"1\",\"x\":\"1\",\"y\":\"2\"}"), ParseContext.Default);
        var b = Order.Parse(Object("{\"norenordno\":\"1\",\"y\":\"2\",\"x\":\"1\"}"), ParseContext.Default);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void RecordsWithNestedRecordsAndListsCompareByContent()
    {
        var first = Gtt.Parse(FirstRow("pending_gtts_success.json"), ParseContext.Default);
        var second = Gtt.Parse(FirstRow("pending_gtts_success.json"), ParseContext.Default);

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void StreamMessagesCompareByContent()
    {
        const string Wire = "{\"t\":\"tf\",\"e\":\"NSE\",\"tk\":\"2885\",\"lp\":\"101.10\",\"zz\":[1]}";
        StreamMessage a = StreamMessages.Parse(Object(Wire));
        StreamMessage b = StreamMessages.Parse(Object(Wire));
        StreamMessage changed = StreamMessages.Parse(Object(Wire.Replace("101.10", "101.15", StringComparison.Ordinal)));
        StreamMessage otherExtra = StreamMessages.Parse(Object(Wire.Replace("[1]", "[2]", StringComparison.Ordinal)));

        Assert.IsType<TouchlineFeed>(a);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, changed);
        Assert.NotEqual(a, otherExtra);
    }

    [Fact]
    public void UnknownMessagesCompareByContent()
    {
        StreamMessage a = StreamMessages.Parse(Object("{\"t\":\"zz\",\"k\":[1,{\"x\":\"y\"}]}"));
        StreamMessage b = StreamMessages.Parse(Object("{\"t\":\"zz\",\"k\":[1,{\"x\":\"y\"}]}"));
        StreamMessage c = StreamMessages.Parse(Object("{\"t\":\"zz\",\"k\":[1,{\"x\":\"z\"}]}"));

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void AMessageWithANullTypeStillHashesAndCompares()
    {
        var a = new UnknownMessage { T = null! };
        var b = new UnknownMessage { T = null! };

        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal(a, b);
        Assert.NotEqual(a, new UnknownMessage());
    }

    [Fact]
    public void DifferentMessageTypesAreNotEqual()
    {
        StreamMessage feed = StreamMessages.Parse(Object("{\"t\":\"tf\",\"e\":\"NSE\",\"tk\":\"2885\"}"));
        StreamMessage ack = StreamMessages.Parse(Object("{\"t\":\"tk\",\"e\":\"NSE\",\"tk\":\"2885\"}"));

        Assert.NotEqual(feed, ack);
    }

    [Fact]
    public void SlicedOrderResultsCompareTheirListsByContent()
    {
        var a = new SlicedOrderResult(10, [5, 5], ["1", "2"], 10, 0, complete: true, error: null);
        var b = new SlicedOrderResult(10, [5, 5], ["1", "2"], 10, 0, complete: true, error: null);
        var c = new SlicedOrderResult(10, [5, 5], ["1", "3"], 10, 0, complete: true, error: null);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void SlicedOrderResultsCompareTheirErrorByReference()
    {
        var error = new OrderStatusUnknownException("PlaceOrder", "unknown");
        var a = new SlicedOrderResult(10, [5, 5], ["1"], 5, 5, complete: false, error);
        var b = new SlicedOrderResult(10, [5, 5], ["1"], 5, 5, complete: false, error);
        var c = new SlicedOrderResult(
            10, [5, 5], ["1"], 5, 5, complete: false, new OrderStatusUnknownException("PlaceOrder", "unknown"));

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }
}
