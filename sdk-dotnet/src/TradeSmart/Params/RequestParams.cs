namespace TradeSmartOnline.Sdk.Params;

/// <summary>The options of the low-level <c>TradeSmart.Request</c> (contract §2.5). Immutable and reusable.</summary>
public sealed record RequestParams
{
    /// <summary>
    /// Whether the call changes state (required: leaving it unset is an <see cref="ArgumentException"/>). A
    /// state-changing call is sent at most once and never retried; an ambiguous outcome is
    /// <c>OrderStatusUnknownException</c>. The order, GTT, OCO and iceberg writes and <c>GenAcsTok</c> are
    /// state-changing whatever this says.
    /// </summary>
    public bool? StateChanging { get; init; }

    /// <summary>The shape of a successful response: an object (the default) or a list.</summary>
    public Expect Expect { get; init; } = Expect.Object;
}
