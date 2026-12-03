using System.Text;
using TradeSmartOnline.Sdk.Core.Json;

namespace TradeSmartOnline.Sdk.Tests.Unit;

public sealed class JsonReaderTests
{
    [Fact]
    public void NumbersKeepTheirExactText()
    {
        var map = Assert.IsType<OrderedMap>(JsonReader.Parse("""{"a":26111500000123456,"b":1.10,"c":1E+2}"""));

        Assert.Equal(new JsonNumber("26111500000123456"), map["a"]);
        Assert.Equal(new JsonNumber("1.10"), map["b"]);
        Assert.Equal(new JsonNumber("1E+2"), map["c"]);
        Assert.Equal("1.10", ((JsonNumber)map["b"]!).ToString());
    }

    [Fact]
    public void ADuplicateKeyKeepsTheLastValueAtTheFirstKeysPosition()
    {
        var map = Assert.IsType<OrderedMap>(JsonReader.Parse("""{"a":1,"b":2,"a":3}"""));

        Assert.Equal(["a", "b"], map.Keys);
        Assert.Equal(new JsonNumber("3"), map["a"]);
        Assert.Equal(2, map.Count);
    }

    [Fact]
    public void ADuplicateKeyPairKeepsTwo()
    {
        var map = Assert.IsType<OrderedMap>(JsonReader.Parse("""{"a":1,"a":2}"""));

        Assert.Equal(new JsonNumber("2"), Assert.Single(map).Value);
    }

    [Fact]
    public void ObjectsKeepTheirSourceOrder()
    {
        var map = Assert.IsType<OrderedMap>(JsonReader.Parse("""{"z":1,"y":2,"x":3,"w":4}"""));

        Assert.Equal(["z", "y", "x", "w"], map.Keys);
        Assert.Equal(["z", "y", "x", "w"], map.Select(entry => entry.Key));
    }

