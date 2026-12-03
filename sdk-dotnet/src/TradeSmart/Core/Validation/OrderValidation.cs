using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Validation;

/// <summary>
/// The client-side validation of the order, margin and GTT calls and their wire payloads (contract §2.4, §2.8; Python
/// <c>models/orders.py</c>, <c>models/gtt.py</c>; Java <c>OrderValidation</c>).
/// </summary>
/// <remarks>
/// As Python's request models: every field is checked first, in wire key order, and every failing field is reported in
/// one <see cref="RequestValidationException"/> whose entries name the wire keys; only when every field is valid do the
/// cross-field rules run, and the first one that fails is reported alone, with an empty <c>loc</c> and its message. Each
/// method returns the payload in wire key order, the optional keys only when given. Messages never contain a value.
/// </remarks>
internal static class OrderValidation
{
    /// <summary>The exchanges a GTT or OCO is documented for.</summary>
    public static readonly IReadOnlySet<string> AlertExchanges =
        new HashSet<string>(StringComparer.Ordinal) { "NSE", "NFO", "BSE", "BFO", "MCX" };

    /// <summary>The products a GTT or OCO order is documented for: CNC, NRML, CO.</summary>
    public static readonly IReadOnlySet<string> AlertProducts =
        new HashSet<string>(StringComparer.Ordinal) { Product.CNC.Wire, Product.NRML.Wire, Product.CO.Wire };

    private const string Api = "API";

    /// <summary>
    /// The <c>PlaceOrder</c> payload: <c>uid, actid, exch, tsym, qty, prc, trgprc, dscqty, prd, trantype, prctyp, ret,
    /// amo, remarks, ordersource, blprc, bpprc, trailprc, mkt_protection, algo_id</c>; <c>amo</c> always
    /// (<c>Yes</c>/<c>No</c>), <c>ordersource</c> always <c>API</c>.
    /// </summary>
    /// <param name="uid">The client id.</param>
    /// <param name="p">The parameters.</param>
    /// <param name="configAlgoId"><c>ClientConfig.AlgoId</c>, used when <paramref name="p"/> sets none.</param>
    /// <exception cref="RequestValidationException">A parameter is invalid.</exception>
    public static OrderedMap PlaceOrder(string uid, PlaceOrderParams p, string? configAlgoId)
    {
        var v = new Checks();
        string exch = v.Exchange(p.Exchange);
        string tsym = v.Text(p.Tradingsymbol, "tsym");
        long qty = v.Quantity(p.Quantity, "qty", 1);
        string prctyp = v.OrderType(p.OrderType);
        CheckedPrice prc = v.OrderPrice(p.Price, prctyp);
        CheckedPrice? trgprc = v.Price(p.TriggerPrice, "trgprc");
        long? dscqty = v.OptionalQuantity(p.DisclosedQuantity, "dscqty", 0);
        string prd = v.Product(p.Product);
        string trantype = v.TransactionType(p.TransactionType);
        string ret = v.Validity(p.Validity);
        CheckedPrice? blprc = v.Price(p.BookLossPrice, "blprc");
        CheckedPrice? bpprc = v.Price(p.BookProfitPrice, "bpprc");
        CheckedPrice? trailprc = v.Price(p.TrailPrice, "trailprc");
        CheckedPrice? mkt = v.Price(p.MarketProtection, "mkt_protection");
        string? algo = v.AlgoId(p.AlgoId ?? configAlgoId);
        v.ThrowIfInvalid();

        // Every field is valid here: the rules of Python's PlaceOrderRequest, in its order.
        PriceRules(prctyp, prc, trgprc);
        if (dscqty > qty)
        {
            throw Checks.Rule("disclosed_quantity cannot exceed quantity");
        }

        if (prd == Product.CO.Wire && blprc is null)
        {
            throw Checks.Rule("book_loss_price is required for cover orders");
        }

        if (prd == Product.BO.Wire && (blprc is null || bpprc is null))
        {
            throw Checks.Rule("book_loss_price and book_profit_price are required for bracket orders");
        }

        TriggerAndLegRules(prctyp, prd, trgprc, blprc, bpprc, trailprc);
        if (prd == Product.MTF.Wire && exch == Exchange.MCX.Wire)
        {
            throw Checks.Rule("MTF is not offered for MCX");
        }

        var o = new OrderedMap();
        o.Set("uid", uid);
        o.Set("actid", uid);
        o.Set("exch", exch);
        o.Set("tsym", tsym);
        o.Set("qty", Integer(qty));
        o.Set("prc", prc.Text);
        SetPrice(o, "trgprc", trgprc);
        if (dscqty is { } disclosed)
        {
            o.Set("dscqty", Integer(disclosed));
        }

        o.Set("prd", prd);
        o.Set("trantype", trantype);
        o.Set("prctyp", prctyp);
        o.Set("ret", ret);
        o.Set("amo", p.Amo ? "Yes" : "No");
        SetText(o, "remarks", p.Tag);
        o.Set("ordersource", Api);
        SetPrice(o, "blprc", blprc);
        SetPrice(o, "bpprc", bpprc);
        SetPrice(o, "trailprc", trailprc);
        SetPrice(o, "mkt_protection", mkt);
        SetText(o, "algo_id", algo);
        return o;
    }

