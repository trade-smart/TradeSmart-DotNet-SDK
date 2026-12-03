using System.Diagnostics.CodeAnalysis;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// The one pinned list of conformance cases C# cannot express (conformance README "Inexpressible cases"):
/// <c>"&lt;file&gt;:&lt;case name&gt;"</c> to the reason. A vector test skips a case only through <see cref="Skip"/>, which
/// fails for a case that is not listed, and calls <see cref="Ran"/> for every case it runs, which fails for a listed
/// case, so a skip is never unlisted and a listed case never runs. <see cref="CompletenessTests"/> checks that every
/// listed name still exists and that every case of every vector file is given to its test class.
/// </summary>
internal static class Skips
{
    /// <summary>A typed C# parameter cannot receive an integer: the call does not compile.</summary>
    private const string IntegerForString = "a string parameter cannot receive an integer (the call does not compile)";

    /// <summary>A typed C# parameter cannot receive a boolean: the call does not compile.</summary>
    private const string BooleanForString = "a string parameter cannot receive a boolean (the call does not compile)";

    /// <summary>A boolean for a <see cref="long"/> quantity.</summary>
    private const string BooleanForQuantity = "Quantity is a long? property: a boolean does not compile";

    /// <summary>A boolean for a price.</summary>
    private const string BooleanForPrice =
        "a price is a PriceInput: there is no conversion from bool (the call does not compile)";

    /// <summary>The listed cases (17) and why each cannot be written in C#.</summary>
    public static IReadOnlyDictionary<string, string> List { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // read_payloads.json
        ["read_payloads.json:error_order_history_integer_id"] = IntegerForString + ": an order id is a string",
        ["read_payloads.json:error_quote_integer_token"] = IntegerForString + ": a token is a string",
        ["read_payloads.json:error_historical_data_float_time"] =
            "a time is a TimeInput: its double conversion is [Obsolete(error: true)] (the call does not compile)",
        ["read_payloads.json:error_historical_data_text_time"] =
            "a time is a TimeInput: there is no conversion from text (the call does not compile)",

        // order_validation.json
        ["order_validation.json:error_integer_algo_id"] = IntegerForString + ": AlgoId is a string",
        ["order_validation.json:error_boolean_algo_id"] = BooleanForString + ": AlgoId is a string",
        ["order_validation.json:error_boolean_quantity"] = BooleanForQuantity,
        ["order_validation.json:gtt_error_place_integer_tag"] = IntegerForString + ": Tag is a string",
        ["order_validation.json:gtt_error_place_boolean_trigger_value"] = BooleanForPrice + ": TriggerValue",
        ["order_validation.json:gtt_error_modify_integer_alert_id"] = IntegerForString + ": an alert id is a string",
        ["order_validation.json:gtt_error_cancel_integer_alert_id"] = IntegerForString + ": an alert id is a string",

        // oco_requests.json
        ["oco_requests.json:error_place_boolean_quantity"] = BooleanForQuantity,
        ["oco_requests.json:error_place_boolean_trigger_value"] = BooleanForPrice + ": OcoLeg.TriggerValue",
        ["oco_requests.json:error_cancel_integer_alert_id"] = IntegerForString + ": an alert id is a string",

        // slice_plan.json
        ["slice_plan.json:quantity_fraction_is_an_error"] = "Quantity is a long? property: a fraction does not compile",
        ["slice_plan.json:quantity_boolean_is_an_error"] = BooleanForQuantity,
        ["slice_plan.json:max_slices_boolean_is_an_error"] = "MaxSlices is an int property: a boolean does not compile",
    };

    /// <summary>Whether <paramref name="file"/>:<paramref name="caseName"/> is listed.</summary>
    private static bool IsListed(string file, string caseName) => List.ContainsKey(file + ":" + caseName);

    /// <summary>
    /// Skips <paramref name="file"/>:<paramref name="caseName"/> with its listed reason; fails the test when the case is
    /// not listed.
    /// </summary>
    [DoesNotReturn]
    public static void Skip(string file, string caseName)
    {
        string key = file + ":" + caseName;
        Assert.True(List.TryGetValue(key, out string? reason), key + " is skipped but not in Skips.List");
        Assert.Skip("inexpressible in C#: " + reason);
        throw new InvalidOperationException("unreachable");
    }

    /// <summary>Marks a case as run: fails the test when it is listed (a listed case must not run).</summary>
    public static void Ran(string file, string caseName) =>
        Assert.False(IsListed(file, caseName), file + ":" + caseName + " is in Skips.List but ran");
}
