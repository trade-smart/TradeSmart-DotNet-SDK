using System.Collections.ObjectModel;
using System.Globalization;

namespace TradeSmartOnline.Sdk.Errors;

/// <summary>One failed check of a <see cref="RequestValidationException"/> (contract §4.1).</summary>
public sealed record FieldError
{
    /// <summary>Creates the entry.</summary>
    /// <param name="loc">
    /// The path of the failing field: wire keys (<see cref="string"/>) and list indexes (<see cref="int"/>), such as
    /// <c>["qty"]</c>; empty for a rule that spans several fields. It is copied.
    /// </param>
    /// <param name="msg">An English description that never contains the value.</param>
    /// <param name="type">A short machine-readable kind, such as <c>value_error</c> or <c>enum</c>.</param>
    /// <exception cref="ArgumentException">An element of <paramref name="loc"/> is neither a string nor an int.</exception>
    public FieldError(IReadOnlyList<object> loc, string msg, string type)
    {
        ArgumentNullException.ThrowIfNull(loc);
        ArgumentNullException.ThrowIfNull(msg);
        ArgumentNullException.ThrowIfNull(type);
        object[] copy = [.. loc];
        foreach (object part in copy)
        {
            if (part is not (string or int))
            {
                throw new ArgumentException("loc elements are strings or ints", nameof(loc));
            }
        }

        Loc = new ReadOnlyCollection<object>(copy);
        Msg = msg;
        Type = type;
    }

    /// <summary>The path of the failing field (wire keys and list indexes); empty for a cross-field rule.</summary>
    public IReadOnlyList<object> Loc { get; }

    /// <summary>An English description that never contains the value.</summary>
    public string Msg { get; }

    /// <summary>A short machine-readable kind, such as <c>value_error</c>, <c>enum</c> or <c>greater_than_equal</c>.</summary>
    public string Type { get; }

    /// <summary>The path joined with dots (<c>legs.1.qty</c>), or <see cref="Msg"/> for a cross-field rule.</summary>
    internal string Name => Loc.Count == 0
        ? Msg
        : string.Join(".", Loc.Select(part => Convert.ToString(part, CultureInfo.InvariantCulture)));

    /// <inheritdoc />
    public bool Equals(FieldError? other) =>
        other is not null && Msg == other.Msg && Type == other.Type && Loc.SequenceEqual(other.Loc);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Msg);
        hash.Add(Type);
        foreach (object part in Loc)
        {
            hash.Add(part);
        }

        return hash.ToHashCode();
    }

    /// <summary>The entry as <c>&lt;path&gt;: &lt;msg&gt; (&lt;type&gt;)</c>.</summary>
    public override string ToString() => Loc.Count == 0 ? $"{Msg} ({Type})" : $"{Name}: {Msg} ({Type})";
}
