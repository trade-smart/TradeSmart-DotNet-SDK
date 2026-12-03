using TradeSmartOnline.Sdk.Core.Models;

namespace TradeSmartOnline.Sdk.Models;

/// <summary>
/// An inbound stream message (contract §9.2). Each wire type <c>t</c> has its own sealed record; a message that is not
/// valid JSON, has an unknown <c>t</c>, or fails its model is an <see cref="UnknownMessage"/> with the data kept in
/// <see cref="Raw"/>.
/// </summary>
public abstract record StreamMessage
{
    /// <summary>
    /// For the SDK's own message records only. A record's copy constructor must stay protected, so a record elsewhere
    /// could still derive through it; the stream never creates or expects one.
    /// </summary>
    private protected StreamMessage()
    {
    }

    /// <summary>The message type (wire key <c>t</c>); <c>""</c> when absent.</summary>
    public string T { get; init; } = "";

    /// <summary>
    /// The wire object as received: the value of every secret key (any case, any depth) is <c>***</c>, a JSON number
    /// is its exact text, and nested objects and arrays are read-only. In wire order; never <see langword="null"/>.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Raw
    {
        get;
        init => field = ModelSupport.Map(value);
    } = ModelSupport.EmptyMap;

    /// <summary>The wire keys this message's model does not name, with their values, in wire order (read-only).</summary>
    public IReadOnlyDictionary<string, object?> Extra
    {
        get;
        init => field = ModelSupport.Map(value);
    } = ModelSupport.EmptyMap;

    /// <summary>
    /// Whether <paramref name="other"/> is the same message type with the same content: <see cref="T"/>, and
    /// <see cref="Raw"/> and <see cref="Extra"/> key by key (nested values by content, JSON numbers by their text).
    /// Each message record adds its own fields.
    /// </summary>
    /// <param name="other">The message to compare with.</param>
    /// <returns><see langword="true"/> when both hold the same content.</returns>
    public virtual bool Equals(StreamMessage? other) =>
        ReferenceEquals(this, other)
        || (other is not null
            && EqualityContract == other.EqualityContract
            && string.Equals(T, other.T, StringComparison.Ordinal)
            && ModelEquality.Same(Raw, other.Raw)
            && ModelEquality.Same(Extra, other.Extra));

    /// <summary>A hash code of the content <see cref="Equals(StreamMessage?)"/> compares.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode() =>
        HashCode.Combine(EqualityContract, ModelEquality.Hash(T), ModelEquality.Hash(Raw), ModelEquality.Hash(Extra));
}
