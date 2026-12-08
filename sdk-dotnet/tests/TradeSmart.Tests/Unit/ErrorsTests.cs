using System.Reflection;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>The exception hierarchy of contract §4.1 and its §13 redaction.</summary>
public sealed class ErrorsTests
{
    /// <summary>Each class of contract §4.1 with its parent.</summary>
    private static readonly (Type Type, Type Parent)[] Hierarchy =
    [
        (typeof(TradeSmartException), typeof(Exception)),
        (typeof(ConfigurationException), typeof(TradeSmartException)),
        (typeof(KeyFileException), typeof(ConfigurationException)),
        (typeof(RequestValidationException), typeof(TradeSmartException)),
        (typeof(SubscriptionLimitException), typeof(TradeSmartException)),
        (typeof(TransportException), typeof(TradeSmartException)),
        (typeof(NetworkException), typeof(TransportException)),
        (typeof(RequestTimeoutException), typeof(TransportException)),
        (typeof(OrderStatusUnknownException), typeof(TradeSmartException)),
        (typeof(ApiException), typeof(TradeSmartException)),
        (typeof(AuthenticationException), typeof(ApiException)),
        (typeof(RateLimitException), typeof(ApiException)),
        (typeof(NotFoundException), typeof(ApiException)),
        (typeof(ServerException), typeof(ApiException)),
        (typeof(OrderRejectedException), typeof(ApiException)),
        (typeof(PriceBandException), typeof(OrderRejectedException)),
        (typeof(ResponseParseException), typeof(TradeSmartException)),
    ];

    public static TheoryData<Type, Type> Parents => new(Hierarchy);

    private static Type[] PublicExceptionTypes =>
        [.. typeof(TradeSmartException).Assembly.GetExportedTypes().Where(type => typeof(Exception).IsAssignableFrom(type))];

    [Theory]
    [MemberData(nameof(Parents))]
    public void EachClassHasTheParentOfTheContract(Type type, Type parent)
    {
        Assert.Equal(parent, type.BaseType);
    }

