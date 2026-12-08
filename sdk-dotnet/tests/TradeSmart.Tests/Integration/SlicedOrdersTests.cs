using System.Text;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// <c>PlaceSlicedOrder</c> end to end through the in-memory transport (contract §5.7): the script-master row,
/// <c>GetSecurityInfo</c>, the plan, then one <c>PlaceOrder</c> per slice in order; stop at the first failure (a definite
/// one is returned, an unknown one is thrown with the partial result, a cancellation passes through with a note and the
/// partial result in <see cref="Exception.Data"/>); the refusals before any order; the blocking and the async form.
/// </summary>
public sealed class SlicedOrdersTests
{
    private const string Symbol = "NIFTY26NOV24000CE";

    private const string ScriptMaster =
        "Exchange,Token,LotSize,Symbol,TradingSymbol,Instrument,TickSize,\n"
        + "NFO,35001,65,NIFTY," + Symbol + ",OPTIDX,0.05,\n";

    private const string SecurityInfo =
        "{\"stat\":\"Ok\",\"exch\":\"NFO\",\"tsym\":\"" + Symbol + "\",\"token\":\"35001\",\"ls\":\"65\",\"frzqty\":\"1801\"}";

    private const string Rejected =
        "{\"stat\":\"Not_Ok\",\"emsg\":\"synthetic rejection\",\"request_time\":\"10:00:00 30-11-2026\"}";

    private const string PriceBand =
        "{\"stat\":\"Not_Ok\",\"emsg\":\"17070: The Price is out of the current LPP range.\",\"request_time\":\"10:00:00 30-11-2026\"}";

