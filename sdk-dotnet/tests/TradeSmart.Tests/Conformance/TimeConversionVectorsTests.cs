using System.Globalization;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>Every case of <c>time_conversion.json</c> (request times, IST text, epoch seconds).</summary>
public sealed partial class TimeConversionVectorsTests
{
    private const string File = "time_conversion.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        string function = (string)input["function"]!;

        switch (function)
        {
            case "to_epoch":
                ToEpoch((OrderedMap)input["value"]!, expected);
                break;
            case "parse_ist":
                AssertDateTime(expected, FieldTypes.IstDateTime(input["value"], new UnknownShapes(), _ => { }));
                break;
            case "parse_epoch":
                if (expected.TryGetValue("error", out object? error))
                {
                    Assert.Equal("ValueError", error);
                    Assert.Throws<FieldParseException>(() => FieldTypes.EpochTime(input["value"]));
                }
                else
                {
                    AssertDateTime(expected, FieldTypes.EpochTime(input["value"]));
                }

                break;
            default:
                Assert.Fail("unknown function " + function);
                break;
        }
    }

    private static void ToEpoch(OrderedMap value, OrderedMap expected)
    {
        TimeInput time = ToTimeInput(value);

        if (expected.TryGetValue("error", out object? error))
        {
            Assert.Equal("RequestValidationError", error);
            Assert.Equal(["time"], Assert.Single(Assert.Throws<RequestValidationException>(() => TimeConversion.ToEpochSeconds(time)).Errors).Loc);
            return;
        }

        string epoch = (string)expected["epoch"]!;
        Assert.Equal(epoch, TimeConversion.ToEpochSeconds(time).ToString(CultureInfo.InvariantCulture));
    }

    private static TimeInput ToTimeInput(OrderedMap value)
    {
        var (kind, raw) = Assert.Single(value);
        switch (kind)
        {
            case "datetime":
                string text = (string)raw!;
                if (!HasOffset().IsMatch(text))
                {
                    // A naive datetime: .NET's equivalent is a DateTime of kind Unspecified.
                    var naive = DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.None);
                    Assert.Equal(DateTimeKind.Unspecified, naive.Kind);
                    return naive;
                }

                return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
            case "date":
                return DateOnly.ParseExact((string)raw!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            case "epoch":
                return long.Parse(((JsonNumber)raw!).Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            default:
                Assert.Fail("unknown time kind " + kind);
                return default;
        }
    }

    private static void AssertDateTime(OrderedMap expected, DateTimeOffset? actual)
    {
        object? text = expected["datetime"];
        if (text is null)
        {
            Assert.Null(actual);
            return;
        }

        var want = DateTimeOffset.Parse((string)text, CultureInfo.InvariantCulture);
        Assert.NotNull(actual);
        Assert.Equal(want, actual.Value);
        Assert.Equal(want.Offset, actual.Value.Offset);
    }

    [GeneratedRegex(@"(Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex HasOffset();
}
