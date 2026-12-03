using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Validation;

/// <summary>
/// The client-side validation of the OCO writes and their nested wire bodies (contract §2.9; Python
/// <c>models/oco.py</c>, <c>endpoints/oco.py</c>; Java <c>OcoValidation</c>).
/// </summary>
/// <remarks>
/// Every field is checked and every failure reported in one <see cref="RequestValidationException"/>, each entry's
/// <c>loc</c> the wire path of the field: a shared field under its bare key (<c>exch</c>, <c>prd</c>, <c>qty</c>,
/// <c>trantype</c>, <c>ret</c>, <c>validity</c>, <c>remarks</c>, <c>al_id</c>), a trigger value under
/// <c>oivariable</c>, its index (0 stop-loss, 1 target) and <c>d</c>, a leg's order field under the leg's key
/// (<c>place_order_params</c> for the stop-loss, <c>place_order_params_leg2</c> for the target) and <c>prctyp</c> /
/// <c>prc</c> / <c>trgprc</c>. The side rule (BUY: the stop-loss trigger above the target trigger; SELL: below; never
/// equal; compared as numbers, never as text) runs only when both triggers and the side are valid, and fails on
/// <c>oivariable</c>. Messages never contain a value.
/// </remarks>
internal static class OcoValidation
{
    /// <summary>The stop-loss leg's wire key (always slot <c>x</c>).</summary>
    private const string StopLossKey = "place_order_params";

    /// <summary>The target leg's wire key (always slot <c>y</c>).</summary>
    private const string TargetKey = "place_order_params_leg2";

    private const string Oivariable = "oivariable";
    private const string Api = "API";

    /// <summary>
    /// The <c>PlaceOCOOrder</c> body: <c>uid, tsym, exch, validity, ai_t, oivariable, place_order_params,
    /// place_order_params_leg2</c>.
    /// </summary>
    /// <exception cref="RequestValidationException">A parameter is invalid.</exception>
    public static OrderedMap PlaceOco(string uid, PlaceOcoParams p) => Body(
        uid,
        modify: false,
        alertId: null,
        new Fields(
            p.Exchange, p.Tradingsymbol, p.TransactionType, p.Quantity, p.Product, p.StopLoss, p.Target, p.Tag,
            p.Validity, p.AlertValidity));

    /// <summary>
    /// The <c>ModifyOCOOrder</c> body: the <c>PlaceOCOOrder</c> keys with <c>al_id</c> second. The validities have no
    /// defaults: unset is <c>missing</c> on <c>ret</c> / <c>validity</c>.
    /// </summary>
    /// <exception cref="RequestValidationException">A parameter is invalid.</exception>
    public static OrderedMap ModifyOco(string uid, string? alertId, ModifyOcoParams p) => Body(
        uid,
        modify: true,
        alertId,
        new Fields(
            p.Exchange, p.Tradingsymbol, p.TransactionType, p.Quantity, p.Product, p.StopLoss, p.Target, p.Tag,
            p.Validity, p.AlertValidity));

    private static OrderedMap Body(string uid, bool modify, string? alertId, Fields f)
    {
        var errors = new List<FieldError>();
        var v = new Checks();
        string? alId = modify ? v.NonBlank(alertId, "al_id") : null;
        string exch = v.Exchange(f.Exchange);
        if (v.Ok("exch") && !OrderValidation.AlertExchanges.Contains(exch))
        {
            v.Fail("exch", "value_error", "an OCO is offered on NSE, NFO, BSE, BFO and MCX only");
        }

        string tsym = v.Text(f.Tradingsymbol, "tsym");
        string trantype = v.TransactionType(f.TransactionType);
        string prd = v.Product(f.Product);
        if (v.Ok("prd") && !OrderValidation.AlertProducts.Contains(prd))
        {
            v.Fail("prd", "value_error", "an OCO order's product must be CNC, NRML or CO (not MIS, BO or MTF)");
        }

        long qty = v.Quantity(f.Quantity, "qty", 1);
        string ret = v.Validity(f.Validity);
        string validity = v.GttValidity(f.AlertValidity);
        string? remarks = f.Tag is null ? null : v.NonBlank(f.Tag, "remarks");
        errors.AddRange(v.Errors);

        Leg stopLoss = CheckLeg(StopLossKey, 0, f.StopLoss, errors);
        Leg target = CheckLeg(TargetKey, 1, f.Target, errors);

        // The side rule, only when both triggers and the side are valid (web terminal, no last price).
        bool buy = trantype == TransactionType.BUY.Wire;
        if (stopLoss.Trigger is { } sl && target.Trigger is { } tg && v.Ok("trantype"))
        {
            int order = sl.Value.CompareTo(tg.Value);
            if (buy && order <= 0)
            {
                errors.Add(new FieldError(
                    [Oivariable], "a BUY OCO needs the stop-loss trigger above the target trigger", "value_error"));
            }
            else if (!buy && order >= 0)
            {
                errors.Add(new FieldError(
                    [Oivariable], "a SELL OCO needs the stop-loss trigger below the target trigger", "value_error"));
            }
        }

        if (errors.Count > 0 || stopLoss.Trigger is null || target.Trigger is null)
        {
            throw new RequestValidationException(errors);
        }

        var shared = new Shared(uid, tsym, exch, trantype, prd, ret, OrderValidation.Integer(qty), remarks);
        var o = new OrderedMap();
        o.Set("uid", uid);
        if (alId is not null)
        {
            o.Set("al_id", alId);
        }

        o.Set("tsym", tsym);
        o.Set("exch", exch);
        o.Set("validity", validity);
        o.Set("ai_t", buy ? GttAlertType.OCO_BUY.Wire : GttAlertType.OCO_SELL.Wire);
        o.Set(
            Oivariable,
            new object?[] { Variable("x", stopLoss.Trigger.Value.Text), Variable("y", target.Trigger.Value.Text) });
        o.Set(StopLossKey, LegWire(shared, stopLoss));
        o.Set(TargetKey, LegWire(shared, target));
        return o;
    }

