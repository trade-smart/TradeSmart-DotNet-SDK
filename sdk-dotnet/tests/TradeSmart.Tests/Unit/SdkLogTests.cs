using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>The SDK's loggers (contract §13 names) and their redaction.</summary>
public sealed class SdkLogTests
{
    private const string Token = "eyTOKEN123secret";

    [Fact]
    public void TheCategoriesAreExactlyTheContractLoggerNames()
    {
        var provider = new InMemoryLoggerProvider();
        using ILoggerFactory factory = provider.CreateFactory();

        _ = new SdkLog(factory);

        Assert.Equal(
            ["tradesmart", "tradesmart.instruments", "tradesmart.orders", "tradesmart.stream", "tradesmart.transport"],
            provider.Categories.Order(StringComparer.Ordinal));
        Assert.Equal(
            ["tradesmart", "tradesmart.transport", "tradesmart.orders", "tradesmart.stream", "tradesmart.instruments"],
            SdkLog.Names);
    }

    [Fact]
    public void AnOrderOutcomeLineWithATokenInItsInputWritesNoToken()
    {
        var provider = new InMemoryLoggerProvider();
        using ILoggerFactory factory = provider.CreateFactory();
        var log = new SdkLog(factory);

        log.OrderOutcome("PlaceOrder", "accepted", "order_id", "Bearer " + Token, 41);
        log.OrderOutcome("PlaceOrder", "rejected", "susertoken=" + Token, "-", 7);

        Assert.Equal(2, provider.Lines.Count);
        Assert.All(provider.Lines, line =>
        {
            Assert.Equal("tradesmart.orders", line.Category);
            Assert.Equal(LogLevel.Information, line.Level);
            Assert.DoesNotContain(Token, line.Message, StringComparison.Ordinal);
            Assert.All(line.State, pair => Assert.DoesNotContain(Token, pair.Value ?? "", StringComparison.Ordinal));
        });
        Assert.Equal("PlaceOrder accepted order_id=Bearer *** in 41 ms", provider.Lines[0].Message);
    }

    [Fact]
    public void TheOutcomeLineHasTheContractForm()
    {
        var provider = new InMemoryLoggerProvider();
        using ILoggerFactory factory = provider.CreateFactory();
        var log = new SdkLog(factory);

        log.OrderOutcome("PlaceGTTOrder", "accepted", "al_id", "26111200000010", 41);
        log.OrderStatusUnknown("PlaceOrder", "orders()");
        log.OutcomeUnknown("PlaceGTTOrder", "pending_gtts()");

        Assert.Equal(
            [
                "PlaceGTTOrder accepted al_id=26111200000010 in 41 ms",
                "PlaceOrder: order status unknown; check orders() before acting",
                "PlaceGTTOrder: outcome unknown - check pending_gtts()",
            ],
            provider.Lines.Select(line => line.Message));
        Assert.Equal(
            [LogLevel.Information, LogLevel.Warning, LogLevel.Warning],
            provider.Lines.Select(line => line.Level));
        Assert.All(provider.Lines, line => Assert.Equal("tradesmart.orders", line.Category));
    }

    [Fact]
    public void WriteRedactsTheTextOnTheChosenLogger()
    {
        var provider = new InMemoryLoggerProvider();
        using ILoggerFactory factory = provider.CreateFactory();
        var log = new SdkLog(factory);

        log.Write(LogCategory.Transport, LogLevel.Debug, """POST /UserDetails jData={"uid":"AB1"} Authorization: Bearer """ + Token);

        LogLine line = Assert.Single(provider.Lines);
        Assert.Equal("tradesmart.transport", line.Category);
        Assert.Equal(LogLevel.Debug, line.Level);
        Assert.Equal("""POST /UserDetails jData={"uid":"AB1"} Authorization: Bearer ***""", line.Message);
        Assert.All(line.State, pair => Assert.DoesNotContain(Token, pair.Value ?? "", StringComparison.Ordinal));
    }

