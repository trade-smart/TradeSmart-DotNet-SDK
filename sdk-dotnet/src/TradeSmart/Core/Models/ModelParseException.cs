namespace TradeSmartOnline.Sdk.Core.Models;

/// <summary>
/// A wire record its model cannot accept (contract §7.2): not a JSON object, a missing required field, a failing
/// protected key, or a failing field of a strict model. The message names the endpoint (or model) and the failing
/// field paths only, never a value; no inner exception is ever set.
/// </summary>
/// <remarks>Internal: it never leaves the SDK. The call path turns it into the contract's exception (contract §4.2:
/// <c>ResponseParseException</c> on a read, <c>OrderStatusUnknownException</c> on a state-changing call); the stream
/// layer delivers an <c>UnknownMessage</c> instead.</remarks>
internal sealed class ModelParseException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="model">The model name.</param>
    /// <param name="subject">The endpoint (or model) named in the message.</param>
    /// <param name="fields">The failing field paths, sorted (empty: the value is not a JSON object).</param>
    /// <param name="protectedKey">Whether a protected key failed.</param>
    public ModelParseException(string model, string subject, IReadOnlyList<string> fields, bool protectedKey)
        : base(fields.Count == 0
            ? $"Could not parse {subject} response (expected a JSON object)"
            : $"Could not parse {subject} response (fields: {string.Join(", ", fields)})")
    {
        Model = model;
        Subject = subject;
        Fields = fields;
        ProtectedKey = protectedKey;
    }

    /// <summary>The model name.</summary>
    public string Model { get; }

    /// <summary>The endpoint (or model) named in the message.</summary>
    public string Subject { get; }

    /// <summary>The failing field paths (wire keys, dotted below a list or nested model), sorted.</summary>
    public IReadOnlyList<string> Fields { get; }

    /// <summary>Whether a protected key (<c>norenordno</c>, <c>status</c>, <c>al_id</c>) failed.</summary>
    public bool ProtectedKey { get; }
}