    /// <summary>
    /// The <c>ModifyOrder</c> payload: <c>uid, actid, exch, norenordno, tsym, qty, prc, prctyp, prd, trgprc, ret,
    /// remarks, ordersource, blprc, bpprc, trailprc, algo_id</c> (no <c>amo</c>; <c>ret</c> only when a validity is set).
    /// </summary>
    /// <param name="uid">The client id.</param>
    /// <param name="orderId">The order id (non-empty).</param>
    /// <param name="p">The parameters.</param>
    /// <param name="configAlgoId"><c>ClientConfig.AlgoId</c>, used when <paramref name="p"/> sets none.</param>
    /// <exception cref="RequestValidationException">A parameter is invalid.</exception>
    public static OrderedMap ModifyOrder(string uid, string? orderId, ModifyOrderParams p, string? configAlgoId)
    {
        var v = new Checks();
        string exch = v.Exchange(p.Exchange);
        string norenordno = v.NonEmpty(orderId, "norenordno");
        string tsym = v.Text(p.Tradingsymbol, "tsym");
        long qty = v.Quantity(p.Quantity, "qty", 1);
        string prctyp = v.OrderType(p.OrderType);
        CheckedPrice prc = v.OrderPrice(p.Price, prctyp);
        string prd = v.Product(p.Product);
        CheckedPrice? trgprc = v.Price(p.TriggerPrice, "trgprc");
        string? ret = p.Validity is null ? null : v.Validity(p.Validity);
        CheckedPrice? blprc = v.Price(p.BookLossPrice, "blprc");
        CheckedPrice? bpprc = v.Price(p.BookProfitPrice, "bpprc");
        CheckedPrice? trailprc = v.Price(p.TrailPrice, "trailprc");
        string? algo = v.AlgoId(p.AlgoId ?? configAlgoId);
        v.ThrowIfInvalid();

        PriceRules(prctyp, prc, trgprc);
        TriggerAndLegRules(prctyp, prd, trgprc, blprc, bpprc, trailprc);

        var o = new OrderedMap();
        o.Set("uid", uid);
        o.Set("actid", uid);
        o.Set("exch", exch);
        o.Set("norenordno", norenordno);
        o.Set("tsym", tsym);
        o.Set("qty", Integer(qty));
        o.Set("prc", prc.Text);
        o.Set("prctyp", prctyp);
        o.Set("prd", prd);
        SetPrice(o, "trgprc", trgprc);
        SetText(o, "ret", ret);
        SetText(o, "remarks", p.Tag);
        o.Set("ordersource", Api);
        SetPrice(o, "blprc", blprc);
        SetPrice(o, "bpprc", bpprc);
        SetPrice(o, "trailprc", trailprc);
        SetText(o, "algo_id", algo);
        return o;
    }

    /// <summary>The <c>CancelOrder</c> payload: <c>uid, norenordno</c>.</summary>
    /// <exception cref="RequestValidationException">On <c>norenordno</c>.</exception>
    public static OrderedMap CancelOrder(string uid, string? orderId)
    {
        var v = new Checks();
        string norenordno = v.NonEmpty(orderId, "norenordno");
        v.ThrowIfInvalid();
        var o = new OrderedMap();
        o.Set("uid", uid);
        o.Set("norenordno", norenordno);
        return o;
    }

    /// <summary>The <c>ExitSNOOrder</c> payload: <c>uid, norenordno, prd</c>; the product must be CO (<c>H</c>) or BO (<c>B</c>).</summary>
    /// <exception cref="RequestValidationException">A parameter is invalid.</exception>
    public static OrderedMap ExitOrder(string uid, string? orderId, Product product)
    {
        var v = new Checks();
        string norenordno = v.NonEmpty(orderId, "norenordno");
        string prd = v.Product(product);
        v.ThrowIfInvalid();
        if (prd != Product.CO.Wire && prd != Product.BO.Wire)
        {
            throw Checks.Rule("product must be H (cover) or B (bracket)");
        }

        var o = new OrderedMap();
        o.Set("uid", uid);
        o.Set("norenordno", norenordno);
        o.Set("prd", prd);
        return o;
    }