    [Fact]
    public void TheLoggersAreTheirNamedCategories()
    {
        var provider = new InMemoryLoggerProvider();
        using ILoggerFactory factory = provider.CreateFactory();
        var log = new SdkLog(factory);

        log.Write(LogCategory.Root, LogLevel.Information, "a");
        log.Write(LogCategory.Transport, LogLevel.Information, "b");
        log.Write(LogCategory.Orders, LogLevel.Information, "c");
        log.Write(LogCategory.Stream, LogLevel.Information, "d");
        log.Write(LogCategory.Instruments, LogLevel.Information, "e");

        Assert.Equal(
            ["tradesmart", "tradesmart.transport", "tradesmart.orders", "tradesmart.stream", "tradesmart.instruments"],
            provider.Lines.Select(line => line.Category));
    }

    [Fact]
    public void WithoutAFactoryNothingIsLoggedAndNothingFails()
    {
        var log = new SdkLog();

        log.OrderOutcome("PlaceOrder", "accepted", "order_id", "1", 1);
        log.Write(LogCategory.Stream, LogLevel.Error, "x");

        Assert.All(Enum.GetValues<LogCategory>(), category =>
        {
            Assert.False(log.IsEnabled(category, LogLevel.Critical));
            Assert.False(SdkLog.None.IsEnabled(category, LogLevel.Critical));
        });
    }

    [Fact]
    public void IsEnabledFollowsTheApplicationsLevels()
    {
        using ILoggerFactory factory = LoggerFactory.Create(builder => builder
            .AddProvider(new InMemoryLoggerProvider())
            .SetMinimumLevel(LogLevel.Information)
            .AddFilter("tradesmart.transport", LogLevel.Debug));
        var log = new SdkLog(factory);

        Assert.True(log.IsEnabled(LogCategory.Transport, LogLevel.Debug));
        Assert.False(log.IsEnabled(LogCategory.Orders, LogLevel.Debug));
        Assert.True(log.IsEnabled(LogCategory.Orders, LogLevel.Information));
    }

    [Fact]
    public void NoLoggerIsReachableFromOutsideCoreLogging()
    {
        string[] exposed = [.. typeof(SdkLog)
            .GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static)
            .Where(member => member switch
            {
                System.Reflection.PropertyInfo property => typeof(ILogger).IsAssignableFrom(property.PropertyType)
                    && (property.GetMethod?.IsPrivate == false),
                System.Reflection.FieldInfo field => typeof(ILogger).IsAssignableFrom(field.FieldType) && !field.IsPrivate,
                System.Reflection.MethodInfo method => typeof(ILogger).IsAssignableFrom(method.ReturnType) && !method.IsPrivate,
                _ => false,
            })
            .Select(member => member.Name)];

        Assert.Empty(exposed);
    }

    [Fact]
    public void ALoggerThatThrowsNeverReachesTheCaller()
    {
        using ILoggerFactory factory = LoggerFactory.Create(builder =>
            builder.AddProvider(new ThrowingProvider()).SetMinimumLevel(LogLevel.Trace));
        var log = new SdkLog(factory);

        log.OrderOutcome("PlaceOrder", "accepted", "order_id", "1", 1);
        log.OrderStatusUnknown("PlaceOrder", "orders()");
        log.OutcomeUnknown("PlaceOrder", "orders()");
        log.Write(LogCategory.Transport, LogLevel.Warning, "x");
    }

    [Fact]
    public void AFactoryThatThrowsGivesNoOpLoggers()
    {
        var log = new SdkLog(new ThrowingFactory());

        Assert.False(log.IsEnabled(LogCategory.Root, LogLevel.Critical));
        log.Write(LogCategory.Orders, LogLevel.Information, "x");
        log.OrderOutcome("PlaceOrder", "accepted", "order_id", "1", 1);
    }

    private sealed class ThrowingProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ThrowingLogger();

        public void Dispose()
        {
        }
    }

    private sealed class ThrowingLogger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => throw new InvalidOperationException("scope");

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            throw new InvalidOperationException("backend failed");
    }

    private sealed class ThrowingFactory : ILoggerFactory
    {
        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName) => throw new InvalidOperationException("no logger");

        public void Dispose()
        {
        }
    }
}
