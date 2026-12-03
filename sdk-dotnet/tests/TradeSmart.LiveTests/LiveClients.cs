using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.LiveTests;

/// <summary>
/// The suite's client, created on first use: after <see cref="LiveGate"/> let a test run, so a skipped run needs no
/// credentials and sends nothing.
/// </summary>
public sealed class LiveClients : IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Task<ScripMatch?>> _equities = new(StringComparer.Ordinal);
    private TradeSmart? _client;

    /// <summary>The client from <c>TradeSmart.FromEnv()</c>.</summary>
    public TradeSmart Client
    {
        get
        {
            lock (_lock)
            {
                return _client ??= TradeSmart.FromEnv();
            }
        }
    }

    /// <summary>The run's own account ids (the recorder writes ids only as whether they match these).</summary>
    public IReadOnlyCollection<string> OwnIds => [Client.ClientId];

    /// <summary>The NSE equity match of <paramref name="symbol"/>, searched once per run by <paramref name="search"/>.</summary>
    public Task<ScripMatch?> Equity(string symbol, Func<Task<ScripMatch?>> search)
    {
        ArgumentNullException.ThrowIfNull(search);
        lock (_lock)
        {
            if (!_equities.TryGetValue(symbol, out Task<ScripMatch?>? found))
            {
                _equities[symbol] = found = search();
            }

            return found;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _client?.Dispose();
        }
    }
}
