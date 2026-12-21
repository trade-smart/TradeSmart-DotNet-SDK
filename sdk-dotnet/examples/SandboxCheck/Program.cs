// Sandbox check (read-only): profile, funds, one quote and up to three live ticks. Run it once after
// your first sandbox login to see that the switch, the login and the stream all work. It places no order.
//
//   dnx TradeSmart.Tool login --sandbox
//   dotnet run --project examples/SandboxCheck
//
// Set-up: see docs/sandbox.md (sandbox access comes from TradeSmart). The program asks for the sandbox
// itself (ClientConfig.Environment), so it reads only the TRADESMART_SANDBOX_* variables or the saved
// sandbox login, never your production login.
//
// Exit codes: 0 once the sandbox answered the reads and the stream connected (a quiet sandbox that sends
// fewer than three ticks in 30 seconds is not a failure: the program says how many arrived); 1 on any SDK
// error, including no usable sandbox login; and 1 when NSE RELIANCE-EQ is not found, on purpose: the
// sandbox shares production's script master, so a missing symbol means a broken setup.
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;

const int TicksWanted = 3;
const int TickWaitSeconds = 30;

var config = new ClientConfig { Environment = TradeSmartEnvironment.Sandbox };
try
{
    await using var client = TradeSmart.FromEnv(config);
    Console.WriteLine($"Environment: {client.Environment}");
    Console.WriteLine($"Profile:     {(await client.ProfileAsync()).Uname}");
    Console.WriteLine($"Cash:        {(await client.MarginsAsync()).Cash}");

    IReadOnlyList<ScripMatch> matches = await client.SearchInstrumentsAsync("RELIANCE-EQ");
    ScripMatch? match = matches.FirstOrDefault(m => m.Exchange == "NSE" && m.Tradingsymbol == "RELIANCE-EQ");
    if (match?.Token is not { } token)
    {
        await Console.Error.WriteLineAsync("NSE RELIANCE-EQ was not found in the sandbox.");
        return 1;
    }

    Quote quote = await client.QuoteAsync(Exchange.NSE, token);
    Console.WriteLine($"RELIANCE-EQ: last price {quote.LastPrice}");

    // The sandbox client's own stream: it connects to the sandbox WebSocket.
    int ticks = 0;
    Exception? failure = null;
    var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var stream = TradeSmartStream.FromClient(client);
    stream.Touchline += (_, message) =>
    {
        if (message is TouchlineAck ack)
        {
            // The subscription's acknowledgement (the snapshot), not a tick.
            Console.WriteLine($"Snapshot:    {ack.Exchange}|{ack.Token}");
        }
        else if (message is TouchlineFeed feed)
        {
            int n = Interlocked.Increment(ref ticks);
            Console.WriteLine($"Tick {n}:      {feed.Exchange}|{feed.Token} {feed.LastPrice}");
            if (n == TicksWanted)
            {
                done.TrySetResult();
            }
        }
    };
    stream.Error += (_, error) =>
    {
        failure = error;
        done.TrySetResult();
    };

    await stream.StartAsync();
    await stream.SubscribeTouchlineAsync("NSE|" + token);
    await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(TickWaitSeconds)));
    await stream.StopAsync();

    if (failure is not null)
    {
        await Console.Error.WriteLineAsync("Stream error: " + failure.Message);
        return 1;
    }

    int arrived = Volatile.Read(ref ticks);
    if (arrived < TicksWanted)
    {
        Console.WriteLine(
            $"{arrived} of {TicksWanted} ticks arrived in {TickWaitSeconds} s (the sandbox may be quiet; that is not a failure).");
    }

    Console.WriteLine("Sandbox check passed.");
    return 0;
}
catch (TradeSmartException e)
{
    // No usable sandbox login (or it expired at 06:00 IST), a refusal, a network failure, ...
    await Console.Error.WriteLineAsync("Sandbox check failed: " + e.Message);
    return 1;
}
