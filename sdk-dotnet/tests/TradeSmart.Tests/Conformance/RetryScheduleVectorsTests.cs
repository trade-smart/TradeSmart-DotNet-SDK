using System.Globalization;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>retry_schedule.json</c> (contract §5.1): the back-off delay bounds with an injected random source,
/// the clamped <c>Retry-After</c>, which failures a read retries and when the attempts run out, and the
/// <c>Retry-After</c> header rule.
/// </summary>
public sealed class RetryScheduleVectorsTests
{
    private const string File = "retry_schedule.json";

    /// <summary>The random factor's extremes and middle: <c>U</c> = 0, 0.5 and the largest double below 1.</summary>
    private static readonly double[] Uniforms = [0.0, 0.5, Math.BitDecrement(1.0)];

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorFile file = VectorFiles.Load(File);
        VectorCase vector = file.Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        double tolerance = file.Tolerance!.Abs!.Value;

        switch ((string)input["function"]!)
        {
            case "delay":
                Delay(input, expected, tolerance);
                break;
            case "should_retry":
                ShouldRetry(input, expected);
                break;
            case "retry_after_header":
                RetryAfterHeader(input, expected);
                break;
            default:
                Assert.Fail("unknown function " + input["function"]);
                break;
        }
    }

    private static void Delay(OrderedMap input, OrderedMap expected, double tolerance)
    {
        var config = ClientConfig.Default with { BackoffBase = Number(input["base"]), BackoffCap = Number(input["cap"]) };
        int attempt = Integer(input["attempt"]);
        TimeSpan? retryAfter = input["retry_after"] is null ? null : RetryPolicy.Seconds(Number(input["retry_after"]));
        double min = Number(expected["min"]);
        double max = Number(expected["max"]);

        foreach (double u in Uniforms)
        {
            double delay = new RetryPolicy(config.Validate(), () => u).Delay(attempt, retryAfter).TotalSeconds;
            if (min == max)
            {
                Assert.InRange(delay, min - tolerance, min + tolerance);
            }
            else
            {
                Assert.InRange(delay, min - tolerance, max);
                Assert.True(delay < max, $"delay {delay} must stay below {max} (U = {u})");
                if (u == 0.0)
                {
                    Assert.InRange(delay, min - tolerance, min + tolerance);
                }
            }
        }
    }

    private static void ShouldRetry(OrderedMap input, OrderedMap expected)
    {
        var config = ClientConfig.Default with { MaxRetries = Integer(input["max_retries"]) };
        var policy = new RetryPolicy(config.Validate(), () => 0.5);

        TimeSpan? next = policy.Next(
            Integer(input["attempt"]), null, Kind((string)input["error"]!), (bool)input["state_changing"]!);

        Assert.Equal((bool)expected["retry"]!, next is not null);
    }

    private static void RetryAfterHeader(OrderedMap input, OrderedMap expected)
    {
        TimeSpan? actual = RetryPolicy.RetryAfterHeader(Integer(input["http_status"]), (string?)input["header"]);

        if (expected["retry_after"] is null)
        {
            Assert.Null(actual);
        }
        else
        {
            Assert.Equal(TimeSpan.FromSeconds(Number(expected["retry_after"])), actual);
        }
    }

    /// <summary>The error a vector names, as the failure kind the call engine hands the policy.</summary>
    private static FailureKind Kind(string error) => error switch
    {
        "APIError" => FailureKind.Api,
        "AuthenticationError" => FailureKind.Authentication,
        "NetworkError" => FailureKind.Network,
        "NotFoundError" => FailureKind.NotFound,
        "RateLimitError" => FailureKind.RateLimit,
        "RequestTimeoutError" => FailureKind.RequestTimeout,
        "ResponseParseError" => FailureKind.ResponseParse,
        "ServerError" => FailureKind.Server,
        _ => throw new InvalidDataException("unknown error " + error),
    };

    /// <summary>A JSON number, or the vectors' spelling of a non-finite one (<c>"NaN"</c>, <c>"Infinity"</c>).</summary>
    private static double Number(object? value) => value switch
    {
        JsonNumber number => double.Parse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture),
        "NaN" => double.NaN,
        "Infinity" => double.PositiveInfinity,
        "-Infinity" => double.NegativeInfinity,
        _ => throw new InvalidDataException("not a number: " + value),
    };

    private static int Integer(object? value) =>
        int.Parse(((JsonNumber)value!).Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
}