    /// <summary>
    /// Checks one leg; its failures are added to <paramref name="errors"/> under their wire path. A missing leg is
    /// <c>missing</c> on the leg's key.
    /// </summary>
    private static Leg CheckLeg(string key, int index, OcoLeg? leg, List<FieldError> errors)
    {
        if (leg is null)
        {
            errors.Add(new FieldError([key], "is required", "missing"));
            return new Leg(null, "", CheckedPrice.Failed, null);
        }

        var tv = new Checks();
        CheckedPrice trigger = tv.SignedPrice(leg.TriggerValue, "d");
        if (tv.Ok("d") && trigger.Value <= 0)
        {
            tv.Fail("d", "greater_than", "must be greater than 0");
        }

        Nest(errors, tv, [Oivariable, index]);

        var lv = new Checks();
        string prctyp = lv.OrderType(leg.OrderType);
        CheckedPrice prc = lv.OrderPrice(leg.Price, prctyp);
        CheckedPrice? trgprc = lv.Price(leg.TriggerPrice, "trgprc");
        if (lv.Ok("prctyp"))
        {
            bool stop = Checks.StopTypes.Contains(prctyp);
            if (lv.Ok("prc") && !Checks.MarketTypes.Contains(prctyp) && prc.Value <= 0)
            {
                lv.Fail("prc", "value_error", "price must be greater than 0 for " + prctyp + " orders");
            }

            if (lv.Ok("trgprc") && stop && (trgprc is null || trgprc.Value.Value <= 0))
            {
                lv.Fail("trgprc", "value_error", "trigger_price is required and must be greater than 0 for " + prctyp);
            }
            else if (lv.Ok("trgprc") && !stop && trgprc is not null)
            {
                lv.Fail("trgprc", "value_error", "trigger_price applies to SL-LMT and SL-MKT orders only");
            }
        }

        Nest(errors, lv, [key]);
        return new Leg(tv.Ok("d") ? trigger : null, prctyp, prc, trgprc);
    }

    /// <summary>Adds <paramref name="checks"/>' errors to <paramref name="errors"/>, each <c>loc</c> after <paramref name="prefix"/>.</summary>
    private static void Nest(List<FieldError> errors, Checks checks, object[] prefix)
    {
        foreach (FieldError e in checks.Errors)
        {
            errors.Add(new FieldError([.. prefix, .. e.Loc], e.Msg, e.Type));
        }
    }

    private static OrderedMap Variable(string name, string trigger)
    {
        var o = new OrderedMap();
        o.Set("var_name", name);
        o.Set("d", trigger);
        return o;
    }

    /// <summary>A leg: <c>tsym, exch, trantype, prctyp, prd, ret, actid, uid, qty, prc, ordersource[, trgprc][, remarks]</c>.</summary>
    private static OrderedMap LegWire(Shared s, Leg leg)
    {
        var o = new OrderedMap();
        o.Set("tsym", s.Tsym);
        o.Set("exch", s.Exch);
        o.Set("trantype", s.Trantype);
        o.Set("prctyp", leg.Prctyp);
        o.Set("prd", s.Prd);
        o.Set("ret", s.Ret);
        o.Set("actid", s.Uid);
        o.Set("uid", s.Uid);
        o.Set("qty", s.Qty);
        o.Set("prc", leg.Prc.Text);
        o.Set("ordersource", Api);
        if (leg.Trgprc is { } trgprc)
        {
            o.Set("trgprc", trgprc.Text);
        }

        if (s.Remarks is not null)
        {
            o.Set("remarks", s.Remarks);
        }

        return o;
    }

    /// <summary>The OCO's fields, as the caller set them.</summary>
    private sealed record Fields(
        Exchange? Exchange,
        string? Tradingsymbol,
        TransactionType? TransactionType,
        long? Quantity,
        Product? Product,
        OcoLeg? StopLoss,
        OcoLeg? Target,
        string? Tag,
        Validity? Validity,
        GttValidity? AlertValidity);

    /// <summary>One checked leg: its trigger (<see langword="null"/> when invalid) and its order fields.</summary>
    private sealed record Leg(CheckedPrice? Trigger, string Prctyp, CheckedPrice Prc, CheckedPrice? Trgprc);

    /// <summary>The fields both legs share, already checked.</summary>
    private sealed record Shared(
        string Uid, string Tsym, string Exch, string Trantype, string Prd, string Ret, string Qty, string? Remarks);
}