    private static readonly ClientConfig Config = ClientConfig.Default with { AlgoId = "ALGO7" };

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public enum Form
    {
        Blocking,
        Async,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- complete --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ThreeSlicesArePlacedInOrderWithTheSameArguments(Form form)
    {
        using var harness = new ClientHarness();
        Replies(harness, Placed("1001"), Placed("1002"), Placed("1003"));
        using TradeSmart client = harness.Create(Options());

        SlicedOrderResult result = await PlaceAsync(client, form, Order(3965));

        Assert.Equal(3965, result.RequestedQuantity);
        Assert.Equal([1755L, 1755L, 455L], result.SliceQuantities);
        Assert.Equal(["1001", "1002", "1003"], result.OrderIds);
        Assert.Equal(3965, result.PlacedQuantity);
        Assert.Equal(0, result.UnsentQuantity);
        Assert.True(result.Complete);
        Assert.Null(result.Error);
        Assert.Equal(["zip", "GetSecurityInfo", "PlaceOrder", "PlaceOrder", "PlaceOrder"], Endpoints(harness));
        Assert.Contains("\"token\":\"35001\"", Body(harness, 1), StringComparison.Ordinal);
        Assert.Contains("\"exch\":\"NFO\"", Body(harness, 1), StringComparison.Ordinal);
        List<string> bodies = PlaceOrderBodies(harness);
        Assert.Contains("\"qty\":\"1755\"", bodies[0], StringComparison.Ordinal);
        Assert.Contains("\"qty\":\"1755\"", bodies[1], StringComparison.Ordinal);
        Assert.Contains("\"qty\":\"455\"", bodies[2], StringComparison.Ordinal);
        Assert.All(bodies, body =>
        {
            Assert.Contains("\"tsym\":\"" + Symbol + "\"", body, StringComparison.Ordinal);
            Assert.Contains("\"prc\":\"101.5\"", body, StringComparison.Ordinal);
            Assert.Contains("\"remarks\":\"slices\"", body, StringComparison.Ordinal);
            Assert.Contains("\"algo_id\":\"ALGO7\"", body, StringComparison.Ordinal);
        });
        Assert.Equal(
            [
                "PlaceOrder accepted order_id=1001",
                "PlaceOrder accepted order_id=1002",
                "PlaceOrder accepted order_id=1003",
                "place_sliced_order complete: 3/3 slices placed, quantity 3965 placed, 0 unsent",
            ],
            harness.OutcomeLines);
        Assert.Empty(harness.OutcomeWarnings);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ASmallOrderIsOneSlice(Form form)
    {
        using var harness = new ClientHarness();
        Replies(harness, Placed("1001"));
        using TradeSmart client = harness.Create(Options());

        SlicedOrderResult result = await PlaceAsync(client, form, Order(130));

        Assert.Equal([130L], result.SliceQuantities);
        Assert.Equal(["1001"], result.OrderIds);
        Assert.True(result.Complete);
    }

    [Fact]
    public void EveryPlaceOrderPropertyIsASlicedOrderPropertyCopiedToEachSlice()
    {
        var source = new PlaceSlicedOrderParams
        {
            Exchange = Exchange.BFO,
            Tradingsymbol = "SYNTH",
            Quantity = 999,
            TransactionType = TransactionType.SELL,
            Product = Product.BO,
            OrderType = OrderType.SL,
            Price = 1.5m,
            TriggerPrice = 1.25m,
            Validity = Validity.IOC,
            DisclosedQuantity = 7,
            Amo = true,
            Tag = "synthetic-tag",
            BookLossPrice = 2m,
            BookProfitPrice = 3m,
            TrailPrice = 4m,
            MarketProtection = 5m,
            AlgoId = "ALGO9",
        };

        PlaceOrderParams slice = source.Slice(65);

        Assert.All(typeof(PlaceOrderParams).GetProperties(), property =>
        {
            System.Reflection.PropertyInfo? twin = typeof(PlaceSlicedOrderParams).GetProperty(property.Name);
            Assert.NotNull(twin);
            Assert.Equal(property.PropertyType, twin.PropertyType);
            object? expected = property.Name == nameof(PlaceOrderParams.Quantity) ? 65L : twin.GetValue(source);
            Assert.NotNull(expected);
            Assert.NotEqual(property.GetValue(new PlaceOrderParams()), expected);
            Assert.Equal(expected, property.GetValue(slice));
        });
    }

    [Fact]
    public void TheResultListsAreReadOnly()
    {
        using var harness = new ClientHarness();
        Replies(harness, Placed("1001"), Placed("1002"), Placed("1003"));
        using TradeSmart client = harness.Create(Options());

        SlicedOrderResult result = client.PlaceSlicedOrder(Order(3965), Ct);

        Assert.Throws<NotSupportedException>(() => ((IList<long>)result.SliceQuantities)[0] = 1);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)result.OrderIds).Add("x"));
    }

    [Fact]
    public void ABlockingSlicedOrderReturnsOnAUiThread()
    {
        using var harness = new ClientHarness();
        Replies(harness, Placed("1001"), Placed("1002"), Placed("1003"));
        using TradeSmart client = harness.Create(Options());
        SlicedOrderResult? result = null;

        SingleThreadSyncContext.RunBlocking(() => result = client.PlaceSlicedOrder(Order(3965)), Limit);

        Assert.True(result!.Complete);
    }

    // ---- stops -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ARejectedSecondSliceStopsTheRun(Form form)
    {
        using var harness = new ClientHarness();
        Replies(harness, Placed("1001"), ScriptedReply.Ok(Rejected));
        using TradeSmart client = harness.Create(Options());

        SlicedOrderResult result = await PlaceAsync(client, form, Order(3965));

        Assert.False(result.Complete);
        Assert.Equal(["1001"], result.OrderIds);
        Assert.Equal(1755, result.PlacedQuantity);
        Assert.Equal(2210, result.UnsentQuantity); // the rejected 1755 and the unsent 455
        Assert.Equal([1755L, 1755L, 455L], result.SliceQuantities);
        Assert.Equal(typeof(OrderRejectedException), result.Error!.GetType()); // a plain refusal, not a typed one
        Assert.Equal(["zip", "GetSecurityInfo", "PlaceOrder", "PlaceOrder"], Endpoints(harness));
        Assert.Equal(["PlaceOrder accepted order_id=1001", "PlaceOrder rejected order_id=-"], harness.OutcomeLines);
        Assert.Equal(
            ["place_sliced_order stopped (OrderRejectedException): 1/3 slices placed, quantity 1755 placed, 2210 unsent"],
            harness.OutcomeWarnings);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task APriceBandSliceIsRecordedAsAPriceBandException(Form form)
    {
        using var harness = new ClientHarness();
        Replies(harness, Placed("1001"), ScriptedReply.Ok(PriceBand));
        using TradeSmart client = harness.Create(Options());

        SlicedOrderResult result = await PlaceAsync(client, form, Order(3965));

        Assert.False(result.Complete);
        Assert.Equal(["1001"], result.OrderIds);
        Assert.Equal([1755L, 1755L, 455L], result.SliceQuantities);
        PriceBandException error = Assert.IsType<PriceBandException>(result.Error);
        Assert.IsAssignableFrom<OrderRejectedException>(error);
        Assert.Equal("17070: The Price is out of the current LPP range.", error.Emsg);
        Assert.Equal(["zip", "GetSecurityInfo", "PlaceOrder", "PlaceOrder"], Endpoints(harness));
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ARejectedFirstSliceStopsWithNothingPlaced(Form form)
    {
        using var harness = new ClientHarness();
        Replies(harness, ScriptedReply.Ok(Rejected));
        using TradeSmart client = harness.Create(Options());

        SlicedOrderResult result = await PlaceAsync(client, form, Order(3965));

        Assert.False(result.Complete);
        Assert.Empty(result.OrderIds);
        Assert.Equal(0, result.PlacedQuantity);
        Assert.Equal(3965, result.UnsentQuantity);
        Assert.IsType<OrderRejectedException>(result.Error);
        Assert.Equal(["zip", "GetSecurityInfo", "PlaceOrder"], Endpoints(harness));
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AnUnknownSliceOutcomeStopsTheRunAndCarriesThePartialResult(Form form)
    {
        using var harness = new ClientHarness();
        Replies(harness, Placed("1001"), ScriptedReply.Failing("read_timeout"));
        using TradeSmart client = harness.Create(Options());

        var error = await Assert.ThrowsAsync<OrderStatusUnknownException>(() => PlaceAsync(client, form, Order(3965)));

        Assert.Equal("PlaceOrder", error.Endpoint);
        Assert.StartsWith("PlaceOrder: order status unknown: ", error.Message, StringComparison.Ordinal);
        Assert.Contains("slice 2 of 3 has an unknown outcome", error.Message, StringComparison.Ordinal);
        Assert.Contains("1 slice(s) placed (1755 of 3965)", error.Message, StringComparison.Ordinal);
        Assert.Contains("Check orders() before sending anything again", error.Message, StringComparison.Ordinal);
        SlicedOrderResult partial = Assert.IsType<SlicedOrderResult>(error.SlicedResult);
        Assert.Equal(["1001"], partial.OrderIds);
        Assert.Equal([1755L, 1755L, 455L], partial.SliceQuantities);
        Assert.Equal(1755, partial.PlacedQuantity);
        Assert.Equal(2210, partial.UnsentQuantity);
        Assert.False(partial.Complete);
        Assert.Null(partial.Error);
        Assert.Equal(["zip", "GetSecurityInfo", "PlaceOrder", "PlaceOrder"], Endpoints(harness));
        Assert.Equal(["PlaceOrder accepted order_id=1001", "PlaceOrder unknown order_id=-"], harness.OutcomeLines);
        Assert.Equal(
            [
                "PlaceOrder: order status unknown; check orders() before acting",
                "place_sliced_order unknown: 1/3 slices placed, quantity 1755 placed, 2210 unsent",
            ],
            harness.OutcomeWarnings);
    }

    [Fact]
    public void AnUnknownOutcomeFromAPlainOrderHasNoSlicedResult()
    {
        var error = new OrderStatusUnknownException("PlaceOrder", "synthetic");

        Assert.Null(error.SlicedResult);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ACancellationBetweenSlicesStopsFurtherSlices(Form form)
    {
        using var harness = new ClientHarness();
        Replies(harness, Placed("1001"), Placed("1002"), Placed("1003"));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // The caller cancels while the first slice is answered: it is placed, nothing more is sent.
        harness.Transport.AfterSent = () =>
        {
            if (harness.Transport.Count == 3)
            {
                cancel.Cancel();
            }
        };
        using TradeSmart client = harness.Create(Options());

        Exception error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PlaceAsync(client, form, Order(3965), cancel.Token));

        string note = Assert.IsType<string>(error.Data["TradeSmart.Note"]);
        Assert.StartsWith("PlaceSlicedOrder interrupted (", note, StringComparison.Ordinal);
        Assert.Contains("1 slice(s) placed (order ids: 1001)", note, StringComparison.Ordinal);
        Assert.Contains("quantity 1755 of 3965 placed, 2210 unsent", note, StringComparison.Ordinal);
        Assert.Contains("slice 2 of 3 may have been sent", note, StringComparison.Ordinal);
        Assert.Contains("Check orders() before sending anything again", note, StringComparison.Ordinal);
        SlicedOrderResult partial = Assert.IsType<SlicedOrderResult>(error.Data["TradeSmart.SlicedResult"]);
        Assert.Equal(["1001"], partial.OrderIds);
        Assert.Equal(2210, partial.UnsentQuantity);
        Assert.False(partial.Complete);
        Assert.Equal(["zip", "GetSecurityInfo", "PlaceOrder"], Endpoints(harness));

        // The second slice was cancelled before it was handed over: no outcome line for it.
        Assert.Equal(["PlaceOrder accepted order_id=1001"], harness.OutcomeLines);
        string summary = Assert.Single(harness.OutcomeWarnings);
        Assert.Equal(
            "place_sliced_order interrupted (" + error.GetType().Name + "): 1/3 slices placed, quantity 1755 placed, 2210 unsent",
            summary);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ACancellationDuringASliceLogsItUnknownAndStopsFurtherSlices(Form form)
    {
        using var harness = new ClientHarness();
        Replies(harness, Placed("1001"), ScriptedReply.Failing("keyboard_interrupt"), Placed("1003"));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        harness.Transport.AfterSent = () =>
        {
            if (harness.Transport.Count == 4)
            {
                cancel.Cancel();
            }
        };
        using TradeSmart client = harness.Create(Options());

        Exception error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PlaceAsync(client, form, Order(3965), cancel.Token));

        string note = Assert.IsType<string>(error.Data["TradeSmart.Note"]);
        Assert.Contains("1 slice(s) placed (order ids: 1001)", note, StringComparison.Ordinal);
        Assert.Contains("slice 2 of 3 may have been sent", note, StringComparison.Ordinal);
        Assert.IsType<SlicedOrderResult>(error.Data["TradeSmart.SlicedResult"]);
        Assert.Equal(["zip", "GetSecurityInfo", "PlaceOrder", "PlaceOrder"], Endpoints(harness));
        Assert.Equal(["PlaceOrder accepted order_id=1001", "PlaceOrder unknown order_id=-"], harness.OutcomeLines);
        Assert.Equal(
            [
                "PlaceOrder: outcome unknown - check orders()",
                "place_sliced_order interrupted (" + error.GetType().Name + "): 1/3 slices placed, quantity 1755 placed, 2210 unsent",
            ],
            harness.OutcomeWarnings);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ACancellationAfterTheReadsStopsTheFirstSliceBeforeItIsSent(Form form)
    {
        using var harness = new ClientHarness();
        Replies(harness);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // Cancelled while the security info is answered: the reads finish, the first slice stops before the hand-over.
        harness.Transport.AfterSent = () =>
        {
            if (harness.Transport.Count == 2)
            {
                cancel.Cancel();
            }
        };
        using TradeSmart client = harness.Create(Options());

        Exception error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PlaceAsync(client, form, Order(3965), cancel.Token));

        Assert.Equal(["zip", "GetSecurityInfo"], Endpoints(harness));
        Assert.Empty(harness.OutcomeLines);
        string note = Assert.IsType<string>(error.Data["TradeSmart.Note"]);
        Assert.Contains("0 slice(s) placed (order ids: none)", note, StringComparison.Ordinal);
        Assert.Contains("quantity 0 of 3965 placed, 3965 unsent", note, StringComparison.Ordinal);
        SlicedOrderResult partial = Assert.IsType<SlicedOrderResult>(error.Data["TradeSmart.SlicedResult"]);
        Assert.Empty(partial.OrderIds);
        Assert.Equal(
            ["place_sliced_order interrupted (" + error.GetType().Name + "): 0/3 slices placed, quantity 0 placed, 3965 unsent"],
            harness.OutcomeWarnings);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task ACancellationDuringTheReadsSendsNoOrderAndLogsNoSummary(Form form)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ZipReply()).Reply(ScriptedReply.Failing("keyboard_interrupt"));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        harness.Transport.AfterSent = () =>
        {
            if (harness.Transport.Count == 2)
            {
                cancel.Cancel();
            }
        };
        using TradeSmart client = harness.Create(Options());

        Exception error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PlaceAsync(client, form, Order(3965), cancel.Token));

        Assert.Equal(["zip", "GetSecurityInfo"], Endpoints(harness));
        Assert.Empty(harness.OutcomeLines);
        Assert.Empty(harness.OutcomeWarnings);
        Assert.False(error.Data.Contains("TradeSmart.SlicedResult"));
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AClosedClientBetweenSlicesStopsTheRunWithADefiniteFailure(Form form)
    {
        using var harness = new ClientHarness();
        Replies(harness, Placed("1001"), Placed("1002"), Placed("1003"));
        using TradeSmart client = harness.Create(Options());
        harness.Transport.AfterSent = () =>
        {
            if (harness.Transport.Count == 3)
            {
                client.Dispose();
            }
        };

        SlicedOrderResult result = await PlaceAsync(client, form, Order(3965));

        Assert.False(result.Complete);
        Assert.Equal(["1001"], result.OrderIds);
        Assert.IsType<ConfigurationException>(result.Error);
        Assert.Equal(["zip", "GetSecurityInfo", "PlaceOrder"], Endpoints(harness));
        Assert.Equal(["PlaceOrder accepted order_id=1001", "PlaceOrder not_sent order_id=-"], harness.OutcomeLines);
    }

    // ---- refused before any order ----------------------------------------------------------------------------------

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task AnUnknownSymbolIsRefusedBeforeAnyOrder(Form form)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ZipReply());
        using TradeSmart client = harness.Create(Options());

        var error = await Assert.ThrowsAnyAsync<ArgumentException>(
            () => PlaceAsync(client, form, Order(65) with { Tradingsymbol = "NOSUCHSYMBOL" }));

        Assert.DoesNotContain("NOSUCHSYMBOL", error.Message, StringComparison.Ordinal);
        Assert.Contains("NFO script master", error.Message, StringComparison.Ordinal);
        Assert.Equal(["zip"], Endpoints(harness));
    }

    [Fact]
    public void TheSymbolIsMatchedTrimmedInAnyCase()
    {
        using var harness = new ClientHarness();
        Replies(harness, Placed("1001"));
        using TradeSmart client = harness.Create(Options());

        SlicedOrderResult result = client.PlaceSlicedOrder(Order(65) with { Tradingsymbol = " nifty26nov24000ce " }, Ct);

        Assert.True(result.Complete);
    }

    [Theory]
    [InlineData("Exchange,Token,LotSize,TradingSymbol,\nNFO,,65," + Symbol + ",\n")]
    [InlineData("Exchange,Token,LotSize,TradingSymbol,\nNFO,35001,," + Symbol + ",\n")]
    [InlineData("Exchange,Token,LotSize,TradingSymbol,\nNFO,35001,0," + Symbol + ",\n")]
    [InlineData("Exchange,Token,LotSize,TradingSymbol,\nNFO,35001,6.5," + Symbol + ",\n")]
    [InlineData("Exchange,Token,LotSize,TradingSymbol,\nNFO,35001,abc," + Symbol + ",\n")]
    public void ARowWithoutAUsableTokenOrLotSizeIsRefused(string scriptMaster)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(ZipReply(scriptMaster));
        using TradeSmart client = harness.Create(Options());

        var error = Assert.ThrowsAny<ArgumentException>(() => client.PlaceSlicedOrder(Order(65), Ct));

        Assert.Contains("no usable token or lot size", error.Message, StringComparison.Ordinal);
        Assert.Equal(["zip"], Endpoints(harness));
    }

    [Fact]
    public void AWholeLotSizeWithDecimalsIsAccepted()
    {
        using var harness = new ClientHarness();
        Replies(harness, ScriptMaster.Replace(",65,", ",65.00,", StringComparison.Ordinal), SecurityInfo, Placed("1001"));
        using TradeSmart client = harness.Create(Options());

        Assert.True(client.PlaceSlicedOrder(Order(130), Ct).Complete);
    }

    [Fact]
    public void ALotSizeThatDiffersFromTheScriptMasterIsRefused()
    {
        using var harness = new ClientHarness();
        Replies(harness, ScriptMaster, SecurityInfo.Replace("\"ls\":\"65\"", "\"ls\":\"75\"", StringComparison.Ordinal));
        using TradeSmart client = harness.Create(Options());

        var error = Assert.ThrowsAny<ArgumentException>(() => client.PlaceSlicedOrder(Order(130), Ct));

        Assert.Contains("lot size differs", error.Message, StringComparison.Ordinal);
        Assert.Equal(["zip", "GetSecurityInfo"], Endpoints(harness));
    }

    [Fact]
    public void AnUnknownFreezeQuantityNeedsMaxSliceQuantity()
    {
        using var harness = new ClientHarness();
        string noFreeze = SecurityInfo.Replace(",\"frzqty\":\"1801\"", "", StringComparison.Ordinal);
        Replies(harness, ScriptMaster, noFreeze);
        using TradeSmart client = harness.Create(Options());

        var error = Assert.ThrowsAny<ArgumentException>(() => client.PlaceSlicedOrder(Order(260), Ct));
        Assert.Contains("freeze quantity unknown", error.Message, StringComparison.Ordinal);
        Assert.Equal(["zip", "GetSecurityInfo"], Endpoints(harness));

        // The script master is fresh now: the second call reads the security info, then places two slices.
        harness.Transport.Reply(ScriptedReply.Ok(noFreeze)).Reply(Placed("1001")).Reply(Placed("1002"));
        SlicedOrderResult result = client.PlaceSlicedOrder(Order(260) with { MaxSliceQuantity = 130 }, Ct);
        Assert.Equal([130L, 130L], result.SliceQuantities);
        Assert.Equal(["1001", "1002"], result.OrderIds);
        Assert.True(result.Complete);
        Assert.Equal(["zip", "GetSecurityInfo", "GetSecurityInfo", "PlaceOrder", "PlaceOrder"], Endpoints(harness));
    }

    [Fact]
    public void AFreezeQuantityThatIsNotAnIntegerFailsTheRead()
    {
        using var harness = new ClientHarness();
        Replies(harness, ScriptMaster, SecurityInfo.Replace("\"1801\"", "\"1801.5\"", StringComparison.Ordinal));
        using TradeSmart client = harness.Create(Options());

        Assert.Throws<ResponseParseException>(
            () => client.PlaceSlicedOrder(Order(260) with { MaxSliceQuantity = 130 }, Ct));
        Assert.Equal(["zip", "GetSecurityInfo"], Endpoints(harness));
    }

    [Fact]
    public void MoreSlicesThanMaxSlicesAreRefused()
    {
        using var harness = new ClientHarness();
        Replies(harness);
        using TradeSmart client = harness.Create(Options());

        var error = Assert.ThrowsAny<ArgumentException>(() => client.PlaceSlicedOrder(Order(3965) with { MaxSlices = 2 }, Ct));

        Assert.Contains("needs 3 slices", error.Message, StringComparison.Ordinal);
        Assert.Contains("MaxSlices", error.Message, StringComparison.Ordinal);
        Assert.Equal(["zip", "GetSecurityInfo"], Endpoints(harness));
    }

    [Fact]
    public void ADisclosedQuantityAboveTheSmallestSliceIsRefused()
    {
        using var harness = new ClientHarness();
        Replies(harness);
        using TradeSmart client = harness.Create(Options());

        var error = Assert.ThrowsAny<ArgumentException>(
            () => client.PlaceSlicedOrder(Order(3965) with { DisclosedQuantity = 520 }, Ct));

        Assert.Contains("smallest slice 455", error.Message, StringComparison.Ordinal);
        Assert.Equal(["zip", "GetSecurityInfo"], Endpoints(harness));
    }

    [Fact]
    public void PlaceOrdersOwnChecksRunOnceBeforeAnyOrder()
    {
        using var harness = new ClientHarness();
        Replies(harness);
        using TradeSmart client = harness.Create(Options());

        var error = Assert.Throws<RequestValidationException>(
            () => client.PlaceSlicedOrder(Order(3965) with { Price = null }, Ct));

        Assert.Contains(error.Errors, entry => entry.Loc.Contains("prc"));
        Assert.Equal(["zip", "GetSecurityInfo"], Endpoints(harness));
        Assert.Empty(harness.OutcomeLines);
    }

    [Theory]
    [InlineData(null, "MaxSlices must be an integer of at least 1, got 0", 0)]
    [InlineData(0L, "MaxSliceQuantity must be an integer of at least 1, got 0", 25)]
    public async Task BadSizesAreRefusedBeforeAnyRequest(long? maxSliceQuantity, string message, int maxSlices)
    {
        using var harness = new ClientHarness();
        using TradeSmart client = harness.Create(Options());

        var error = await Assert.ThrowsAnyAsync<ArgumentException>(
            () => client.PlaceSlicedOrderAsync(Order(65) with { MaxSliceQuantity = maxSliceQuantity, MaxSlices = maxSlices }, Ct));

        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
        Assert.Equal(0, harness.Transport.Count);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task MissingArgumentsAreRefusedBeforeAnyRequest(Form form)
    {
        using var harness = new ClientHarness();
        using TradeSmart client = harness.Create(Options());

        await Assert.ThrowsAnyAsync<ArgumentException>(() => PlaceAsync(client, form, Order(65) with { Quantity = null }));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => PlaceAsync(client, form, Order(0)));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => PlaceAsync(client, form, Order(65) with { Tradingsymbol = " " }));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => PlaceAsync(client, form, Order(65) with { Exchange = null }));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => PlaceAsync(client, form, Order(65) with { Exchange = "XYZ" }));
        await Assert.ThrowsAsync<ArgumentNullException>(() => PlaceAsync(client, form, null!));
        Assert.Equal(0, harness.Transport.Count);
    }

    [Fact]
    public void AnAsyncRefusalSurfacesWhenTheTaskIsAwaited()
    {
        using var harness = new ClientHarness();
        using TradeSmart client = harness.Create(Options());

        Task<SlicedOrderResult> task = client.PlaceSlicedOrderAsync(Order(65) with { Quantity = null }, Ct);

        Assert.True(task.IsFaulted);
    }

    [Fact]
    public void MoreSlicesThanThePerSecondLimitInRaiseModeAreAConfigurationError()
    {
        using var harness = new ClientHarness();
        Replies(harness);
        using TradeSmart client = harness.Create(Options(Config with { RateLimitMode = "raise" }));

        // 11 slices of 1755 with the default 10 per second.
        var error = Assert.Throws<ConfigurationException>(() => client.PlaceSlicedOrder(Order(1755L * 11), Ct));

        Assert.Contains("order_rate_limit_per_second=10", error.Message, StringComparison.Ordinal);
        Assert.Contains("rate_limit_mode=\"raise\"", error.Message, StringComparison.Ordinal);
        Assert.Contains("nothing was sent", error.Message, StringComparison.Ordinal);
        Assert.Equal(["zip", "GetSecurityInfo"], Endpoints(harness));
    }

    [Fact]
    public void MoreSlicesThanThePerSecondLimitWithAShortMaxWaitAreAConfigurationError()
    {
        using var harness = new ClientHarness();
        Replies(harness);
        using TradeSmart client = harness.Create(Options(Config with { OrderRateLimitMaxWait = 0.5 }));

        var error = Assert.Throws<ConfigurationException>(() => client.PlaceSlicedOrder(Order(1755L * 11), Ct));

        Assert.Contains("order_rate_limit_max_wait=0.5 is below the 1 second window", error.Message, StringComparison.Ordinal);
        Assert.Equal(["zip", "GetSecurityInfo"], Endpoints(harness));
    }

    [Fact]
    public void MoreSlicesThanThePerMinuteLimitAreAConfigurationError()
    {
        using var harness = new ClientHarness();
        Replies(harness);
        using TradeSmart client = harness.Create(
            Options(Config with { OrderRateLimitPerSecond = 2, OrderRateLimitPerMinute = 2 }));

        var error = Assert.Throws<ConfigurationException>(() => client.PlaceSlicedOrder(Order(3965), Ct));

        Assert.Contains("order_rate_limit_per_minute=2", error.Message, StringComparison.Ordinal);
        Assert.Equal(["zip", "GetSecurityInfo"], Endpoints(harness));
    }

    [Fact]
    public void ElevenSlicesWaitForTheNextSecondInTheDefaultConfiguration()
    {
        using var harness = new ClientHarness();
        Replies(harness, [.. Enumerable.Range(1, 11).Select(i => Placed("10" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture)))]);
        using TradeSmart client = harness.Create(Options());

        SlicedOrderResult result = client.PlaceSlicedOrder(Order(1755L * 11), Ct);

        Assert.True(result.Complete);
        Assert.Equal(11, result.OrderIds.Count);
        Assert.Equal([TimeSpan.FromSeconds(1)], harness.Sleeper!.Waits);
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task NoRoomInTheCurrentMinuteIsARateLimitErrorBeforeAnyOrder(Form form)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(Placed("9001"));
        Replies(harness);
        using TradeSmart client = harness.Create(
            Options(Config with { OrderRateLimitPerSecond = 3, OrderRateLimitPerMinute = 3 }));
        client.PlaceOrder(
            new PlaceOrderParams
            {
                Exchange = Exchange.NSE,
                Tradingsymbol = "ACC-EQ",
                Quantity = 1,
                TransactionType = TransactionType.BUY,
                Product = Product.CNC,
                OrderType = OrderType.MARKET,
            },
            Ct);

        // Three slices, but one of the three slots of the minute is taken (the clock stands still).
        var error = await Assert.ThrowsAsync<RateLimitException>(() => PlaceAsync(client, form, Order(3965)));

        Assert.Equal("PlaceOrder", error.Endpoint);
        Assert.Null(error.HttpStatus);
        Assert.Equal(TimeSpan.FromSeconds(60), error.RetryAfter);
        Assert.Equal("client-side rate limit for orders (3 per minute)", error.Message);
        Assert.Equal(["PlaceOrder", "zip", "GetSecurityInfo"], Endpoints(harness));
    }

    [Theory]
    [InlineData(Form.Blocking)]
    [InlineData(Form.Async)]
    public async Task TheUpFrontRoomCountsCancelsAndModifiesToo(Form form)
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(Placed("9001")).Reply(Placed("9001"));
        Replies(harness);
        using TradeSmart client = harness.Create(
            Options(Config with { OrderRateLimitPerSecond = 3, OrderRateLimitPerMinute = 3 }));
        client.CancelOrder("9001", Ct);
        client.ModifyOrder(
            "9001",
            new ModifyOrderParams
            {
                Exchange = Exchange.NSE,
                Tradingsymbol = "ACC-EQ",
                Quantity = 1,
                OrderType = OrderType.LIMIT,
                Price = "101.10",
                Product = Product.CNC,
                Validity = Validity.DAY,
            },
            Ct);

        // Three slices, but a cancel and a modify took two of the three slots of the minute (the clock stands still).
        var error = await Assert.ThrowsAsync<RateLimitException>(() => PlaceAsync(client, form, Order(3965)));

        Assert.Equal("PlaceOrder", error.Endpoint);
        Assert.Equal("client-side rate limit for orders (3 per minute)", error.Message);
        Assert.Equal(TimeSpan.FromSeconds(60), error.RetryAfter);
        Assert.Equal(["CancelOrder", "ModifyOrder", "zip", "GetSecurityInfo"], Endpoints(harness));
    }

    [Fact]
    public void RoomThatFreesWithinTheMaxWaitIsWaitedFor()
    {
        using var harness = new ClientHarness();
        harness.Transport.Reply(Placed("9001"));
        Replies(harness, Placed("1001"), Placed("1002"), Placed("1003"));
        using TradeSmart client = harness.Create(
            Options(Config with { OrderRateLimitPerSecond = 3, OrderRateLimitPerMinute = 3, OrderRateLimitMaxWait = 5 }));
        client.PlaceOrder(
            new PlaceOrderParams
            {
                Exchange = Exchange.NSE,
                Tradingsymbol = "ACC-EQ",
                Quantity = 1,
                TransactionType = TransactionType.BUY,
                Product = Product.CNC,
                OrderType = OrderType.MARKET,
            },
            Ct);
        harness.Clock.Advance(TimeSpan.FromSeconds(57));

        SlicedOrderResult result = client.PlaceSlicedOrder(Order(3965), Ct);

        Assert.True(result.Complete);
        Assert.Equal([TimeSpan.FromSeconds(3)], harness.Sleeper!.Waits);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static TradeSmartOptions Options(ClientConfig? config = null) =>
        new() { AccessToken = ClientHarness.Token, Config = config ?? Config };

    private static PlaceSlicedOrderParams Order(long quantity) => new()
    {
        Exchange = Exchange.NFO,
        Tradingsymbol = Symbol,
        Quantity = quantity,
        TransactionType = TransactionType.BUY,
        Product = Product.NRML,
        OrderType = OrderType.LIMIT,
        Price = 101.5m,
        Tag = "slices",
    };

    private static ScriptedReply Placed(string id) =>
        ScriptedReply.Ok("{\"stat\":\"Ok\",\"norenordno\":\"" + id + "\",\"request_time\":\"10:00:00 30-11-2026\"}");

    private static ScriptedReply ZipReply(string scriptMaster = ScriptMaster) => ScriptedReply.Binary(
        200,
        ZipFiles.Of(("NFO_symbols.txt", scriptMaster)),
        new Dictionary<string, string> { ["Last-Modified"] = "Mon, 30 Nov 2026 01:30:00 GMT" });

    /// <summary>The script master, the security info, then <paramref name="orders"/>.</summary>
    private static void Replies(ClientHarness harness, params ScriptedReply[] orders) =>
        Replies(harness, ScriptMaster, SecurityInfo, orders);

    private static void Replies(ClientHarness harness, string scriptMaster, string securityInfo, params ScriptedReply[] orders)
    {
        harness.Transport.Reply(ZipReply(scriptMaster)).Reply(ScriptedReply.Ok(securityInfo));
        foreach (ScriptedReply order in orders)
        {
            harness.Transport.Reply(order);
        }
    }

    /// <summary>The endpoint names the transport saw, in order (the script master as <c>zip</c>).</summary>
    private static List<string> Endpoints(ClientHarness harness) =>
        [.. harness.Transport.Requests.Select(request =>
        {
            string path = request.Uri.AbsolutePath;
            return path.EndsWith(".zip", StringComparison.Ordinal) ? "zip" : path[(path.LastIndexOf('/') + 1)..];
        })];

    private static string Body(ClientHarness harness, int index) =>
        Encoding.UTF8.GetString(harness.Transport.Requests[index].Body!);

    private static List<string> PlaceOrderBodies(ClientHarness harness)
    {
        List<string> names = Endpoints(harness);
        return [.. Enumerable.Range(0, names.Count).Where(i => names[i] == "PlaceOrder").Select(i => Body(harness, i))];
    }

    /// <summary>The blocking form on a thread-pool thread, or the async form.</summary>
    private static Task<SlicedOrderResult> PlaceAsync(
        TradeSmart client, Form form, PlaceSlicedOrderParams order, CancellationToken? cancellationToken = null)
    {
        CancellationToken token = cancellationToken ?? Ct;
        return form == Form.Blocking
            ? Task.Run(() => client.PlaceSlicedOrder(order, token), CancellationToken.None)
            : client.PlaceSlicedOrderAsync(order, token);
    }
}
