using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Validation;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Endpoints;

/// <summary>
/// The OCO writes <c>PlaceOCOOrder</c>, <c>ModifyOCOOrder</c> and <c>CancelOCOOrder</c> (contract §2.9, §4.2.1, §5.6;
/// Python <c>endpoints/oco.py</c>). State-changing like the GTT writes, through the same spec
/// (<see cref="GttEndpoints.Write"/>): never retried, an ambiguous outcome is <see cref="OrderStatusUnknownException"/>
/// pointing to <c>pending_gtts()</c>, success only on the observed word with a non-blank <c>al_id</c>. The result is the
/// alert id.
/// </summary>
internal static class OcoEndpoints
{
    private const string PlaceName = "PlaceOCOOrder";
    private const string ModifyName = "ModifyOCOOrder";
    private const string CancelName = "CancelOCOOrder";
    private const string AlertIdKey = "al_id";

    /// <summary><c>PlaceOco(p)</c>: returns the acknowledgement's <c>al_id</c>.</summary>
    /// <exception cref="RequestValidationException">A parameter is invalid.</exception>
    public static CallSpec<string> PlaceOco(string uid, SdkLog log, PlaceOcoParams parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        return GttEndpoints.Write(PlaceName, OcoValidation.PlaceOco(uid, parameters), sent: null, log);
    }

    /// <summary>
    /// <c>ModifyOco(alertId, p)</c>: the whole OCO again; returns the acknowledgement's <c>al_id</c> as the server sent
    /// it, with one DEBUG line on <c>tradesmart</c> when it differs from <paramref name="alertId"/>.
    /// </summary>
    /// <exception cref="RequestValidationException">A parameter is invalid (an unset validity included).</exception>
    public static CallSpec<string> ModifyOco(string uid, SdkLog log, string? alertId, ModifyOcoParams parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        OrderedMap payload = OcoValidation.ModifyOco(uid, alertId, parameters);
        return GttEndpoints.Write(ModifyName, payload, (string)payload[AlertIdKey]!, log);
    }

    /// <summary><c>CancelOco(alertId)</c>: as <see cref="ModifyOco"/> for the returned id.</summary>
    /// <exception cref="RequestValidationException">On <c>al_id</c>.</exception>
    public static CallSpec<string> CancelOco(string uid, SdkLog log, string? alertId)
    {
        OrderedMap payload = OrderValidation.CancelAlert(uid, alertId);
        return GttEndpoints.Write(CancelName, payload, (string)payload[AlertIdKey]!, log);
    }
}