    [Fact]
    public void ThePublicExceptionsAreExactlyTheContractClasses()
    {
        string[] expected = [.. Hierarchy.Select(row => row.Type.FullName!).Order(StringComparer.Ordinal)];
        string[] actual = [.. PublicExceptionTypes.Select(type => type.FullName!).Order(StringComparer.Ordinal)];

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NoPublicConstructorTakesAnInnerException()
    {
        string[] offenders = [.. PublicExceptionTypes
            .SelectMany(type => type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            .Where(ctor => ctor.GetParameters().Any(p => typeof(Exception).IsAssignableFrom(p.ParameterType)))
            .Select(ctor => ctor.DeclaringType!.Name + ctor)];

        Assert.Empty(offenders);
    }

    [Fact]
    public void AnOrderStatusUnknownExceptionHasNoInnerException()
    {
        var error = new OrderStatusUnknownException("PlaceOrder", "outcome unknown - check orders()");

        Assert.Null(error.InnerException);
        Assert.Equal("PlaceOrder: order status unknown: outcome unknown - check orders()", error.Message);
        Assert.Equal("PlaceOrder", error.Endpoint);
        Assert.Null(error.HttpStatus);
        Assert.Null(error.Body);
    }

    [Fact]
    public void AnApiExceptionFromABodyWithATokenShowsNoToken()
    {
        var body = (OrderedMap)JsonReader.Parse("""{"stat":"Not_Ok","emsg":"Session Expired","susertoken":"abc"}""")!;

        var error = new ApiException("UserDetails failed: Session Expired", "UserDetails", 200, "Session Expired", null, body);

        Assert.DoesNotContain("abc", error.ToString(), StringComparison.Ordinal);
        var raw = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(error.Raw);
        Assert.Equal("***", raw["susertoken"]);
        Assert.Equal("Not_Ok", raw["stat"]);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void AnApiExceptionKeepsItsFields()
    {
        var error = new ApiException("Limits failed: HTTP 502", "Limits", 502, "  ", "10:00:00 30-11-2026", null);

        Assert.Equal("Limits", error.Endpoint);
        Assert.Equal(502, error.HttpStatus);
        Assert.Equal("  ", error.Emsg);
        Assert.Equal("10:00:00 30-11-2026", error.RequestTime);
        Assert.Null(error.Raw);
        Assert.Equal("Limits failed: HTTP 502", error.Message);
    }

    [Fact]
    public void ApiExceptionRawIsARedactedReadOnlyCopyWithExactNumberText()
    {
        var body = (OrderedMap)JsonReader.Parse("""{"stat":"Not_Ok","prc":101.10,"rows":[{"Access_Token":"t1"},"Bearer abc"]}""")!;

        var error = new ApiException("x", "PlaceOrder", 400, null, null, body);

        var raw = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(error.Raw);
        Assert.False(raw is IDictionary<string, object?>);
        Assert.Equal("101.10", raw["prc"]);
        var rows = Assert.IsAssignableFrom<IReadOnlyList<object?>>(raw["rows"]);
        Assert.False(rows is IList<object?> { IsReadOnly: false });
        Assert.Equal("***", ((IReadOnlyDictionary<string, object?>)rows[0]!)["Access_Token"]);
        Assert.Equal("Bearer ***", rows[1]);
        Assert.Equal("t1", ((OrderedMap)((IReadOnlyList<object?>)body["rows"]!)[0]!)["Access_Token"]);
    }

    [Fact]
    public void ApiExceptionRawOfATextBodyIsRedactedAndCut()
    {
        string text = "<html>Bearer abc " + new string('x', 3000);

        var error = new ApiException("x", "Limits", 502, null, null, text);

        string raw = Assert.IsType<string>(error.Raw);
        Assert.StartsWith("<html>Bearer *** ", raw, StringComparison.Ordinal);
        Assert.Equal(2000, raw.Length);
    }

    [Fact]
    public void EveryMessageIsRedacted()
    {
        Assert.Equal("bad header Bearer ***", new ConfigurationException("bad header Bearer abc").Message);
        Assert.Equal("x susertoken=***", new NetworkException("x susertoken=abc").Message);
        Assert.Equal("x checksum=***", new RequestTimeoutException("x checksum=abc").Message);
        Assert.Equal("x code=***", new SubscriptionLimitException("x code=abc").Message);
        Assert.DoesNotContain("abc", new TransportException("Bearer abc").ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("abc", new TradeSmartException("password=abc").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void OrderStatusUnknownBodyIsRedactedAndCutTo2000()
    {
        string body = "{\"susertoken\":\"abc\"}" + new string('y', 3000);

        var error = new OrderStatusUnknownException("PlaceOrder", "not JSON", 502, body);

        Assert.Equal(502, error.HttpStatus);
        Assert.Equal(2000, error.Body!.Length);
        Assert.StartsWith("{\"susertoken\":\"***\"}", error.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void ResponseParseBodyIsRedactedAndCutTo2000()
    {
        string body = "token=x Bearer abc " + new string('z', 3000);

        var error = new ResponseParseException("Limits: response is not JSON", "Limits", 200, body);

        Assert.Equal("Limits", error.Endpoint);
        Assert.Equal(200, error.HttpStatus);
        Assert.Equal(2000, error.Body.Length);
        Assert.StartsWith("token=x Bearer *** zz", error.Body, StringComparison.Ordinal);
        Assert.Equal("Limits: response is not JSON", error.Message);
    }

    [Fact]
    public void RateLimitExceptionCarriesRetryAfter()
    {
        var error = new RateLimitException(
            "PlaceOrder failed: HTTP 429", "PlaceOrder", 429, null, null, null, TimeSpan.FromSeconds(2));

        Assert.Equal(TimeSpan.FromSeconds(2), error.RetryAfter);
        Assert.Null(new RateLimitException("x", "PlaceOrder", null, null, null, null, null).RetryAfter);
    }

    [Fact]
    public void TheApiSubclassesKeepTheApiFields()
    {
        ApiException[] errors =
        [
            new AuthenticationException("m", "Limits", 401, "e", "t", null),
            new NotFoundException("m", "Limits", 404, "e", "t", null),
            new ServerException("m", "Limits", 503, "e", "t", null),
            new OrderRejectedException("m", "PlaceOrder", 200, "e", "t", null),
        ];

        Assert.All(errors, error =>
        {
            Assert.Equal("m", error.Message);
            Assert.Equal("e", error.Emsg);
            Assert.Equal("t", error.RequestTime);
        });
    }

    [Fact]
    public void RequestValidationOfNamesOneField()
    {
        var error = RequestValidationException.Of("qty", "greater_than_equal", "must be at least 1");

        FieldError entry = Assert.Single(error.Errors);
        Assert.Equal(["qty"], entry.Loc);
        Assert.Equal("greater_than_equal", entry.Type);
        Assert.Equal("must be at least 1", entry.Msg);
        Assert.StartsWith("Invalid request parameters: ", error.Message, StringComparison.Ordinal);
        Assert.Contains("qty", error.Message, StringComparison.Ordinal);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void RequestValidationMessageNamesEveryWireKeyOrTheCrossFieldRule()
    {
        var error = new RequestValidationException(
        [
            new FieldError(["prc"], "required for LMT", "missing"),
            new FieldError(["legs", 1, "qty"], "must be at least 1", "greater_than_equal"),
            new FieldError([], "MTF is not offered for MCX", "value_error"),
        ]);

        Assert.Equal(
            "Invalid request parameters: prc, legs.1.qty, MTF is not offered for MCX",
            error.Message);
        Assert.Equal(3, error.Errors.Count);
    }

    [Fact]
    public void FieldErrorLocAcceptsOnlyNamesAndIndexesAndIsACopy()
    {
        object[] loc = ["qty"];
        var entry = new FieldError(loc, "m", "t");
        loc[0] = "changed";

        Assert.Equal(["qty"], entry.Loc);
        Assert.Throws<ArgumentException>(() => new FieldError([1.5m], "m", "t"));
        Assert.Equal(new FieldError(["qty", 0], "m", "t"), new FieldError(["qty", 0], "m", "t"));
        Assert.Equal(
            new FieldError(["qty", 0], "m", "t").GetHashCode(),
            new FieldError(["qty", 0], "m", "t").GetHashCode());
    }

    [Fact]
    public void RequestValidationErrorsAreReadOnly()
    {
        var error = RequestValidationException.Of("qty", "t", "m");

        Assert.False(error.Errors is IList<FieldError> { IsReadOnly: false });
    }
}