    /// <summary>
    /// The <c>GetOrderMargin</c> payload: <c>uid, actid, exch, tsym, qty, prc, prd, trantype, prctyp[, trgprc, blprc,
    /// norenordno, snonum]</c>; the price is required (no market default) and every order type is accepted.
    /// </summary>
    /// <exception cref="RequestValidationException">A parameter is invalid.</exception>
    public static OrderedMap OrderMargin(string uid, OrderMarginParams p)
    {
        var v = new Checks();
        string exch = v.Exchange(p.Exchange);
        string tsym = v.Text(p.Tradingsymbol, "tsym");
        long qty = v.Quantity(p.Quantity, "qty", 1);
        CheckedPrice prc = v.RequiredPrice(p.Price, "prc");
        string prd = v.Product(p.Product);
        string trantype = v.TransactionType(p.TransactionType);
        string prctyp = v.OrderType(p.OrderType);
        CheckedPrice? trgprc = v.Price(p.TriggerPrice, "trgprc");
        CheckedPrice? blprc = v.Price(p.BookLossPrice, "blprc");
        v.ThrowIfInvalid();

        var o = new OrderedMap();
        o.Set("uid", uid);
        o.Set("actid", uid);
        o.Set("exch", exch);
        o.Set("tsym", tsym);
        o.Set("qty", Integer(qty));
        o.Set("prc", prc.Text);
        o.Set("prd", prd);
        o.Set("trantype", trantype);
        o.Set("prctyp", prctyp);
        SetPrice(o, "trgprc", trgprc);
        SetPrice(o, "blprc", blprc);
        SetText(o, "norenordno", p.OrderId);
        SetText(o, "snonum", p.SnoNumber);
        return o;
    }

    /// <summary>
    /// The <c>PlaceGTTOrder</c> payload: <c>uid, actid, exch, tsym, ai_t, d, validity, remarks, trantype, prctyp, prd,
    /// ret, qty, prc[, trgprc][, dscqty]</c>; no <c>ordersource</c>, <c>amo</c> or <c>algo_id</c>.
    /// </summary>
    /// <exception cref="RequestValidationException">A parameter is invalid (an OCO alert type included).</exception>
    public static OrderedMap PlaceGtt(string uid, PlaceGttParams p) => Gtt(
        uid,
        modify: false,
        alertId: null,
        new GttFields(
            p.Exchange,
            p.Tradingsymbol,
            p.AlertType,
            p.TriggerValue,
            p.AlertValidity,
            p.Tag,
            p.TransactionType,
            p.OrderType,
            p.Product,
            p.Validity,
            p.Quantity,
            p.Price,
            p.TriggerPrice,
            p.DisclosedQuantity));

    /// <summary>The <c>ModifyGTTOrder</c> payload: the <c>PlaceGTTOrder</c> keys with <c>al_id</c> third.</summary>
    /// <exception cref="RequestValidationException">A parameter is invalid (an unset validity included).</exception>
    public static OrderedMap ModifyGtt(string uid, string? alertId, ModifyGttParams p) => Gtt(
        uid,
        modify: true,
        alertId,
        new GttFields(
            p.Exchange,
            p.Tradingsymbol,
            p.AlertType,
            p.TriggerValue,
            p.AlertValidity,
            p.Tag,
            p.TransactionType,
            p.OrderType,
            p.Product,
            p.Validity,
            p.Quantity,
            p.Price,
            p.TriggerPrice,
            p.DisclosedQuantity));

    /// <summary>The <c>CancelGTTOrder</c> / <c>CancelOCOOrder</c> payload: <c>uid, al_id</c> (no <c>actid</c>, as documented).</summary>
    /// <exception cref="RequestValidationException">On <c>al_id</c>.</exception>
    public static OrderedMap CancelAlert(string uid, string? alertId)
    {
        var v = new Checks();
        string alId = v.NonBlank(alertId, "al_id");
        v.ThrowIfInvalid();
        var o = new OrderedMap();
        o.Set("uid", uid);
        o.Set("al_id", alId);
        return o;
    }

