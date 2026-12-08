using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>request_names.json</c> (contract §2.5) at the wire layer: the canonical name, the state-changing
/// flag (the caller's flag or a state-changing name), the rate group, the success words and required ack field as
/// data, the refused names, and the body the encoder writes for the payload as the client's <c>Request()</c> turns it
/// into wire strings (<c>uid</c> appended when absent; a <see langword="null"/> is a programming error). The same file
/// runs through <c>Request()</c> itself once the client exists.
/// </summary>
public sealed class RequestNamesVectorsTests
{
    private const string File = "request_names.json";
    private const string ClientId = "TEST123";

    private static readonly string[] StateChangingNames =
    [
        "PlaceOrder", "PlaceMultiOrder", "ModifyOrder", "CancelOrder", "ExitSNOOrder", "GenAcsTok", "PlaceGTTOrder",
        "ModifyGTTOrder", "CancelGTTOrder", "PlaceOCOOrder", "ModifyOCOOrder", "CancelOCOOrder", "PlaceIceBergOrder",
        "ModifyIceBergOrder", "CancelIceBergOrder",
    ];

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        string endpoint = (string)input["endpoint"]!;
        expected.TryGetValue("error", out object? error);

        if ("ConfigurationError".Equals(error))
        {
            var refused = Assert.Throws<ConfigurationException>(() => RequestNames.Canonical(endpoint));
            string trimmed = endpoint.Trim().Trim('/').Trim();
            if (trimmed.Length > 0)
            {
                Assert.DoesNotContain(trimmed, refused.Message, StringComparison.Ordinal);
            }

            return;
        }

        CanonicalName canonical = RequestNames.Canonical(endpoint);
        OrderedMap payload = WirePayload((IReadOnlyList<object?>)input["payload"]!);
        if ("TypeError".Equals(error))
        {
            Assert.Throws<ArgumentException>(() => JData.Encode(payload));
            return;
        }

        Assert.Null(error);
        Assert.Equal(false, expected["allow_empty"]);
        Assert.Equal(expected["endpoint"], canonical.Endpoint);
        bool callerFlag = (bool)input["state_changing"]!;
        Assert.Equal(expected["state_changing"], callerFlag || canonical.StateChanging);
        Assert.Equal(expected["rate_group"], canonical.RateGroup);
        Assert.Equal(expected["requires_ack_id"], canonical.AckField);
        Assert.Equal(
            ((IReadOnlyList<object?>)expected["success_stats"]!).Cast<string>(),
            canonical.SuccessStats);
        Assert.Equal(expected["body"], Encoding.UTF8.GetString(JData.Encode(payload)));
    }

    [Fact]
    public void OnlyTheFifteenWritesAreStateChangingByName()
    {
        foreach (string name in StateChangingNames)
        {
            Assert.Equal(
                new CanonicalName(
                    name,
                    true,
                    name is "PlaceOrder" or "PlaceMultiOrder" or "ModifyOrder" or "CancelOrder" or "ExitSNOOrder" ? RequestNames.OrdersGroup : null),
                RequestNames.Canonical(name.ToLowerInvariant()));
        }

        Assert.False(RequestNames.Canonical("GetQuotes").StateChanging);
        Assert.Equal(new CanonicalName("TPSeries", false, "tpseries"), RequestNames.Canonical("tpseries"));
        Assert.Equal(new CanonicalName("GetOptionChain", false, "option_chain"), RequestNames.Canonical("GETOPTIONCHAIN"));
        Assert.Equal(new CanonicalName("limits", false, null), RequestNames.Canonical("limits"));
    }

    [Fact]
    public void SuccessWordsAndAckFieldAreDataPerName()
    {
        Assert.Equal(["Oi created"], RequestNames.Canonical("placegttorder").SuccessStats);
        Assert.Equal(["Oi replaced"], RequestNames.Canonical("modifygttorder").SuccessStats);
        Assert.Equal(["OI deleted"], RequestNames.Canonical("cancelgttorder").SuccessStats);
        Assert.Equal(["OI created"], RequestNames.Canonical("placeocoorder").SuccessStats);
        Assert.Equal(["OI replaced"], RequestNames.Canonical("modifyocoorder").SuccessStats);
        Assert.Equal(["OI deleted"], RequestNames.Canonical("cancelocoorder").SuccessStats);
        Assert.Equal(["true"], RequestNames.Canonical("placeicebergorder").SuccessStats);
        Assert.Equal(["Ok"], RequestNames.Canonical("PlaceOrder").SuccessStats);
        Assert.Equal(["Ok"], RequestNames.Canonical("Limits").SuccessStats);
        Assert.Equal("al_id", RequestNames.Canonical("CancelOCOOrder").AckField);
        Assert.Null(RequestNames.Canonical("CancelIceBergOrder").AckField);
        Assert.Null(RequestNames.Canonical("PlaceOrder").AckField);
    }

    [Fact]
    public void PythonWhitespaceIsTrimmedBeforeTheSlashes()
    {
        // U+0085 and U+00A0 are whitespace for Python's str.strip().
        Assert.Equal("PlaceOrder", RequestNames.Canonical(" /placeorder/\u0085").Endpoint);
        Assert.Equal("PlaceOrder", RequestNames.Canonical(" placeorder\u001F").Endpoint);
        // Slashes are trimmed once, after the whitespace: a space inside them stays and is refused.
        Assert.Throws<ConfigurationException>(() => RequestNames.Canonical("/ PlaceOrder /"));
        Assert.Equal("Limits", RequestNames.Canonical("//Limits//").Endpoint);
    }

    [Fact]
    public void ANonAsciiLetterThatFoldsToAKnownNameIsRefused()
    {
        // The Kelvin sign folds to 'k' in some case-insensitive comparisons; it is not an ASCII letter.
        Assert.Throws<ConfigurationException>(() => RequestNames.Canonical("GenAcsToK"));
        Assert.Throws<ConfigurationException>(() => RequestNames.Canonical("placeorderı"));
    }

    [Fact]
    public void ANullNameIsAProgrammingError() =>
        Assert.Throws<ArgumentNullException>(() => RequestNames.Canonical(null!));

    /// <summary>
    /// The vector payload as the client's <c>Request()</c> turns it into wire strings: booleans <c>Yes</c>/<c>No</c>, a
    /// JSON integer through <see cref="long"/> and any other number through <see cref="double"/> (what a caller
    /// writes as a literal), both via <see cref="PriceText"/>; then <c>uid</c> appended when absent. Nested values
    /// are kept; a <see langword="null"/> stays for the encoder to refuse.
    /// </summary>
    private static OrderedMap WirePayload(IReadOnlyList<object?> pairs)
    {
        var payload = new OrderedMap();
        foreach (object? pair in pairs)
        {
            var kv = (IReadOnlyList<object?>)pair!;
            string key = (string)kv[0]!;
            object? value = kv[1] switch
            {
                bool flag => flag ? "Yes" : "No",
                JsonNumber number when number.Text.All(c => char.IsAsciiDigit(c) || c == '-') =>
                    PriceText.Of(long.Parse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), key),
                JsonNumber number =>
                    PriceText.Of(double.Parse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture), key),
                var other => other,
            };
            payload.Set(key, value);
        }

        if (!payload.ContainsKey("uid"))
        {
            payload.Set("uid", ClientId);
        }

        return payload;
    }
}
