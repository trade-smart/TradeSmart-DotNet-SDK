using System.Text;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>Every case of <c>jdata_encoding.json</c>: the REST body, text and bytes (contract §3.2).</summary>
public sealed class JdataEncodingVectorsTests
{
    private const string File = "jdata_encoding.json";

    /// <summary>U+FFFD, which stands for a lone surrogate in a key named by an error.</summary>
    private const char Replacement = (char)0xFFFD;

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        // The pairs in file order; a nested value is the reader's OrderedMap or list, in the file's (wire) order.
        var payload = new OrderedMap();
        foreach (object? pair in (IReadOnlyList<object?>)input["payload"]!)
        {
            var kv = (IReadOnlyList<object?>)pair!;
            payload.Set((string)kv[0]!, kv[1]);
        }

        if (expected.TryGetValue("error", out object? error))
        {
            Assert.Equal("RequestValidationError", error);
            object[][] fields = [.. ((IReadOnlyList<object?>)expected["fields"]!).Select(f => new object[] { f! })];
            var refused = Assert.Throws<RequestValidationException>(() => JData.Encode(payload));
            Assert.Equal(fields, refused.Errors.Select(e => e.Loc.ToArray()));
            Assert.All(refused.Errors, e => Assert.Equal("string_unicode", e.Type));
            return;
        }

        byte[] body = JData.Encode(payload);

        Assert.Equal((string)expected["utf8_hex"]!, Convert.ToHexStringLower(body));
        Assert.Equal((string)expected["body"]!, Encoding.UTF8.GetString(body));
    }

    [Fact]
    public void ALoneSurrogateInAValueIsRefusedNamingTheKeyNotTheValue()
    {
        var payload = new Dictionary<string, object?> { ["uid"] = "TEST123", ["remarks"] = "bad\uD800value" };

        var refused = Assert.Throws<RequestValidationException>(() => JData.Encode(payload));

        Assert.Equal(new[] { new FieldError(["remarks"], "text is not valid UTF-8", "string_unicode") }, refused.Errors);
        Assert.Contains("remarks", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bad", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OneEntryPerOffendingKeySortedIncludingABadKey()
    {
        var payload = new OrderedMap();
        payload.Set("zz", "\uDC00");
        payload.Set("ok", "fine");
        payload.Set("aa", "x\uDBFF");
        payload.Set("k\uD801", "v"); // the key itself cannot be encoded

        var refused = Assert.Throws<RequestValidationException>(() => JData.Encode(payload));

        Assert.Equal(
            new object[][] { ["aa"], ["k" + Replacement], ["zz"] },
            refused.Errors.Select(e => e.Loc.ToArray()));
        Assert.All(refused.Errors, e => Assert.Equal("string_unicode", e.Type));
    }

    [Fact]
    public void ALoneSurrogateInANestedKeyOrDeepValueNamesOnlyItsTopLevelKeyOnce()
    {
        var nested = new OrderedMap();
        nested.Set("re\uD800marks", "fine");
        var leg1 = new OrderedMap();
        leg1.Set("d", "\uDFFF");
        var leg2 = new OrderedMap();
        leg2.Set("d", new object?[] { "x\uD800" });
        var payload = new OrderedMap();
        payload.Set("uid", "TEST123");
        payload.Set("place_order_params", nested);
        payload.Set("oivariable", new object?[] { leg1, leg2 });

        var refused = Assert.Throws<RequestValidationException>(() => JData.Encode(payload));

        Assert.Equal(new object[][] { ["oivariable"], ["place_order_params"] }, refused.Errors.Select(e => e.Loc.ToArray()));
    }

    public static TheoryData<string> NotWireValues() =>
    [
        "nested_null", "null_item", "number", "boolean", "top_level_null", "top_level_number", "cyclic_list",
    ];

    [Theory]
    [MemberData(nameof(NotWireValues))]
    public void ANullOrAnotherTypeAtAnyDepthIsAProgrammingErrorNamingTheTopLevelKey(string kind)
    {
        var leg = new OrderedMap();
        leg.Set("prc", null);
        var cyclic = new List<object?>();
        cyclic.Add(cyclic);
        object? value = kind switch
        {
            "nested_null" => leg,
            "null_item" => new object?[] { "x", null },
            "number" => new object?[] { new Dictionary<string, object?> { ["d"] = 5L } },
            "boolean" => new Dictionary<string, object?> { ["flag"] = true },
            "top_level_null" => null,
            "top_level_number" => 101.5m,
            "cyclic_list" => cyclic,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var payload = new Dictionary<string, object?> { ["the_key"] = value };

        var error = Assert.Throws<ArgumentException>(() => JData.Encode(payload));

        Assert.Contains("the_key", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("101.5", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANullIsRefusedEvenWhenAnotherKeyHoldsALoneSurrogate()
    {
        var payload = new OrderedMap();
        payload.Set("remarks", "bad\uD800");
        payload.Set("prc", null);

        Assert.Throws<ArgumentException>(() => JData.Encode(payload));
    }

    [Fact]
    public void TheDepthLimitIsAHundredNestedContainers()
    {
        object deepest = "x";
        for (int i = 0; i < JData.MaxDepth; i++)
        {
            deepest = new object?[] { deepest };
        }

        Assert.NotEmpty(JData.Encode(new Dictionary<string, object?> { ["k"] = deepest }));

        object tooDeep = new object?[] { deepest };
        var error = Assert.Throws<ArgumentException>(
            () => JData.Encode(new Dictionary<string, object?> { ["k"] = tooDeep }));
        Assert.Contains("k", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AValidSurrogatePairIsSentAsUtf8()
    {
        byte[] body = JData.Encode(new Dictionary<string, object?> { ["remarks"] = "\U0001F600" });

        Assert.Equal("6a446174613d7b2272656d61726b73223a22f09f9880227d", Convert.ToHexStringLower(body));
    }

    [Fact]
    public void EveryControlCharacterHasItsExactEscape()
    {
        var text = new StringBuilder();
        for (char c = '\0'; c < ' '; c++)
        {
            text.Append(c);
        }

        string body = Encoding.UTF8.GetString(JData.Encode(new Dictionary<string, object?> { ["k"] = text.ToString() }));

        Assert.Equal(
            "jData={\"k\":\"\\u0000\\u0001\\u0002\\u0003\\u0004\\u0005\\u0006\\u0007\\b\\t\\n\\u000b\\f\\r\\u000e\\u000f"
            + "\\u0010\\u0011\\u0012\\u0013\\u0014\\u0015\\u0016\\u0017\\u0018\\u0019\\u001a\\u001b\\u001c\\u001d\\u001e\\u001f\"}",
            body);
    }

    [Fact]
    public void ReadOnlyListsOfStringsAndNestedDictionariesAreAccepted()
    {
        var payload = new Dictionary<string, object?>
        {
            ["tags"] = new List<string> { "a", "b" },
            ["params"] = new Dictionary<string, object?> { ["x"] = "1" },
        };

        Assert.Equal(
            "jData={\"tags\":[\"a\",\"b\"],\"params\":{\"x\":\"1\"}}",
            Encoding.UTF8.GetString(JData.Encode(payload)));
    }
}
