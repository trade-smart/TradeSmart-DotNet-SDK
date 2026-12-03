// Read-only: the pattern a WinForms or WPF program uses, without a UI framework. Stream events arrive
// on the SDK's tradesmart-callbacks thread; the handlers only queue the update (never block, never touch
// UI state), and one consumer, standing in for the UI thread, reads the queues and "renders". In a real
// form, the consumer is your UI thread: Control.BeginInvoke (WinForms) or Dispatcher.InvokeAsync (WPF)
// from the handler, or a UI timer that drains the queues a few times a second (as below).
//
//   dotnet run --project examples/UiPattern
using System.Threading.Channels;
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;

// Ticks: a bounded queue that drops the oldest when the screen falls behind (a later price replaces it),
// so a slow screen never stalls the stream.
var ticks = Channel.CreateBounded<string>(new BoundedChannelOptions(1000)
{
    FullMode = BoundedChannelFullMode.DropOldest,
    SingleReader = true,
});

// Order updates and state changes: their own unbounded queue, so none is ever dropped.
var events = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
await using var client = TradeSmart.FromEnv();
await using var stream = TradeSmartStream.FromClient(client);
stream.Touchline += (_, message) =>
{
    if (message is TouchlineFeed { LastPrice: { } price } feed)
    {
        ticks.Writer.TryWrite($"{feed.Token}: {price}");
    }
};
stream.OrderUpdate += (_, update) => events.Writer.TryWrite($"order {update.OrderId}: {update.Status?.Wire}");
stream.StateChanged += (_, state) => events.Writer.TryWrite($"stream {state}");

// "Button click": async all the way, so the UI thread never waits on the network.
await stream.StartAsync(cts.Token);
await stream.SubscribeTouchlineAsync("NSE|22", cts.Token);
await stream.SubscribeOrdersAsync(cts.Token);

// The "UI thread": a timer drains the order updates first, then the ticks, four times a second.
using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
try
{
    while (await timer.WaitForNextTickAsync(cts.Token))
    {
        while (events.Reader.TryRead(out string? line))
        {
            Console.WriteLine(line);
        }

        while (ticks.Reader.TryRead(out string? line))
        {
            Console.WriteLine(line);
        }
    }
}
catch (OperationCanceledException)
{
    // the window closed
}
