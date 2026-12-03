// Read-only: live prices and order updates for 60 seconds (Ctrl+C stops earlier).
//
//   dotnet run --project examples/StreamTouchline
//
// Events run on the SDK's tradesmart-callbacks thread; keep the handlers short.
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

await using var stream = TradeSmartStream.FromEnv();
stream.Touchline += (_, message) =>
{
    if (message is TouchlineFeed feed && feed.LastPrice is { } price)
    {
        Console.WriteLine($"{feed.Exchange}|{feed.Token} {price}");
    }
};
stream.OrderUpdate += (_, update) => Console.WriteLine($"Order {update.OrderId} {update.Status?.Wire}");
stream.Reconnected += (_, _) => Console.WriteLine("Reconnected: read Orders() again, updates are not replayed.");
stream.Error += (_, error) => Console.Error.WriteLine("Stream error: " + error.Message);

await stream.StartAsync(cts.Token);
await stream.SubscribeTouchlineAsync(new object[] { "NSE|22", new ScripKey("NSE", "3045") }, cts.Token);
await stream.SubscribeOrdersAsync(cts.Token);
try
{
    await Task.Delay(Timeout.InfiniteTimeSpan, cts.Token);
}
catch (OperationCanceledException)
{
    // time is up, or Ctrl+C
}

await stream.StopAsync();
Console.WriteLine($"Stopped; reconnects {stream.ReconnectCount}, heartbeats {stream.HeartbeatAcks}.");