    /// <summary>A whole number's wire text.</summary>
    public static string Integer(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Checks a GTT write's fields (Python <c>_GttRules</c>) and builds its payload.</summary>
    private static OrderedMap Gtt(string uid, bool modify, string? alertId, GttFields f)
    {
        var v = new Checks();
        string? alId = modify ? v.NonBlank(alertId, "al_id") : null;
        string exch = v.Exchange(f.Exchange);
        if (v.Ok("exch") && !AlertExchanges.Contains(exch))
        {
            v.Fail("exch", "value_error", "a GTT is offered on NSE, NFO, BSE, BFO and MCX only");
        }

        string tsym = v.Text(f.Tradingsymbol, "tsym");
        string aiT = v.AlertType(f.AlertType);
        CheckedPrice d = v.SignedPrice(f.TriggerValue, "d");
        string validity = v.GttValidity(f.AlertValidity);
        string remarks = v.NonBlank(f.Tag, "remarks");
        string trantype = v.TransactionType(f.TransactionType);
        string prctyp = v.OrderType(f.OrderType);
        string prd = v.Product(f.Product);
        if (v.Ok("prd") && !AlertProducts.Contains(prd))
        {
            v.Fail("prd", "value_error", "a GTT order's product must be CNC, NRML or CO (not MIS, BO or MTF)");
        }

        string ret = v.Validity(f.Validity);
        long qty = v.Quantity(f.Quantity, "qty", 1);
        CheckedPrice prc = v.OrderPrice(f.Price, prctyp);
        CheckedPrice? trgprc = v.Price(f.TriggerPrice, "trgprc");
        long? dscqty = v.OptionalQuantity(f.DisclosedQuantity, "dscqty", 0);
        v.ThrowIfInvalid();

        PriceRules(prctyp, prc, trgprc);
        TriggerTypeRule(prctyp, trgprc);
        if (dscqty > qty)
        {
            throw Checks.Rule("disclosed_quantity cannot exceed quantity");
        }

        var o = new OrderedMap();
        o.Set("uid", uid);
        o.Set("actid", uid);
        SetText(o, "al_id", alId);
        o.Set("exch", exch);
        o.Set("tsym", tsym);
        o.Set("ai_t", aiT);
        o.Set("d", d.Text);
        o.Set("validity", validity);
        o.Set("remarks", remarks);
        o.Set("trantype", trantype);
        o.Set("prctyp", prctyp);
        o.Set("prd", prd);
        o.Set("ret", ret);
        o.Set("qty", Integer(qty));
        o.Set("prc", prc.Text);
        SetPrice(o, "trgprc", trgprc);
        if (dscqty is { } disclosed)
        {
            o.Set("dscqty", Integer(disclosed));
        }

        return o;
    }

    /// <summary>Price &gt; 0 unless MKT / SL-MKT; SL-LMT / SL-MKT need a trigger price &gt; 0 (Python).</summary>
    private static void PriceRules(string orderType, CheckedPrice price, CheckedPrice? triggerPrice)
    {
        if (!Checks.MarketTypes.Contains(orderType) && price.Value <= 0)
        {
            throw Checks.Rule("price must be greater than 0 for " + orderType + " orders");
        }

        if (Checks.StopTypes.Contains(orderType) && (triggerPrice is null || triggerPrice.Value.Value <= 0))
        {
            throw Checks.Rule("trigger_price is required and must be greater than 0 for " + orderType);
        }
    }

    /// <summary>A trigger price only on SL-LMT / SL-MKT (Python <c>_check_trigger_type</c>).</summary>
    private static void TriggerTypeRule(string orderType, CheckedPrice? triggerPrice)
    {
        if (triggerPrice is not null && !Checks.StopTypes.Contains(orderType))
        {
            throw Checks.Rule("trigger_price applies to SL-LMT and SL-MKT orders only");
        }
    }

    /// <summary>Python <c>_check_trigger_and_legs</c>: the trigger type, the CO / BO legs.</summary>
    private static void TriggerAndLegRules(
        string orderType,
        string product,
        CheckedPrice? triggerPrice,
        CheckedPrice? bookLossPrice,
        CheckedPrice? bookProfitPrice,
        CheckedPrice? trailPrice)
    {
        TriggerTypeRule(orderType, triggerPrice);
        bool coOrBo = product == Product.CO.Wire || product == Product.BO.Wire;
        if (!coOrBo && (bookLossPrice is not null || bookProfitPrice is not null || trailPrice is not null))
        {
            throw Checks.Rule("book_loss_price, book_profit_price and trail_price apply to cover/bracket orders only");
        }

        if (bookProfitPrice is not null && product != Product.BO.Wire)
        {
            throw Checks.Rule("book_profit_price applies to bracket orders only");
        }
    }

    private static void SetPrice(OrderedMap o, string key, CheckedPrice? price)
    {
        if (price is { } value)
        {
            o.Set(key, value.Text);
        }
    }

    private static void SetText(OrderedMap o, string key, string? value)
    {
        if (value is not null)
        {
            o.Set(key, value);
        }
    }

    /// <summary>The order fields of a GTT write, as the caller set them.</summary>
    private sealed record GttFields(
        Exchange? Exchange,
        string? Tradingsymbol,
        GttAlertType? AlertType,
        PriceInput? TriggerValue,
        GttValidity? AlertValidity,
        string? Tag,
        TransactionType? TransactionType,
        OrderType? OrderType,
        Product? Product,
        Validity? Validity,
        long? Quantity,
        PriceInput? Price,
        PriceInput? TriggerPrice,
        long? DisclosedQuantity);
}
