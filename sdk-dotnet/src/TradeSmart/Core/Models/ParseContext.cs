using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Models;

/// <summary>
/// The hooks of one model parse. Every hook receives names only (wire keys, shapes, field paths), never a value. The
/// defaults report nothing; the client and stream layers add their logging with <c>with</c>.
/// </summary>
internal sealed record ParseContext
{
    /// <summary>No endpoint, the process-wide shape registry, and hooks that report nothing.</summary>
    public static ParseContext Default { get; } = new();

    /// <summary>The endpoint named in failures and reports (<see langword="null"/>: the model name).</summary>
    public string? Endpoint { get; init; }

    /// <summary>The registry of unrecognised date-time shapes already reported.</summary>
    public UnknownShapes Shapes { get; init; } = UnknownShapes.Default;

    /// <summary>Called once per unrecognised date-time shape (digits shown as <c>9</c>).</summary>
    public Action<string> OnUnknownShape { get; init; } = static _ => { };

    /// <summary>
    /// Called once per record whose lenient fields failed and became <see langword="null"/>: the endpoint (or model)
    /// name and the sorted wire keys.
    /// </summary>
    public Action<string, IReadOnlyList<string>> OnLenientFields { get; init; } = static (_, _) => { };

    /// <summary>Called when a stream message fails its model and is delivered as an <c>UnknownMessage</c>.</summary>
    public Action<ModelParseException> OnStreamFailure { get; init; } = static _ => { };

    /// <summary>The name used in failures and reports: the endpoint, or else <paramref name="model"/>.</summary>
    public string Subject(string model) => Endpoint ?? model;
}
