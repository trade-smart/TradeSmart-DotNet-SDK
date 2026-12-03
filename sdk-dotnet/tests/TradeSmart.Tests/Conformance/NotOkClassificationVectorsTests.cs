using System.Globalization;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>not_ok_classification.json</c> (contract §4.2, §4.3): the HTTP status, <c>stat</c> / <c>emsg</c>
/// and the endpoint kind decide the error type (with its <c>emsg</c> and message) or the returned body, plus the
/// classifier's own rules around them (<c>Retry-After</c>, the empty signal, depth, the authentication words, the
/// check hint, redaction and a leading byte-order mark).
/// </summary>
public sealed class NotOkClassificationVectorsTests
{
    private const string File = "not_ok_classification.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        string endpoint = (string)input["endpoint"]!;
        int status = Status(input);

        Classified result = Classifier.Classify(
            endpoint,
            status,
            (string)input["body"]!,
            (bool)input["state_changing"]!,
            ExpectOf(input),
            (bool)input["allow_empty"]!,
            retryAfter: null);

        AssertOutcome(result, expected, endpoint, status);
    }

    [Fact]
    public void RetryAfterIsKeptOnARateLimitFromNotOk()
    {
        Classified result = Classifier.Classify(
            "Limits", 429, """{"stat":"Not_Ok","emsg":"Too many requests"}""", false, Expect.Object, false,
            TimeSpan.FromSeconds(3));

        var error = Assert.IsType<RateLimitException>(Failure(result));
        Assert.Equal(TimeSpan.FromSeconds(3), error.RetryAfter);
    }

    [Fact]
    public void RetryAfterIsKeptOnARateLimitFromTheStatusClass()
    {
        Classified result = Classifier.Classify(
            "Limits", 429, "slow down", false, Expect.Object, false, TimeSpan.FromMilliseconds(1500));

        var error = Assert.IsType<RateLimitException>(Failure(result));
        Assert.Equal(TimeSpan.FromMilliseconds(1500), error.RetryAfter);
        Assert.Equal("Limits failed: HTTP 429", error.Message);
        Assert.Equal("slow down", error.Raw);
    }

    [Fact]
    public void WithoutRetryAfterTheRateLimitHasNone()
    {
        var error = Assert.IsType<RateLimitException>(
            Failure(Classifier.Classify("Limits", 429, "slow down", false, Expect.Object)));
        Assert.Null(error.RetryAfter);
    }

    [Fact]
    public void TheShortFormNeverAllowsEmpty()
    {
        Classified result = Classifier.Classify(
            "Positions", 200, """{"stat":"Not_Ok","emsg":"no data"}""", false, Expect.List);

        Assert.IsType<ApiException>(Failure(result));
    }

    [Fact]
    public void NoDataIsTheEmptySignal()
    {
        Classified result = Classifier.Classify(
            "Positions", 200, """{"stat":"Not_Ok","emsg":"no data"}""", false, Expect.List, true, null);

        Assert.IsType<Classified.Empty>(result);
    }

    [Fact]
    public void ABareEmptyListIsReturnedAsAList()
    {
        Classified result = Classifier.Classify("Positions", 200, "[]", false, Expect.List, true, null);

        var ok = Assert.IsType<Classified.Ok>(result);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<object?>>(ok.Body));
    }

    /// <summary>A body too deep for the parser counts as not valid JSON (§4.2, rows 1 to 3).</summary>
    [Fact]
    public void ABodyTooDeepToParseIsNotJson()
    {
        string deep = new string('[', 2000) + new string(']', 2000);

        Assert.IsType<OrderStatusUnknownException>(
            Failure(Classifier.Classify("PlaceOrder", 200, deep, true, Expect.Object)));
        Assert.IsType<ResponseParseException>(
            Failure(Classifier.Classify("Limits", 200, deep, false, Expect.Object)));
        Assert.IsType<ServerException>(Failure(Classifier.Classify("Limits", 503, deep, false, Expect.Object)));
    }

    /// <summary>
    /// Python's <c>re.IGNORECASE</c>: the dotless i, the dotted capital I and the long s match <c>i</c> and <c>s</c>
    /// of the authentication words.
    /// </summary>
    [Theory]
    [InlineData("ınvalİd SESSION")]
    [InlineData("Invalid ſeſſion")]
    [InlineData("SESSION EXPIRED")]
    [InlineData("error: Invalid Acct Id given")]
    public void TheAuthenticationWordsIgnoreCaseAsPythonDoes(string emsg)
    {
        Classified result = Classifier.Classify(
            "Limits", 200, "{\"stat\":\"Not_Ok\",\"emsg\":\"" + emsg + "\"}", false, Expect.Object);

        var error = Assert.IsType<AuthenticationException>(Failure(result));
        Assert.Equal(emsg, error.Emsg);
    }

    [Theory]
    [InlineData("Ｉnvalid session")] // a full-width I: its Python fold is not ASCII
    [InlineData("invalid  session")]
    public void OtherSpellingsAreNotAuthenticationWords(string emsg)
    {
        Classified result = Classifier.Classify(
            "Limits", 200, "{\"stat\":\"Not_Ok\",\"emsg\":\"" + emsg + "\"}", false, Expect.Object);

        Assert.IsType<ApiException>(Failure(result));
    }

    [Fact]
    public void AnUnknownOutcomeNamesTheReadToCheck()
    {
        Assert.Contains("orders()", Failure(Classifier.Classify("PlaceOrder", 200, "oops", true, Expect.Object)).Message, StringComparison.Ordinal);
        Assert.Contains(
            "pending_gtts()",
            Failure(Classifier.Classify("PlaceGTTOrder", 200, "oops", true, Expect.Object)).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "pending_gtts()",
            Failure(Classifier.Classify("CancelOCOOrder", 200, "oops", true, Expect.Object)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownOutcomeKeepsTheStatusAndTheRedactedBody()
    {
        var error = Assert.IsType<OrderStatusUnknownException>(
            Failure(Classifier.Classify("PlaceOrder", 502, """{"susertoken":"SYNTHSECRET"}""", true, Expect.Object)));

        Assert.Equal("PlaceOrder", error.Endpoint);
        Assert.Equal(502, error.HttpStatus);
        Assert.NotNull(error.Body);
        Assert.DoesNotContain("SYNTHSECRET", error.Body, StringComparison.Ordinal);
        Assert.Equal(
            "PlaceOrder: order status unknown: unexpected response shape (HTTP 502); the request may have been "
            + "executed, check orders() before retrying",
            error.Message);
    }

    [Fact]
    public void ARejectionKeepsTheParsedBodyRedacted()
    {
        var error = Assert.IsType<OrderRejectedException>(Failure(Classifier.Classify(
            "PlaceOrder",
            200,
            """{"stat":"Not_Ok","emsg":"RMS rejected","susertoken":"SYNTHSECRET","request_time":"10:00:00 01-01-2026"}""",
            true,
            Expect.Object)));

        var raw = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(error.Raw);
        Assert.Equal("***", raw["susertoken"]);
        Assert.Equal("RMS rejected", raw["emsg"]);
        Assert.Equal("10:00:00 01-01-2026", error.RequestTime);
        Assert.Equal("PlaceOrder failed: RMS rejected", error.Message);
    }

    [Fact]
    public void AParseErrorKeepsTheRedactedBody()
    {
        var error = Assert.IsType<ResponseParseException>(
            Failure(Classifier.Classify("Limits", 200, "susertoken=SYNTHSECRET", false, Expect.Object)));

        Assert.DoesNotContain("SYNTHSECRET", error.Body, StringComparison.Ordinal);
        Assert.Equal("Limits: response is not valid JSON", error.Message);
    }

    [Fact]
    public void ALoneSurrogateEscapeIsNotJson()
    {
        Assert.IsType<OrderStatusUnknownException>(
            Failure(Classifier.Classify("PlaceOrder", 200, """{"stat":"Ok","x":"\ud800"}""", true, Expect.Object)));
    }

    /// <summary>
    /// A body starting with a byte-order mark (U+FEFF, the decoded <c>EF BB BF</c>) is not JSON, as in Python (httpx
    /// keeps it in the text and <c>json.loads</c> refuses it) and Java: a read is a parse error, a write unknown.
    /// </summary>
    [Fact]
    public void ALeadingByteOrderMarkIsNotJson()
    {
        const string Body = "﻿{\"stat\":\"Ok\",\"norenordno\":\"1\"}";

        var read = Assert.IsType<ResponseParseException>(Failure(Classifier.Classify("Limits", 200, Body, false, Expect.Object)));
        Assert.Equal("Limits: response is not valid JSON", read.Message);
        var write = Assert.IsType<OrderStatusUnknownException>(
            Failure(Classifier.Classify("PlaceOrder", 200, Body, true, Expect.Object)));
        Assert.StartsWith("PlaceOrder: order status unknown: response is not valid JSON (HTTP 200)", write.Message, StringComparison.Ordinal);
        Assert.False(Classifier.Parse(Body).IsJson);
    }

    [Fact]
    public void ThreeHundredIsNotAStatusClass()
    {
        var error = Assert.IsType<ResponseParseException>(
            Failure(Classifier.Classify("Limits", 302, "<html>moved</html>", false, Expect.Object)));
        Assert.Equal(302, error.HttpStatus);
    }

    // ---- shared by SuccessWordsVectorsTests ----

    internal static int Status(OrderedMap input) =>
        int.Parse(((JsonNumber)input["http_status"]!).Text, NumberStyles.None, CultureInfo.InvariantCulture);

    internal static Expect ExpectOf(OrderedMap input) => (string)input["expect"]! switch
    {
        "object" => Expect.Object,
        "list" => Expect.List,
        string other => throw new InvalidDataException("unknown expect " + other),
    };

    /// <summary>
    /// Checks a classification against a vector's <c>expected</c>: <c>returns</c> (the empty signal counts as
    /// <c>[]</c>) or <c>error</c> (the exact type, the contract's <c>Error</c> suffix read as <c>Exception</c> and
    /// <c>APIError</c> as <c>ApiException</c>), plus <c>emsg</c> and <c>message</c> when given.
    /// </summary>
    internal static void AssertOutcome(Classified result, OrderedMap expected, string endpoint, int status)
    {
        if (expected.TryGetValue("returns", out object? returns))
        {
            if (result is Classified.Empty)
            {
                Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<object?>>(returns));
                return;
            }

            var ok = Assert.IsType<Classified.Ok>(result);
            Assert.True(JsonValues.Equal(returns, ok.Body), "the returned body differs from the vector");
            return;
        }

        TradeSmartException error = Failure(result);
        Assert.Equal(ExceptionName((string)expected["error"]!), error.GetType().Name);
        Assert.Null(error.InnerException);
        switch (error)
        {
            case ApiException api:
                Assert.Equal(endpoint, api.Endpoint);
                Assert.Equal(status, api.HttpStatus);
                Assert.NotNull(api.Raw);
                if (expected.TryGetValue("emsg", out object? emsg))
                {
                    Assert.Equal(emsg, api.Emsg);
                }

                if (expected.TryGetValue("message", out object? message))
                {
                    Assert.Equal(message, api.Message);
                }

                break;
            case OrderStatusUnknownException unknown:
                Assert.Equal(endpoint, unknown.Endpoint);
                Assert.Equal(status, unknown.HttpStatus);
                Assert.NotNull(unknown.Body);
                break;
            default:
                var parse = Assert.IsType<ResponseParseException>(error);
                Assert.Equal(endpoint, parse.Endpoint);
                Assert.Equal(status, parse.HttpStatus);
                break;
        }
    }

    internal static TradeSmartException Failure(Classified result) => Assert.IsType<Classified.Failed>(result).Error;

    private static string ExceptionName(string contractName) =>
        contractName == "APIError" ? "ApiException" : contractName[..^"Error".Length] + "Exception";
}
