using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Wire;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>success_words.json</c> (contract §4.2.1): each body classified as a reply to its endpoint with
/// that endpoint's success words (<c>allow_empty</c> false, state-changing as the endpoint is), plus the letter-case
/// rules around them (Python's <c>casefold()</c> on both sides, nothing trimmed).
/// </summary>
public sealed class SuccessWordsVectorsTests
{
    private const string File = "success_words.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        string endpoint = (string)input["endpoint"]!;
        int status = NotOkClassificationVectorsTests.Status(input);

        Classified result = Classifier.Classify(
            endpoint,
            status,
            (string)input["body"]!,
            RequestNames.Canonical(endpoint).StateChanging,
            NotOkClassificationVectorsTests.ExpectOf(input),
            allowEmpty: false,
            retryAfter: null);

        NotOkClassificationVectorsTests.AssertOutcome(result, expected, endpoint, status);
    }

    /// <summary>
    /// The documented cancel word is no longer a success (owner decision 2026-11-18), in any case fold either: Python's
    /// <c>casefold()</c> spells it with the sharp s, the capital sharp s or the long s, and every spelling is unknown.
    /// </summary>
    [Theory]
    [InlineData("Oi delete success")]
    [InlineData("Oi delete succeß")]
    [InlineData("OI DELETE SUCCEẞ")]
    [InlineData("Oi delete ſuccess")]
    public void TheDocumentedCancelWordIsUnknownInAnyFold(string stat)
    {
        foreach (string endpoint in new[] { "CancelGTTOrder", "CancelOCOOrder" })
        {
            Classified result = Classifier.Classify(
                endpoint, 200, "{\"stat\":\"" + stat + "\",\"al_id\":\"1\"}", true, Expect.Object);
            Assert.IsType<OrderStatusUnknownException>(NotOkClassificationVectorsTests.Failure(result));
        }
    }

    [Fact]
    public void FoldMatchesPythonCasefoldForAsciiResults()
    {
        Assert.Equal("ss", SuccessWords.Fold("ß"));
        Assert.Equal("ss", SuccessWords.Fold("ẞ"));
        Assert.Equal("s", SuccessWords.Fold("ſ"));
        Assert.Equal("k", SuccessWords.Fold("\u212A"));
        Assert.Equal("ffifflstst", SuccessWords.Fold("ﬃﬄﬅﬆ"));
        Assert.Equal("fffifl", SuccessWords.Fold("ﬀﬁﬂ"));
        Assert.Equal("oi created", SuccessWords.Fold("OI CREATED"));
        Assert.Equal("İı", SuccessWords.Fold("İı"));
    }

    /// <summary>
    /// Every endpoint with a success word of its own is a state-changing name of <see cref="RequestNames"/>, so the two
    /// tables cannot drift apart (a write's own word on a name never classified as state-changing would be dead).
    /// </summary>
    [Fact]
    public void EveryEndpointWithItsOwnWordIsStateChanging()
    {
        Assert.Equal(9, SuccessWords.EndpointsWithOwnWords.Count());
        Assert.All(SuccessWords.EndpointsWithOwnWords, endpoint => Assert.True(RequestNames.IsStateChanging(endpoint), endpoint));
    }

    /// <summary><c>Invalid Oi</c> folds as Python's <c>casefold()</c> too, and only on the four names.</summary>
    [Fact]
    public void InvalidOiIsARejectionOnTheModifyAndCancelNamesOnly()
    {
        foreach (string endpoint in new[] { "ModifyGTTOrder", "CancelGTTOrder", "ModifyOCOOrder", "CancelOCOOrder" })
        {
            Classified result = Classifier.Classify(
                endpoint, 200, """{"stat":"INVALID OI","request_time":"10:00:00 18-11-2026"}""", true, Expect.Object);
            var error = Assert.IsType<OrderRejectedException>(NotOkClassificationVectorsTests.Failure(result));
            Assert.Equal("Invalid Oi", error.Message);
            Assert.Equal("INVALID OI", error.Emsg);
            Assert.Equal("10:00:00 18-11-2026", error.RequestTime);
        }

        foreach (string endpoint in new[] { "PlaceOCOOrder", "PlaceGTTOrder", "CancelOrder" })
        {
            Classified result = Classifier.Classify(endpoint, 200, """{"stat":"Invalid Oi"}""", true, Expect.Object);
            Assert.IsType<OrderStatusUnknownException>(NotOkClassificationVectorsTests.Failure(result));
        }

        Assert.True(SuccessWords.IsFailureWord("ModifyOCOOrder", "invalid oi"));
        Assert.False(SuccessWords.IsFailureWord("ModifyOCOOrder", "Invalid Oi "));
        Assert.False(SuccessWords.IsFailureWord("ModifyOCOOrder", false));
        Assert.False(SuccessWords.IsFailureWord("PlaceOCOOrder", "Invalid Oi"));
    }

    /// <summary>Characters whose Python case fold is not ASCII never spell an ASCII word.</summary>
    [Theory]
    [InlineData("Oi creatеd")] // a Cyrillic e
    [InlineData("Oı created")]
    [InlineData("Ｏi created")]
    [InlineData("O\u0130 created")]
    public void OtherUnicodeVariantsAreUnknown(string stat)
    {
        Classified result = Classifier.Classify(
            "PlaceGTTOrder", 200, "{\"stat\":\"" + stat + "\",\"al_id\":\"26111200000010\"}", true, Expect.Object);

        Assert.IsType<OrderStatusUnknownException>(NotOkClassificationVectorsTests.Failure(result));
    }

    [Fact]
    public void AnAlertWordWithANonStringEmsgIsUnknown()
    {
        foreach (string emsg in new[] { "0", "false", "[]", "{}", "\" x \"" })
        {
            Classified result = Classifier.Classify(
                "PlaceOCOOrder", 200, "{\"stat\":\"OI created\",\"al_id\":\"1\",\"emsg\":" + emsg + "}", true, Expect.Object);
            Assert.IsType<OrderStatusUnknownException>(NotOkClassificationVectorsTests.Failure(result));
        }

        Assert.IsType<Classified.Ok>(Classifier.Classify(
            "PlaceOCOOrder", 200, """{"stat":"OI created","al_id":"1","emsg":null}""", true, Expect.Object));
        Assert.IsType<Classified.Ok>(Classifier.Classify(
            "PlaceOCOOrder", 200, "{\"stat\":\"OI created\",\"al_id\":\"1\",\"emsg\":\" \\u0085\"}", true, Expect.Object));
    }

    [Fact]
    public void AnAlertWordOnAListRequestIsUnknownNotAParseError()
    {
        Classified result = Classifier.Classify(
            "PlaceGTTOrder", 200, """{"stat":"Oi created","al_id":"1"}""", true, Expect.List);

        Assert.IsType<OrderStatusUnknownException>(NotOkClassificationVectorsTests.Failure(result));
    }

    [Fact]
    public void AnOkObjectOnAStateChangingListRequestIsUnknownAndOnAReadAParseError()
    {
        Assert.IsType<OrderStatusUnknownException>(NotOkClassificationVectorsTests.Failure(
            Classifier.Classify("PlaceMultiOrder", 200, """{"stat":"Ok"}""", true, Expect.List)));
        Assert.IsType<ResponseParseException>(NotOkClassificationVectorsTests.Failure(
            Classifier.Classify("OrderBook", 200, """{"stat":"Ok"}""", false, Expect.List)));
    }

    [Fact]
    public void NoDataOnAnAlertWriteIsARejectionEvenWhenEmptyIsAllowed()
    {
        Classified result = Classifier.Classify(
            "PlaceGTTOrder", 200, """{"stat":"Not_Ok","emsg":"no data"}""", true, Expect.Object, true, null);

        Assert.IsType<OrderRejectedException>(NotOkClassificationVectorsTests.Failure(result));
    }

    [Fact]
    public void TheWordsAndTheAckField()
    {
        Assert.True(SuccessWords.IsSuccess("PlaceGTTOrder", "oI CrEaTeD"));
        Assert.False(SuccessWords.IsSuccess("ModifyGTTOrder", "Oi created"));
        Assert.True(SuccessWords.IsSuccess("PlaceIceBergOrder", "true"));
        Assert.False(SuccessWords.IsSuccess("PlaceIceBergOrder", "True"));
        Assert.False(SuccessWords.IsSuccess("PlaceIceBergOrder", true));
        Assert.True(SuccessWords.IsSuccess("Limits", "Ok"));
        Assert.False(SuccessWords.IsSuccess("Limits", "ok"));
        Assert.False(SuccessWords.IsSuccess("Limits", null));
        Assert.True(SuccessWords.IsSuccess("CancelGTTOrder", "OI deleted"));
        Assert.False(SuccessWords.IsSuccess("CancelGTTOrder", "Oi delete success"));
        Assert.True(SuccessWords.IsSuccess("PlaceOCOOrder", "oi CREATED"));
        Assert.True(SuccessWords.IsSuccess("CancelOCOOrder", "OI deleted"));
        Assert.False(SuccessWords.IsSuccess("CancelOCOOrder", "OI replaced"));
        Assert.Equal("al_id", SuccessWords.AckField("CancelGTTOrder"));
        Assert.Equal("al_id", SuccessWords.AckField("ModifyOCOOrder"));
        Assert.Null(SuccessWords.AckField("PlaceIceBergOrder"));
        Assert.True(SuccessWords.HasOwnWords("ModifyIceBergOrder"));
        Assert.True(SuccessWords.HasOwnWords("CancelOCOOrder"));
        Assert.False(SuccessWords.HasOwnWords("PlaceOrder"));
        Assert.Equal("pending_gtts()", SuccessWords.CheckHint("PlaceOCOOrder"));
        Assert.Equal("pending_gtts()", SuccessWords.CheckHint("CancelGTTOrder"));
        Assert.Equal("orders()", SuccessWords.CheckHint("PlaceIceBergOrder"));
    }

    /// <summary>One source of truth: the request-name data reads the classifier's table.</summary>
    [Fact]
    public void RequestNamesReadTheSameTable()
    {
        foreach (string endpoint in new[]
        {
            "PlaceGTTOrder", "ModifyGTTOrder", "CancelGTTOrder", "PlaceOCOOrder", "ModifyOCOOrder", "CancelOCOOrder",
            "PlaceIceBergOrder", "ModifyIceBergOrder", "CancelIceBergOrder", "PlaceOrder", "Limits",
        })
        {
            CanonicalName canonical = RequestNames.Canonical(endpoint);
            Assert.Equal(SuccessWords.StatsOf(endpoint), canonical.SuccessStats);
            Assert.Equal(SuccessWords.AckField(endpoint), canonical.AckField);
        }
    }
}