    [Fact]
    public void EveryValueKindHasItsType()
    {
        var map = Assert.IsType<OrderedMap>(JsonReader.Parse(
            """ {"s":"t\u00e9xt\n","t":true,"f":false,"n":null,"l":[1,"2",[]],"o":{},"e":"\ud83d\ude00"} """));

        Assert.Equal("t\u00e9xt\n", map["s"]);
        Assert.Equal(true, map["t"]);
        Assert.Equal(false, map["f"]);
        Assert.True(map.ContainsKey("n"));
        Assert.Null(map["n"]);
        var list = Assert.IsAssignableFrom<IReadOnlyList<object?>>(map["l"]);
        Assert.Equal(new JsonNumber("1"), list[0]);
        Assert.Equal("2", list[1]);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<object?>>(list[2]));
        Assert.Empty(Assert.IsType<OrderedMap>(map["o"]));
        Assert.Equal("\U0001F600", map["e"]);
    }

    [Fact]
    public void ArraysAreReadOnly()
    {
        object? parsed = JsonReader.Parse("[1,2]");

        var list = Assert.IsAssignableFrom<IList<object?>>(parsed);
        Assert.True(list.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => list.Add(null));
    }

    [Fact]
    public void AMissingKeyIsNotFoundWithoutNamingIt()
    {
        var map = Assert.IsType<OrderedMap>(JsonReader.Parse("""{"a":1}"""));

        Assert.False(map.TryGetValue("secretkey", out _));
        var error = Assert.Throws<KeyNotFoundException>(() => map["secretkey"]);
        Assert.DoesNotContain("secretkey", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"a":"x"}""")]
    [InlineData(" 1 ")]
    [InlineData("\"\"")]
    [InlineData("-0.5e-3")]
    [InlineData("null")]
    public void TopLevelValuesOfEveryKindParse(string json)
    {
        _ = JsonReader.Parse(json);
    }

    public static TheoryData<string> InvalidDocuments() =>
    [
        "[NaN]",
        "[Infinity]",
        "[-Infinity]",
        "[1,]",
        """{"a":1,}""",
        "\"\\ud800\"",
        "\"\\udc00 tail\"",
        "\"\\ud800\\u0041\"",
        "[01]",
        "[1.]",
        "[.5]",
        "[+1]",
        "// comment\n1",
        "/* comment */ 1",
        "",
        "   ",
        "1 2",
        "{\"a\" 1}",
        "{a:1}",
        "['a']",
        "\"raw\u0001control\"",
        "\"bad \\x escape\"",
        "[1",
        "{\"a\":1",
        "tru",
        "[true false]",
    ];

    [Theory]
    [MemberData(nameof(InvalidDocuments))]
    public void InvalidJsonIsRefusedWithAPositionAndNoInput(string json)
    {
        var error = Assert.Throws<JsonParseException>(() => JsonReader.Parse(json));

        Assert.Matches("[0-9]", error.Message);
        Assert.Null(error.InnerException);
        foreach (string token in new[] { "NaN", "Infinity", "comment", "control", "escape", "tru", "ud800", "udc00", "tail" })
        {
            if (json.Contains(token, StringComparison.Ordinal))
            {
                Assert.DoesNotContain(token, error.Message, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void AnErrorMessageNeverHoldsASecretFromTheBody()
    {
        const string Secret = "SYNTHETICSECRET0123";
        string[] bodies =
        [
            $$"""{"susertoken":"{{Secret}}",}""",
            $$"""{"susertoken":"{{Secret}}" "x"}""",
            $$"""{"susertoken":{{Secret}}}""",
            $$"""{"susertoken":"{{Secret}}\ud800"}""",
        ];

        foreach (string body in bodies)
        {
            var error = Assert.Throws<JsonParseException>(() => JsonReader.Parse(body));
            Assert.DoesNotContain(Secret, error.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("susertoken", error.ToString(), StringComparison.Ordinal);
            Assert.Null(error.InnerException);
        }
    }

    [Fact]
    public void Depth512IsAcceptedAnd513IsRefused()
    {
        string deepest = new string('[', 512) + new string(']', 512);
        string tooDeep = new string('[', 513) + new string(']', 513);
        string tooDeepObjects = string.Concat(Enumerable.Repeat("{\"a\":", 513)) + "1" + new string('}', 513);

        _ = JsonReader.Parse(deepest);
        Assert.Throws<JsonParseException>(() => JsonReader.Parse(tooDeep));
        Assert.Throws<JsonParseException>(() => JsonReader.Parse(tooDeepObjects));
    }

    [Fact]
    public void BytesAndTextParseAlike()
    {
        const string Json = """{"a":[1.50,"\u20b9"]}""";

        var fromBytes = Assert.IsType<OrderedMap>(JsonReader.Parse(Encoding.UTF8.GetBytes(Json)));
        var fromText = Assert.IsType<OrderedMap>(JsonReader.Parse(Json));

        Assert.Equal(fromText["a"], fromBytes["a"]);
    }

    [Fact]
    public void InvalidUtf8IsRefused()
    {
        byte[] body = [(byte)'"', 0xC3, 0x28, (byte)'"'];

        var error = Assert.Throws<JsonParseException>(() => JsonReader.Parse(body));
        Assert.Null(error.InnerException);
    }

    // Indexed: xUnit's test-case serialization does not keep a lone surrogate in a string argument.
    private static readonly (string Json, string Expected)[] LoneSurrogates =
    [
        ("\"a\\ud800b\"", "a\ud800b"),
        ("\"\\udc00\"", "\udc00"),
        ("\"x\\ud800\\u0041\\n\\\"\\\\\\/\\b\\f\\r\\t\u00e9\"", "x\ud800A\n\"\\/\b\f\r\t\u00e9"),
        ("\"\\ud83d\\ude00 \\ud83d\"", "\U0001F600 \ud83d"),
    ];

    public static TheoryData<int> LoneSurrogateCases() => [.. Enumerable.Range(0, LoneSurrogates.Length)];

    [Theory]
    [MemberData(nameof(LoneSurrogateCases))]
    public void ALoneSurrogateEscapeIsKeptOnlyWhenAsked(int index)
    {
        (string json, string expected) = LoneSurrogates[index];
        byte[] body = Encoding.UTF8.GetBytes(json);

        Assert.Throws<JsonParseException>(() => JsonReader.Parse(body));
        Assert.Equal(expected, JsonReader.Parse(body, keepLoneSurrogates: true));
    }

    [Fact]
    public void ALoneSurrogateKeyIsKeptOnlyWhenAsked()
    {
        byte[] body = Encoding.UTF8.GetBytes("""{"k\udfff":1}""");

        var map = Assert.IsType<OrderedMap>(JsonReader.Parse(body, keepLoneSurrogates: true));
        Assert.Equal("k\udfff", Assert.Single(map.Keys));
    }

    [Fact]
    public void InvalidUtf8IsRefusedEvenWhenLoneSurrogatesAreKept()
    {
        byte[] body = [(byte)'"', (byte)'\\', (byte)'n', 0xC3, 0x28, (byte)'"'];

        Assert.Throws<JsonParseException>(() => JsonReader.Parse(body, keepLoneSurrogates: true));
    }

    [Fact]
    public void TextWithALoneSurrogateIsRefused()
    {
        Assert.Throws<JsonParseException>(() => JsonReader.Parse("\"a\ud800b\""));
    }
}
