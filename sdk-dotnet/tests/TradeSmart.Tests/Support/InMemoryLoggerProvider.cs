using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>One line an <see cref="InMemoryLoggerProvider"/> received.</summary>
/// <param name="Category">The logger's category name.</param>
/// <param name="Level">The level.</param>
/// <param name="Message">The formatted message.</param>
/// <param name="State">The structured values (<c>{OriginalFormat}</c> included), as text.</param>
public sealed record LogLine(string Category, LogLevel Level, string Message, IReadOnlyList<KeyValuePair<string, string?>> State);

/// <summary>
/// A logger provider that keeps every line in memory, with the categories it was asked for, so a test can read what
/// the SDK logged (text and structured values).
/// </summary>
public sealed class InMemoryLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<LogLine> _lines = new();
    private readonly ConcurrentQueue<string> _categories = new();

    /// <summary>Every line logged, in order.</summary>
    public IReadOnlyList<LogLine> Lines => [.. _lines];

    /// <summary>Every category a logger was created for, in order.</summary>
    public IReadOnlyList<string> Categories => [.. _categories];

    /// <summary>A factory that sends every level to this provider only.</summary>
    public ILoggerFactory CreateFactory() =>
        LoggerFactory.Create(builder => builder.AddProvider(this).SetMinimumLevel(LogLevel.Trace));

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName)
    {
        _categories.Enqueue(categoryName);
        return new Logger(categoryName, _lines);
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private sealed class Logger(string category, ConcurrentQueue<LogLine> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            List<KeyValuePair<string, string?>> values = [];
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                values.AddRange(pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value?.ToString())));
            }

            lines.Enqueue(new LogLine(category, logLevel, formatter(state, exception), values));
        }
    }
}
