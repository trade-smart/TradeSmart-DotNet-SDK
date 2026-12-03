using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Core.Validation;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Endpoints;

/// <summary>
/// The GTT writes <c>PlaceGTTOrder</c>, <c>ModifyGTTOrder</c> and <c>CancelGTTOrder</c> (contract §2.8, §4.2.1, §5.2;
/// Python <c>endpoints/gtt.py</c>), and the alert write spec the OCO writes share. The GTT reads live in
/// <see cref="OrderBookEndpoints"/>. The writes are state-changing: sent at most once, never retried, success only on
/// the endpoint's word with a non-blank <c>al_id</c> and no <c>emsg</c> (the classifier), <c>Invalid Oi</c> on a modify
/// or cancel a rejection, anything else an unknown outcome pointing to <c>pending_gtts()</c>.
/// </summary>
internal static class GttEndpoints
{
    private const string PlaceName = "PlaceGTTOrder";
    private const string ModifyName = "ModifyGTTOrder";
    private const string CancelName = "CancelGTTOrder";
    private const string AlertIdKey = "al_id";

    /// <summary><c>PlaceGtt(p)</c>: returns the acknowledgement's <c>al_id</c>.</summary>
    /// <exception cref="RequestValidationException">A parameter is invalid (an OCO alert type included).</exception>
    public static CallSpec<string> PlaceGtt(string uid, SdkLog log, PlaceGttParams parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        return Write(PlaceName, OrderValidation.PlaceGtt(uid, parameters), sent: null, log);
    }

    /// <summary>
    /// <c>ModifyGtt(alertId, p)</c>: returns the acknowledgement's <c>al_id</c> as the server sent it, with one DEBUG
    /// line on <c>tradesmart</c> when it differs from <paramref name="alertId"/>.
    /// </summary>
    /// <exception cref="RequestValidationException">A parameter is invalid (an unset validity included).</exception>
    public static CallSpec<string> ModifyGtt(string uid, SdkLog log, string? alertId, ModifyGttParams parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        OrderedMap payload = OrderValidation.ModifyGtt(uid, alertId, parameters);
        return Write(ModifyName, payload, (string)payload[AlertIdKey]!, log);
    }

    /// <summary><c>CancelGtt(alertId)</c>: as <see cref="ModifyGtt"/> for the returned id.</summary>
    /// <exception cref="RequestValidationException">On <c>al_id</c>.</exception>
    public static CallSpec<string> CancelGtt(string uid, SdkLog log, string? alertId)
    {
        OrderedMap payload = OrderValidation.CancelAlert(uid, alertId);
        return Write(CancelName, payload, (string)payload[AlertIdKey]!, log);
    }

    /// <summary>
    /// A GTT or OCO write: state-changing (never retried); the classifier already required the success word, a
    /// non-blank <c>al_id</c> and no <c>emsg</c>. The result and the outcome id is that <c>al_id</c>, exactly as
    /// received; when it differs from <paramref name="sent"/> one DEBUG line says so (no ids).
    /// </summary>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="payload">The validated payload.</param>
    /// <param name="sent">The alert id sent (modify, cancel), or <see langword="null"/> (place).</param>
    /// <param name="log">The SDK's loggers.</param>
    public static CallSpec<string> Write(string endpoint, OrderedMap payload, string? sent, SdkLog log) => new(
        endpoint,
        payload,
        (classified, response) =>
        {
            string returned = classified is Classified.Ok { Body: IReadOnlyDictionary<string, object?> body }
                && body.TryGetValue(AlertIdKey, out object? value)
                && value is string id
                && !Whitespace.IsBlank(id)
                ? id
                : throw new OrderStatusUnknownException(
                    endpoint,
                    endpoint + " was accepted by the server but the acknowledgement carried no alert id; check"
                        + " pending_gtts() before acting",
                    response.HttpStatus,
                    response.BodyText);
            if (sent is not null && !string.Equals(returned, sent, StringComparison.Ordinal))
            {
                log.Write(
                    LogCategory.Root,
                    LogLevel.Debug,
                    endpoint + ": the acknowledged alert id differs from the one sent");
            }

            return returned;
        },
        stateChanging: true,
        ackId: id => id);
}
