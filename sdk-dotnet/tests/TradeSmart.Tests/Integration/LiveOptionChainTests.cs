using System.Globalization;
using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Streaming;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// The live option chain on the public stream (contract §9.4, §9.9): contracts from a
/// loopback script master, values from touchline messages of a loopback WebSocket server, the window, the
/// recentres, the key holders shared with the client's own subscriptions, <c>Updated</c> on the callbacks thread,
/// reconnect, close and stop. Building, reading, recentring, reconnecting and disposing a chain send no REST request:
/// the loopback HTTP server (both the script-master and the REST base URL) sees only the script-master GET.
/// </summary>
/// <remarks>
/// The script master is NIFTY options on NFO, expiries 03-Dec-2026 and 10-Dec-2026, strikes 24000 to 26000 in steps of
/// 50; on 03-Dec the CE of strike <c>s</c> has token <c>50000 + 2 × (s − 24000) / 50</c> and its PE the next token.
/// The stream's clock is a <see cref="FakeClock"/> at 2026-11-30 10:00 IST.
/// </remarks>
public sealed class LiveOptionChainTests
{
    private const string CallbacksThread = "tradesmart-callbacks";
    private const string Underlying = "NSE|26000";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    // --- no REST request (§9.9)

    [Fact]
    public async Task BuildingReadingRecentringReconnectingAndDisposingSendNoRestRequest()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();

        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 2, Underlying = Underlying });
        StreamHarness.WaitUntil(() => chain.Rows().All(r => r.LastPrice is not null), "the acknowledgements");
        _ = chain.Snapshot();
        chain.Recenter(25200);
        StreamHarness.WaitUntil(() => chain.Rows().All(r => r.LastPrice is not null), "the new window's acknowledgements");
        c.H.Server.WaitForPeer(0).Drop();
        c.H.AdvanceUntil(() => c.H.Server.Peers.Count == 2 && c.H.Stream.State == StreamState.CONNECTED, "the reconnect");
        _ = chain.Rows();
        await chain.DisposeAsync();
        c.H.Stream.Stop();
        await c.Http.StopAsync();

        ReceivedRequest request = Assert.Single(c.Http.Requests);
        Assert.Equal("GET /NFO_symbols.txt.zip HTTP/1.1", request.RequestLine);
    }

    // --- window and reading (§9.9)

    [Fact]
    public async Task TheWindowIsCountListedStrikesOnEachSideWithCeAndPe()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);

        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, " nifty ", new OptionChainParams { Strike = "25010", Count = 2 });

        Assert.Equal([24950m, 25000m, 25050m, 25100m], chain.Strikes);
        Assert.Equal(25000m, chain.Centre);
        Assert.Equal(new DateOnly(2026, 12, 3), chain.Expiry);
        Assert.Equal(Exchange.NFO, chain.Exchange);
        Assert.Equal("nifty", chain.Symbol);
        Assert.False(chain.IsClosed);
        List<string> sent = KeysOf(WaitForFrame(peer, "t"));
        Assert.Equal(
            Window(24950, 25100).Order(StringComparer.Ordinal),
            sent.Order(StringComparer.Ordinal));
        Assert.Equal(
            [(24950m, "CE"), (24950m, "PE"), (25000m, "CE"), (25000m, "PE"), (25050m, "CE"), (25050m, "PE"), (25100m, "CE"), (25100m, "PE")],
            chain.Rows().Select(r => (r.Strike, r.OptionType)));
        Assert.Equal(Token(25000, "CE"), chain.Rows()[2].Token);
        Assert.Equal("NIFTY03DEC2625000CE", chain.Rows()[2].Tradingsymbol);
        Assert.Equal(
            "LiveOptionChain(exchange=NFO, symbol=nifty, expiry=2026-12-03, centre=25000, closed=false)", chain.ToString());
    }

    [Fact]
    public async Task AnExpiryCanBeChosen()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();

        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1, Expiry = new DateOnly(2026, 12, 10) });

        Assert.Equal(new DateOnly(2026, 12, 10), chain.Expiry);
        Assert.Equal([25000m, 25050m], chain.Strikes);
        Assert.All(chain.Rows(), r => Assert.StartsWith("6", r.Token, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TicksUpdateRowsAndRaiseUpdatedOnTheCallbacksThread()
    {
        await using var c = new ChainHarness();
        var updates = new Updates();
        var clientTicks = new List<string>();
        c.H.Stream.Touchline += (_, m) =>
        {
            lock (clientTicks)
            {
                clientTicks.Add(m.T);
            }
        };
        c.H.Stream.Start();
        LiveOptionChain? created = null;
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO,
            "NIFTY",
            new OptionChainParams { Strike = 25000, Count = 1, Updated = updates.Handler((sender, _) => created ??= sender) });
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        StreamHarness.WaitUntil(() => updates.Count >= 4, "the acknowledgements' updates");
        c.H.Clock.Advance(TimeSpan.FromSeconds(1));

        string ce = Token(25000, "CE");
        c.H.SendAndWaitRead(
            peer,
            "{\"t\":\"tf\",\"e\":\"NFO\",\"tk\":\"" + ce + "\",\"lp\":\"12.50\",\"bp1\":\"12.45\",\"sp1\":\"12.55\",\"oi\":\"1500\",\"poi\":\"1400\",\"v\":\"900\"}");
        StreamHarness.WaitUntil(() => updates.Rows.Any(r => r.LastPrice == 12.50m), "the tick's update");

        ChainRow row = chain.Rows().Single(r => r.Token == ce);
        Assert.Equal(12.50m, row.LastPrice);
        Assert.Equal(12.45m, row.Bid);
        Assert.Equal(12.55m, row.Ask);
        Assert.Equal(1500m, row.OpenInterest);
        Assert.Equal(1400m, row.PreviousOpenInterest);
        Assert.Equal(900m, row.Volume);
        Assert.Equal(10.10m, row.Close);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 10, 0, 1, TimeSpan.FromHours(5.5)), row.UpdatedAt);
        Assert.Equal(TimeSpan.FromHours(5.5), row.UpdatedAt!.Value.Offset);
        Assert.All(updates.Threads, t => Assert.Equal(CallbacksThread, t));
        Assert.Same(chain, created);
        lock (clientTicks)
        {
            Assert.Empty(clientTicks); // chain-only keys never reach the client's handlers
        }
    }

    [Fact]
    public async Task TheSnapshotNamesTheContractsWithNoTickYet()
    {
        await using var c = new ChainHarness { AckOptions = false };
        c.H.Stream.Start();
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1 });
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        _ = WaitForFrame(peer, "t");
        Assert.All(chain.Rows(), r => Assert.Null(r.LastPrice));
        Assert.All(chain.Rows(), r => Assert.Null(r.UpdatedAt));

        c.H.SendAndWaitRead(peer, "{\"t\":\"tk\",\"e\":\"NFO\",\"tk\":\"" + Token(25050, "PE") + "\",\"lp\":\"7.00\",\"oi\":\"10\"}");
        StreamHarness.WaitUntil(() => chain.Rows().Any(r => r.LastPrice is not null), "the row");
        OptionChainSnapshot snapshot = chain.Snapshot();

        Assert.Equal("NFO", snapshot.Exchange);
        Assert.Equal("NIFTY", snapshot.Tradingsymbol);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.FromHours(5.5)), snapshot.FetchedAt);
        ChainRow only = Assert.Single(snapshot.Rows);
        Assert.Equal((25050m, "PE", 7.00m, 10m), (only.Strike, only.OptionType, only.LastPrice, only.OpenInterest));
        Assert.Equal(
            ["NIFTY03DEC2625000CE", "NIFTY03DEC2625000PE", "NIFTY03DEC2625050CE"],
            snapshot.Missing);
    }

    [Fact]
    public async Task UpdatedFollowsTheClientsOwnTouchlineHandlerForASharedKey()
    {
        await using var c = new ChainHarness();
        var order = new List<string>();
        var threads = new List<string?>();
        string ce = Token(25000, "CE");
        c.H.Stream.Touchline += (_, m) =>
        {
            lock (order)
            {
                order.Add("Touchline:" + ((m as TouchlineFeed)?.LastPrice?.ToString(CultureInfo.InvariantCulture) ?? m.T));
                threads.Add(Thread.CurrentThread.Name);
            }
        };
        c.H.Stream.Start();
        c.H.Stream.SubscribeTouchline("NFO|" + ce);
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        _ = WaitForFrame(peer, "t");
        // The client's own acknowledgement must reach its handler first: delivered late (a busy callbacks thread), its
        // Updated would carry the newest values already read, the 9.95 below, ahead of the client's handler for that tick.
        StreamHarness.WaitUntil(
            () =>
            {
                lock (order)
                {
                    return order.Contains("Touchline:tk");
                }
            },
            "the client's acknowledgement");
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO,
            "NIFTY",
            new OptionChainParams
            {
                Strike = 25000,
                Count = 1,
                Updated = (_, row) =>
                {
                    if (row.Token == ce && row.LastPrice == 9.95m)
                    {
                        lock (order)
                        {
                            order.Add("Updated:" + row.LastPrice.Value.ToString(CultureInfo.InvariantCulture));
                            threads.Add(Thread.CurrentThread.Name);
                        }
                    }
                },
            });
        _ = WaitForFrame(peer, "t", 1);

        c.H.SendAndWaitRead(peer, "{\"t\":\"tf\",\"e\":\"NFO\",\"tk\":\"" + ce + "\",\"lp\":\"9.95\"}");
        StreamHarness.WaitUntil(
            () =>
            {
                lock (order)
                {
                    return order.Contains("Updated:9.95");
                }
            },
            "the update");

        lock (order)
        {
            Assert.Equal(["Touchline:9.95", "Updated:9.95"], order.Where(e => e.EndsWith("9.95", StringComparison.Ordinal)));
            Assert.All(threads, t => Assert.Equal(CallbacksThread, t));
        }

        Assert.Equal(9.95m, chain.Rows().Single(r => r.Token == ce).LastPrice);
    }

    // --- validation (§9.9), before anything is downloaded or subscribed

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task ACountOutside1To50IsRefusedAndNothingIsSubscribed(int count)
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);

        RequestValidationException e = Assert.Throws<RequestValidationException>(
            () => c.H.Stream.OptionChain(Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = count }));
        RequestValidationException async = await Assert.ThrowsAsync<RequestValidationException>(
            () => c.H.Stream.OptionChainAsync(
                Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = count }, TestContext.Current.CancellationToken));

        Assert.Equal("count", Assert.Single(e.Errors).Loc[0]);
        Assert.Equal("count", Assert.Single(async.Errors).Loc[0]);
        AssertNothingSubscribed(c, peer);
        Assert.Empty(c.Http.Requests);
    }

    [Theory]
    [InlineData("auto_recenter_without_underlying", "NFO", "auto_recenter")]
    [InlineData("neither_strike_nor_underlying", "NFO", "strike")]
    [InlineData("exchange_without_options", "NSE", "exchange")]
    [InlineData("underlying_not_one_key", "NFO", "underlying")]
    [InlineData("strike_text", "NFO", "strike")]
    [InlineData("strike_nan", "NFO", "strike")]
    public async Task InvalidArgumentsAreRefusedBeforeAnyDownload(string which, string exchange, string field)
    {
        OptionChainParams parameters = which switch
        {
            "auto_recenter_without_underlying" => new OptionChainParams { Strike = 25000, AutoRecenter = true },
            "neither_strike_nor_underlying" => new OptionChainParams(),
            "exchange_without_options" => new OptionChainParams { Strike = 25000 },
            "underlying_not_one_key" => new OptionChainParams { Underlying = "NSE" },
            "strike_text" => new OptionChainParams { Strike = "abc" },
            _ => new OptionChainParams { Strike = double.NaN },
        };
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);

        RequestValidationException e = Assert.Throws<RequestValidationException>(
            () => c.H.Stream.OptionChain(Exchange.Of(exchange), "NIFTY", parameters));

        Assert.Equal(field, Assert.Single(e.Errors).Loc[0]);
        AssertNothingSubscribed(c, peer);
        Assert.Empty(c.Http.Requests);
    }

    [Fact]
    public async Task ABlankSymbolIsRefusedBeforeAnyDownload()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();

        RequestValidationException e = Assert.Throws<RequestValidationException>(
            () => c.H.Stream.OptionChain(Exchange.NFO, "  ", new OptionChainParams { Strike = 25000 }));

        Assert.Equal("symbol", Assert.Single(e.Errors).Loc[0]);
        Assert.Empty(c.Http.Requests);
    }

    [Fact]
    public async Task NoMatchingSeriesIsRefusedBeforeSubscribing()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);

        ArgumentException e = Assert.Throws<ArgumentException>(
            () => c.H.Stream.OptionChain(Exchange.NFO, "SENSEX", new OptionChainParams { Strike = 25000, Underlying = Underlying }));

        Assert.StartsWith("no option contracts for symbol \"SENSEX\" on NFO", e.Message, StringComparison.Ordinal);
        AssertNothingSubscribed(c, peer);
    }

    [Fact]
    public async Task AScriptMasterFailureSubscribesNothingAndTheStreamStaysUsable()
    {
        await using var c = new ChainHarness { HttpStatus = "404 Not Found" };
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);

        NotFoundException e = Assert.Throws<NotFoundException>(
            () => c.H.Stream.OptionChain(Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Underlying = Underlying }));

        Assert.Equal("script_master", e.Endpoint);
        AssertNothingSubscribed(c, peer);
        c.H.Stream.SubscribeTouchline("NSE|22");
        Assert.Equal(["NSE|22"], KeysOf(WaitForFrame(peer, "t")));
    }

    // --- holders (§9.4)

    [Fact]
    public async Task DisposingTheChainUnsubscribesItsInstrumentsOnce()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1, Underlying = Underlying });
        StreamHarness.WaitUntil(() => chain.Rows().All(r => r.LastPrice is not null), "the acknowledgements");
        List<ChainRow> before = [.. chain.Rows()];

        chain.Dispose();
        chain.Dispose();

        Assert.True(chain.IsClosed);
        Assert.Equal(
            Window(25000, 25050).Append(Underlying).Order(StringComparer.Ordinal),
            KeysOf(WaitForFrame(peer, "u")).Order(StringComparer.Ordinal));
        c.H.Stream.SubscribeTouchline("NSE|22");
        Assert.Equal(["NSE|22"], KeysOf(WaitForFrame(peer, "t", 1)));
        Assert.Single(Frames(peer, "u"));
        Assert.Equal(before, chain.Rows()); // a closed chain reads its last values
    }

    [Fact]
    public async Task TheClientsUnsubscribeKeepsAChainHeldKey()
    {
        await using var c = new ChainHarness();
        var clientTicks = new List<string>();
        c.H.Stream.Touchline += (_, m) =>
        {
            lock (clientTicks)
            {
                clientTicks.Add(m.T);
            }
        };
        var updates = new Updates();
        string ce = Token(25000, "CE");
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        c.H.Stream.SubscribeTouchline("NFO|" + ce);
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1, Updated = updates.Handler() });
        _ = WaitForFrame(peer, "t", 1);

        c.H.Stream.UnsubscribeTouchline("NFO|" + ce);
        c.H.Stream.SubscribeTouchline("NSE|22");
        Assert.Equal(["NSE|22"], KeysOf(WaitForFrame(peer, "t", 2)));
        Assert.Empty(Frames(peer, "u")); // no u: the chain still holds the key
        StreamHarness.WaitUntil(() => updates.Count >= 3, "the acknowledgements' updates"); // the client's key: no new ack
        lock (clientTicks)
        {
            clientTicks.Clear();
        }

        c.H.SendAndWaitRead(peer, "{\"t\":\"tf\",\"e\":\"NFO\",\"tk\":\"" + ce + "\",\"lp\":\"3.30\"}");
        StreamHarness.WaitUntil(() => updates.Rows.Any(r => r.LastPrice == 3.30m), "the chain's update");
        Assert.Equal(3.30m, chain.Rows().Single(r => r.Token == ce).LastPrice);
        lock (clientTicks)
        {
            Assert.Empty(clientTicks);
        }
    }

    [Fact]
    public async Task RecenterSubscribesTheNewContractsFirstThenReleasesTheDroppedOnes()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 2 });
        StreamHarness.WaitUntil(() => chain.Rows().All(r => r.LastPrice is not null), "the acknowledgements");
        c.AckOptions = false;
        ChainRow kept = chain.Rows().Single(r => r.Token == Token(25100, "CE"));

        chain.Recenter(25100);

        Assert.Equal([25050m, 25100m, 25150m, 25200m], chain.Strikes);
        Assert.Equal(25100m, chain.Centre);
        string added = WaitForFrame(peer, "t", 1);
        string dropped = WaitForFrame(peer, "u");
        List<string> frames = [.. peer.Frames];
        Assert.True(frames.IndexOf(added) < frames.IndexOf(dropped), "t before u");
        Assert.Equal(Window(25150, 25200).Order(StringComparer.Ordinal), KeysOf(added).Order(StringComparer.Ordinal));
        Assert.Equal(Window(24950, 25000).Order(StringComparer.Ordinal), KeysOf(dropped).Order(StringComparer.Ordinal));
        Assert.Equal(kept, chain.Rows().Single(r => r.Token == Token(25100, "CE")));
    }

    [Fact]
    public async Task ADuplicatedScriptMasterRowInTheWindowBuildsTheChainAndKeepsItConsistent()
    {
        string ce = Token(25000, "CE");
        await using var c = new ChainHarness
        {
            ExtraRows = $"NFO,{ce},75,NIFTY,NIFTY03DEC2625000CE,03-DEC-2026,OPTIDX,CE,25000,0.05,\n",
        };
        var updates = new Updates();
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);

        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1, Updated = updates.Handler() });
        StreamHarness.WaitUntil(() => chain.Rows().All(r => r.LastPrice is not null), "the acknowledgements");
        c.H.SendAndWaitRead(peer, "{\"t\":\"tf\",\"e\":\"NFO\",\"tk\":\"" + ce + "\",\"lp\":\"12.50\"}");
        StreamHarness.WaitUntil(() => updates.Rows.Any(r => r.Token == ce && r.LastPrice == 12.50m), "the tick's update");

        Assert.Equal([25000m, 25050m], chain.Strikes);
        Assert.Equal(
            Window(25000, 25050).Order(StringComparer.Ordinal),
            KeysOf(WaitForFrame(peer, "t")).Order(StringComparer.Ordinal));
        Assert.Equal(
            Window(25000, 25050).Select(k => k[4..]).Order(StringComparer.Ordinal),
            chain.Rows().Select(r => r.Token).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        Assert.All(chain.Rows().Where(r => r.Token == ce), r => Assert.Equal(12.50m, r.LastPrice));
        Assert.All(chain.Rows().Where(r => r.Token != ce), r => Assert.Equal(10.00m, r.LastPrice));
    }

    [Fact]
    public async Task AnExplicitRecenterReadsTheScriptMasterAgain()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 26000, Count = 1 });
        Assert.Equal([26000m], chain.Strikes);

        c.RewriteCachedFile(Content(extraStrike: 26050));
        chain.Recenter(26000);
        Assert.Equal([26000m, 26050m], chain.Strikes);

        c.RewriteCachedFile(Content(firstExpiry: false));
        ArgumentException e = Assert.Throws<ArgumentException>(() => chain.Recenter(25000));
        Assert.Contains("2026-12-03", e.Message, StringComparison.Ordinal);
        Assert.Equal([26000m, 26050m], chain.Strikes);
        Assert.Equal(26000m, chain.Centre);
        Assert.Single(c.Http.Requests);
    }

    // --- automatic recentre (§9.9)

    [Fact]
    public async Task AutoRecenterNeedsTwoListedStrikesAndTriesAtMostOncePerFiveSeconds()
    {
        await using var c = new ChainHarness { UnderlyingPrice = "25000.00" };
        Func<int> moves = CountMoves(c);
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO,
            "NIFTY",
            new OptionChainParams { Strike = 25000, Count = 1, Underlying = Underlying, AutoRecenter = true });
        StreamHarness.WaitUntil(() => c.H.Stream.Snapshot(Underlying) is not null, "the underlying's acknowledgement");
        int before = moves();

        // The feed decides on the reader thread, before the message after it is read: no try now means none later.
        SendUnderlying(c, peer, "25060.00"); // one listed strike away
        Assert.Equal(before, moves());
        Assert.Equal(25000m, chain.Centre);

        SendUnderlying(c, peer, "25110.00"); // two listed strikes away: 25100
        StreamHarness.WaitUntil(() => chain.Centre == 25100m, "the automatic recentre");
        Assert.Equal(before + 1, moves());

        c.H.Clock.Advance(TimeSpan.FromSeconds(3));
        SendUnderlying(c, peer, "25210.00"); // two away again, but within 5 s of the last try
        Assert.Equal(before + 1, moves());
        Assert.Equal(25100m, chain.Centre);

        c.H.Clock.Advance(TimeSpan.FromSeconds(2));
        SendUnderlying(c, peer, "25210.00");
        StreamHarness.WaitUntil(() => chain.Centre == 25200m, "the second automatic recentre");
        Assert.Equal([25200m, 25250m], chain.Strikes);
        Assert.Equal(before + 2, moves());
    }

    [Fact]
    public async Task ARefusedAutomaticRecentreGoesToErrorAndStillStartsTheWait()
    {
        await using var c = new ChainHarness { UnderlyingPrice = "25000.00" };
        Func<int> moves = CountMoves(c);
        var errors = new List<Exception>();
        c.H.Stream.Error += (_, e) =>
        {
            lock (errors)
            {
                errors.Add(e);
            }
        };
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO,
            "NIFTY",
            new OptionChainParams { Strike = 25000, Count = 1, Underlying = Underlying, AutoRecenter = true });
        StreamHarness.WaitUntil(() => c.H.Stream.Snapshot(Underlying) is not null, "the underlying's acknowledgement");
        c.H.Stream.SubscribeTouchline(Enumerable.Range(1, 993).Select(i => "BSE|" + i.ToString(CultureInfo.InvariantCulture)).ToList());

        SendUnderlying(c, peer, "25110.00"); // needs 4 more keys: 1002 > 1000
        StreamHarness.WaitUntil(() => ErrorCount(errors) == 1, "the refusal");
        Assert.IsType<SubscriptionLimitException>(errors[0]);
        Assert.Equal(25000m, chain.Centre);
        Assert.Contains(c.H.LinesAt(LogLevel.Warning), l => l.Message.Contains("live option chain", StringComparison.Ordinal));
        int tried = moves();

        c.H.Clock.Advance(TimeSpan.FromSeconds(1));
        SendUnderlying(c, peer, "25110.00");
        Assert.Equal(tried, moves()); // within 5 s of the refused try: no new try
        c.H.WaitDelivered(peer);
        Assert.Equal(1, ErrorCount(errors));

        c.H.Clock.Advance(TimeSpan.FromSeconds(4));
        SendUnderlying(c, peer, "25110.00");
        StreamHarness.WaitUntil(() => ErrorCount(errors) == 2, "the retry five seconds after the refused try");
        Assert.Equal(25000m, chain.Centre);
    }

    // --- the centre from the underlying (§9.9)

    [Fact]
    public async Task WithoutAStrikeTheFirstWindowComesFromTheUnderlyingsAcknowledgement()
    {
        await using var c = new ChainHarness { AckUnderlying = false };
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);

        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Count = 1, Underlying = Underlying });

        Assert.Null(chain.Centre);
        Assert.Empty(chain.Rows());
        Assert.Empty(chain.Strikes);
        Assert.Equal([Underlying], KeysOf(WaitForFrame(peer, "t")));

        c.H.SendAndWaitRead(peer, "{\"t\":\"tk\",\"e\":\"NSE\",\"tk\":\"26000\",\"lp\":\"25030.00\"}");
        StreamHarness.WaitUntil(() => chain.Centre == 25050m, "the first window");
        Assert.Equal(Window(25050, 25100).Order(StringComparer.Ordinal), KeysOf(WaitForFrame(peer, "t", 1)).Order(StringComparer.Ordinal));
        Assert.Equal(4, chain.Rows().Count);
    }

    [Fact]
    public async Task WithoutAStrikeAKnownUnderlyingPriceFillsTheWindowBeforeReturning()
    {
        await using var c = new ChainHarness { UnderlyingPrice = "25010.00" };
        c.H.Stream.Start();
        c.H.Stream.SubscribeTouchline(Underlying);
        StreamHarness.WaitUntil(() => c.H.Stream.Snapshot(Underlying) is not null, "the underlying's acknowledgement");

        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Count = 1, Underlying = Underlying });

        Assert.Equal(25000m, chain.Centre);
        Assert.Equal([25000m, 25050m], chain.Strikes);
        Assert.Equal(4, chain.Rows().Count);
    }

    // --- UI thread

    [Fact]
    public async Task OptionChainReturnsOnAUiThread()
    {
        await using var c = new ChainHarness();
        LiveOptionChain? chain = null;

        SingleThreadSyncContext.RunBlocking(
            () =>
            {
                c.H.Stream.Start();
                chain = c.H.Stream.OptionChain(
                    Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1, Underlying = Underlying });
                chain.Recenter(25100);
                chain.Dispose();
            },
            Limit);

        Assert.NotNull(chain);
        Assert.True(chain.IsClosed);
    }

    [Fact]
    public async Task OptionChainAsyncCompletesOnAUiThread()
    {
        await using var c = new ChainHarness { UnderlyingPrice = "25010.00" };
        Thread? resumedOn = null;

        SingleThreadSyncContext.Run(
            async context =>
            {
                await c.H.Stream.StartAsync(TestContext.Current.CancellationToken);
                await c.H.Stream.SubscribeTouchlineAsync(Underlying, TestContext.Current.CancellationToken);
                StreamHarness.WaitUntil(() => c.H.Stream.Snapshot(Underlying) is not null, "the underlying");
                LiveOptionChain chain = await c.H.Stream.OptionChainAsync(
                    Exchange.NFO, "NIFTY", new OptionChainParams { Count = 1, Underlying = Underlying }, TestContext.Current.CancellationToken);
                Assert.Equal(25000m, chain.Centre);
                await chain.RecenterAsync(25100, TestContext.Current.CancellationToken);
                await chain.DisposeAsync();
                resumedOn = Thread.CurrentThread;
                Assert.Same(context.Thread, resumedOn);
            },
            Limit);

        Assert.NotNull(resumedOn);
    }

    // --- reconnect, errors, close and stop (§9.9)

    [Fact]
    public async Task AReconnectReplaysEveryHeldKeyOnceAndKeepsTheRows()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        c.H.Stream.SubscribeTouchline("NFO|" + Token(25000, "CE"));
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1, Underlying = Underlying });
        StreamHarness.WaitUntil(() => chain.Rows().All(r => r.LastPrice is not null), "the acknowledgements");
        List<ChainRow> before = [.. chain.Rows()];
        c.AckOptions = false;
        c.AckUnderlying = false;

        c.H.Server.WaitForPeer(0).Drop();
        c.H.AdvanceUntil(() => c.H.Server.Peers.Count == 2 && c.H.Stream.State == StreamState.CONNECTED, "the reconnect");

        List<string> replayed = KeysOf(WaitForFrame(c.H.Server.WaitForPeer(1), "t"));
        Assert.Equal(
            Window(25000, 25050).Append(Underlying).Order(StringComparer.Ordinal),
            replayed.Order(StringComparer.Ordinal));
        Assert.Equal(replayed.Count, replayed.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(before, chain.Rows()); // last values and old UpdatedAt until the new acknowledgement
    }

    [Fact]
    public async Task AnUpdatedHandlerThatThrowsGoesToErrorAndTheChainGoesOn()
    {
        await using var c = new ChainHarness();
        var errors = new List<Exception>();
        c.H.Stream.Error += (_, e) =>
        {
            lock (errors)
            {
                errors.Add(e);
            }
        };
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO,
            "NIFTY",
            new OptionChainParams { Strike = 25000, Count = 1, Updated = (_, _) => throw new InvalidOperationException("synthetic") });
        StreamHarness.WaitUntil(() => ErrorCount(errors) >= 1, "the handler's error");
        // Every contract is acknowledged before the price below: a later acknowledgement would overwrite it.
        StreamHarness.WaitUntil(() => chain.Rows().All(r => r.LastPrice is not null), "the acknowledgements");

        string ce = Token(25050, "CE");
        c.H.SendAndWaitRead(peer, "{\"t\":\"tf\",\"e\":\"NFO\",\"tk\":\"" + ce + "\",\"lp\":\"4.40\"}");
        StreamHarness.WaitUntil(() => chain.Rows().Single(r => r.Token == ce).LastPrice == 4.40m, "the row");
        Assert.IsType<InvalidOperationException>(errors[0]);
        Assert.Contains(c.H.LinesAt(LogLevel.Error), l => l.Message.StartsWith("Updated handler raised", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DisposingTheChainFromInsideUpdatedReturnsAndStopsTheUpdates()
    {
        await using var c = new ChainHarness();
        int calls = 0;
        using var disposed = new ManualResetEventSlim();
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        using ManualResetEventSlim release = HoldCallbacks(c, peer);
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO,
            "NIFTY",
            new OptionChainParams
            {
                Strike = 25000,
                Count = 1,
                Updated = (sender, _) =>
                {
                    Interlocked.Increment(ref calls);
                    ((LiveOptionChain)sender!).Dispose();
                    disposed.Set();
                },
            });

        WaitWindowFed(c, peer, Window(25000, 25050)); // the whole first window waits for one delivery
        release.Set();
        Assert.True(disposed.Wait(Limit, TestContext.Current.CancellationToken));
        List<string> released = KeysOf(WaitForFrame(peer, "u"));
        Assert.Equal(Window(25000, 25050).Order(StringComparer.Ordinal), released.Order(StringComparer.Ordinal));
        c.H.SendAndWaitRead(peer, "{\"t\":\"tf\",\"e\":\"NFO\",\"tk\":\"" + Token(25000, "CE") + "\",\"lp\":\"1.10\"}");
        c.H.WaitDelivered(peer); // the tick, and any Updated it raised, were delivered before the marker
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.True(chain.IsClosed);
    }

    /// <summary>
    /// The first acknowledgement can raise <c>Updated</c> before the factory returns: the factory is held (test seam)
    /// once the first window is held until that first <c>Updated</c> has disposed the chain. The factory still returns
    /// the chain, closed, its keys released, and no further update comes.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposingTheChainFromTheFirstUpdatedBeforeTheFactoryReturnsReturnsTheClosedChain(bool async)
    {
        await using var c = new ChainHarness();
        int calls = 0;
        using var disposed = new ManualResetEventSlim();
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        using ManualResetEventSlim release = HoldCallbacks(c, peer);
        c.H.Stream.AfterChainHeld = () =>
        {
            WaitWindowFed(c, peer, Window(25000, 25050)); // the whole first window waits for one delivery
            release.Set();
            Assert.True(disposed.Wait(Limit), "the first Updated disposed the chain");
        };
        var parameters = new OptionChainParams
        {
            Strike = 25000,
            Count = 1,
            Updated = (sender, _) =>
            {
                Interlocked.Increment(ref calls);
                ((LiveOptionChain)sender!).Dispose();
                disposed.Set();
            },
        };

        LiveOptionChain chain = async
            ? await c.H.Stream.OptionChainAsync(Exchange.NFO, "NIFTY", parameters, TestContext.Current.CancellationToken)
            : c.H.Stream.OptionChain(Exchange.NFO, "NIFTY", parameters);

        Assert.True(chain.IsClosed);
        List<string> released = KeysOf(WaitForFrame(peer, "u"));
        Assert.Equal(Window(25000, 25050).Order(StringComparer.Ordinal), released.Order(StringComparer.Ordinal));
        c.H.SendAndWaitRead(peer, "{\"t\":\"tf\",\"e\":\"NFO\",\"tk\":\"" + Token(25000, "CE") + "\",\"lp\":\"1.10\"}");
        c.H.WaitDelivered(peer); // the tick, and any Updated it raised, were delivered before the marker
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    /// <summary>
    /// With no strike and an underlying someone already holds at a known price, a tick of the underlying while the factory
    /// subscribes makes the feed queue the first window: the factory then waits for that move. The move is held (test
    /// seam) until the factory waits; the first <c>Updated</c> disposes the chain during that wait, and the factory
    /// returns it closed, its keys released, with no further update.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposingTheChainFromTheFirstUpdatedWhileTheFactoryWaitsForTheQueuedFirstWindowReturnsTheClosedChain(bool async)
    {
        await using var c = new ChainHarness { UnderlyingPrice = "25000.00" };
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        c.H.Stream.SubscribeTouchline(Underlying);
        StreamHarness.WaitUntil(() => c.H.Stream.Snapshot(Underlying) is not null, "the underlying's acknowledgement");
        using ManualResetEventSlim release = HoldCallbacks(c, peer);
        Action? held = null;
        bool waited = false;
        int calls = 0;
        using var disposed = new ManualResetEventSlim();
        c.H.Stream.QueueChainMove = move =>
        {
            if (Interlocked.CompareExchange(ref held, move, null) is not null)
            {
                ThreadPool.UnsafeQueueUserWorkItem(static m => m(), move, preferLocal: false);
            }
        };
        c.H.Stream.AfterChainHeld = () => SendUnderlying(c, peer, "25010.00"); // the feed queues the first window
        c.H.Stream.BeforeChainMoveWait = () =>
        {
            waited = true;
            Action move = Volatile.Read(ref held) ?? throw new InvalidOperationException("no move was queued");
            ThreadPool.UnsafeQueueUserWorkItem(static m => m(), move, preferLocal: false);
            WaitWindowFed(c, peer, Window(25000, 25050)); // the whole first window waits for one delivery
            release.Set();
            Assert.True(disposed.Wait(Limit), "the first Updated disposed the chain");
        };
        var parameters = new OptionChainParams
        {
            Count = 1,
            Underlying = Underlying,
            Updated = (sender, _) =>
            {
                Interlocked.Increment(ref calls);
                ((LiveOptionChain)sender!).Dispose();
                disposed.Set();
            },
        };

        LiveOptionChain chain = async
            ? await Task.Run(() => c.H.Stream.OptionChainAsync(Exchange.NFO, "NIFTY", parameters, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken)
            : await Task.Run(() => c.H.Stream.OptionChain(Exchange.NFO, "NIFTY", parameters), TestContext.Current.CancellationToken);

        Assert.True(waited, "the factory waited for the queued first window");
        Assert.True(chain.IsClosed);
        List<string> released = KeysOf(WaitForFrame(peer, "u"));
        Assert.Equal(Window(25000, 25050).Order(StringComparer.Ordinal), released.Order(StringComparer.Ordinal));
        c.H.SendAndWaitRead(peer, "{\"t\":\"tf\",\"e\":\"NFO\",\"tk\":\"" + Token(25000, "CE") + "\",\"lp\":\"1.10\"}");
        c.H.WaitDelivered(peer);
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    /// <summary>
    /// A stream stop racing a dispose from the first <c>Updated</c>: the stop closes the chain first (its keys dropped),
    /// then the running handler disposes it. The factory still throws the closed error of a stopped stream: only a
    /// dispose that closed the chain itself makes the factory return it closed.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStreamStopThatClosesTheChainBeforeTheFirstUpdatedDisposesItStillMakesTheFactoryThrow(bool async)
    {
        await using var c = new ChainHarness();
        using var inHandler = new ManualResetEventSlim();
        using var disposed = new ManualResetEventSlim();
        c.H.Stream.Start();
        c.H.Stream.AfterChainHeld = () => Assert.True(disposed.Wait(Limit), "the first Updated disposed the chain");
        var parameters = new OptionChainParams
        {
            Strike = 25000,
            Count = 1,
            Updated = (sender, _) =>
            {
                var chain = (LiveOptionChain)sender!;
                if (inHandler.IsSet)
                {
                    return;
                }

                inHandler.Set();
                StreamHarness.WaitUntil(() => chain.IsClosed, "the stop to close the chain");
                chain.Dispose();
                disposed.Set();
            },
        };
        Task<LiveOptionChain> factory = async
            ? Task.Run(() => c.H.Stream.OptionChainAsync(Exchange.NFO, "NIFTY", parameters, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken)
            : Task.Run(() => c.H.Stream.OptionChain(Exchange.NFO, "NIFTY", parameters), TestContext.Current.CancellationToken);
        Assert.True(inHandler.Wait(Limit, TestContext.Current.CancellationToken), "the first Updated");

        c.H.Stream.Stop();

        TradeSmartException e = await Assert.ThrowsAsync<TradeSmartException>(() => factory.WaitAsync(Limit, TestContext.Current.CancellationToken));
        Assert.Equal("live option chain is closed", e.Message);
        Assert.True(disposed.IsSet);
    }

    [Fact]
    public async Task StoppingTheStreamClosesItsChainsWithoutU()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1, Underlying = Underlying });
        _ = WaitForFrame(peer, "t");

        c.H.Stream.Stop();

        Assert.True(chain.IsClosed);
        await peer.ClosedByClient.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Empty(Frames(peer, "u"));
        chain.Dispose(); // nothing to send any more
        Assert.Throws<TradeSmartException>(
            () => c.H.Stream.OptionChain(Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000 }));
    }

    /// <summary>
    /// A callback on the stream's stop token that throws (a download's own cancellation handling failing) neither makes
    /// Stop throw nor keeps the chains open.
    /// </summary>
    [Fact]
    public async Task AThrowingStopTokenCallbackStillClosesTheChains()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        LiveOptionChain chain = c.H.Stream.OptionChain(Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1 });
        _ = WaitForFrame(peer, "t");
        using CancellationTokenRegistration failing =
            c.H.Stream.StoppingToken.Register(static () => throw new InvalidOperationException("synthetic callback failure"));

        Exception? thrown = Record.Exception(() => c.H.Stream.Stop());

        Assert.Null(thrown);
        Assert.True(chain.IsClosed);
        Assert.True(c.H.Stream.StoppingToken.IsCancellationRequested);
    }

    /// <summary>
    /// Once Stop has been asked for, the stream's own script master refuses to start a download (a chain factory that
    /// passed its own check just before Stop downloads nothing).
    /// </summary>
    [Fact]
    public async Task AStoppedStreamsScriptMasterDownloadsNothing()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        _ = c.H.Server.WaitForPeer(0);

        c.H.Stream.Stop();

        Assert.Throws<ConfigurationException>(
            () => c.H.Stream.ChainScriptMaster().Index(Exchange.NFO, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ConfigurationException>(
            () => c.H.Stream.ChainScriptMaster().IndexAsync(Exchange.NFO, TestContext.Current.CancellationToken));
        await c.Http.StopAsync();
        Assert.Empty(c.Http.Requests);
    }

    [Fact]
    public async Task ChainOnlyTicksCoalesceWhileTheHandlersAreBehind()
    {
        await using var c = new ChainHarness();
        using var release = new ManualResetEventSlim();
        var updates = new Updates();
        string ce = Token(25000, "CE");
        c.H.Stream.Start();
        TestWebSocketServer.Peer peer = c.H.Server.WaitForPeer(0);
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO,
            "NIFTY",
            new OptionChainParams
            {
                Strike = 25000,
                Count = 1,
                Updated = updates.Handler((_, row) =>
                {
                    if (row.LastPrice == 0.01m)
                    {
                        release.Wait(Limit); // the handlers fall behind
                    }
                }),
            });
        StreamHarness.WaitUntil(() => updates.Count >= 4, "the acknowledgements' updates");

        c.H.SendAndWaitRead(peer, "{\"t\":\"tf\",\"e\":\"NFO\",\"tk\":\"" + ce + "\",\"lp\":\"0.01\"}");
        StreamHarness.WaitUntil(() => updates.Rows.Any(r => r.LastPrice == 0.01m), "the blocked handler");
        string[] ticks = [.. Enumerable.Range(1, 3000).Select(i =>
            "{\"t\":\"tf\",\"e\":\"NFO\",\"tk\":\"" + ce + "\",\"lp\":\"" + i.ToString(CultureInfo.InvariantCulture) + ".00\"}")];
        c.H.SendAndWaitRead(peer, ticks);
        release.Set();

        StreamHarness.WaitUntil(() => updates.Rows.Any(r => r.LastPrice == 3000m), "the latest row");
        Assert.InRange(updates.Count, 5, 8); // the waiting ticks of one contract came as one row
        Assert.Equal(3000m, chain.Rows().Single(r => r.Token == ce).LastPrice);
    }

    [Fact]
    public async Task AStreamThatEndsClosesItsChains()
    {
        await using var c = new ChainHarness(config => config with { ReconnectMaxAttempts = 0 });
        var errors = new List<Exception>();
        c.H.Stream.Error += (_, e) =>
        {
            lock (errors)
            {
                errors.Add(e);
            }
        };
        c.H.Stream.Start();
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1 });

        c.H.Server.WaitForPeer(0).Drop();
        StreamHarness.WaitUntil(() => c.H.Stream.State == StreamState.CLOSED, "the end of the stream");

        StreamHarness.WaitUntil(() => chain.IsClosed, "the chain closed");
        StreamHarness.WaitUntil(() => ErrorCount(errors) == 1, "the terminal error");
        Assert.IsType<NetworkException>(errors[0]);
        chain.Dispose();
    }

    [Fact]
    public async Task RecenterAfterDisposeIsRefused()
    {
        await using var c = new ChainHarness();
        c.H.Stream.Start();
        LiveOptionChain chain = c.H.Stream.OptionChain(
            Exchange.NFO, "NIFTY", new OptionChainParams { Strike = 25000, Count = 1 });
        await chain.DisposeAsync();

        Assert.Throws<TradeSmartException>(() => chain.Recenter(25100));
        await Assert.ThrowsAsync<TradeSmartException>(() => chain.RecenterAsync(25100, TestContext.Current.CancellationToken));
    }

    // --- helpers

    private static int ErrorCount(List<Exception> errors)
    {
        lock (errors)
        {
            return errors.Count;
        }
    }

    /// <summary>
    /// Counts the chains' automatic moves (test seam) and runs each on the thread pool as the stream does. The feed
    /// queues a move on the reader thread while it reads the underlying's tick, so after
    /// <see cref="StreamHarness.SendAndWaitRead"/> the count is final: a check that no move was tried needs no sleep.
    /// </summary>
    private static Func<int> CountMoves(ChainHarness c)
    {
        int moves = 0;
        c.H.Stream.QueueChainMove = move =>
        {
            Interlocked.Increment(ref moves);
            ThreadPool.UnsafeQueueUserWorkItem(static m => m(), move, preferLocal: false);
        };
        return () => Volatile.Read(ref moves);
    }

    private static void SendUnderlying(ChainHarness c, TestWebSocketServer.Peer peer, string price) =>
        c.H.SendAndWaitRead(peer, "{\"t\":\"tf\",\"e\":\"NSE\",\"tk\":\"26000\",\"lp\":\"" + price + "\"}");

    private static void AssertNothingSubscribed(ChainHarness c, TestWebSocketServer.Peer peer)
    {
        c.H.Stream.SubscribeOrders(); // a marker: every frame before it has been sent
        StreamHarness.WaitUntil(() => peer.Frames.Any(f => f.StartsWith("{\"t\":\"o\"", StringComparison.Ordinal)), "the marker");
        Assert.Empty(Frames(peer, "t"));
    }

    /// <summary>The CE token of <paramref name="strike"/> on 03-Dec-2026 (its PE is the next number).</summary>
    private static string Token(int strike, string type, int expiry = 0) =>
        ((expiry == 0 ? 50000 : 60000) + (2 * ((strike - 24000) / 50)) + (type == "PE" ? 1 : 0))
            .ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Holds the callbacks thread in an order-update handler until the returned event is set, so the chain updates read
    /// meanwhile wait for one delivery: a dispose from the first <c>Updated</c> then still has rows of the same delivery
    /// to refuse, which a broken closed guard would raise.
    /// </summary>
    private static ManualResetEventSlim HoldCallbacks(ChainHarness c, TestWebSocketServer.Peer peer)
    {
        var release = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        c.H.Stream.OrderUpdate += (_, update) =>
        {
            if (update.OrderId == "hold")
            {
                held.Set();
                Assert.True(release.Wait(Limit), "the held callbacks thread was released");
            }
        };
        peer.SendText("""{"t":"om","norenordno":"hold"}""");
        Assert.True(held.Wait(Limit), "the callbacks thread is held");
        return release;
    }

    /// <summary>Waits until the stream has read the acknowledgement of every key (so the chain was fed each one).</summary>
    private static void WaitWindowFed(ChainHarness c, TestWebSocketServer.Peer peer, List<string> keys)
    {
        StreamHarness.WaitUntil(() => keys.All(k => c.H.Stream.Snapshot(k) is not null), "the window's acknowledgements");
        c.H.SendAndWaitRead(peer); // a frame after them: every acknowledgement was handled
    }

    private static List<string> Window(int from, int to)
    {
        var keys = new List<string>();
        for (int strike = from; strike <= to; strike += 50)
        {
            keys.Add("NFO|" + Token(strike, "CE"));
            keys.Add("NFO|" + Token(strike, "PE"));
        }

        return keys;
    }

    private static List<string> Frames(TestWebSocketServer.Peer peer, string type) =>
        [.. peer.Frames.Where(f => Type(f) == type)];

    private static string WaitForFrame(TestWebSocketServer.Peer peer, string type, int index = 0)
    {
        StreamHarness.WaitUntil(() => Frames(peer, type).Count > index, "frame " + type + " #" + index);
        return Frames(peer, type)[index];
    }

    private static string? Type(string frame) =>
        JsonReader.Parse(frame) is OrderedMap map && map.TryGetValue("t", out object? t) ? t as string : null;

    private static List<string> KeysOf(string frame) =>
        [.. ((string)((OrderedMap)JsonReader.Parse(frame)!)["k"]!).Split('#')];

    private static string Content(int extraStrike = 0, bool firstExpiry = true)
    {
        var text = new StringBuilder("Exchange,Token,LotSize,Symbol,TradingSymbol,Expiry,Instrument,OptionType,StrikePrice,TickSize,\n");
        foreach ((string expiry, string code, int expiryIndex) in new[] { ("03-DEC-2026", "03DEC26", 0), ("10-DEC-2026", "10DEC26", 1) })
        {
            if (expiryIndex == 0 && !firstExpiry)
            {
                continue;
            }

            for (int strike = 24000; strike <= 26000; strike += 50)
            {
                foreach (string type in new[] { "CE", "PE" })
                {
                    text.Append(CultureInfo.InvariantCulture, $"NFO,{Token(strike, type, expiryIndex)},75,NIFTY,NIFTY{code}{strike}{type},{expiry},OPTIDX,{type},{strike},0.05,\n");
                }
            }
        }

        if (extraStrike > 0)
        {
            foreach (string type in new[] { "CE", "PE" })
            {
                text.Append(CultureInfo.InvariantCulture, $"NFO,{Token(extraStrike, type)},75,NIFTY,NIFTY03DEC26{extraStrike}{type},03-DEC-2026,OPTIDX,{type},{extraStrike},0.05,\n");
            }
        }

        text.Append("NFO,70001,75,BANKNIFTY,BANKNIFTY03DEC2652000CE,03-DEC-2026,OPTIDX,CE,52000,0.05,\n");
        return text.ToString();
    }

    /// <summary>Records <c>Updated</c> calls: their rows and threads.</summary>
    private sealed class Updates
    {
        private readonly List<ChainRow> _rows = [];
        private readonly List<string?> _threads = [];

        public int Count
        {
            get
            {
                lock (_rows)
                {
                    return _rows.Count;
                }
            }
        }

        public List<ChainRow> Rows
        {
            get
            {
                lock (_rows)
                {
                    return [.. _rows];
                }
            }
        }

        public List<string?> Threads
        {
            get
            {
                lock (_rows)
                {
                    return [.. _threads];
                }
            }
        }

        public EventHandler<ChainRow> Handler(Action<LiveOptionChain, ChainRow>? also = null) => (sender, row) =>
        {
            lock (_rows)
            {
                _rows.Add(row);
                _threads.Add(Thread.CurrentThread.Name);
            }

            also?.Invoke((LiveOptionChain)sender!, row);
        };
    }

    /// <summary>
    /// A <see cref="StreamHarness"/> whose stream reads its script master from a loopback HTTP server (also its REST base
    /// URL, so any REST request would be seen) into a temp instruments folder, and whose WebSocket server acknowledges
    /// each touchline subscription with a <c>tk</c> per key (options: <c>lp</c> 10.00, <c>c</c> 10.10, <c>bp1</c>,
    /// <c>sp1</c>, <c>oi</c>, <c>poi</c>, <c>v</c>; the underlying: <see cref="UnderlyingPrice"/>) while enabled.
    /// </summary>
    private sealed class ChainHarness : IAsyncDisposable
    {
        private readonly string _folder = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "tradesmart-tests", Guid.NewGuid().ToString("N"))).FullName;

        public ChainHarness(Func<ClientConfig, ClientConfig>? config = null)
        {
            Http = new LoopbackHttpServer(_ => ServerAction.Respond, responder: Respond);
            H = new StreamHarness(settings => (config ?? (c => c))(settings with
            {
                ScriptMasterBaseUrl = Http.BaseUri.ToString(),
                BaseUrl = Http.BaseUri.ToString(),
                InstrumentsDir = _folder,
                ReadTimeout = 10,
            }));
            H.Server.OnText = Acknowledge;
        }

        public LoopbackHttpServer Http { get; }

        public StreamHarness H { get; }

        public string HttpStatus { get; init; } = "200 OK";

        public volatile bool AckOptions = true;

        public volatile bool AckUnderlying = true;

        public string UnderlyingPrice { get; init; } = "25010.00";

        /// <summary>Script-master lines appended to <see cref="Content"/> (for example a duplicated row).</summary>
        public string ExtraRows { get; init; } = "";

        /// <summary>Replaces the downloaded file in place (a refreshed script master), keeping it fresh.</summary>
        public void RewriteCachedFile(string content)
        {
            string path = Path.Combine(_folder, "NFO_symbols.txt");
            DateTime modified = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path, content);
            File.SetLastWriteTimeUtc(path, modified.AddSeconds(1));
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

        private string Respond(ReceivedRequest request)
        {
            byte[] body;
            using (var buffer = new MemoryStream())
            {
                using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using Stream entry = zip.CreateEntry("NFO_symbols.txt").Open();
                    entry.Write(Encoding.UTF8.GetBytes(Content() + ExtraRows));
                }

                body = buffer.ToArray();
            }

            if (HttpStatus != "200 OK")
            {
                body = Encoding.UTF8.GetBytes("{\"emsg\":\"no\"}");
            }

            return "HTTP/1.1 " + HttpStatus + "\r\nLast-Modified: Mon, 30 Nov 2026 01:30:00 GMT\r\nContent-Length: "
                + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n" + Encoding.Latin1.GetString(body);
        }

        private void Acknowledge(TestWebSocketServer.Peer peer, string text)
        {
            if (Type(text) != "t")
            {
                return;
            }

            foreach (string key in KeysOf(text))
            {
                string[] parts = key.Split('|');
                if (key == LiveOptionChainTests.Underlying)
                {
                    if (AckUnderlying)
                    {
                        peer.SendText("{\"t\":\"tk\",\"e\":\"NSE\",\"tk\":\"26000\",\"lp\":\"" + UnderlyingPrice + "\"}");
                    }
                }
                else if (parts[0] == "NFO" && AckOptions)
                {
                    peer.SendText(
                        "{\"t\":\"tk\",\"e\":\"NFO\",\"tk\":\"" + parts[1]
                        + "\",\"lp\":\"10.00\",\"c\":\"10.10\",\"bp1\":\"9.95\",\"sp1\":\"10.05\",\"oi\":\"100\",\"poi\":\"90\",\"v\":\"5\"}");
                }
            }
        }
    }
}
