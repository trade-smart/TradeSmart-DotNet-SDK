using System.Reflection;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>Time inputs (contract §2.3: a <see cref="DateTime"/> passed as a time).</summary>
public sealed class TimeInputTests
{
    private static readonly TimeSpan Ist = new(5, 30, 0);

    [Fact]
    public void ALocalDateTimeIsRefusedOnFieldTime()
    {
        var error = Assert.Throws<RequestValidationException>(() => TimeConversion.ToEpochSeconds(DateTime.Now));

        Assert.Equal(["time"], Assert.Single(error.Errors).Loc);
    }

    [Fact]
    public void AnUnspecifiedDateTimeIsRefusedOnFieldTime()
    {
        var error = Assert.Throws<RequestValidationException>(() => TimeConversion.ToEpochSeconds(new DateTime(2026, 11, 30)));

        Assert.Equal(["time"], Assert.Single(error.Errors).Loc);
    }

    [Fact]
    public void AUtcDateTimeIsAnInstant()
    {
        DateTime now = DateTime.UtcNow;

        long seconds = TimeConversion.ToEpochSeconds(now);

        Assert.Equal(new DateTimeOffset(now).ToUnixTimeSeconds(), seconds);
        Assert.Equal(1794282300L, TimeConversion.ToEpochSeconds(new DateTime(2026, 11, 10, 3, 45, 0, 900, DateTimeKind.Utc)));
    }

    [Fact]
    public void ADateIsMidnightIst()
    {
        long seconds = TimeConversion.ToEpochSeconds(new DateOnly(2026, 11, 30));

        Assert.Equal(new DateTimeOffset(2026, 11, 30, 0, 0, 0, Ist).ToUnixTimeSeconds(), seconds);
    }

    [Fact]
    public void TheFirstDateIsMidnightIstToo()
    {
        Assert.Equal(-62135596800L - 19800L, TimeConversion.ToEpochSeconds(DateOnly.MinValue));
    }

    [Fact]
    public void ADateTimeOffsetIsAnInstantTruncatedTowardZero()
    {
        Assert.Equal(1794282300L, TimeConversion.ToEpochSeconds(new DateTimeOffset(2026, 11, 10, 9, 15, 0, 900, Ist)));
        Assert.Equal(0L, TimeConversion.ToEpochSeconds(new DateTimeOffset(1969, 12, 31, 23, 59, 59, 500, TimeSpan.Zero)));
        Assert.Equal(-1L, TimeConversion.ToEpochSeconds(new DateTimeOffset(1969, 12, 31, 23, 59, 58, 500, TimeSpan.Zero)));
    }

    [Fact]
    public void EpochSecondsPassThrough()
    {
        Assert.Equal(1794282300L, TimeConversion.ToEpochSeconds(1794282300L));
        Assert.Equal(1794282300L, TimeConversion.ToEpochSeconds(1794282300));
        Assert.Equal(-5L, TimeConversion.ToEpochSeconds(-5));
    }

    [Fact]
    public void NoValueIsRefusedOnFieldTime()
    {
        var error = Assert.Throws<RequestValidationException>(() => TimeConversion.ToEpochSeconds(default));

        Assert.Equal(["time"], Assert.Single(error.Errors).Loc);
    }

    [Fact]
    public void TheMessageNamesTheFieldAndNoValue()
    {
        var error = Assert.Throws<RequestValidationException>(() => TimeConversion.ToEpochSeconds(new DateTime(2026, 11, 30)));

        Assert.StartsWith("Invalid request parameters: time", error.Message, StringComparison.Ordinal);
        Assert.Equal("value_error", Assert.Single(error.Errors).Type);
        Assert.DoesNotContain("2026", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheFiveKindsConvertImplicitly()
    {
        Type[] sources = [.. typeof(TimeInput).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name == "op_Implicit")
            .Select(method => method.GetParameters().Single().ParameterType)
            .OrderBy(type => type.Name, StringComparer.Ordinal)];

        Assert.Equal([typeof(DateOnly), typeof(DateTime), typeof(DateTimeOffset), typeof(int), typeof(long)], sources);
    }

    [Theory]
    [InlineData(typeof(double))]
    [InlineData(typeof(float))]
    [InlineData(typeof(decimal))]
    public void AnExplicitCastFromAFractionalNumberDoesNotCompile(Type source)
    {
        // Without these operators, (TimeInput)1.5 would compile through the long conversion and drop the fraction.
        MethodInfo? cast = typeof(TimeInput).GetMethod("op_Explicit", BindingFlags.Public | BindingFlags.Static, [source]);

        Assert.NotNull(cast);
        ObsoleteAttribute? obsolete = cast.GetCustomAttribute<ObsoleteAttribute>();
        Assert.NotNull(obsolete);
        Assert.True(obsolete.IsError);
    }
}
