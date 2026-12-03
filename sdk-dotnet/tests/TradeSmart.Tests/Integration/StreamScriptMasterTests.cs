using System.Diagnostics;
using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// <c>Stop()</c> while a live option chain factory is downloading the stream's own script master: the download ends
/// within a second (the body read watches the stop, not only the read timeout) and the factory throws the stream's
/// closed error. The loopback script master announces a large body, sends a part of it and then stalls; the read timeout
/// is 10 s, so only the stop can end the read in time.
/// </summary>
public sealed class StreamScriptMasterTests
{
    private const string Closed = "stream is closed; create a new stream";

    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task StopEndsTheBlockingFactorysDownloadAndTheFactoryThrowsTheClosedError()
    {
        await using var s = new StallingScriptMaster();
        s.H.Stream.Start();
        _ = s.H.Server.WaitForPeer(0);
        Task<LiveOptionChain> factory = Task.Run(
            () => s.H.Stream.OptionChain(Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1 }),
            TestContext.Current.CancellationToken);
        s.WaitForTheBodyToStall();

        TimeSpan took = await StopAndTime(s, factory);

        Assert.True(took < StopLimit, "the factory ended " + took + " after Stop");
        TradeSmartException error = await Assert.ThrowsAsync<TradeSmartException>(() => factory);
        Assert.Equal(typeof(TradeSmartException), error.GetType());
        Assert.Equal(Closed, error.Message);
    }

    [Fact]
    public async Task StopEndsTheAsyncFactorysDownloadAndTheFactoryThrowsTheClosedError()
    {
        await using var s = new StallingScriptMaster();
        await s.H.Stream.StartAsync(TestContext.Current.CancellationToken);
        _ = s.H.Server.WaitForPeer(0);
        Task<LiveOptionChain> factory = s.H.Stream.OptionChainAsync(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1 }, TestContext.Current.CancellationToken);
        s.WaitForTheBodyToStall();

        TimeSpan took = await StopAndTime(s, factory);

        Assert.True(took < StopLimit, "the factory ended " + took + " after Stop");
        TradeSmartException error = await Assert.ThrowsAsync<TradeSmartException>(() => factory);
        Assert.Equal(typeof(TradeSmartException), error.GetType());
        Assert.Equal(Closed, error.Message);
    }

    /// <summary>
    /// A Stop that lands after the factory's own check but before the download starts: the script master refuses to
    /// start (its "client is closed" refusal), and the factory throws the stream's closed error instead; nothing is sent.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStopBetweenTheFactorysCheckAndTheDownloadIsTheClosedError(bool useAsync)
    {
        await using var s = new StallingScriptMaster();
        s.H.Stream.Start();
        _ = s.H.Server.WaitForPeer(0);
        s.H.Stream.BeforeChainDownload = () => s.H.Stream.Stop();
        var parameters = new OptionChainParams { Strike = 25000, Count = 1 };

        TradeSmartException error = useAsync
            ? await Assert.ThrowsAsync<TradeSmartException>(
                () => s.H.Stream.OptionChainAsync(Exchange.NFO, "NIFTY", parameters, TestContext.Current.CancellationToken))
            : Assert.Throws<TradeSmartException>(() => s.H.Stream.OptionChain(Exchange.NFO, "NIFTY", parameters));

        Assert.Equal(typeof(TradeSmartException), error.GetType());
        Assert.Equal(Closed, error.Message);
        await s.Http.StopAsync();
        Assert.Empty(s.Http.Requests);
    }

    /// <summary>The caller's own cancellation still ends the async factory with <see cref="OperationCanceledException"/>.</summary>
    [Fact]
    public async Task TheCallersCancellationIsStillACancellation()
    {
        await using var s = new StallingScriptMaster();
        await s.H.Stream.StartAsync(TestContext.Current.CancellationToken);
        _ = s.H.Server.WaitForPeer(0);
        using var cancel = new CancellationTokenSource();
        Task<LiveOptionChain> factory = s.H.Stream.OptionChainAsync(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1 }, cancel.Token);
        s.WaitForTheBodyToStall();

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => factory.WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken));
        s.H.Stream.Stop();
    }

    /// <summary>Stops the stream on another thread and times how long the factory takes to end after the stop began.</summary>
    private static async Task<TimeSpan> StopAndTime(StallingScriptMaster s, Task<LiveOptionChain> factory)
    {
        var watch = Stopwatch.StartNew();
        var stop = Task.Run(() => s.H.Stream.Stop(), TestContext.Current.CancellationToken);
        try
        {
            await factory.WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken);
        }
        catch (Exception error) when (error is not TimeoutException)
        {
            // the factory's own error is asserted by the caller
        }

        TimeSpan took = watch.Elapsed;
        await stop.WaitAsync(StreamHarness.Wait, TestContext.Current.CancellationToken);
        return took;
    }

    /// <summary>
    /// A stream whose script master is a loopback server that answers <c>200</c> with a 4 MB <c>Content-Length</c>, sends
    /// 1 KB of it and then holds the connection until the server stops.
    /// </summary>
    private sealed class StallingScriptMaster : IAsyncDisposable
    {
        private const int Announced = 4_000_000;
        private const int Sent = 1024;

        private readonly string _folder = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "tradesmart-tests", Guid.NewGuid().ToString("N"))).FullName;

        public StallingScriptMaster()
        {
            Http = new LoopbackHttpServer(_ => ServerAction.RespondAndHold, responder: _ => Response());
            H = new StreamHarness(settings => settings with
            {
                ScriptMasterBaseUrl = Http.BaseUri.ToString(),
                BaseUrl = Http.BaseUri.ToString(),
                InstrumentsDir = _folder,
                ReadTimeout = 10,
            });
        }

        public LoopbackHttpServer Http { get; }

        public StreamHarness H { get; }

        /// <summary>Waits until the download's request arrived, then a little longer, so the body read is under way.</summary>
        public void WaitForTheBodyToStall()
        {
            StreamHarness.WaitUntil(() => Http.Requests.Count == 1 && Http.Requests[0].Body is not null, "the script-master request");
            Thread.Sleep(300);
        }

        public async ValueTask DisposeAsync()
        {
            await H.DisposeAsync();
            await Http.DisposeAsync();
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }

        private static string Response() =>
            "HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nContent-Length: "
            + Announced.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n"
            + Encoding.Latin1.GetString(new byte[Sent]);
    }
}
