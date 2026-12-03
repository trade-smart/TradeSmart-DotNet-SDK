using System.Collections.ObjectModel;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Models;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>The secret redaction of contract §13.</summary>
public sealed class RedactorTests
{
    private static readonly string[] ContractKeys =
    [
        "authorization", "access_token", "accesstoken", "susertoken", "refresh_token",
        "checksum", "code", "secret_key", "app_key", "password",
    ];

    [Theory]
    // The Authorization header.
    [InlineData("Authorization: Bearer eyJhbGciOi.payload.sig", "Authorization: Bearer ***")]
    [InlineData("header bearer\tabc123 end", "header Bearer *** end")]
    // The token in a JSON body (jData) and in a response.
    [InlineData("""jData={"uid":"AB1","susertoken":"abc123"}""", """jData={"uid":"AB1","susertoken":"***"}""")]
    [InlineData("""{"SUSERTOKEN" : "abc123"}""", """{"SUSERTOKEN" : "***"}""")]
    [InlineData("{'access_token': 'abc123', 'x': 1}", "{'access_token': '***', 'x': 1}")]
    [InlineData("susertoken=abc123&uid=AB1", "susertoken=***&uid=AB1")]
    // The checksum of the session request.
    [InlineData("""{"checksum":"9f86d081884c7d65","code":"c1"}""", """{"checksum":"***","code":"***"}""")]
    [InlineData("checksum=9f86d081884c7d65", "checksum=***")]
    // The auth code in the redirect URL.
    [InlineData("GET /callback?code=AUTH123&state=s1 HTTP/1.1", "GET /callback?code=***&state=s1 HTTP/1.1")]
    [InlineData("https://example.test/cb?state=s1&CODE=AUTH123", "https://example.test/cb?state=s1&CODE=***")]
    // The secret key and the app key.
    [InlineData("secret_key=S3cr3tValue app_key=K1", "secret_key=*** app_key=***")]
    [InlineData("""{"secret_key": "S3cr3tValue"}""", """{"secret_key": "***"}""")]
    // The other keys of the list.
    [InlineData("""{"refresh_token":"r1","accessToken":"a1","password":"p1"}""", """{"refresh_token":"***","accessToken":"***","password":"***"}""")]
    [InlineData("authorization=abc", "authorization=***")]
    // A number, an escaped quote, the other quote, a missing closing quote.
    [InlineData("""{"code": 12345, "x": 1}""", """{"code": ***, "x": 1}""")]
    [InlineData("""{"password": "it's \"quoted\"", "x": 1}""", """{"password": "***", "x": 1}""")]
    [InlineData("""{"susertoken": "abc123""", """{"susertoken": "***""")]
    public void EverySecretIsMasked(string text, string expected)
    {
        Assert.Equal(expected, Redactor.Redact(text));
    }

    [Theory]
    [InlineData("PlaceOrder accepted order_id=26113000000123 in 41 ms")]
    [InlineData("""{"stat":"Ok","norenordno":"26113000000123","prc":"101.10"}""")]
    [InlineData("zipcode=560001 decode=1 barcode: x")]
    [InlineData("Bearer")]
    [InlineData("")]
    [InlineData("the code is in the docs; checksum mismatch")]
    public void TextWithoutSecretsIsUnchanged(string text)
    {
        Assert.Equal(text, Redactor.Redact(text));
    }

    [Fact]
    public void TheKeysAreTheContractListInAnyCase()
    {
        Assert.All(ContractKeys, key =>
        {
            Assert.True(Redactor.IsSensitiveKey(key), key);
            Assert.True(Redactor.IsSensitiveKey(key.ToUpperInvariant()), key);
        });
        Assert.False(Redactor.IsSensitiveKey("jKey"));
        Assert.False(Redactor.IsSensitiveKey("uid"));
        Assert.False(Redactor.IsSensitiveKey("token"));
    }

