using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// Every log line goes through <c>SdkLog</c>, which redacts it (contract §13): no library source outside
/// <c>Core/Logging/</c> calls an <c>ILogger</c>, creates one, or defines its own <c>[LoggerMessage]</c>.
/// </summary>
public sealed class NoDirectLoggingTests
{
    /// <summary>
    /// The forbidden uses. <c>Log</c> called on anything but a maths type (<c>Math.Log</c>, <c>MathF.Log</c>,
    /// <c>double.Log</c>, ... compute a logarithm), or bare (after <c>using static LoggerExtensions</c>); the level
    /// extensions as calls or method groups; creating a logger (a call or a method group); the logger-message
    /// generators; scopes. Whitespace and generic arguments before the parenthesis are covered. A method group of
    /// <c>Log</c> itself is not: the SDK's own <c>Log</c> properties (an <c>SdkLog</c>) read the same without types.
    /// </summary>
    private static readonly Regex[] Forbidden =
    [
        new(@"(?<!\b(?:Math|MathF|double|float|decimal|Double|Single|Decimal|Half|BigInteger|Complex)\s*)\.\s*Log\s*[(<]"),
        new(@"(?<![\w.])Log\s*[(<]"),
        new(@"\bLog(?:Trace|Debug|Information|Warning|Error|Critical)\b"),
        new(@"\bCreateLogger\s*[(<;,)]"), // a call, or a method group
        new(@"\bILogger\s*<"),
        new(@"\bLoggerExtensions\b"),
        new(@"\[\s*LoggerMessage\b"),
        new(@"\bLoggerMessage\s*\.\s*Define"),
        new(@"\bBeginScope\s*[(<]"),
    ];

    /// <summary>The forbidden logging uses found in <paramref name="source"/> (C# text), as the matched texts.</summary>
    internal static IReadOnlyList<string> Offences(string source) =>
        [.. Forbidden.SelectMany(pattern => pattern.Matches(source)).Select(match => match.Value)];

    [Theory]
    [InlineData("double d = Math.Log(s / k);")]
    [InlineData("double d = System.Math.Log(s / k) + MathF.Log(x) + double.Log(y) + float.Log(z);")]
    [InlineData("double d = Math.Log (s / k);")]
    [InlineData("double d = Math.Log10(x) + Math.Log2(x);")]
    [InlineData("_log.Write(LogCategory.Transport, LogLevel.Debug, text);")]
    [InlineData("_log.OrderOutcome(endpoint, \"accepted\", \"order_id\", id, ms);")]
    [InlineData("if (_log.IsEnabled(LogCategory.Transport, LogLevel.Debug)) { }")]
    [InlineData("var c = Catalog(x); Login(user); var s = SdkLog.None;")]
    public void MathsAndSdkLogCallsAreAllowed(string source)
    {
        Assert.Empty(Offences(source));
    }

    [Theory]
    [InlineData("logger.Log(LogLevel.Debug, \"x\");")]
    [InlineData("logger.Log<FormattedLogValues>(LogLevel.Debug, id, state, null, f);")]
    [InlineData("logger.Log (LogLevel.Debug, \"x\");")]
    [InlineData("Log(logger, LogLevel.Debug, \"x\");")]
    [InlineData("logger.LogDebug(\"x\");")]
    [InlineData("logger.LogDebug (\"x\");")]
    [InlineData("logger.LogTrace(\"x\"); ")]
    [InlineData("logger.LogInformation(\"x\");")]
    [InlineData("logger.LogWarning(\"x\");")]
    [InlineData("logger.LogError(\"x\");")]
    [InlineData("logger.LogCritical(\"x\");")]
    [InlineData("Action<string> write = logger.LogDebug;")]
    [InlineData("ILogger logger = factory.CreateLogger(\"tradesmart\");")]
    [InlineData("var logger = factory.CreateLogger<TradeSmart>();")]
    [InlineData("Func<string, ILogger> make = factory.CreateLogger;")]
    [InlineData("Use(factory.CreateLogger, x);")]
    [InlineData("Use(x, factory.CreateLogger);")]
    [InlineData("private readonly ILogger<TradeSmart> _logger;")]
    [InlineData("using static Microsoft.Extensions.Logging.LoggerExtensions;")]
    [InlineData("[LoggerMessage(Level = LogLevel.Debug, Message = \"x\")]")]
    [InlineData("static readonly Action<ILogger, string, Exception?> M = LoggerMessage.Define<string>(LogLevel.Debug, default, \"{X}\");")]
    [InlineData("using IDisposable? scope = logger.BeginScope(\"x\");")]
    public void DirectLoggerUseIsFound(string source)
    {
        Assert.NotEmpty(Offences(source));
    }

    [Fact]
    public void OnlyCoreLoggingTalksToILogger()
    {
        string library = Path.Combine(RepoPaths.SdkRoot, "src", "TradeSmart");
        string logging = Path.Combine("Core", "Logging") + Path.DirectorySeparatorChar;
        string[] sources = [.. Directory
            .EnumerateFiles(library, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(library, path))
            .Where(path => !IsBuildOutput(path) && !path.StartsWith(logging, StringComparison.Ordinal))];

        Assert.NotEmpty(sources);
        string[] offenders = [.. sources
            .SelectMany(path => Offences(File.ReadAllText(Path.Combine(library, path))).Select(found => $"{path}: {found}"))];
        Assert.Empty(offenders);
    }

    private static bool IsBuildOutput(string relativePath)
    {
        string first = relativePath.Split(Path.DirectorySeparatorChar)[0];
        return first is "bin" or "obj";
    }
}