    [Fact]
    public void ModelRawUsesTheSameKeys()
    {
        var wire = new OrderedMap();
        foreach (string key in ContractKeys)
        {
            wire.Set(key.ToUpperInvariant(), "v");
        }

        wire.Set("uid", "AB1");

        IReadOnlyDictionary<string, object?> raw = ModelSupport.Raw(wire);

        Assert.All(ContractKeys, key => Assert.Equal("***", raw[key.ToUpperInvariant()]));
        Assert.Equal("AB1", raw["uid"]);
    }

    [Fact]
    public void ACutTextIsRedactedFirstAndKeepsSurrogatePairs()
    {
        Assert.Equal("Bearer ***", Redactor.Redact("Bearer abcdefghijklmnop", 10));
        Assert.Equal("ab\U0001F600", Redactor.Redact("ab\U0001F600cd", 3));
        Assert.Equal("short", Redactor.Redact("short", 2000));
    }

    [Fact]
    public void RedactMapMasksKeysAtAnyDepthAndTextValues()
    {
        var inner = new OrderedMap();
        inner.Set("Password", "p1");
        inner.Set("note", "Bearer abc");
        var map = new OrderedMap();
        map.Set("susertoken", null);
        map.Set("nested", inner);
        map.Set("list", new List<object?> { "code=abc", new Dictionary<string, string> { ["checksum"] = "c1" }, 5m });
        map.Set("num", new JsonNumber("101.10"));

        IReadOnlyDictionary<string, object?> output = Redactor.RedactMap(map);

        Assert.Equal(["susertoken", "nested", "list", "num"], output.Keys);
        Assert.Equal("***", output["susertoken"]);
        var nested = (IReadOnlyDictionary<string, object?>)output["nested"]!;
        Assert.Equal("***", nested["Password"]);
        Assert.Equal("Bearer ***", nested["note"]);
        var list = (IReadOnlyList<object?>)output["list"]!;
        Assert.Equal("code=***", list[0]);
        Assert.Equal("***", ((IReadOnlyDictionary<string, object?>)list[1]!)["checksum"]);
        Assert.Equal(5m, list[2]);
        Assert.Equal("101.10", output["num"]);
        Assert.Equal("p1", inner["Password"]);
        Assert.False(output is IDictionary<string, object?>);
        Assert.False(list is IList<object?> { IsReadOnly: false });
    }

    [Fact]
    public void RedactValueShowsAnExceptionAsItsTypeAndRedactedMessage()
    {
        Assert.Equal(
            "InvalidOperationException: failed with Bearer ***",
            Redactor.RedactValue(new InvalidOperationException("failed with Bearer abc")));
    }

    [Fact]
    public void RedactValueOfAStructureTooDeepIsTheFixedText()
    {
        object? value = "leaf";
        for (int i = 0; i < 1200; i++)
        {
            value = new ReadOnlyCollection<object?>([value]);
        }

        Assert.Equal("<response nested too deeply to show>", Redactor.RedactValue(value));
    }

    [Fact]
    public void RedactValueOfAParsedBodyAtTheReaderLimitIsComplete()
    {
        string json = string.Concat(Enumerable.Repeat("[", JsonReader.MaxDepth - 1))
            + "{\"code\":\"abc\"}"
            + string.Concat(Enumerable.Repeat("]", JsonReader.MaxDepth - 1));

        object? output = Redactor.RedactValue(JsonReader.Parse(json));

        for (int i = 0; i < JsonReader.MaxDepth - 1; i++)
        {
            output = Assert.Single((IReadOnlyList<object?>)output!);
        }

        Assert.Equal("***", ((IReadOnlyDictionary<string, object?>)output!)["code"]);
    }

    [Fact]
    public void ALongValueIsMaskedInLinearTime()
    {
        string text = "{\"susertoken\":\"" + new string('a', 600_000) + "\"}";

        Assert.Equal("{\"susertoken\":\"***\"}", Redactor.Redact(text));
    }
}
